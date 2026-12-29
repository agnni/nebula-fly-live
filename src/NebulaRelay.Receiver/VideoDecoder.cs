using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace NebulaRelay.Receiver;

public enum FramePixelFormat { Bgra32 }
public enum FrameIntegrity { Unverified, DiagnosticUnverified, CompatibilityUnverified }
public enum DecoderMode { Strict, DiagnosticShowAll }
public sealed record DecoderProcessSample(string Code, int Pid, long? WorkingSetBytes = null,
    double? CpuSeconds = null, int? ExitCode = null);

/// <summary>
/// A single consumer owns the frame. When reuse is enabled, consumers must dispose it after
/// use and must neither copy the record nor retain views of Pixels beyond disposal.
/// </summary>
public sealed record DecodedFrame(
    long Generation, long Sequence, TimeSpan DecodedAtHost, int Width, int Height, int Stride,
    FramePixelFormat PixelFormat, VideoColor? SourceColor, FrameIntegrity Integrity, ReadOnlyMemory<byte> Pixels) : IDisposable
{
    public bool SynchronizationVerified { get; init; }
    public H264Format? InputFormat { get; init; }
    public long DecoderGeneration { get; init; }
    public PublicationStamp? IntegratedStamp { get; init; }
    internal BgraBufferLease? Lease { get; init; }
    public void Dispose() => Lease?.Dispose();
}

public sealed class FrameDispatcher
{
    private readonly Channel<DecodedFrame> frames;
    private readonly ReceiverPerformance? performance;
    private long dropped;

    public FrameDispatcher(ReceiverPerformance? performance = null)
    {
        this.performance = performance;
        frames = Channel.CreateBounded<DecodedFrame>(new BoundedChannelOptions(1)
        {
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest
        }, frame =>
        {
            Interlocked.Increment(ref dropped);
            performance?.Replaced();
            ObserveFrame?.Invoke(frame, SignalEpochDiagnostics.Event.Replaced);
            frame.Dispose();
        });
    }

    internal Action<DecodedFrame, SignalEpochDiagnostics.Event>? ObserveFrame { get; set; }

    public long Dropped => Interlocked.Read(ref dropped);
    public ChannelReader<DecodedFrame> Frames => frames.Reader;
    internal void Publish(DecodedFrame frame)
    {
        if (frames.Writer.TryWrite(frame)) ObserveFrame?.Invoke(frame, SignalEpochDiagnostics.Event.Published);
        else
        {
            ObserveFrame?.Invoke(frame, SignalEpochDiagnostics.Event.Discarded);
            frame.Dispose();
        }
    }
    internal void DiscardLast()
    {
        if (frames.Reader.TryRead(out var frame))
        {
            performance?.Cleared();
            ObserveFrame?.Invoke(frame, SignalEpochDiagnostics.Event.Cleared);
            frame.Dispose();
        }
    }
    internal void Complete() => frames.Writer.TryComplete();
}

public interface IVideoDecoder
{
    Task RunAsync(H264Format format, ChannelReader<byte[]> annexB, Action<byte[]> publish,
        Action<string> diagnostics, CancellationToken token);
}

public sealed class FfmpegVideoDecoder(string path, DecoderMode mode = DecoderMode.Strict,
    ReceiverPerformance? performance = null, bool verifyNativeRaster = false) : IVideoDecoder
{
    public event Action<DecoderProcessSample>? ProcessObserved;

    public Task RunAsync(H264Format format, ChannelReader<byte[]> annexB, Action<byte[]> publish,
        Action<string> diagnostics, CancellationToken token) =>
        RunCoreAsync(format, annexB, (pixels, _) => publish(pixels), diagnostics, token, reuseBuffers: false);

    internal Task RunLeasedAsync(H264Format format, ChannelReader<byte[]> annexB,
        Action<byte[], BgraBufferLease?> publish, Action<string> diagnostics, CancellationToken token) =>
        RunCoreAsync(format, annexB, publish, diagnostics, token, reuseBuffers: true);

    private async Task RunCoreAsync(H264Format format, ChannelReader<byte[]> annexB,
        Action<byte[], BgraBufferLease?> publish, Action<string> diagnostics, CancellationToken token, bool reuseBuffers)
    {
        if (format.Width is < 1 or > 4096 || format.Height is < 1 or > 2160)
            throw new InvalidDataException("Decoder raster exceeds the frame buffer limits.");
        string executable = Path.GetFullPath(path);
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (string arg in new[] { "-hide_banner", "-loglevel", verifyNativeRaster ? "info" : "error", "-nostats" })
            start.ArgumentList.Add(arg);
        foreach (string arg in mode == DecoderMode.DiagnosticShowAll
                     ? new[] { "-flags2", "+showall" }
                     : new[] { "-xerror", "-err_detect", "explode" })
            start.ArgumentList.Add(arg);
        foreach (string arg in new[]
        {
            "-threads", "1", "-probesize", "65536", "-analyzeduration", "0",
            "-f", "h264", "-i", "pipe:0", "-an", "-threads", "1", "-pix_fmt", "bgra",
            "-fps_mode", "passthrough", "-f", "rawvideo", "pipe:1"
        })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Unable to start FFmpeg.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var outputFormat = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ObserveProcess("decoder_process_started");
        Task sampling = SampleProcessAsync();
        Task stdin = WriteInputAsync();
        Task stdout = ReadOutputAsync();
        Task stderr = DrainErrorsAsync();
        Task exited = process.WaitForExitAsync(stop.Token);
        try
        {
            // A completed pipe on EOF may precede process exit. A failed task must stop
            // the other pipes so that FFmpeg cannot outlive its generation.
            var pending = new List<Task> { stdin, stdout, stderr, exited };
            while (pending.Count != 0)
            {
                Task completed = await Task.WhenAny(pending).ConfigureAwait(false);
                await completed.ConfigureAwait(false);
                pending.Remove(completed);
                if (completed == exited && !stdin.IsCompleted)
                    throw new IOException($"FFmpeg exited while receiving video ({process.ExitCode}).");
            }
            if (process.ExitCode != 0)
                throw new IOException($"FFmpeg exited with code {process.ExitCode}.");
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            ObserveProcess("decoder_process_sample");
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
            try { await Task.WhenAll(stdin, stdout, stderr, exited, sampling).ConfigureAwait(false); }
            catch (Exception) { /* Preserve the first pipe or process error. */ }
            ProcessObserved?.Invoke(new("decoder_process_exited", process.Id, ExitCode: process.ExitCode));
        }

        async Task WriteInputAsync()
        {
            try
            {
                await foreach (byte[] data in annexB.ReadAllAsync(stop.Token).ConfigureAwait(false))
                {
                    long start = performance is null ? 0 : Stopwatch.GetTimestamp();
                    await process.StandardInput.BaseStream.WriteAsync(data, stop.Token).ConfigureAwait(false);
                    performance?.Write.AddSince(start);
                }
            }
            finally { process.StandardInput.Close(); }
        }

        async Task ReadOutputAsync()
        {
            if (verifyNativeRaster)
                await outputFormat.Task.WaitAsync(TimeSpan.FromSeconds(10), stop.Token).ConfigureAwait(false);
            int frameSize = checked(format.Width * format.Height * 4);
            var pool = reuseBuffers ? new BgraBufferPool(frameSize, performance) : null;
            var output = process.StandardOutput.BaseStream;
            while (!stop.IsCancellationRequested)
            {
                long allocated = performance is null ? 0 : Stopwatch.GetTimestamp();
                BgraBufferLease? lease = pool?.Rent();
                try
                {
                    var pixels = lease?.Buffer ?? new byte[frameSize];
                    performance?.Allocate.AddSince(allocated);
                    long started = performance is null ? 0 : Stopwatch.GetTimestamp();
                    int read = await output.ReadAtLeastAsync(pixels, pixels.Length, false, stop.Token)
                        .ConfigureAwait(false);
                    if (read == 0) return;
                    if (read != pixels.Length) throw new InvalidDataException("FFmpeg emitted an incomplete raw frame.");
                    performance?.Read.AddSince(started);
                    long deliver = performance is null ? 0 : Stopwatch.GetTimestamp();
                    publish(pixels, lease);
                    lease = null; // Ownership was transferred to the frame.
                    performance?.Deliver.AddSince(deliver);
                }
                finally { lease?.Dispose(); }
            }
        }

        async Task DrainErrorsAsync()
        {
            bool rawOutput = false;
            while (await process.StandardError.ReadLineAsync(stop.Token).ConfigureAwait(false) is { } line)
            {
                if (verifyNativeRaster)
                {
                    if (line.StartsWith("Output #0, rawvideo,", StringComparison.Ordinal)) rawOutput = true;
                    if (!outputFormat.Task.IsCompleted && rawOutput && line.Contains("Video: rawvideo", StringComparison.Ordinal))
                    {
                        var dimensions = Regex.Match(line, @", (\d{1,5})x(\d{1,5})(?!\d)");
                        if (!line.Contains(", bgra", StringComparison.Ordinal) || !dimensions.Success ||
                            int.Parse(dimensions.Groups[1].Value) != format.Width || int.Parse(dimensions.Groups[2].Value) != format.Height)
                            throw new InvalidDataException("FFmpeg raw BGRA raster differs from the active SPS.");
                        outputFormat.TrySetResult();
                    }
                    if (!line.StartsWith('[') || line.StartsWith("[swscaler", StringComparison.Ordinal) ||
                        line.StartsWith("[out#0/", StringComparison.Ordinal) ||
                        line.Contains("not enough frames to estimate rate", StringComparison.Ordinal)) continue;
                }
                diagnostics(line);
            }
            if (verifyNativeRaster && !outputFormat.Task.IsCompleted && !stop.IsCancellationRequested)
                throw new InvalidDataException("FFmpeg exited before declaring its raw output raster.");
        }

        async Task SampleProcessAsync()
        {
            if (ProcessObserved is null) return;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false))
                ObserveProcess("decoder_process_sample");
        }

        void ObserveProcess(string code)
        {
            if (ProcessObserved is null) return;
            long? memory = null;
            double? cpu = null;
            try
            {
                process.Refresh();
                if (!process.HasExited) memory = process.WorkingSet64;
                cpu = process.TotalProcessorTime.TotalSeconds;
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            ProcessObserved?.Invoke(new(code, process.Id, memory, cpu));
        }
    }
}

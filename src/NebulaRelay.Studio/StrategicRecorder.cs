using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using NebulaRelay.Receiver;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

// Writes one local MP4 segment from already-authorized Program copies. Studio owns
// authorization. The worker owns the encoder, files and all rented buffers it accepts.
internal sealed class StrategicRecorder
{
    private const long MinimumFreeBytes = 256L * 1024 * 1024;
    private static readonly TimeSpan MaximumDuration = TimeSpan.FromMinutes(30);
    private readonly Channel<Sample> queue = Channel.CreateBounded<Sample>(new BoundedChannelOptions(2)
    {
        SingleReader = true
    });
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly int width;
    private readonly int height;
    private readonly string destination;
    private readonly string encoder;
    private readonly FramingPlan framing;
    internal enum Backend { Software, MediaFoundation, Nvenc, QuickSync }
    private readonly Backend backend;
    private string Codec => backend switch { Backend.Nvenc => "h264_nvenc", Backend.QuickSync => "h264_qsv", _ => "h264_mf" };
    private readonly bool legacy;
    private readonly int megabits;
    private long freeBytes;
    private readonly List<double> writes = [];
    private int offered;
    private int dropped;
    private int encoded;
    private string? stopReason;

    private sealed record Sample(BgraBufferLease Lease, long CopyTick, long SourceTick);
    internal sealed record Receipt(string Name, string Reason, int Offered, int Dropped, int Written,
        bool Finalized, int? EncoderPid, string? Error, string? EvidenceFile, double? PipeWriteP95Ms = null, string? EncodingMode = null);

    internal StrategicRecorder(string path, string executable, int frameWidth, int frameHeight, FramingPlan plan, Backend selected, int rate, bool baseline)
    {
        if (frameWidth is < 32 or > 1920 || frameHeight is < 32 or > 1080 ||
            (frameWidth | frameHeight) % 2 != 0 || !File.Exists(executable))
            throw new IOException("Recorder raster or local encoder is unavailable.");
        destination = Path.GetFullPath(path);
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("The recording destination already exists.");
        EnsureFreeSpace();
        width = frameWidth;
        height = frameHeight;
        encoder = executable;
        framing = plan;
        backend = selected;
        megabits = rate;
        legacy = baseline;
        Completion = Task.Run(EncodeAsync);
    }

    internal Task<Receipt> Completion { get; }
    internal bool Accepting => Volatile.Read(ref stopReason) is null && !Completion.IsCompleted;
    internal int Enqueued => offered - dropped;
    internal FramingPlan Framing => framing;
    internal string Summary => FormattableString.Invariant(
        $"{Path.GetFileName(destination)} · {framing.Output.Width} × {framing.Output.Height} · {Codec} · {backend} · {megabits} Mb/s · {Stopwatch.GetElapsedTime(started):mm\\:ss} · {Interlocked.Read(ref freeBytes) / 1073741824.0:F1} GiB");

    internal void Offer(ReadOnlySpan<byte> bgra, int rasterWidth, int rasterHeight, int stride, TimeSpan sourceTime, BgraBufferLease? shared = null)
    {
        if (!Accepting) return;
        if (rasterWidth != width || rasterHeight != height ||
            stride < width * 4 || bgra.Length < (height - 1) * stride + width * 4)
        {
            Stop("raster_changed");
            return;
        }
        if (Stopwatch.GetElapsedTime(started) >= MaximumDuration)
        {
            Stop("duration_limit");
            return;
        }
        offered++;
        int rowSize = width * 4;
        if (queue.Reader.Count >= 2) { dropped++; return; }
        var lease = stride == rowSize && shared is not null ? shared.Retain() : BgraBufferLease.RentShared(rowSize * height);
        if (stride != rowSize)
            for (int row = 0; row < height; row++)
                bgra.Slice(row * stride, rowSize).CopyTo(lease.Buffer.AsSpan(row * rowSize));
        else if (shared is null) bgra[..(rowSize * height)].CopyTo(lease.Buffer);
        if (queue.Writer.TryWrite(new(lease, Stopwatch.GetTimestamp(), sourceTime.Ticks))) return;
        lease.Dispose();
        dropped++;
    }

    internal void Stop(string reason)
    {
        Interlocked.CompareExchange(ref stopReason, reason, null);
        queue.Writer.TryComplete();
    }

    private void EnsureFreeSpace()
    {
        var drive = new DriveInfo(Path.GetPathRoot(destination)!);
        long available = drive.AvailableFreeSpace;
        Interlocked.Exchange(ref freeBytes, available);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || available < MinimumFreeBytes)
            throw new IOException("The recorder requires a local volume with at least 256 MiB free.");
    }

    private async Task<Receipt> EncodeAsync()
    {
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".partial.mp4";
        string times = temporary + ".csv";
        Process? process = null;
        Task<string>? log = null;
        bool complete = false;
        int? pid = null;
        string? error = null;
        try
        {
            await using (var ticks = new StreamWriter(new FileStream(times, FileMode.CreateNew, FileAccess.Write)))
            {
                await ticks.WriteLineAsync("submitted,copyStopwatchTick,sourceElapsed100ns");
                await foreach (var sample in queue.Reader.ReadAllAsync())
                {
                    try
                    {
                        if (process is null)
                        {
                            process = Start(temporary);
                            pid = process.Id;
                            log = process.StandardError.ReadToEndAsync();
                        }
                        if (encoded % 30 == 0) EnsureFreeSpace();
                        long beforeWrite = Stopwatch.GetTimestamp();
                        Task write = process.StandardInput.BaseStream.WriteAsync(
                            sample.Lease.Buffer.AsMemory(0, width * height * 4)).AsTask();
                        try { await write.WaitAsync(TimeSpan.FromSeconds(5)); }
                        catch (TimeoutException)
                        {
                            if (!process.HasExited) process.Kill();
                            try { await write; }
                            catch (IOException) { }
                            throw;
                        }
                        if (writes.Count < 4096) writes.Add(Stopwatch.GetElapsedTime(beforeWrite).TotalMilliseconds);
                        encoded++;
                        await ticks.WriteLineAsync(FormattableString.Invariant($"{encoded},{sample.CopyTick},{sample.SourceTick}"));
                    }
                    finally { sample.Lease.Dispose(); }
                }
            }
            if (process is not null)
            {
                process.StandardInput.Close();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                await process.WaitForExitAsync(deadline.Token);
                string detail = await log!;
                if (process.ExitCode != 0 || !File.Exists(temporary) || new FileInfo(temporary).Length == 0)
                    throw new IOException($"{Codec} failed ({process.ExitCode}). {detail}");
                File.Move(temporary, destination);
                complete = true;
            }
        }
        catch (Exception problem) when (problem is IOException or InvalidOperationException or OperationCanceledException or TimeoutException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            error = problem.Message;
        }
        finally
        {
            Stop(error is null ? "stopped" : "failed");
            while (queue.Reader.TryRead(out var remaining)) remaining.Lease.Dispose();
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill();
                        await process.WaitForExitAsync();
                    }
                    if (log is not null) await log;
                }
                finally { process.Dispose(); }
            }
        }
        return new(Path.GetFileName(destination), stopReason!, offered, dropped, encoded, complete, pid, error,
            File.Exists(times) ? Path.GetFileName(times) : null,
            writes.Count == 0 ? null : writes.Order().ElementAt((int)Math.Ceiling(.95 * writes.Count) - 1),
            $"{Codec}:{backend}");
    }

    private Process Start(string path)
    {
        var start = new ProcessStartInfo(encoder)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
        };
        if (!legacy)
        {
            start.ArgumentList.Add("-filter_threads");
            start.ArgumentList.Add("1");
        }
        string ScaleFilter()
        {
            var output = framing.Output;
            var image = framing.Image;
            if (width == output.Width && height == output.Height && image.Width == 1 && image.Height == 1)
                return FormattableString.Invariant($"format=nv12,setsar={output.SarNumerator}/{output.SarDenominator}");
            int w = Math.Max(2, (int)(image.Width * output.Width) & ~1);
            int h = Math.Max(2, (int)(image.Height * output.Height) & ~1);
            return FormattableString.Invariant(
                $"scale={w}:{h},pad={output.Width}:{output.Height}:(ow-iw)/2:(oh-ih)/2,setsar={output.SarNumerator}/{output.SarDenominator},format=nv12");
        }
        foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-n",
            "-use_wallclock_as_timestamps", "1", "-f", "rawvideo", "-pixel_format", "bgra",
            "-video_size", FormattableString.Invariant($"{width}x{height}"), "-framerate", "30", "-i", "pipe:0",
            "-an", "-vf", ScaleFilter(), "-fps_mode", "vfr", "-enc_time_base", "1:1000",
            "-c:v", Codec, "-b:v", $"{megabits}M", "-movflags", "+faststart" })
            start.ArgumentList.Add(arg);
        if (backend is Backend.Software or Backend.MediaFoundation)
        {
            start.ArgumentList.Add("-hw_encoding");
            start.ArgumentList.Add(backend == Backend.MediaFoundation ? "1" : "0");
        }
        start.ArgumentList.Add(path);
        return Process.Start(start) ?? throw new IOException("The local encoder could not be started.");
    }
}

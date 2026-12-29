using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal sealed class StudioSession
{
    private readonly object gate = new();
    private CancellationTokenSource? lifetime;
    private Task? running;

    public bool TryStart(IReceiverSession receiver, out Task completion)
    {
        lock (gate)
        {
            if (running is { IsCompleted: false })
            {
                completion = running;
                return false;
            }
            var source = new CancellationTokenSource();
            lifetime = source;
            completion = running = Task.Run(async () =>
            {
                try { await receiver.RunAsync(source.Token).ConfigureAwait(false); }
                finally
                {
                    lock (gate)
                    {
                        lifetime = null;
                        source.Dispose();
                    }
                }
            });
            return true;
        }
    }

    public async Task StopAsync()
    {
        Task? finish;
        lock (gate)
        {
            lifetime?.Cancel();
            finish = running;
        }
        if (finish is not null) await finish.ConfigureAwait(false);
    }

    public static IReceiverSession Create(StudioOptions options, StudioEngine engine,
        Action<ReceiverTrace> observer, Action endOfReplay, ReceiverPerformance? performance = null, NativeAttemptJournal? journal = null,
        SubscriptionRecovery? recovery = null, Func<ILiveViewTransport>? validationTransport = null)
    {
#if PHYSICAL_PROGRAM_PROTECTION
        if (!options.PhysicalBatteryBench || !options.RecoveryLab || options.Capture is not null ||
            validationTransport is not null || engine != StudioEngine.Native || options.LabActions ||
            options.Benchmark is not null || options.PhysicalProgramProtection is null ||
            !options.IntegratedNative || !options.IntegratedR1 || journal is not { IsPhysicalBatteryCapture: true } ||
            recovery is not { AssistedEnabled: true })
            throw new InvalidOperationException("The physical edition rejects replay and simulated transport.");
        return CompatibilityEngine.ForPhysicalBatteryBench(options.Ffmpeg, observer, performance, journal, recovery);
#else
        if (validationTransport is not null && (options.PhysicalBatteryBench || options.Capture is null ||
            engine != StudioEngine.Native || !options.IntegratedR1 || !options.IntegratedNative))
            throw new InvalidOperationException("R1 validation requires isolated offline Native replay.");
        if (options.PhysicalBatteryBench)
            return CompatibilityEngine.ForPhysicalBatteryBench(options.Ffmpeg, observer, performance,
                journal ?? throw new InvalidOperationException("The battery run requires a journal."), recovery);
        TimeSpan duration = TimeSpan.FromSeconds(options.Capture is null ? 60 : 80);
        var advanced = new ReceiverOptions { MaximumRecoveries = 0, MaximumSessionDuration = duration, ReuseBgraBuffers = true };
        bool native = engine.NativeRaster();
        bool recover = engine == StudioEngine.Native40;
        bool extended = engine == StudioEngine.Native80;
        TimeSpan? syncLimit = engine == StudioEngine.Native ? options.NativeSyncLimit : null;
        if (options.Capture is null)
            return engine == StudioEngine.Advanced
                ? ReceiverEngine.ForGoggles(options.Ffmpeg, advanced, observer, performance)
                : CompatibilityEngine.ForGoggles(options.Ffmpeg, duration, observer, performance, native, recover, journal, syncLimit, recovery, extended);

        string path = Path.Combine(options.Capture, "udp-datagrams.bin");
        ILiveViewTransport OpenReplay() => validationTransport?.Invoke() ?? new CaptureTransport(path, endOfReplay);
        return engine == StudioEngine.Advanced
            ? new ReceiverEngine(_ => ValueTask.FromResult(OpenReplay()), new FfmpegVideoDecoder(options.Ffmpeg, performance: performance),
                advanced, observer, performance)
            : CompatibilityEngine.ForReplay(options.Ffmpeg, OpenReplay, duration, observer, performance, native, recover, journal,
                syncLimit, recovery, extended, options.AccessUnitAssembler);
#endif
    }
}

/// <summary>Studio playback uses a captured UDP source without opening a network socket.</summary>
internal sealed class CaptureTransport(string path, Action endOfReplay) : ILiveViewTransport, ILiveViewReplayBoundary
{
    private readonly BinaryReader records = new(File.OpenRead(path));
    private readonly Stopwatch elapsed = new();
    private (double Seconds, byte[] Bytes)? pending;
    private ushort? recordedId = ushort.Parse(File.ReadAllText(
        Path.Combine(Path.GetDirectoryName(path)!, "recorded-liveview-id.txt")),
        System.Globalization.CultureInfo.InvariantCulture);
    private ushort session;
    private bool ended;
    public bool EndOfCapture => ended;

    public ValueTask SendAsync(ReadOnlyMemory<byte> packet, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!elapsed.IsRunning && packet.Length == 48)
        {
            session = BinaryPrimitives.ReadUInt16LittleEndian(packet.Span[2..]);
            elapsed.Start();
        }
        return ValueTask.CompletedTask;
    }

    public async ValueTask<byte[]> ReceiveAsync(CancellationToken token)
    {
        if (pending is null)
        {
            if (records.BaseStream.Position == records.BaseStream.Length)
            {
                if (!ended) { ended = true; endOfReplay(); }
                await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
                throw new OperationCanceledException(token);
            }
            double time = records.ReadDouble();
            int size = records.ReadInt32();
            if (!double.IsFinite(time) || time < 0 || size is < 8 or > 32767)
                throw new InvalidDataException("Invalid capture record.");
            byte[] packet = records.ReadBytes(size);
            if (packet.Length != size) throw new EndOfStreamException();
            pending = (time, packet);
        }

        var next = pending.Value;
        double delay = next.Seconds - elapsed.Elapsed.TotalSeconds;
        if (delay > 0) await Task.Delay(TimeSpan.FromSeconds(delay), token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        pending = null;
        byte[] bytes = next.Bytes;
        if (bytes[7] == PacketParser.HeaderXor(bytes))
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2));
            recordedId ??= id;
            if (id == recordedId)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), session);
                bytes[7] = PacketParser.HeaderXor(bytes);
            }
            else if (id == session)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), unchecked((ushort)(session + 1)));
                bytes[7] = PacketParser.HeaderXor(bytes);
            }
        }
        return bytes;
    }

    public void Dispose() => records.Dispose();
}

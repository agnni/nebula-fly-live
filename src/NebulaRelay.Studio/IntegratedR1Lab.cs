using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Goggles3.Core;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal static partial class IntegratedR1Lab
{
    private sealed record Plan(string Name, string Udp, string Ffmpeg, string Output);
    private sealed record Datagram(double At, byte[] Bytes);

    public static async Task<int> RunAsync(string planPath)
    {
        var plan = JsonSerializer.Deserialize<Plan>(File.ReadAllText(planPath)) ??
            throw new InvalidDataException("Plan missing.");
        string mode = plan.Name;
        bool finite = mode is "disabled" or "idle" or "on";
        bool sends = mode is "success" or "dependent" or "timeout" or "cancel";
        bool restores = mode is "success" or "spontaneous";
        Directory.CreateDirectory(plan.Output);
        var input = ReadTape(plan.Udp);
        var prefix = finite ? input : input.Where(d => d.At <= 1.1).ToArray();
        var reply = finite ? [] : BuildReply(prefix);
        if (mode == "dependent")
        {
            // The shared fixture prepends an archived P group before its IDR.
            int count = reply[0].Bytes[17] & 127;
            reply = reply[..count];
        }
        var tape = new Tape(prefix, finite, mode is "success" or "dependent" ? reply : []);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(finite ? 110 : 22));
        await using var journal = new NativeAttemptJournal(Path.Combine(plan.Output, "trace"), Guid.NewGuid(),
            Path.Combine(plan.Output, "protocol"), TimeSpan.FromSeconds(finite ? 145 : 30), physicalBatteryCapture: true);
        var probe = mode == "disabled" ? null : SubscriptionRecovery.ForIntegrated(journal,
            mode == "success" ? null : TimeSpan.FromMilliseconds(350),
            mode == "success" ? null : TimeSpan.FromMilliseconds(300),
            mode == "success" ? null : TimeSpan.FromSeconds(3));
        var initial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signal = new SignalFreshness();
        signal.ProtectProgram(OutputMode.Black);
        probe?.SetProgramBlack(true);
        var processes = new List<DecoderProcessSample>();
        var presented = new Dictionary<long,int>();
        var gate = new object();
        PublicationStamp? old = null;
        bool blocked = false;
        long retired = 0;
        int buffered = 0;
        var engine = CompatibilityEngine.ForReplay(plan.Ffmpeg, () => tape, TimeSpan.FromSeconds(finite ? 115 : 26),
            Observe, new ReceiverPerformance(), nativeRaster: true, journal: journal, recovery: probe, accessUnits: true);
        engine.ConfigureIntegrated(new SourceId(Guid.NewGuid()), 1, observeContinuity: false);
        var manager = engine.Integrated!;
        Require(probe?.CanConfirmGogglesCamera != true && probe?.Request() != true, "Guards before acquisition");
        var task = engine.RunAsync(stop.Token);
        var consumer = ConsumeAsync();
        try
        {
            await initial.Task.WaitAsync(TimeSpan.FromSeconds(9));
            if (!finite)
            {
                var active = probe!;
                await WaitAsync(() => active.CanConfirmGogglesCamera, TimeSpan.FromSeconds(9));
                blocked = manager.EnterPublication(old) is null;
                Require(blocked, "Late publication rejected after retirement");
                Require(!active.Request(), "Missing goggles confirmation");
                active.SetProgramBlack(false);
                Require(!active.ConfirmGogglesCamera(), "Manual black required");
                active.SetProgramBlack(true);
                Require(active.ConfirmGogglesCamera() && !active.ConfirmGogglesCamera(), "One separate goggles confirmation");
                Require(!active.Request(), "Post-confirmation delay");
                await WaitAsync(() => active.Available, TimeSpan.FromSeconds(9));
                if (mode == "spontaneous")
                    tape.ScheduleSpontaneous(reply, () => Require(active.Request(), "Queue at spontaneous RX"));
                else
                {
                    Require(active.Request(), "Renewal accepted");
                    Require(!active.Request(), "Duplicate renewal blocked");
                    await tape.Renewed.Task.WaitAsync(TimeSpan.FromSeconds(3));
                }
                if (mode == "cancel") await stop.CancelAsync();
                if (restores)
                {
                    await recovered.Task.WaitAsync(TimeSpan.FromSeconds(8));
                    Require(manager.Read().Generation.Transport == 1, "Transport generation retained");
                    Require(!active.Request(), "A second renewal is forbidden");
                    Require(manager.EnterPublication(old) is null, "Late publication rejected after recovery");
                    lock (gate)
                        Require(signal.ProgramHeld && !signal.Resume(engine.Elapsed, true), "Program remains latched");
                    await stop.CancelAsync();
                }
            }
            await task.WaitAsync(TimeSpan.FromSeconds(finite ? 111 : 12));
        }
        finally
        {
            await stop.CancelAsync();
            await task;
            await consumer;
        }
        await journal.DisposeAsync();
        var result = tape.Snapshot();
        Require(result.Handshakes.Length == (sends ? 2 : 1), "Expected subscription count");
        Require(result.Handshakes.All(packet => packet.Length == 48 && packet.SequenceEqual(result.Handshakes[0])),
            "Same session and bytes");
        Require(result.AckMatches, "Exact ACK oracle");
        Require(tape.Closed && journal.Lost == 0 && !manager.Read().TransportOpen, "Closed transport and journal");
        Require(presented.ContainsKey(1) && (!finite ? presented.ContainsKey(2) == restores : true), "Expected Source recovery");
        Require(signal.ProgramHeld && signal.ManualProgramMode == OutputMode.Black, "Program protected throughout");
        var started = processes.Where(p => p.Code == "decoder_process_started").Select(p => p.Pid).Order().ToArray();
        var exited = processes.Where(p => p.Code == "decoder_process_exited").Select(p => p.Pid).Order().ToArray();
        Require(started.SequenceEqual(exited), "Balanced FFmpeg PIDs");
        foreach (int pid in exited)
        {
            try { using var process = Process.GetProcessById(pid); Require(process.HasExited, "Residual FFmpeg"); }
            catch (ArgumentException) { }
        }
        File.WriteAllText(Path.Combine(plan.Output, "result.json"), JsonSerializer.Serialize(new
        {
            mode, result.Rx, result.Acks, result.AckMatches, subscriptions = result.Handshakes.Length,
            liveViewId = BinaryPrimitives.ReadUInt16LittleEndian(result.Handshakes[0].AsSpan(2)),
            presented, retired, lateRejected = blocked, buffered, started, exited,
            end = engine.EndReason?.ToString(), journal.Lost, programBlack = signal.ProgramHeld
        }));
        return 0;

        void Observe(ReceiverTrace e)
        {
            lock (gate)
            {
                if (e.Process is { Code: "decoder_process_started" or "decoder_process_exited" } process)
                    processes.Add(process);
                if (e.Event?.RetiredDecoderGeneration is { } generation)
                {
                    retired = Math.Max(generation, retired);
                    signal.Invalidate(e.Elapsed, retirement: new(e.Generation, generation, 0));
                }
            }
        }

        async Task ConsumeAsync()
        {
            await foreach (var frame in engine.Dispatcher.Frames.ReadAllAsync())
                using (frame)
                using (var permit = manager.EnterPublication(frame.IntegratedStamp))
                {
                    if (permit is null) { buffered++; continue; }
                    lock (gate)
                    {
                        Require(frame.SynchronizationVerified, "Strict frame only");
                        Require(signal.ProgramHeld && signal.ManualProgramMode == OutputMode.Black, "No Program delivery");
                        var id = new OutputFrameId(frame.Generation, frame.DecoderGeneration, frame.Sequence);
                        signal.Presented(id, frame.DecodedAtHost);
                        journal.Presented(frame.Sequence, frame.Generation, frame.DecoderGeneration);
                        probe?.Presented(frame.DecoderGeneration);
                        long generation = frame.DecoderGeneration;
                        presented[generation] = presented.GetValueOrDefault(generation) + 1;
                        if (generation == 1)
                        {
                            old = frame.IntegratedStamp;
                            initial.TrySetResult();
                        }
                        if (generation == 2) recovered.TrySetResult();
                    }
                }
        }
    }

    // build.py appends the unchanged tape and fixture helpers from BatteryR1Lab.cs.

    private static async Task WaitAsync(Func<bool> ready, TimeSpan limit)
    {
        long start = Stopwatch.GetTimestamp();
        while (!ready() && Stopwatch.GetElapsedTime(start) < limit) await Task.Delay(15);
        Require(ready(), "Timed out waiting for expected state");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static Datagram[] ReadTape(string path)
    {
        using var input = new BinaryReader(File.OpenRead(path));
        var rows = new List<Datagram>();
        while (input.BaseStream.Position < input.BaseStream.Length)
            rows.Add(new(input.ReadDouble(), input.ReadBytes(input.ReadInt32())));
        return rows.ToArray();
    }

    private static int Ordinal(byte[] bytes) => (bytes[17] >> 7) | (bytes[18] << 1) | (bytes[19] << 9);

    private static Datagram[] BuildReply(Datagram[] prefix)
    {
        // Insert one archived P group before the archived SPS/PPS + IDR. Remap only
        // sequence numbers, session and XOR in the in-memory transport fixture.
        var video = prefix.Where(p => p.Bytes[6] == 2).ToArray();
        var last = Array.FindLastIndex(video, p => Ordinal(p.Bytes) + 1 == (p.Bytes[17] & 127));
        var pGroup = video[(last - Ordinal(video[last].Bytes))..(last + 1)];
        int baseSeq = BinaryPrimitives.ReadUInt16LittleEndian(video[0].Bytes.AsSpan(4));
        int pBase = BinaryPrimitives.ReadUInt16LittleEndian(pGroup[0].Bytes.AsSpan(4));
        return pGroup.Select(p => Remap(p, baseSeq - pBase - 8 * pGroup.Length + 0x4000,
                    p.At-pGroup[0].At+0.02))
            .Concat(video.Select(p => Remap(p,0x4000,p.At-video[0].At+0.055))).ToArray();

        static Datagram Remap(Datagram p, int delta, double at)
        {
            var bytes = (byte[])p.Bytes.Clone();
            int seq = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4));
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4),unchecked((ushort)(seq+delta)));
            bytes[7] = LiveProtocol.HeaderXor(bytes);
            return new(at,bytes);
        }
    }

    private sealed class Tape(Datagram[] rows, bool finite, Datagram[] reply) : ILiveViewTransport, ILiveViewReplayBoundary
    {
        private readonly Stopwatch clock = new();
        private readonly List<byte[]> handshakes = [];
        private readonly Queue<byte[]> expectedAcks = new();
        private readonly SemaphoreSlim wake = new(0);
        private readonly object gate = new();
        private Datagram[] later = [];
        private int firstPosition, laterPosition, rx, acks;
        private double baseTime;
        private bool matches = true;
        private ushort session;
        private Action? onFirstVideo;
        public bool EndOfCapture => finite && firstPosition == rows.Length;
        public bool Closed { get; private set; }
        public TaskCompletionSource Renewed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask SendAsync(ReadOnlyMemory<byte> packet,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (packet.Length == 48)
                {
                    handshakes.Add(packet.ToArray());
                    if (handshakes.Count == 1)
                    {
                        session = BinaryPrimitives.ReadUInt16LittleEndian(packet.Span[2..]);
                        clock.Start();
                    }
                    else if (handshakes.Count == 2)
                    {
                        if (reply.Length > 0) Queue(reply,null);
                        Renewed.TrySetResult();
                    }
                }
                else
                {
                    acks++;
                    matches &= expectedAcks.TryDequeue(out var expected) && packet.Span.SequenceEqual(expected);
                }
            }
            return ValueTask.CompletedTask;
        }

        public async ValueTask<byte[]> ReceiveAsync(CancellationToken ct)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                double delay = 10;
                lock (gate)
                {
                    bool initial = firstPosition < rows.Length;
                    var list = initial ? rows : later;
                    int position = initial ? firstPosition : laterPosition;
                    if (position == list.Length && EndOfCapture) delay = 1;
                    if (position < list.Length)
                    {
                        var item = list[position];
                        delay = item.At + (initial ? 0 : baseTime) - clock.Elapsed.TotalSeconds;
                        if (delay <= 0)
                        {
                            if (initial) firstPosition++;
                            else laterPosition++;
                            var bytes = (byte[])item.Bytes.Clone();
                            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2),session);
                            bytes[7] = LiveProtocol.HeaderXor(bytes);
                            if (bytes[6] == 2)
                            {
                                var arrival = onFirstVideo;
                                onFirstVideo = null;
                                arrival?.Invoke();
                                if (Ordinal(bytes)+1 == (bytes[17]&127)) expectedAcks.Enqueue(ExpectedAck(bytes));
                            }
                            rx++;
                            return bytes;
                        }
                    }
                }
                await wake.WaitAsync(TimeSpan.FromSeconds(Math.Max(0.001,delay)),ct);
            }
        }

        public void ScheduleSpontaneous(Datagram[] packets,Action atVideo)
        {
            lock (gate) Queue(packets,atVideo);
        }

        private void Queue(Datagram[] packets,Action? atVideo)
        {
            later = packets;
            baseTime = clock.Elapsed.TotalSeconds;
            onFirstVideo = atVideo;
            wake.Release();
        }

        private byte[] ExpectedAck(byte[] p)
        {
            byte[] ack = [0x1e,0x80,0,0,0,0,4,0,0,0,0,0,0,0,0xd0,0xe9,0xd0,0xe9,0,0,0xd0,0xe9,0xd8,0xe9,0,0,0,0,0,0];
            BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(2),session);
            p.AsSpan(4,2).CopyTo(ack.AsSpan(8));
            p.AsSpan(4,2).CopyTo(ack.AsSpan(10));
            ack[7] = LiveProtocol.HeaderXor(ack);
            return ack;
        }

        public (byte[][] Handshakes, int Rx, int Acks, bool AckMatches) Snapshot() =>
            (handshakes.ToArray(),rx,acks,matches && expectedAcks.Count == 0);

        public void Dispose() { Closed = true; wake.Dispose(); }
    }
}

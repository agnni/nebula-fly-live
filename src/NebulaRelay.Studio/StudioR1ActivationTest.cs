using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Goggles3.Core;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private Func<ILiveViewTransport>? r1ValidationTransport;
    private sealed record R1Plan(string Capture, string Ffmpeg, string Output);
    private sealed record R1Datagram(double At, byte[] Bytes);

    internal static int VerifyR1Activation(string planPath)
    {
        var plan = JsonSerializer.Deserialize<R1Plan>(File.ReadAllText(planPath)) ?? throw new InvalidDataException("Missing WPF plan.");
        string output = Path.GetFullPath(plan.Output);
        R1Require(!Directory.Exists(output), "Use a new WPF run directory.");
        Directory.CreateDirectory(output);
        var options = StudioOptions.Parse(["--offline", plan.Capture, "--engine", "native", "--language", "es",
            "--workspace", "engineering", "--view", "dual", "--profile", "balanced", "--framing", "native",
            "--format", "native", "--ffmpeg", plan.Ffmpeg, "--manual-program-protection",
            "--native-trace", Path.Combine(output, "trace"), "--protocol-evidence", Path.Combine(output, "protocol"),
            "--preferences", Path.Combine(output, "studio.settings.json")]) with
        { IntegratedNative = true, IntegratedR1 = true, AccessUnitAssembler = true };
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var text = new StudioText(app);
        text.SetLanguage("es");
        var prefs = StudioPreferences.Defaults(text.Culture) with
        { Language = "es", Workspace = Workspace.Engineering, Engine = StudioEngine.Native,
            Layout = MonitorLayout.Dual, Profile = GlassProfile.Balanced, ReduceMotion = true };
        var prefix = ReadTape(Path.Combine(plan.Capture, "udp-datagrams.bin")).Where(row => row.At <= 1.1).ToArray();
        var reply = BuildReply(prefix);
        var dependent = reply[..(reply[0].Bytes[17] & 127)];
        var tapes = new[] { new R1Tape(prefix, false, reply), new R1Tape(prefix, false, []) };
        int opens = 0;
        // Real WPF controls and dispatcher, without focus or any external output.
        var window = new StudioWindow(options, prefs, text)
        {
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -16000, Top = -16000, r1ValidationTransport = () => tapes[opens++]
        };
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        var checks = new List<string>();
        var frame = new DispatcherFrame();
        Exception? error = null;
        window.Dispatcher.InvokeAsync(async () =>
        {
            try { await Exercise(); }
            catch (Exception failure) { error = failure; }
            finally
            {
                try
                {
                    window.Close();
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(8));
                }
                catch (Exception failure) { error ??= failure; }
                frame.Continue = false;
            }
        }, DispatcherPriority.Background);
        window.Show();
        Dispatcher.PushFrame(frame);
        app.Shutdown();
        if (error is not null) throw new InvalidOperationException("R1 WPF activation regression", error);
        R1Require(opens == 2 && tapes.All(tape => tape.Closed), "Both simulated transports closed");
        var results = tapes.Select(tape =>
        {
            var record = tape.Snapshot();
            R1Require(record.AckMatches, "Byte-by-byte ACK oracle");
            return new { record.Rx, record.Acks, record.AckMatches, subscriptions = record.Handshakes.Length,
                identical = record.Handshakes.All(b => b.Length == 48 && b.SequenceEqual(record.Handshakes[0])) };
        }).ToArray();
        R1Require(results[0].subscriptions == 2 && results[0].identical && results[1].subscriptions == 1,
            "One renewal, then spontaneous RX without renewal");
        checks.Add("11 Cooperative WPF and transport closure");
        File.WriteAllText(Path.Combine(output, "wpf-result.json"), JsonSerializer.Serialize(new
        { checks = checks.Order().ToArray(), window = window.connectionWindowId, results }));
        return 0;

        async Task Exercise()
        {
            Click(window.ConnectButton);
            await Wait(() => window.receiver is not null && window.ProgramProtectionPattern.IsVisible);
            R1Require(window.signal.ProgramHeld && window.signal.ManualProgramMode == OutputMode.Black &&
                !window.ProtectProgramButton.IsEnabled && !window.ResumeProgramButton.IsEnabled,
                "Initial WPF Black latch with Protect Program already disabled");
            checks.Add("01 Initial Black latch via BeginSignal");
            await Wait(() => window.lastVerified && window.sourcePresented >= 3 && window.integratedPresented.HasValue);
            var old = window.integratedPresented;
            var authority = window.Integrated!;
            checks.Add("02 Strict initial acquisition");
            await Wait(() => window.handledRetirement is not null && window.current?.DecoderGeneration == 0);
            R1Require(!authority.Accepts(old) && Black(), "Old generation rejected and Black preserved");
            checks.Add("03 Silence and decoder retirement");
            await Wait(() => window.GogglesCameraReturnButton.IsEnabled);
            R1Require(window.GogglesCameraReturnButton.IsVisible, "Goggles action in real Engineering view");
            Click(window.GogglesCameraReturnButton);
            checks.Add("04 Goggles confirmation through WPF");
            R1Require(!window.SubscriptionProbeButton.IsEnabled && Black(), "Confirmation alone neither arms immediately nor releases Program");
            await Wait(() => window.SubscriptionProbeButton.IsEnabled);
            checks.Add("05 R1 enabled after actual holdoff and silence");
            Click(window.SubscriptionProbeButton);
            await tapes[0].Renewed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            R1Require(!window.SubscriptionProbeButton.IsEnabled && Black(), "Duplicate UI request disabled and Program held during TX");
            checks.Add("06 Single effective TX through WPF");
            await Wait(() => window.integratedPresented is { Generation.Decoder: 2 } && window.lastVerified &&
                window.ConfirmCameraButton.IsEnabled);
            R1Require(window.Integrated == authority && authority.Read().Generation.Transport == 1 &&
                !authority.Accepts(old) && Black() && window.programPresented == 0 &&
                !window.ResumeProgramButton.IsEnabled, "Fresh strict decoder, unchanged transport, no Program leak");
            Click(window.ConfirmCameraButton);
            R1Require(Black(), "Confirmation alone leaves Black");
            await Wait(() => window.ResumeProgramButton.IsEnabled);
            Click(window.ResumeProgramButton);
            await Wait(() => !window.signal.ProgramHeld && window.programPresented > 0);
            Click(window.ProtectProgramButton);
            R1Require(Black(), "WPF re-latch after explicit resume");
            checks.Add("09 Explicit resume plus re-latch through WPF");
            Click(window.ConnectButton);
            await Wait(() => window.receiver is null && window.ConnectButton.IsEnabled);
            R1Require(tapes[0].Closed, "First attempt closed before second");

            Click(window.ConnectButton);
            await Wait(() => window.lastVerified && window.ConfirmCameraButton.IsEnabled);
            R1Require(Black() && window.Integrated!.Read().Generation.Transport == 2, "New attempt in same window starts Black");
            checks.Add("10 Second attempt in same WPF window");
            Click(window.ConfirmCameraButton);
            await Wait(() => window.ResumeProgramButton.IsEnabled);
            Click(window.ResumeProgramButton);
            await Wait(() => window.current?.DecoderGeneration == 0 && window.handledRetirement is not null);
            R1Require(window.signal.ProgramHeld && window.signal.ManualProgramMode is null &&
                !window.GogglesCameraReturnButton.IsEnabled && !window.SubscriptionProbeButton.IsEnabled &&
                window.subscriptionProbe?.GogglesBlock() == SubscriptionRecovery.Block.ProgramNotProtected,
                "Automatic safety hold is not an explicit Black latch");
            checks.Add("08 R1 blocked after explicit release of Black");
            Click(window.ProtectProgramButton);
            await Wait(() => window.GogglesCameraReturnButton.IsEnabled);
            Click(window.GogglesCameraReturnButton);
            await Wait(() => window.SubscriptionProbeButton.IsEnabled);
            // The first spontaneous datagram arrives after the real WPF click and before any pump TX.
            tapes[1].ScheduleSpontaneous(dependent, () => window.Dispatcher.Invoke(() => Click(window.SubscriptionProbeButton)));
            await Wait(() => window.subscriptionProbe?.RenewalBlock() == SubscriptionRecovery.Block.AttemptUsed);
            checks.Add("07 Spontaneous RX cancels the queued WPF request");
            await Task.Delay(550);
            R1Require(Black() && window.current?.DecoderGeneration == 0 && !window.ResumeProgramButton.IsEnabled &&
                !window.ConfirmCameraButton.IsEnabled && window.integratedPresented is null, "Dependent video still blocked");
            checks.Add("12 Strict Recovery and Broadcast Safety retained");
        }

        bool Black() => window.signal.ProgramHeld && window.signal.ManualProgramMode == OutputMode.Black;
        static void Click(Button button)
        {
            R1Require(button.IsEnabled && button.IsVisible, $"Interactive WPF control unavailable: {button.Name}");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static Task Wait(Func<bool> predicate) => R1WaitAsync(predicate, TimeSpan.FromSeconds(10));
    }

    // The build appends the sealed 06E.3 tape, ACK oracle and fixture helpers.

    private static async Task R1WaitAsync(Func<bool> ready, TimeSpan limit)
    {
        long start = Stopwatch.GetTimestamp();
        while (!ready() && Stopwatch.GetElapsedTime(start) < limit) await Task.Delay(15);
        R1Require(ready(), "Timed out waiting for expected state");
    }

    private static void R1Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static R1Datagram[] ReadTape(string path)
    {
        using var input = new BinaryReader(File.OpenRead(path));
        var rows = new List<R1Datagram>();
        while (input.BaseStream.Position < input.BaseStream.Length)
            rows.Add(new(input.ReadDouble(), input.ReadBytes(input.ReadInt32())));
        return rows.ToArray();
    }

    private static int Ordinal(byte[] bytes) => (bytes[17] >> 7) | (bytes[18] << 1) | (bytes[19] << 9);

    private static R1Datagram[] BuildReply(R1Datagram[] prefix)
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

        static R1Datagram Remap(R1Datagram p, int delta, double at)
        {
            var bytes = (byte[])p.Bytes.Clone();
            int seq = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4));
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4),unchecked((ushort)(seq+delta)));
            bytes[7] = LiveProtocol.HeaderXor(bytes);
            return new(at,bytes);
        }
    }

    private sealed class R1Tape(R1Datagram[] rows, bool finite, R1Datagram[] reply) : ILiveViewTransport, ILiveViewReplayBoundary
    {
        private readonly Stopwatch clock = new();
        private readonly List<byte[]> handshakes = [];
        private readonly Queue<byte[]> expectedAcks = new();
        private readonly SemaphoreSlim wake = new(0);
        private readonly object gate = new();
        private R1Datagram[] later = [];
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

        public void ScheduleSpontaneous(R1Datagram[] packets,Action atVideo)
        {
            lock (gate) Queue(packets,atVideo);
        }

        private void Queue(R1Datagram[] packets,Action? atVideo)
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

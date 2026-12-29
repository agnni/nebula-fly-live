using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Threading.Channels;
using Goggles3.Core;

namespace NebulaRelay.Receiver;

public sealed class CompatibilityEngine : IReceiverSession
{
    private readonly string ffmpeg;
    private readonly Func<UdpVideoReceiver> open;
    private readonly TimeSpan duration;
    private readonly Action<ReceiverTrace>? observer;
    private readonly ReceiverPerformance? performance;
    private readonly bool nativeRaster;
    private readonly bool recoverBit40;
    private readonly bool recoverBit80;
    private readonly NativeAttemptJournal? journal;
    private readonly TimeSpan? initialSyncLimit;
    private readonly SubscriptionRecovery? recovery;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Channel<ReceiverEvent> diagnostics = Channel.CreateBounded<ReceiverEvent>(new BoundedChannelOptions(128)
    { FullMode = BoundedChannelFullMode.DropOldest });
    private int runStarted;
    private bool experimentalAccessUnits;
    private bool physicalBatteryBench;

    internal CompatibilityEngine(string ffmpeg, Func<UdpVideoReceiver> open, TimeSpan duration,
        Action<ReceiverTrace>? observer = null, ReceiverPerformance? performance = null, bool nativeRaster = false,
        bool recoverBit40 = false, NativeAttemptJournal? journal = null, TimeSpan? initialSyncLimit = null,
        SubscriptionRecovery? recovery = null, bool recoverBit80 = false)
    {
        this.ffmpeg = Path.GetFullPath(ffmpeg);
        this.open = open;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        this.duration = duration;
        this.observer = observer;
        this.performance = performance;
        this.nativeRaster = nativeRaster;
        if (!nativeRaster && (recoverBit40 || recoverBit80 || journal is not null) || recoverBit40 && recoverBit80)
            throw new ArgumentException("Fragment recovery and attempt diagnostics require Native.");
        if (initialSyncLimit is { } limit && (!nativeRaster || recoverBit40 || recoverBit80 || limit <= TimeSpan.Zero || limit >= duration))
            throw new ArgumentOutOfRangeException(nameof(initialSyncLimit), "The initial synchronization limit applies to Native within its session limit.");
        this.initialSyncLimit = initialSyncLimit;
        if (recovery is not null && (!nativeRaster || recoverBit40 || recoverBit80))
            throw new ArgumentException("Subscription probe requires conventional Native.");
        this.recovery = recovery;
        this.recoverBit40 = recoverBit40;
        this.recoverBit80 = recoverBit80;
        this.journal = journal;
        Dispatcher = new(performance);
    }

    [SupportedOSPlatform("windows")]
    public static CompatibilityEngine ForGoggles(string ffmpeg, TimeSpan duration, Action<ReceiverTrace>? observer = null,
        ReceiverPerformance? performance = null, bool nativeRaster = false, bool recoverBit40 = false,
        NativeAttemptJournal? journal = null, TimeSpan? initialSyncLimit = null, SubscriptionRecovery? recovery = null,
        bool recoverBit80 = false) => new(ffmpeg, () =>
    {
        var adapters = DeviceDiscovery.FindConfigured();
        if (adapters.Count != 1) throw new IOException($"Expected one configured Goggles 3 adapter, found {adapters.Count}.");
        GogglesAdapter adapter = adapters[0];
        return new(adapter.Address)
        {
            ProbeLinkPresent = recovery is null ? null : () => DeviceDiscovery.FindConfigured().Contains(adapter)
        };
    }, duration, observer, performance, nativeRaster, recoverBit40, journal, initialSyncLimit, recovery, recoverBit80);

    [SupportedOSPlatform("windows")]
    public static CompatibilityEngine ForPhysicalBatteryBench(string ffmpeg, Action<ReceiverTrace> observer,
        ReceiverPerformance? performance, NativeAttemptJournal journal,
        SubscriptionRecovery? recovery = null)
    {
        ArgumentNullException.ThrowIfNull(journal);
        if (recovery is { IsIntegrated: false }) throw new ArgumentException("Integrated R1 guard required.", nameof(recovery));
        if (!journal.IsPhysicalBatteryCapture) throw new ArgumentException("Physical battery evidence is required.", nameof(journal));
        return new(ffmpeg, () =>
        {
            var adapters = DeviceDiscovery.FindConfigured();
            if (adapters.Count != 1) throw new IOException($"Expected one configured Goggles 3 adapter, found {adapters.Count}.");
            var adapter = adapters[0];
            return new UdpVideoReceiver(adapter.Address)
            {
                ExperimentalAccessUnits = true,
                ProbeLinkPresent = recovery is null ? null : () => DeviceDiscovery.FindConfigured().Contains(adapter)
            };
        }, TimeSpan.FromSeconds(BatteryBenchLimits.SessionSeconds), observer, performance, nativeRaster: true,
            journal: journal, recovery: recovery)
        { experimentalAccessUnits = true, physicalBatteryBench = true };
    }

    public static CompatibilityEngine ForReplay(string ffmpeg, Func<ILiveViewTransport> source, TimeSpan duration,
        Action<ReceiverTrace>? observer = null, ReceiverPerformance? performance = null, bool nativeRaster = false,
        bool recoverBit40 = false, NativeAttemptJournal? journal = null, TimeSpan? initialSyncLimit = null,
        SubscriptionRecovery? recovery = null, bool recoverBit80 = false, bool accessUnits = false)
    {
        if (accessUnits && (!nativeRaster || recoverBit40 || recoverBit80 || recovery is { IsIntegrated: false } || journal is null))
            throw new ArgumentException("Experimental assembly requires traced conventional Native replay.");
        return new(ffmpeg, () => new UdpVideoReceiver(source) { ExperimentalAccessUnits = accessUnits },
            duration, observer, performance, nativeRaster, recoverBit40, journal, initialSyncLimit, recovery, recoverBit80)
            { experimentalAccessUnits = accessUnits };
    }

    public IntegratedSession? Integrated { get; private set; }

    public void ConfigureIntegrated(SourceId source, long transportGeneration, bool observeContinuity, bool signalDiagnostics = false)
    {
        if (runStarted != 0 || Integrated is not null || !experimentalAccessUnits || journal is null ||
            !nativeRaster || recoverBit40 || recoverBit80 || recovery is { IsIntegrated: false })
            throw new InvalidOperationException("Integrated Native needs an unstarted conventional assembly session.");
        Integrated = new(source, new AttemptId(journal.AttemptId), transportGeneration) {
            ObserveContinuity = observeContinuity,
            SignalDiagnostics = signalDiagnostics ? new(() => Elapsed) : null
        };
        if (Integrated.SignalDiagnostics is { } metrics)
        {
            Dispatcher.ObserveFrame = (frame, kind) => metrics.Observe(frame, kind);
            ExperimentalFrames.ObserveFrame = Dispatcher.ObserveFrame;
        }
        recovery?.Bind(Integrated);
    }

    public FrameDispatcher Dispatcher { get; }
    internal FrameDispatcher ExperimentalFrames { get; } = new();
    internal void ExperimentalPresented(long owner) => recovery?.ExperimentalPresented(owner);
    public ChannelReader<ReceiverEvent> Diagnostics => diagnostics.Reader;
    public TimeSpan Elapsed => clock.Elapsed;
    public ReceiverStopReason? EndReason { get; private set; }
    internal bool ReplayDrained { get; private set; }

    public async Task RunAsync(CancellationToken token)
    {
        if (Interlocked.Exchange(ref runStarted, 1) != 0)
            throw new InvalidOperationException("The receiver runs once. Create another receiver to start over.");

        using var deadline = new CancellationTokenSource(duration);
        using var accessDeadline = initialSyncLimit.HasValue ? new CancellationTokenSource() : null;
        using var sessionStop = accessDeadline is null
            ? CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token)
            : CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token, accessDeadline.Token);
        CancellationToken stop = sessionStop.Token;
        long packets = 0, rejected = 0, duplicates = 0, units = 0, acks = 0, acksGenerated = 0, sequence = 0;
        TimeSpan nextCounters = TimeSpan.Zero;
        bool sps = false, pps = false, idr = false, confirmed = false;
        string? decoderEnd = null;
        int nativeStage = -1;
        ReplayDrained = false;

        try
        {
            journal?.Write("attempt_started", physicalBatteryBench ? "native_au_physical" : recoverBit80 ? "native_0x80" : recoverBit40 ? "native_0x40" : "native");
            Report("session_started", ReceiverState.Disconnected, generation: 0);
            if (nativeRaster) NativeStageChanged(NativeSyncStage.Communication);
            stop.ThrowIfCancellationRequested();
            Report("discovering", ReceiverState.WaitingForAdapter);
            UdpVideoReceiver receiver = open();
            stop.ThrowIfCancellationRequested();
            receiver.Trace += OnWire;
            receiver.RecoverBit40 = recoverBit40;
            receiver.RecoverBit80 = recoverBit80;
            receiver.Journal = journal;
            receiver.Recovery = recovery;
            if (recovery is not null) receiver.ProbeRemaining = () => duration - Elapsed;
            if (performance is not null) receiver.AssemblyObserved = performance.Assembly.AddSince;
            if (nativeRaster)
            {
                long lastDecoder = 0;
                var native = new NativeCompatibilityDecoder(ffmpeg, performance ?? new ReceiverPerformance(), journal,
                    allowBoundedAdmissionWait: recoverBit40 || recoverBit80, extendedBit80: recoverBit80);
                await native.RunAsync(receiver.RunAsync, (format, decoderGeneration, pixels, lease) =>
                {
                    long frame = ++sequence;
                    var stamp = Integrated?.Stamp(decoderGeneration, frame);
                    if (Integrated is not null && stamp is null) { lease?.Dispose(); return; }
                    TimeSpan at = Elapsed;
                    performance?.Decoded(frame);
                    observer?.Invoke(new(1, at, "decoded_frame", Width: format.Width, Height: format.Height, SynchronizationVerified: true));
                    if (lastDecoder != decoderGeneration)
                    {
                        lastDecoder = decoderGeneration;
                        journal?.Write("first_decoded", a: frame, b: format.Width, c: format.Height, d: decoderGeneration);
                        NativeStageChanged(NativeSyncStage.Streaming);
                        Report("first_frame", ReceiverState.Streaming);
                    }
                    Dispatcher.Publish(new(1, frame, at, format.Width, format.Height, checked(format.Width * 4),
                        FramePixelFormat.Bgra32, format.Color, FrameIntegrity.CompatibilityUnverified, pixels)
                    { InputFormat = format, DecoderGeneration = decoderGeneration, Lease = lease, SynchronizationVerified = true, IntegratedStamp = stamp });
                }, (decoderGeneration, reason) =>
                {
                    Publish(new(1, ReceiverState.Synchronizing, "decoder_waiting", reason)
                        { RetiredDecoderGeneration = decoderGeneration });
                    Dispatcher.DiscardLast();
                    ExperimentalFrames.DiscardLast();
                }, NativeStageChanged, line => Report("decoder_message", detail: line),
                sample => observer?.Invoke(new(1, Elapsed, sample.Code, Process: sample)), stop,
                value => Publish(new(1, null, "decoder_generation_started") { StartedDecoderGeneration = value }), recovery,
                recoverBit80 ? reset => receiver.ResetNativeReferences = reset : null,
                recoverBit80 ? receiver.Native80VideoIsRecent : null, experimentalAccessUnits ? receiver : null,
                drainAssemblerAtReplayEof: experimentalAccessUnits && !physicalBatteryBench, integrated: Integrated,
                    publishExperimental: recovery?.IsAdaptive == true ? PublishExperimental : null).ConfigureAwait(false);

                void PublishExperimental(H264Format format, SessionGeneration epoch, byte[] pixels, BgraBufferLease? lease)
                {
                    long frame = ++sequence;
                    var stamp = Integrated!.ExperimentalStamp(epoch, frame);
                    if (stamp is null) { lease?.Dispose(); return; }
                    if (Integrated.SignalDiagnostics is null)
                        journal?.Write("adaptive_decoded_experimental", a: frame, b: epoch.Transport, c: epoch.Reception, d: epoch.Decoder);
                    ExperimentalFrames.Publish(new(1, frame, Elapsed, format.Width, format.Height, checked(format.Width * 4),
                        FramePixelFormat.Bgra32, format.Color, FrameIntegrity.CompatibilityUnverified, pixels)
                    { InputFormat = format, DecoderGeneration = epoch.Decoder, Lease = lease, IntegratedStamp = stamp });
                }
                ReplayDrained = experimentalAccessUnits && !physicalBatteryBench && !stop.IsCancellationRequested;
                return;
            }
            await using var decoder = new FfmpegVideoSession(ffmpeg);
            decoder.DecoderStderr += message => Report("decoder_message", detail: message);
            decoder.Ended += detail => decoderEnd = detail;
            decoder.ProcessObserved += (pid, code) =>
            {
                string kind = code.HasValue ? "decoder_process_exited" : "decoder_process_started";
                observer?.Invoke(new(1, Elapsed, kind, Process: new(kind, pid, ExitCode: code)));
            };
            decoder.Frame += pixels =>
            {
                long frame = ++sequence;
                TimeSpan at = Elapsed;
                performance?.Decoded(frame);
                observer?.Invoke(new(1, at, "decoded_frame", Width: FfmpegVideoSession.Width, Height: FfmpegVideoSession.Height));
                Dispatcher.Publish(new(1, frame, at, FfmpegVideoSession.Width, FfmpegVideoSession.Height,
                    FfmpegVideoSession.Width * 4, FramePixelFormat.Bgra32, null, FrameIntegrity.CompatibilityUnverified, pixels));
                if (frame == 1) Report("first_frame", ReceiverState.Streaming, "Decoder output without verified synchronization.");
            };
            decoder.Start(receiver);
            await decoder.Completion.WaitAsync(stop).ConfigureAwait(false);
            if (!stop.IsCancellationRequested)
                Report("generation_failed", detail: decoderEnd ?? "Compatibility decoder stopped.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or SocketException or System.ComponentModel.Win32Exception or UnauthorizedAccessException ||
                                      (nativeRaster && error is InvalidDataException))
        {
            if (!stop.IsCancellationRequested) Report("generation_failed", detail: error.InnerException?.Message ?? error.Message);
        }
        finally
        {
            EndReason = token.IsCancellationRequested || ReplayDrained ? ReceiverStopReason.CancellationRequested :
                accessDeadline?.IsCancellationRequested == true ? ReceiverStopReason.SynchronizationTimeout :
                deadline.IsCancellationRequested ? ReceiverStopReason.DurationLimit : ReceiverStopReason.TerminalFailure;
            Dispatcher.DiscardLast();
            Dispatcher.Complete();
            ExperimentalFrames.DiscardLast();
            ExperimentalFrames.Complete();
            ReportCounters();
            Report("stopped", ReceiverState.Stopped, EndReason.ToString());
            journal?.Write("attempt_stopped", EndReason.ToString(), a: packets, b: units, c: rejected, d: Dispatcher.Dropped);
            diagnostics.Writer.TryComplete();
        }

        void OnWire(string code, ReadOnlyMemory<byte> payload)
        {
            switch (code)
            {
                case "transport_opened":
                    Integrated?.OpenTransport();
                    Report(code);
                    Report("subscribing", ReceiverState.Subscribing);
                    return;
                case "transport_closed":
                    Integrated?.CloseTransport(stop.IsCancellationRequested ? InvalidationCause.Cancellation : InvalidationCause.End);
                    Report(code);
                    return;
                case "datagram":
                    if (++packets == 1) Report("first_datagram");
                    TimeSpan now = Elapsed;
                    if (now >= nextCounters) { ReportCounters(); nextCounters = now + TimeSpan.FromSeconds(1); }
                    break;
                case "session_confirmed":
                    Integrated?.ConfirmTransport();
                    if (!confirmed)
                    {
                        confirmed = true;
                        Report(code);
                        if (nativeRaster && units == 0) NativeStageChanged(NativeSyncStage.ParameterSets);
                    }
                    return;
                case "packet_rejected": rejected++; return;
                case "packet_duplicate": duplicates++; return;
                case "ack_generated": acksGenerated++; return;
                case "ack_sent": acks++; break;
                case "annex_b_unit":
                    if (++units == 1)
                    {
                        Report("complete_unit", ReceiverState.Synchronizing);
                        if (nativeRaster) NativeStageChanged(NativeSyncStage.ParameterSets);
                        if (accessDeadline is not null)
                        {
                            accessDeadline.CancelAfter(initialSyncLimit!.Value);
                            journal?.Write("sync_limit_armed", a: (long)initialSyncLimit.Value.TotalMilliseconds);
                        }
                    }
                    if (observer is not null && !(sps && pps && idr))
                    {
                        foreach (var nal in H264AnnexB.Enumerate(payload))
                        {
                            if (!sps && nal.Type == 7) { sps = true; Report("first_sps"); }
                            if (!pps && nal.Type == 8) { pps = true; Report("first_pps"); }
                            if (!idr && nal.Type == 5) { idr = true; Report("first_idr"); }
                        }
                    }
                    break;
            }
            observer?.Invoke(new(1, Elapsed, code, payload));
        }

        void NativeStageChanged(NativeSyncStage stage)
        {
            if (Interlocked.Exchange(ref nativeStage, (int)stage) == (int)stage) return;
            if (stage == NativeSyncStage.FirstFrame) accessDeadline?.CancelAfter(Timeout.InfiniteTimeSpan);
            string detail = stage.ToString();
            journal?.Write("native_stage", detail);
            Publish(new(1, null, "native_stage", detail) { NativeStage = stage });
        }

        void ReportCounters() => Publish(new(1, null, "packet_counters", Counters: new(packets, rejected, duplicates,
            units, 0, acks, 0, 0, Dispatcher.Dropped, AcksGenerated: acksGenerated)));

        void Report(string code, ReceiverState? state = null, string? detail = null, long generation = 1) =>
            Publish(new(generation, state, code, detail));

        void Publish(ReceiverEvent entry)
        {
            diagnostics.Writer.TryWrite(entry);
            observer?.Invoke(new(entry.Generation, Elapsed, entry.Code, Event: entry));
        }
    }
}

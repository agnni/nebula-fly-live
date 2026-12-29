using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Threading.Channels;

namespace NebulaRelay.Receiver;

public enum ReceiverState { WaitingForAdapter, Subscribing, Synchronizing, Streaming, Recovering, Stopped, Disconnected, Stopping }
public enum ReceiverStopReason { CancellationRequested, DurationLimit, RecoveryDisabled, RecoveryNotAuthorized, RecoveryExhausted, TerminalFailure, SynchronizationTimeout }
public enum NativeSyncStage { Communication, ParameterSets, RandomAccess, FirstFrame, Streaming, Rearming }
public sealed record ReceiverEvent(long Generation, ReceiverState? State, string Code, string? Detail = null,
    ReceiverCounters? Counters = null)
{
    public NativeSyncStage? NativeStage { get; init; }
    public long? RetiredDecoderGeneration { get; init; }
    public long? StartedDecoderGeneration { get; init; }
}
public sealed record ReceiverCounters(long Datagrams, long Rejected, long Duplicates, long CompletedUnits,
    long ExperimentalUnits, long AcksSent, long ExpiredIncomplete, long EvictedIncomplete, long DroppedFrames,
    long RecoveredFragments = 0, long AcksGenerated = 0, int PendingIncompleteGroups = 0);

// Called on receiver and decoder workers. Observers must be thread-safe and return promptly.
// Captured payloads are read-only and remain available after the callback.
public sealed record ReceiverTrace(long Generation, TimeSpan Elapsed, string Code,
    ReadOnlyMemory<byte> Payload = default, ReceiverEvent? Event = null, DecoderProcessSample? Process = null,
    H264RecoveryPoint? Recovery = null, int Width = 0, int Height = 0, bool SynchronizationVerified = false);

public sealed record ReceiverOptions
{
    public const int RecoveryLimit = 2;
    public ReassemblyOptions Reassembly { get; init; } = new();
    public TimeSpan VideoTimeout { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan SyncTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan DecoderTimeout { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(500);
    public DecoderMode DecoderMode { get; init; }
    public int? MaximumRecoveries { get; init; }
    public bool RecoverBeforeFirstFrame { get; init; } = true;
    public bool RetryOnSynchronizationTimeout { get; init; }
    public bool RetryOnReorderGap { get; init; }
    public TimeSpan? MaximumSessionDuration { get; init; }
    public bool ReuseBgraBuffers { get; init; }
}

public sealed class ReceiverEngine : IReceiverSession
{
    private sealed class SynchronizationTimeoutException() : TimeoutException(
        "No usable parameter sets and random access unit before synchronization timeout.") { }
    private sealed class FragmentConflictException(FragmentConflict conflict) : IOException(
        $"Conflicting LiveView fragments under the experimental profile ({conflict}).") { }

    private const int QueueUnits = 8;
    private readonly Func<CancellationToken, ValueTask<ILiveViewTransport>> open;
    private readonly IVideoDecoder decoder;
    private readonly ReceiverOptions options;
    private readonly Action<ReceiverTrace>? observer;
    private readonly ReceiverPerformance? performance;
    private readonly Channel<ReceiverEvent> diagnostics = Channel.CreateBounded<ReceiverEvent>(new BoundedChannelOptions(128)
    {
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly Stopwatch hostClock = Stopwatch.StartNew();
    private long sequence;
    private int runStarted;

    public ReceiverEngine(Func<CancellationToken, ValueTask<ILiveViewTransport>> open,
        IVideoDecoder decoder, ReceiverOptions? options = null, Action<ReceiverTrace>? observer = null,
        ReceiverPerformance? performance = null)
    {
        this.open = open;
        this.decoder = decoder;
        this.options = options ?? new();
        this.observer = observer;
        this.performance = performance;
        Dispatcher = new(performance);
        if (this.options.VideoTimeout <= TimeSpan.Zero || this.options.SyncTimeout <= TimeSpan.Zero ||
            this.options.DecoderTimeout <= TimeSpan.Zero || this.options.RetryDelay <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options));
        if (this.options.MaximumRecoveries is < 0 or > ReceiverOptions.RecoveryLimit ||
            this.options.MaximumSessionDuration is { } maximum && maximum <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options));
        if (this.options.Reassembly.MaximumUnitBytes > H264AnnexB.MaximumAccessUnitBytes)
            throw new ArgumentOutOfRangeException(nameof(options), "The receiver limits each encoded unit to 2 MiB.");
    }

    [SupportedOSPlatform("windows")]
    public static ReceiverEngine ForGoggles(string ffmpegPath, ReceiverOptions? options = null,
        Action<ReceiverTrace>? observer = null, ReceiverPerformance? performance = null) =>
        new(token =>
        {
            token.ThrowIfCancellationRequested();
            var adapters = DeviceDiscovery.FindConfigured();
            if (adapters.Count != 1)
                throw new IOException($"Expected one configured Goggles 3 adapter, found {adapters.Count}.");
            return ValueTask.FromResult<ILiveViewTransport>(RndisUdpTransport.Open(adapters[0]));
        }, new FfmpegVideoDecoder(ffmpegPath, options?.DecoderMode ?? DecoderMode.Strict, performance),
            options, observer, performance);

    public FrameDispatcher Dispatcher { get; }
    public ChannelReader<ReceiverEvent> Diagnostics => diagnostics.Reader;
    public TimeSpan Elapsed => hostClock.Elapsed;
    public ReceiverStopReason? EndReason { get; private set; }

    public async Task RunAsync(CancellationToken token)
    {
        if (Interlocked.Exchange(ref runStarted, 1) != 0)
            throw new InvalidOperationException("The receiver runs once. Create another receiver to start over.");

        using var duration = new CancellationTokenSource();
        if (options.MaximumSessionDuration is { } maximum) duration.CancelAfter(maximum);
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token, duration.Token);
        CancellationToken stop = session.Token;
        int limit = options.MaximumRecoveries ?? ReceiverOptions.RecoveryLimit;
        long generation = 0, openingSequence = 0;
        bool awaitingOutcome = false;
        try
        {
            Report(generation, "session_started", ReceiverState.Disconnected);
            while (!stop.IsCancellationRequested)
            {
                ++generation;
                openingSequence = Interlocked.Read(ref sequence);
                try
                {
                    stop.ThrowIfCancellationRequested();
                    awaitingOutcome = generation > 1;
                    if (awaitingOutcome)
                        Report(generation, "recovery_attempt_started", ReceiverState.Recovering, $"Attempt {generation - 1} of {limit}.");
                    Report(generation, "discovering", ReceiverState.WaitingForAdapter);
                    ILiveViewTransport transport = await open(stop).ConfigureAwait(false);
                    try
                    {
                        Report(generation, "transport_opened");
                        await RunGenerationAsync(transport, generation, stop).ConfigureAwait(false);
                    }
                    finally
                    {
                        Dispatcher.DiscardLast();
                        try { Report(generation, "generation_stopping", ReceiverState.Stopping); }
                        finally { transport.Dispose(); }
                        Report(generation, "transport_closed");
                    }
                }
                catch (Exception error) when (error is IOException or InvalidDataException or SocketException or TimeoutException or Win32Exception or UnauthorizedAccessException)
                {
                    if (stop.IsCancellationRequested) break;
                    if (awaitingOutcome && Interlocked.Read(ref sequence) == openingSequence)
                        Report(generation, "recovery_attempt_failed", detail: error.Message);
                    awaitingOutcome = false;
                    EndReason = DecideAfterFailure(error, generation, limit);
                    Report(generation, "generation_failed", EndReason is null ? ReceiverState.Recovering : null, error.Message);
                    if (EndReason is not null)
                    {
                        Report(generation, "recovery_stopped", detail: $"{EndReason}: {error.Message}");
                        break;
                    }
                    Report(generation, "recovery_scheduled", detail: $"Attempt {generation} of {limit}.");
                    await Task.Delay(options.RetryDelay, stop).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            EndReason ??= token.IsCancellationRequested ? ReceiverStopReason.CancellationRequested :
                duration.IsCancellationRequested ? ReceiverStopReason.DurationLimit : ReceiverStopReason.TerminalFailure;
            Dispatcher.DiscardLast();
            Dispatcher.Complete();
            if (awaitingOutcome && Interlocked.Read(ref sequence) == openingSequence)
                Report(generation, stop.IsCancellationRequested ? "recovery_attempt_cancelled" : "recovery_attempt_failed", detail: EndReason.ToString());
            Report(generation, "stopped", ReceiverState.Stopped, EndReason.ToString());
            diagnostics.Writer.TryComplete();
        }
    }

    private ReceiverStopReason? DecideAfterFailure(Exception error, long generation, int limit)
    {
        if (error is UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException or FragmentConflictException ||
            error is UnitOrderException { Failure: UnitOrderFailure.ByteLimit or UnitOrderFailure.ConflictingIndex or UnitOrderFailure.LateUnit })
            return ReceiverStopReason.TerminalFailure;
        if (limit == 0) return ReceiverStopReason.RecoveryDisabled;
        if (generation > limit) return ReceiverStopReason.RecoveryExhausted;
        bool authorizedAfterFrame = options.RecoverBeforeFirstFrame || Interlocked.Read(ref sequence) != 0;
        bool authorized = error switch
        {
            SynchronizationTimeoutException => options.RetryOnSynchronizationTimeout,
            UnitOrderException => options.RetryOnReorderGap || authorizedAfterFrame,
            _ => authorizedAfterFrame
        };
        return authorized ? null : ReceiverStopReason.RecoveryNotAuthorized;
    }

    private async Task RunGenerationAsync(ILiveViewTransport transport, long generation, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        CancellationToken stop = lifetime.Token;
        performance?.NewGeneration();
        var encoded = MakeQueue();
        var input = performance is null ? MakeQueue() : null;
        var measured = performance is null ? null : new MeasuredDecoderInput(QueueUnits, performance);
        ChannelReader<byte[]> inputReader = measured ?? input!.Reader;
        Task? worker = null;
        var pipeline = new DatagramPipeline(new(), options.Reassembly);
        Stopwatch clock = Stopwatch.StartNew();
        long frameDeadline = 0;
        int decoderStarted = 0;
        var ffmpeg = decoder as FfmpegVideoDecoder;
        if (ffmpeg is not null) ffmpeg.ProcessObserved += ObserveProcess;
        Task receive = ReceiveAsync();
        Task decode = DecodeAsync();

        try
        {
            Task first = await Task.WhenAny(receive, decode).ConfigureAwait(false);
            await first.ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            throw new IOException("Receiver pipeline ended unexpectedly.");
        }
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            try { await Task.WhenAll(receive, decode).ConfigureAwait(false); }
            catch (Exception) { /* Observe both tasks while preserving the session result. */ }
            if (worker is not null)
            {
                try { await worker.ConfigureAwait(false); }
                catch (Exception) { /* Observe the worker while preserving the session result. */ }
            }
            if (ffmpeg is not null) ffmpeg.ProcessObserved -= ObserveProcess;
            performance?.InputDepth(0);
        }

        void ObserveProcess(DecoderProcessSample sample) =>
            observer?.Invoke(new(generation, hostClock.Elapsed, sample.Code, Process: sample));

        async Task ReceiveAsync()
        {
            byte[] subscription = pipeline.Session.CreateSubscription();
            var ordered = new UnitOrderer();
            TimeSpan lastUnit = TimeSpan.Zero;
            TimeSpan nextSubscription = TimeSpan.Zero;
            TimeSpan nextCounters = TimeSpan.FromSeconds(1);
            long previousIncomplete = 0;
            long datagrams = 0, rejected = 0, duplicate = 0, completed = 0, experimental = 0, acks = 0;
            long recovered = 0, generated = 0;
            long initialDrops = Dispatcher.Dropped;
            bool receivedUnit = false;
            bool confirmed = false;
            bool reportedRejectedIndex = false;
            Report(generation, "subscribing", ReceiverState.Subscribing);

            try
            {
                while (!stop.IsCancellationRequested)
                {
                    TimeSpan now = clock.Elapsed;
                    if (now >= nextCounters)
                    {
                        ReportCounters();
                        nextCounters = now + TimeSpan.FromSeconds(1);
                    }
                    try { ordered.CheckDeadline(now); }
                    catch (UnitOrderException) { performance?.TransportFailed(); throw; }
                    if (now - lastUnit >= options.VideoTimeout)
                    {
                        performance?.TransportFailed();
                        throw new TimeoutException("No complete LiveView units before reception timeout.");
                    }
                    if (Volatile.Read(ref decoderStarted) == 0 && now >= options.SyncTimeout)
                        throw new SynchronizationTimeoutException();
                    long deadline = Interlocked.Read(ref frameDeadline);
                    if (deadline != 0 && now.Ticks >= deadline)
                        throw new TimeoutException("Decoder made no frame progress before timeout.");

                    pipeline.Reassembler.Expire(now);
                    CheckIncomplete();
                    if (!receivedUnit && now >= nextSubscription)
                    {
                        await transport.SendAsync(subscription, stop).ConfigureAwait(false);
                        observer?.Invoke(new(generation, hostClock.Elapsed, "subscription_sent", subscription));
                        nextSubscription = now + TimeSpan.FromSeconds(1);
                    }

                    byte[]? bytes = await ReceiveWithPollAsync(transport, stop).ConfigureAwait(false);
                    if (bytes is not null)
                    {
                        datagrams++;
                        if (datagrams == 1) Report(generation, "first_datagram");
                        observer?.Invoke(new(generation, hostClock.Elapsed, "datagram", bytes));
                        var result = pipeline.Accept(bytes, clock.Elapsed);
                        if (result.Kind == PacketKind.Invalid ||
                            (result.Kind == PacketKind.Video && result.Fragment.Disposition == FragmentDisposition.Rejected))
                            rejected++;
                        if (!reportedRejectedIndex && result.Fragment.RejectedIndex is { } invalidIndex)
                        {
                            reportedRejectedIndex = true;
                            Report(generation, "fragment_index_rejected", detail:
                                $"Datagram {datagrams}, sequence 0x{invalidIndex.Sequence:X4}, index {invalidIndex.Index}, count {invalidIndex.Count}.");
                        }
                        if (result.Fragment.Disposition == FragmentDisposition.Duplicate) duplicate++;
                        if (result.Fragment.ExperimentalIndex &&
                            result.Fragment.Disposition is FragmentDisposition.Buffered or FragmentDisposition.Completed)
                        {
                            recovered++;
                            if (observer is not null && result.Fragment.Normalization is { } normalization)
                                Report(generation, "fragment_index_normalized", detail: $"Datagram {datagrams}, sequence 0x{normalization.Sequence:X4}, " +
                                    $"index {normalization.OriginalIndex} -> {normalization.NormalizedIndex}, count {normalization.Count}, rule {normalization.Rule}.");
                        }
                        if (result.Fragment.Conflict is { } conflict)
                        {
                            performance?.TransportFailed();
                            throw new FragmentConflictException(conflict);
                        }
                        if (result.Acknowledgement is not null) generated++;
                        CheckIncomplete();
                        if (!confirmed && result.Kind == PacketKind.Confirmation)
                        {
                            confirmed = true;
                            Report(generation, "session_confirmed");
                        }
                        if (result.Acknowledgement is byte[] ack)
                        {
                            await transport.SendAsync(ack, stop).ConfigureAwait(false);
                            observer?.Invoke(new(generation, hostClock.Elapsed, "ack_sent", ack));
                            acks++;
                        }
                        if (result.Fragment.Unit is not null)
                        {
                            observer?.Invoke(new(generation, hostClock.Elapsed, "annex_b_unit", result.Fragment.Unit));
                            completed++;
                            if (result.Fragment.ExperimentalIndex) experimental++;
                            if (!receivedUnit) Report(generation, "complete_unit", ReceiverState.Synchronizing);
                            receivedUnit = true;
                            lastUnit = clock.Elapsed;
                            try { ordered.Offer(result.Fragment, lastUnit, Enqueue); }
                            catch (UnitOrderException) { performance?.TransportFailed(); throw; }
                        }
                    }
                }
            }
            finally
            {
                ReportCounters();
                encoded.Writer.TryComplete();
            }

            void ReportCounters() => Publish(new(generation, null, "packet_counters",
                Counters: new(datagrams, rejected, duplicate, completed, experimental, acks,
                    pipeline.Reassembler.ExpiredIncomplete, pipeline.Reassembler.EvictedIncomplete,
                    Dispatcher.Dropped - initialDrops, recovered, generated, pipeline.Reassembler.PendingIncompleteGroups)));

            void Enqueue(byte[] unit)
            {
                if (!encoded.Writer.TryWrite(unit))
                {
                    performance?.EncodedOverflow();
                    throw new IOException("Encoded queue full. Starting a new generation.");
                }
            }

            void CheckIncomplete()
            {
                long incomplete = pipeline.Reassembler.ExpiredIncomplete + pipeline.Reassembler.EvictedIncomplete;
                if (incomplete == previousIncomplete) return;
                previousIncomplete = incomplete;
                if (receivedUnit)
                {
                    performance?.TransportFailed();
                    throw new IOException("Incomplete fragment group. References may be discontinuous.");
                }
            }
        }

        async Task DecodeAsync()
        {
            bool diagnostic = options.DecoderMode == DecoderMode.DiagnosticShowAll;
            var synchronizer = new H264Synchronizer(diagnostic);
            bool firstFrame = true;
            bool firstSps = true, firstPps = true, firstIdr = true, firstAccess = true;
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var available = encoded.Reader.WaitToReadAsync(stop).AsTask();
                    if (worker is not null && await Task.WhenAny(worker, available).ConfigureAwait(false) == worker)
                    {
                        await worker.ConfigureAwait(false);
                        throw new IOException("Decoder ended.");
                    }
                    if (!await available.ConfigureAwait(false))
                    {
                        await receive.ConfigureAwait(false);
                        return;
                    }
                    if (!encoded.Reader.TryRead(out var unit)) continue;

                    if (observer is not null && (firstSps || firstPps || firstIdr))
                    {
                        foreach (var nal in H264AnnexB.Enumerate(unit))
                        {
                            if (firstSps && nal.Type == 7) { firstSps = false; Report(generation, "first_sps"); }
                            if (firstPps && nal.Type == 8) { firstPps = false; Report(generation, "first_pps"); }
                            if (firstIdr && nal.Type == 5) { firstIdr = false; Report(generation, "first_idr"); }
                        }
                    }
                    DecodeSyncState before = synchronizer.State;
                    H264Assessment assessment = synchronizer.Inspect(unit);
                    if (assessment.Recovery is H264RecoveryPoint point)
                        observer?.Invoke(new(generation, hostClock.Elapsed, "recovery_sei", Recovery: point));
                    if (firstAccess && assessment.Kind == H264UnitKind.Ready && assessment.IsIdr)
                    {
                        firstAccess = false;
                        Report(generation, "first_verified_access_point");
                    }
                    if (synchronizer.State != before)
                        Report(generation, "decoder_sync", detail: synchronizer.State.ToString());
                    if (assessment.Kind == H264UnitKind.Invalid)
                        Report(generation, "h264_invalid", detail: assessment.Error);
                    if (assessment.Kind == H264UnitKind.MissingParameters)
                        Report(generation, "h264_missing_parameters", detail: "The picture references unavailable SPS/PPS.");
                    if (worker is not null && synchronizer.State is not
                        (DecodeSyncState.Synchronized or DecodeSyncState.DiagnosticUnverified))
                        throw new InvalidDataException("Lost H.264 synchronization.");
                    if (assessment.Kind != H264UnitKind.Ready) continue;
                    performance?.Unit();
                    if (worker is not null && assessment.Initialization is not null)
                        throw new InvalidDataException("H.264 parameters changed.");
                    if (worker is null)
                    {
                        H264Format format = assessment.Format!.Value;
                        Interlocked.Exchange(ref frameDeadline, (clock.Elapsed + options.DecoderTimeout).Ticks);
                        Volatile.Write(ref decoderStarted, 1);
                        void PublishFrame(byte[] pixels, BgraBufferLease? lease)
                        {
                            int stride = checked(format.Width * 4);
                            if (pixels.Length != checked(stride * format.Height))
                                throw new InvalidDataException("Decoder returned a frame of unexpected size.");
                            Interlocked.Exchange(ref frameDeadline, (clock.Elapsed + options.DecoderTimeout).Ticks);
                            TimeSpan decodedAt = hostClock.Elapsed;
                            observer?.Invoke(new(generation, decodedAt, "decoded_frame", Width: format.Width, Height: format.Height,
                                SynchronizationVerified: !diagnostic));
                            long number = Interlocked.Increment(ref sequence);
                            performance?.Decoded(number);
                            if (firstFrame)
                            {
                                firstFrame = false;
                                Report(generation, "first_frame", ReceiverState.Streaming);
                                if (generation > 1)
                                    Report(generation, diagnostic ? "recovery_attempt_unverified" : "recovery_attempt_succeeded");
                            }
                            Dispatcher.Publish(new(generation, number, decodedAt,
                                format.Width, format.Height, stride, FramePixelFormat.Bgra32,
                                format.Color, diagnostic ? FrameIntegrity.DiagnosticUnverified : FrameIntegrity.Unverified, pixels)
                            { Lease = lease, SynchronizationVerified = !diagnostic, InputFormat = format, DecoderGeneration = generation });
                        }
                        void ReportError(string line) => Report(generation, "decoder_message", detail: line);
                        worker = options.ReuseBgraBuffers && ffmpeg is not null
                            ? ffmpeg.RunLeasedAsync(format, inputReader, PublishFrame, ReportError, stop)
                            : decoder.RunAsync(format, inputReader, pixels => PublishFrame(pixels, null), ReportError, stop);
                    }
                    byte[] prepared = H264AnnexB.PrepareAccessUnit(unit, assessment.Initialization);
                    if (!(measured?.TryWrite(prepared) ?? input!.Writer.TryWrite(prepared)))
                    {
                        performance?.Saturated();
                        throw new IOException("Decoder input full. Starting a new generation.");
                    }
                }
            }
            finally
            {
                if (measured is not null) measured.Complete();
                else input!.Writer.TryComplete();
            }
        }
    }

    private static async ValueTask<byte[]?> ReceiveWithPollAsync(ILiveViewTransport transport, CancellationToken stop)
    {
        using var poll = CancellationTokenSource.CreateLinkedTokenSource(stop);
        poll.CancelAfter(TimeSpan.FromMilliseconds(100));
        try { return await transport.ReceiveAsync(poll.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return null; }
    }

    private void Report(long generation, string code, ReceiverState? state = null, string? detail = null) =>
        Publish(new(generation, state, code, detail));

    private void Publish(ReceiverEvent entry)
    {
        diagnostics.Writer.TryWrite(entry);
        observer?.Invoke(new(entry.Generation, hostClock.Elapsed, entry.Code, Event: entry));
    }

    private static Channel<byte[]> MakeQueue() => Channel.CreateBounded<byte[]>(new BoundedChannelOptions(QueueUnits)
    {
        SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait
    });
}

using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading.Channels;

namespace NebulaRelay.Receiver;

// Standard Link protocol templates, modular comparison and timing are adapted
// from IM-LINK Windows v0.9, © 2026 IMFPV - Ivan Molè, MIT. See the lab notice.
internal sealed class PersistentReceiver(Func<ILiveViewTransport> open, NativeAttemptJournal journal,
    Action<ReceiverTrace> observer, bool permissive, bool coldAccess = false, bool extendedOfflineLab = false) : IReceiverSession
{
    // Owned by one explicit Connect. A detached decoder can be claimed once,
    // only after another verified Open for the very same RNDIS binding.
    internal sealed class DecoderHandoff(string key) : IDisposable
    {
        private readonly object gate = new();
        private PersistentH264? saved;
        private long until;
        private bool revoked;
        internal string Key => key;

        internal bool Store(PersistentH264 value,TimeSpan remaining)
        {
            lock(gate)
            {
                if(revoked || saved!=null || remaining<=TimeSpan.Zero ||
                   remaining>RecoveryWindow07.Retention || !value.Linked07 ||
                   value.Errors!=0 || value.Corrupt!=0 || value.Stale!=0)return false;
                until=Stopwatch.GetTimestamp()+(long)(remaining.TotalSeconds*Stopwatch.Frequency);
                saved=value;
                return true;
            }
        }
        internal void Expire()
        {
            lock(gate)
                if(saved!=null && Stopwatch.GetTimestamp()>=until)
                {saved.Dispose();saved=null;}
        }
        internal PersistentH264? Take(string binding,out TimeSpan remaining)
        {
            lock(gate)
            {
                var result=saved;
                saved=null;
                remaining=Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(),until);
                if(result!=null && !revoked && key.Length!=0 && binding==key && remaining>TimeSpan.Zero)
                    return result;
                result?.Dispose();
                remaining=TimeSpan.Zero;
                return null;
            }
        }
        public void Dispose()
        {
            lock(gate){revoked=true;saved?.Dispose();saved=null;}
        }
    }
    internal DecoderHandoff? Handoff { get; init; }
    internal string? TransportKey { get; init; }
    private long previewProgress;
    private bool comparedPreview;
    // Observation only. A withdrawn/reacquired comparison within one epoch
    // must invalidate Studio consent even if both happen between UI ticks.
    private long comparisonSerial;
    private volatile bool rejectHandoff;
    private readonly TimeSpan? laboratoryRetention = extendedOfflineLab ? TimeSpan.FromSeconds(120) : null;
    private const ushort Seed = 0xff98;
    private const int QueueLimit = 64, ReorderLimit = 256, BatchBytes = 16 * 1024;
    private static readonly TimeSpan AckInterval = TimeSpan.FromMilliseconds(25);
    private static readonly TimeSpan GapWait = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan FreshWindow = TimeSpan.FromMilliseconds(750);
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly object publication = new();
    private readonly object evidenceGate = new();
    private readonly Channel<ReceiverEvent> events = Channel.CreateBounded<ReceiverEvent>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Channel<DecoderInput> decoderInput = Channel.CreateBounded<DecoderInput>(
        new BoundedChannelOptions(QueueLimit) { SingleReader = true, SingleWriter = true });
    private readonly Dictionary<ushort, Piece> waiting = [];
    private ushort liveView, first = Seed, last = Seed;
    private ushort? expected;
    private long epoch, decoderSerial, sequence, rx, units, acks;
    private long decoded, corrupt, decoderErrors, stale, copies, renewals, rejected, gaps;
    private readonly RecoveryWindow07.AccessBudget accessBudget=new();
    internal bool AccessStalled => accessBudget.Exhausted;
    private long verifiedFrames;
    private long lastVcl, lastPublished, lastVideo, subscribedAt, lastAck, confirmedAt;
    private long firstCopyMs, lastCompatible, lastRx, lastUnit, lastDecode, annexBytes, publishedCount;
    private long presentationGeneration, firstEpochCopy, lastEpochCopy, epochCopies;
    private long decoderOwner, retainedDeadline;
    private bool independentSource;
    private int coldSync = (int)DecodeSyncState.WaitingForParameterSets;
    private bool linkedClean;
    private long foreignIdentity, duplicateSequence, invalidWire;
    private bool confirmed, waitingForSps = true, closed, adaptive;
    private int started, maxWaiting, maxDecoderQueue;
    private int trailingBytes;
    private readonly byte[] endOfChunk = new byte[4];
    private readonly byte[] batch = new byte[BatchBytes];
    private int batched;
    private bool evidenceEnded;

    private readonly record struct Piece(TimeSpan At, byte[] Wire);
    private readonly record struct DecoderInput(long Epoch, bool Reset, bool KeepReferences, ReadOnlyMemory<byte> Payload);
    internal sealed record State(Guid Attempt, long Epoch, int LiveView, long Decoder, bool Confirmed, bool VideoRecent, bool Published,
        bool Adaptive, bool Closed, long Rx, long OrderedAu, long Ack, long Decoded, long Corrupt, long Errors,
        long Rejected, long Gaps, long Stale, long Copies, long Renewals, long FirstCopyMs, int MaxReorder, int MaxDecoderQueue,
        long Owner, long PublishedCount, bool RxRecent, bool AuRecent, bool DecodeRecent, long AnnexBytes,
        long ForeignIdentity, long DuplicateSequence, long InvalidWire, bool RetentionEligible, double ConfirmedAgeSeconds, bool IndependentSource, DecodeSyncState ColdSync, long PresentationGeneration,
        long FirstEpochCopy, long LastEpochCopy, long EpochCopies)
    {
        internal long ComparisonSerial { get; init; }
    }
    public FrameDispatcher Dispatcher { get; } = new();
    public ChannelReader<ReceiverEvent> Diagnostics => events.Reader;
    public TimeSpan Elapsed => clock.Elapsed;
    public ReceiverStopReason? EndReason { get; private set; }

    internal State Read()
    {
        lock (publication)
            return new(journal.AttemptId, epoch, liveView, Interlocked.Read(ref decoderSerial),
                Volatile.Read(ref confirmed), Fresh(Interlocked.Read(ref lastVideo)), Fresh(lastPublished),
                adaptive, closed, Interlocked.Read(ref rx), Interlocked.Read(ref units), Interlocked.Read(ref acks),
                Interlocked.Read(ref decoded), Interlocked.Read(ref corrupt), Interlocked.Read(ref decoderErrors),
                Interlocked.Read(ref rejected), Interlocked.Read(ref gaps), Interlocked.Read(ref stale),
                copies, Interlocked.Read(ref renewals), firstCopyMs, maxWaiting, maxDecoderQueue,
                Interlocked.Read(ref decoderOwner), publishedCount, Fresh(Interlocked.Read(ref lastRx)),
                Fresh(Interlocked.Read(ref lastUnit)), Fresh(Interlocked.Read(ref lastDecode)), Interlocked.Read(ref annexBytes),
                Interlocked.Read(ref foreignIdentity), Interlocked.Read(ref duplicateSequence), Interlocked.Read(ref invalidWire),
                RecoveryWindow07.CanRetain(Elapsed, Time(lastVcl), Time(lastCompatible), Volatile.Read(ref linkedClean), laboratoryRetention),
                Time(Interlocked.Read(ref confirmedAt)) is { } at ? (Elapsed - at).TotalSeconds : 0,
                independentSource && Fresh(lastPublished), (DecodeSyncState)Volatile.Read(ref coldSync), presentationGeneration, firstEpochCopy, lastEpochCopy, epochCopies)
            { ComparisonSerial = comparedPreview ? comparisonSerial : 0 };
    }

    internal bool CopyIfCurrent(DecodedFrame frame, Action copy)
    {
        lock (publication)
        {
            if (coldAccess && !independentSource && (!comparedPreview || !confirmed || !Fresh(lastVideo)) ||
                closed || frame.Generation != epoch || frame.DecoderGeneration != presentationGeneration || frame.Integrity != (independentSource ? FrameIntegrity.Unverified : FrameIntegrity.CompatibilityUnverified) ||
                frame.SynchronizationVerified != independentSource || Elapsed - frame.DecodedAtHost >= FreshWindow)
            {
                Interlocked.Increment(ref stale);
                return false;
            }
            copy();
            long tick = Elapsed.Ticks;
            if (++copies == 1) firstCopyMs = tick / TimeSpan.TicksPerMillisecond;
            if (++epochCopies == 1) firstEpochCopy = tick;
            lastEpochCopy = tick;
            return true;
        }
    }

    private static TimeSpan? Time(long ticks) => ticks > 0 ? TimeSpan.FromTicks(ticks) : null;

    private bool Fresh(long at) => at > 0 && Elapsed.Ticks - at < FreshWindow.Ticks;

    public async Task RunAsync(CancellationToken token)
    {
        if (Interlocked.Exchange(ref started, 1) != 0) throw new InvalidOperationException("Receiver cannot be reused.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var decode = Task.Run(() => DecodeAsync(stop.Token), CancellationToken.None);
        Task<byte[]>? pending = null;
        try
        {
            if (coldAccess) await Task.Run(PersistentH264.VerifyPinnedRuntime, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            using (var wire = open())
            {
                Report("transport_opened", ReceiverState.Subscribing);
                try
                {
                    liveView = wire is IRecordedLiveViewReplay replay ? replay.SessionId : NewLiveView(0);
                    await Subscribe(wire, initial: true, stop.Token).ConfigureAwait(false);
                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(5));
                    var pulse = timer.WaitForNextTickAsync(stop.Token).AsTask();
                    pending = wire.ReceiveAsync(stop.Token).AsTask();
                    while (!stop.IsCancellationRequested)
                    {
                        await Task.WhenAny(pulse, pending, decode).ConfigureAwait(false);
                        if (decode.IsCompleted)
                        {
                            await decode.ConfigureAwait(false);
                            break;
                        }
                        // Revalidate RX first when a datagram and a renewal deadline coincide.
                        if (pending.IsCompleted)
                        {
                            Ingest(await pending.ConfigureAwait(false));
                            pending = wire.ReceiveAsync(stop.Token).AsTask();
                        }
                        if (!pulse.IsCompleted) continue;
                        if (!await pulse.ConfigureAwait(false)) break;
                        long now = Elapsed.Ticks;
                        ExpireRetainedContext(now);
                        DrainOrdered();
                        FlushBatch();
                        long labDeadline = Interlocked.Read(ref retainedDeadline);
                        var decision = RecoveryWindow07.Decide(TimeSpan.FromTicks(now), TimeSpan.FromTicks(subscribedAt),
                            Time(lastVideo), Time(Interlocked.Read(ref lastVcl)), Time(Interlocked.Read(ref lastCompatible)),
                            Volatile.Read(ref linkedClean), confirmed, (int)renewals, RxReady(wire, pending),
                            wire is ILiveViewReplayBoundary { EndOfCapture: true }, laboratoryRetention, TimeSpan.FromTicks(labDeadline));
                        if(coldAccess && wire is not ILiveViewReplayBoundary && wire is not IRecordedLiveViewReplay)
                        {
                            var next=accessBudget.Poll(decision,TimeSpan.FromTicks(now),TimeSpan.FromTicks(subscribedAt),
                                Time(lastVideo),Interlocked.Read(ref verifiedFrames)+Interlocked.Read(ref previewProgress),RxReady(wire,pending),out bool repeat);
                            if(repeat && !RxReady(wire,pending))
                            {
                                var start=Subscription(liveView);
                                await wire.SendAsync(start,stop.Token).ConfigureAwait(false);
                                Record(EvidenceKind.Subscription,rx,epoch,0,start);
                                journal.Write("liveview_refresh",a:epoch,b:liveView);
                            }
                            if(next==RecoveryWindow07.Action.Renew)
                                journal.Write("liveview_recovery",Fresh(lastVideo)?"missing_access":"no_video",a:epoch,b:liveView);
                            decision=next;
                        }
                        if (decision == RecoveryWindow07.Action.RetireReferences)
                        {
                            Interlocked.Exchange(ref lastVcl, 0);
                            AdvanceEpoch("retention_expired", false);
                        }
                        else if (decision == RecoveryWindow07.Action.Restart)
                        {
                            EndReason = ReceiverStopReason.RecoveryExhausted;
                            break;
                        }
                        else if (decision == RecoveryWindow07.Action.Renew)
                            await Subscribe(wire, initial: false, stop.Token).ConfigureAwait(false);
                        if (now - lastAck >= AckInterval.Ticks)
                        {
                            var packet = Ack(liveView, first, last);
                            await wire.SendAsync(packet, stop.Token).ConfigureAwait(false);
                            Record(EvidenceKind.Ack, rx, epoch, 0, packet);
                            Interlocked.Increment(ref acks);
                            observer(new(epoch, Elapsed, "ack_sent"));
                            lastAck = Elapsed.Ticks;
                        }
                        pulse = timer.WaitForNextTickAsync(stop.Token).AsTask();
                    }
                }
                catch(Exception error) when(error is not (SocketException or OperationCanceledException))
                {
                    // A local failure (e.g. queue overflow) is not a USB handoff.
                    rejectHandoff=true;
                    throw;
                }
                finally
                {
                    if (stop.IsCancellationRequested && EndReason is null)
                        EndReason = ReceiverStopReason.CancellationRequested;
                    stop.Cancel();
                    if (pending is not null)
                    {
                        try { await pending.ConfigureAwait(false); }
                        catch (Exception error) when (error is OperationCanceledException or IOException or SocketException) { }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        { EndReason = ReceiverStopReason.CancellationRequested; }
        catch (Exception error) when (error is IOException or InvalidDataException or SocketException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            EndReason = ReceiverStopReason.TerminalFailure;
            Report("generation_failed", ReceiverState.Disconnected, error.Message);
        }
        finally
        {
            stop.Cancel();
            decoderInput.Writer.TryComplete();
            try { await decode.ConfigureAwait(false); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or InvalidDataException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                EndReason = ReceiverStopReason.TerminalFailure;
                Report("persistent_decoder_failed", ReceiverState.Disconnected, error.Message);
            }
            lock (publication)
            {
                FinishPresentation12();
                closed = true;
                Interlocked.Exchange(ref retainedDeadline, 0);
                Volatile.Write(ref linkedClean, false);
                lastPublished = 0;
                Dispatcher.DiscardLast();
                Dispatcher.Complete();
            }
            EndReason ??= token.IsCancellationRequested ? ReceiverStopReason.CancellationRequested : ReceiverStopReason.TerminalFailure;
            Report("transport_closed", ReceiverState.Stopped, EndReason.ToString());
            events.Writer.TryComplete();
        }
    }

    private void ExpireRetainedContext(long now)
    {
        if (!IsRetainedExpired(now)) return;
        lock (publication)
        {
            if (!IsRetainedExpired(now)) return;
            journal.Write("persistent_retention_elapsed", a: epoch, b: retainedDeadline, c: now);
            Interlocked.Exchange(ref lastVcl, 0);
            AdvanceEpoch("retention_expired", false);
        }
    }

    private bool IsRetainedExpired(long tick) => RecoveryWindow07.RetentionExpired(
        TimeSpan.FromTicks(tick), TimeSpan.FromTicks(Interlocked.Read(ref retainedDeadline)));

    private static bool RxReady(ILiveViewTransport wire, Task<byte[]> pending) =>
        pending.IsCompleted || wire is RndisUdpTransport { HasPendingDatagram: true } ||
        wire is IRecordedLiveViewReplay replay && replay.HasBuffered();

    private async Task Subscribe(ILiveViewTransport wire, bool initial, CancellationToken token)
    {
        var retention = !initial ? RecoveryWindow07.RetainedDeadline(Elapsed, Time(Interlocked.Read(ref lastVcl)),
            Time(Interlocked.Read(ref lastCompatible)), Volatile.Read(ref linkedClean),
            TimeSpan.FromTicks(Interlocked.Read(ref retainedDeadline)), laboratoryRetention) : TimeSpan.Zero;
        bool keep = retention > TimeSpan.Zero;
        if (!initial)
        {
            Interlocked.Increment(ref renewals);
            liveView = NextLiveView(liveView);
        }
        Volatile.Write(ref confirmed, false);
        Interlocked.Exchange(ref confirmedAt, 0);
        expected = null;
        first = last = Seed;
        waiting.Clear();
        lastVideo = 0;
        subscribedAt = Elapsed.Ticks;
        AdvanceEpoch(initial ? "initial_subscription" : "logical_renewal", keep, retention.Ticks);
        byte[] packet = Subscription(liveView);
        await wire.SendAsync(packet, token).ConfigureAwait(false);
        Record(EvidenceKind.Subscription, rx, epoch, 0, packet);
        Report("persistent_subscription_tx", ReceiverState.Subscribing, keep ? "retained_context" : "clean_context");
    }

    private void Ingest(byte[] wire)
    {
        Record(EvidenceKind.Rx, ++rx, epoch, 0, wire);
        observer(new(epoch, Elapsed, "datagram", wire));
        var packet = PacketParser.Parse(wire, liveView);
        if (packet.Kind != PacketKind.Invalid) Interlocked.Exchange(ref lastRx, Elapsed.Ticks);
        if (packet.Kind == PacketKind.Confirmation)
        {
            if (!confirmed)
            {
                Interlocked.Exchange(ref confirmedAt, Elapsed.Ticks);
                Report("session_confirmed", ReceiverState.Synchronizing);
            }
            Volatile.Write(ref confirmed, true);
        }
        else if (packet.Kind == PacketKind.Video && packet.Payload.Length > 0)
        {
            ushort position = (ushort)(packet.Sequence & 0xfff8);
            expected ??= position;
            if (!AfterOrEqual(position, expected.Value) || !waiting.TryAdd(position, new(Elapsed, wire)))
            {
                rejected++;
                duplicateSequence++;
                return;
            }
            if (waiting.Count > ReorderLimit) throw new IOException("Modular reorder window exhausted.");
            if (AfterOrEqual(position, last)) last = position;
            maxWaiting = Math.Max(maxWaiting, waiting.Count);
            long receivedAt = Elapsed.Ticks;
            if (coldAccess && lastVideo > 0 && receivedAt - lastVideo >= FreshWindow.Ticks)
            {
                var deadline = RecoveryWindow07.RetainedDeadline(TimeSpan.FromTicks(receivedAt),
                    Time(Interlocked.Read(ref lastVcl)), Time(Interlocked.Read(ref lastCompatible)), Volatile.Read(ref linkedClean),
                    TimeSpan.FromTicks(Interlocked.Read(ref retainedDeadline)), laboratoryRetention);
                AdvanceEpoch("spontaneous_return_after_video_silence", deadline > TimeSpan.Zero, deadline.Ticks);
                Interlocked.Exchange(ref lastRx, receivedAt);
            }
            lastVideo = receivedAt;
            DrainOrdered();
        }
        else if (packet.Kind == PacketKind.Invalid)
        {
            rejected++;
            if (wire.Length >= 8 && BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(2)) != liveView &&
                PacketParser.Parse(wire, BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(2))).Kind != PacketKind.Invalid)
                foreignIdentity++;
            else invalidWire++;
        }
    }

    private void DrainOrdered()
    {
        while (expected is { } position && waiting.Count != 0)
        {
            if (waiting.Remove(position, out var piece))
            {
                first = position;
                OfferVideo(piece.Wire.AsMemory(20));
            }
            else
            {
                if (Elapsed - waiting.Values.Min(item => item.At) <= GapWait) break;
                gaps++;
                // Move to the nearest buffered sequence, with one invalidation per hole.
                ushort nearest = waiting.Keys.MinBy(candidate => (ushort)(candidate - position));
                AdvanceEpoch("reorder_gap", false);
                Interlocked.Exchange(ref lastVcl, 0);
                expected = nearest;
                continue;
            }
            expected = unchecked((ushort)(position + 8));
        }
    }

    private void AdvanceEpoch(string reason, bool keep, long deadline = 0)
    {
        lock (publication)
        {
            FinishPresentation12();
            epoch++;
            ResetPresentation12();
            adaptive = keep;
            independentSource = comparedPreview = false;
            Volatile.Write(ref coldSync, (int)DecodeSyncState.WaitingForParameterSets);
            Interlocked.Exchange(ref retainedDeadline, deadline);
            lastPublished = 0;
            Interlocked.Exchange(ref lastRx, 0);
            Interlocked.Exchange(ref lastUnit, 0);
            Interlocked.Exchange(ref lastDecode, 0);
            if (!keep)
            {
                Volatile.Write(ref linkedClean, false);
                Interlocked.Exchange(ref lastCompatible, 0);
            }
            Dispatcher.DiscardLast();
        }
        waitingForSps = true;
        trailingBytes = 0;
        batched = 0;
        Queue(new(epoch, true, keep, default));
        Report("persistent_epoch", ReceiverState.Recovering, reason);
        if (keep) journal.Write("persistent_retention_deadline", a: epoch, b: deadline);
    }

    private void OfferVideo(ReadOnlyMemory<byte> payload)
    {
        if (waitingForSps)
        {
            // Detection can cross UDP boundaries. The incremental parser handles
            // all later NAL and picture boundaries independently of transport groups.
            var prefix = endOfChunk.AsSpan(0, trailingBytes);
            byte[] combined = new byte[trailingBytes + payload.Length];
            prefix.CopyTo(combined);
            payload.Span.CopyTo(combined.AsSpan(trailingBytes));
            int position = FindSps(combined);
            if (position < 0)
            {
                trailingBytes = Math.Min(4, combined.Length);
                combined.AsSpan(combined.Length - trailingBytes).CopyTo(endOfChunk);
                return;
            }
            waitingForSps = false;
            payload = combined.AsMemory(position);
            Report("persistent_sps_gate", ReceiverState.Synchronizing);
        }
        if (payload.Length > batch.Length)
        {
            FlushBatch();
            Queue(new(epoch, false, false, payload));
            return;
        }
        if (batched + payload.Length > batch.Length) FlushBatch();
        payload.Span.CopyTo(batch.AsSpan(batched));
        batched += payload.Length;
        if (batched == batch.Length) FlushBatch();
    }

    private void FlushBatch()
    {
        if (batched == 0) return;
        Queue(new(epoch, false, false, batch.AsMemory(0, batched).ToArray()));
        batched = 0;
    }

    private void Queue(DecoderInput input)
    {
        if (!decoderInput.Writer.TryWrite(input)) throw new IOException("Persistent decoder input queue exhausted.");
        maxDecoderQueue = Math.Max(maxDecoderQueue, decoderInput.Reader.Count);
    }

    private async Task DecodeAsync(CancellationToken token)
    {
        PersistentH264? decoder = null;
        bool cleanExit=false;
        try
        {
            await foreach (var input in decoderInput.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                if (input.Epoch != Interlocked.Read(ref epoch)) continue;
                if (input.Reset)
                {
                    if(input.Epoch==1 && coldAccess && TransportKey!=null && Handoff!=null &&
                        Handoff.Take(TransportKey,out var remaining) is {} held)
                    {
                        decoder=held;
                        lock(publication)
                        {
                            if(epoch!=input.Epoch) {CloseDecoder();continue;}
                            Interlocked.Exchange(ref retainedDeadline,checked(Elapsed.Ticks+remaining.Ticks));
                            adaptive=true;
                        }
                        Interlocked.Increment(ref decoderSerial);
                        Interlocked.Exchange(ref decoderOwner,decoderSerial);
                        decoder.ResetParser();
                        decoder.BeginRetainedEpoch07();
                        journal.Write("decoder_rebound_preview_only",a:input.Epoch,b:decoderSerial);
                    }
                    else if (input.KeepReferences && decoder is not null)
                    {
                        decoder.ResetParser();
                        decoder.BeginRetainedEpoch07();
                        journal.Write("persistent_parser_reset", a: input.Epoch, b: decoderSerial);
                    }
                    else CloseDecoder();
                    continue;
                }
                if (IsRetainedExpired(Elapsed.Ticks)) continue;
                if (decoder is null)
                {
                    decoder = new PersistentH264(permissive && !coldAccess, coldAccess);
                    Interlocked.Increment(ref decoderSerial);
                    Interlocked.Exchange(ref decoderOwner, decoderSerial);
                    journal.Write("persistent_decoder_opened", a: input.Epoch, b: decoderSerial);
                }
                int oldDecoded = decoder.Decoded, oldCorrupt = decoder.Corrupt,
                    oldErrors = decoder.Errors, oldStale = decoder.Stale;
                decoder.Feed(input.Payload.Span, input.Epoch, unit =>
                {
                    if (input.Epoch != Interlocked.Read(ref epoch)) return;
                    long id = Interlocked.Increment(ref units);
                    Interlocked.Add(ref annexBytes, unit.Length);
                    Interlocked.Exchange(ref lastUnit, Elapsed.Ticks);
                    Record(EvidenceKind.AnnexB, id, input.Epoch, decoderSerial, unit.Span);
                    observer(new(input.Epoch, Elapsed, "annex_b_unit", unit));
                    if (H264AnnexB.Enumerate(unit).Any(nal => nal.Type is 1 or 5))
                        Interlocked.Exchange(ref lastVcl, Elapsed.Ticks);
                }, (stamp, width, height, pixels) =>
                    PublishCurrent(stamp, width, height, pixels, decoder.IndependentSource, decoder.CompatiblePreview), token, sync =>
                {
                    if (input.Epoch != Interlocked.Read(ref epoch)) return;
                    Volatile.Write(ref coldSync, (int)sync);
                    journal.Write("cold_access", sync.ToString(), a: input.Epoch, b: decoderSerial);
                }, () =>
                {
                    lock (publication)
                    {
                        if (input.Epoch != epoch || closed || IsRetainedExpired(Elapsed.Ticks))
                            throw new InvalidDataException("Independent access overtaken by a reception barrier.");
                        FinishPresentation12();
                        ResetPresentation12();
                        independentSource = comparedPreview = false;
                        adaptive = false;
                        lastPublished = 0;
                        Interlocked.Exchange(ref lastDecode, 0);
                        Dispatcher.DiscardLast();
                        journal.Write("persistent_independent_barrier", a: epoch, b: decoderSerial, c: presentationGeneration);
                    }
                });
                if (!decoder.CompatiblePreview && !decoder.IndependentSource)
                {
                    lock(publication)
                    {
                        if (input.Epoch==epoch && comparedPreview)
                        {
                            comparedPreview=false;
                            lastPublished=0;
                            Dispatcher.DiscardLast();
                            journal.Write("preview_withdrawn",a:epoch,b:decoderSerial);
                        }
                    }
                }
                Interlocked.Add(ref decoded, decoder.Decoded - oldDecoded);
                if (decoder.Decoded != oldDecoded) Interlocked.Exchange(ref lastDecode, Elapsed.Ticks);
                if (input.Epoch == Interlocked.Read(ref epoch))
                    Volatile.Write(ref linkedClean, decoder.Linked07 && decoder.Corrupt == 0 && decoder.Errors == 0);
                Interlocked.Add(ref corrupt, decoder.Corrupt - oldCorrupt);
                Interlocked.Add(ref decoderErrors, decoder.Errors - oldErrors);
                Interlocked.Add(ref stale, decoder.Stale - oldStale);
            }
            cleanExit=true;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) {cleanExit=true;throw;}
        finally
        {
            if(cleanExit && !rejectHandoff && decoder!=null && Handoff!=null && Handoff.Key==TransportKey &&
                linkedClean && (independentSource || comparedPreview ||
                    (adaptive && retainedDeadline>0 && (verifiedFrames>0 || previewProgress>0))) &&
                lastCompatible>0 && lastVcl>0 && !IsRetainedExpired(Elapsed.Ticks) &&
                Handoff.Store(decoder,RecoveryWindow07.Retention-(Elapsed-TimeSpan.FromTicks(Math.Min(lastCompatible,lastVcl)))))
            {
                decoder=null;
                Interlocked.Exchange(ref decoderOwner,0);
                journal.Write("decoder_parked_preview_only",a:epoch,b:decoderSerial);
            }
            CloseDecoder();
        }

        void CloseDecoder()
        {
            if (decoder is null) return;
            decoder.Dispose();
            decoder = null;
            Interlocked.Exchange(ref decoderOwner, 0);
            journal.Write("persistent_decoder_closed", a: Interlocked.Read(ref epoch), b: decoderSerial);
        }
    }

    private bool Publish(long stamp, int width, int height, BgraBufferLease lease, bool independent)
        => PublishCurrent(stamp,width,height,lease,independent,false);

    private bool PublishCurrent(long stamp,int width,int height,BgraBufferLease lease,bool independent,bool preview)
    {
        lock (publication)
        {
            var at = Elapsed;
            if (stamp != epoch || closed || IsRetainedExpired(at.Ticks))
            {
                Interlocked.Increment(ref stale);
                return false;
            }
            if(coldAccess && !independent && !preview)return false;
            if(preview)
            {
                if(independent || !adaptive || !Volatile.Read(ref confirmed) || !Fresh(lastVideo))return false;
                if(!comparedPreview || !Fresh(lastPublished))comparisonSerial++;
                Interlocked.Increment(ref previewProgress);
            }
            if(independent)Interlocked.Increment(ref verifiedFrames);
            independentSource = independent;
            comparedPreview = preview;
            if (lastPublished == 0)
            {
                journal.Write("persistent_first_bgra", independent ? "cold_independent" : preview ? "compatible_compared" : adaptive ? "adaptive_unverified" : "compatible_unverified",
                    a: epoch, b: decoderSerial, c: width, d: height);
            }
            Dispatcher.Publish(new(epoch, ++sequence, at, width, height, width * 4, FramePixelFormat.Bgra32,
                null, independent ? FrameIntegrity.Unverified : FrameIntegrity.CompatibilityUnverified,
                lease.Buffer.AsMemory(0, width * height * 4))
            { DecoderGeneration = presentationGeneration, Lease = lease, SynchronizationVerified = independent });
            lastPublished = at.Ticks;
            // Tentative pictures from the old context cannot extend its lifetime.
            if(independent || preview || !coldAccess)
            {
                Interlocked.Exchange(ref lastCompatible, at.Ticks);
                Interlocked.Exchange(ref retainedDeadline, 0);
            }
            publishedCount++;
            observer(new(epoch, at, "decoded_frame", Width: width, Height: height));
            return true;
        }
    }

    private void ResetPresentation12()
    {
        presentationGeneration++;
        firstEpochCopy = lastEpochCopy = epochCopies = 0;
    }

    private void FinishPresentation12()
    {
        if (epochCopies != 0)
            journal.Write("persistent_epoch_bitmap_summary", a: presentationGeneration, b: epochCopies,
                c: firstEpochCopy, d: lastEpochCopy);
    }

    private void Report(string code, ReceiverState state, string? detail = null)
    {
        var entry = new ReceiverEvent(Interlocked.Read(ref epoch), state, code, detail);
        events.Writer.TryWrite(entry);
        observer(new(entry.Generation, Elapsed, code, Event: entry));
        journal.Write(code, detail, a: entry.Generation, b: liveView, c: Interlocked.Read(ref decoderSerial));
    }

    private void Record(EvidenceKind kind, long id, long stamp, long decoder, ReadOnlySpan<byte> bytes)
    {
        lock (evidenceGate)
        {
            if (journal.Evidence is not { } evidence) return;
            evidence.RecordBytes(kind, id, stamp, decoder, bytes);
            if (!evidenceEnded && (evidence.Failure ?? evidence.Cutoff) is { } reason)
            {
                evidenceEnded = true;
                journal.Write("persistent_evidence_cutoff", reason, a: stamp, b: decoder);
            }
        }
    }

    private static int FindSps(ReadOnlySpan<byte> data)
    {
        for (int i = 0; i <= data.Length - 5; i++)
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 1 && (data[i + 4] & 31) == 7)
                return i;
        return -1;
    }

    internal static bool AfterOrEqual(ushort a, ushort b) => (ushort)(a - b) < 0x8000;
    internal static ushort NextLiveView(ushort old) => unchecked((ushort)(old + 8));
    private static ushort NewLiveView(ushort old) => old == 0 ? (ushort)(Random.Shared.Next(0x1000, 0xfff0) & 0xfff8) : NextLiveView(old);

    internal static byte[] Subscription(ushort id) => Finish([
        0x30,0x80,0,0,0,0,0,0, 0x98,0xff,0x64,0,0x64,0,0xc0,0x05,
        0x14,0,0,0x64,0,0,0x01,0x90, 0x01,0xc0,0x05,0x14,0,0,0x64,0,
        0x14,0,0x64,0,0xc0,0x05,0x14,0, 0,0x64,0,1,1,4,1,2], id);

    internal static byte[] Ack(ushort id, ushort first, ushort last)
    {
        byte[] bytes = [0x22,0x80,0,0,0,0,4,0, 0x18,0,0x18,0,0,0,0,0,
            0x98,0xff,0x98,0xff,0,0,0,0, 0x98,0xff,0x98,0xff,0,0,0,0, 0,0];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), first);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), last);
        return Finish(bytes, id);
    }

    private static byte[] Finish(byte[] packet, ushort id)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2), id);
        packet[7] = PacketParser.HeaderXor(packet);
        return packet;
    }
}

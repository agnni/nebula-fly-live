using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using NebulaRelay.Receiver;

namespace Goggles3.Core;

public sealed class UdpVideoReceiver
{
    private readonly IPEndPoint local;
    private readonly IPEndPoint peer;
    private readonly Func<ILiveViewTransport>? replay;
    public event Action<double>? Bitrate;
    public event Action<string>? Log;
    internal event Action<string, ReadOnlyMemory<byte>>? Trace;
    internal bool ExperimentalAccessUnits { get; set; }
    internal AccessGroup? CurrentGroup { get; private set; }
    internal Func<string, CancellationToken, ValueTask>? AccessDiscontinuity { get; set; }
    internal bool RecoverBit40 { get; set; }
    internal bool RecoverBit80 { get; set; }
    internal Func<CancellationToken, ValueTask>? ResetNativeReferences { get; set; }
    private long native80LastVideo = -1;
    internal bool Native80VideoIsRecent()
    {
        long at = Interlocked.Read(ref native80LastVideo);
        return at >= 0 && Stopwatch.GetElapsedTime(at) < NativeCompatibilityDecoder.PictureSilenceLimit;
    }
    internal NativeAttemptJournal? Journal { get; set; }
    internal SubscriptionRecovery? Recovery { get; set; }
    internal Func<bool>? ProbeLinkPresent { get; init; }
    internal Func<TimeSpan>? ProbeRemaining { get; set; }
    public UdpVideoReceiver(IPAddress localAddress, IPEndPoint? remote = null, int localPort = 12346)
    {
        local = new IPEndPoint(localAddress, localPort);
        peer = remote ?? new IPEndPoint(IPAddress.Parse("192.168.60.2"), 9003);
    }

    internal UdpVideoReceiver(Func<ILiveViewTransport> replay) : this(IPAddress.Loopback) => this.replay = replay;

    public async Task RunAsync(Func<byte[], CancellationToken, ValueTask> receiveVideo, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (replay is not null)
        {
            var transport = replay();
            await RunTransportAsync(transport.SendAsync, transport.ReceiveAsync, transport.Dispose,
                transport as ILiveViewReplayBoundary, (transport as IRecordedLiveViewReplay)?.HasBuffered,
                (transport as IRecordedLiveViewReplay)?.SessionId).ConfigureAwait(false);
            return;
        }
        var udp = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            udp.Client.ExclusiveAddressUse = true;
            udp.Client.ReceiveBufferSize = 2 * 1024 * 1024;
            udp.Client.Bind(local);
            // Binding to the exact DJI adapter prevents Wi-Fi/default-route selection.
            udp.Connect(peer);
            Journal?.Write("socket_endpoints", $"{udp.Client.LocalEndPoint}|{udp.Client.RemoteEndPoint}");
        }
        catch (Exception error)
        {
            udp.Dispose();
            Journal?.Write("socket_open_failed", error.Message);
            throw;
        }
        await RunTransportAsync(async (bytes, ct) => { await udp.SendAsync(bytes, ct).ConfigureAwait(false); },
            async ct => (await udp.ReceiveAsync(ct).ConfigureAwait(false)).Buffer, udp.Dispose,
            hasPendingRx: () => udp.Available != 0).ConfigureAwait(false);

        async Task RunTransportAsync(Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> send,
            Func<CancellationToken, ValueTask<byte[]>> receive, Action close, ILiveViewReplayBoundary? boundary = null,
            Func<bool>? hasPendingRx = null, ushort? recordedSession = null)
        {
            try
            {
                Journal?.Write(replay is null ? "socket_opened" : "replay_transport_opened");
                Trace?.Invoke("transport_opened", default);
                await RunProtocolAsync(send, receive, receiveVideo, token, boundary, hasPendingRx, recordedSession).ConfigureAwait(false);
            }
            finally
            {
                close();
                Journal?.Write(replay is null ? "socket_closed" : "replay_transport_closed");
                Trace?.Invoke("transport_closed", default);
            }
        }
    }

    private async Task RunProtocolAsync(Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> send,
        Func<CancellationToken, ValueTask<byte[]>> receive, Func<byte[], CancellationToken, ValueTask> receiveVideo,
        CancellationToken token, ILiveViewReplayBoundary? boundary, Func<bool>? hasPendingRx, ushort? recordedSession)
    {
        ushort sessionId = recordedSession ?? new LiveViewSession().Id;
        var protocol = new CompatibilityPacketStream(sessionId, RecoverBit40, Journal, RecoverBit80);
        SubscriptionRecovery? recovery = Recovery;
        ProtocolEvidence? evidence = Journal?.Evidence;
        long rxId = 0;
        byte[] handshake = protocol.CreateHandshake();
        var watch = Stopwatch.StartNew();
        double lastStats = 0, lastSubscribe = -1;
        long lastBytes = 0;
        bool started = false;
        var ready = new List<byte[]>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                CheckProbeDeadline();
                if (!started && watch.Elapsed.TotalSeconds - lastSubscribe >= 1)
                {
                    await SendSubscriptionAsync(token).ConfigureAwait(false);
                    lastSubscribe = watch.Elapsed.TotalSeconds;
                }
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                TimeSpan wait = TimeSpan.FromMilliseconds(250);
                if (recovery?.Active == true && recovery.Remaining < wait)
                    wait = TimeSpan.FromTicks(Math.Max(0, recovery.Remaining.Ticks));
                deadline.CancelAfter(wait);
                byte[] datagram;
                try { datagram = await receive(deadline.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    if (boundary is { EndOfCapture: true }) protocol.FinishCapture(ready);
                    else protocol.Tick(watch.Elapsed, ready);
                    await DeliverAsync().ConfigureAwait(false);
                    if (ExperimentalAccessUnits && boundary is { EndOfCapture: true }) return;
                    if (recovery?.Pending == true) await ProbeAsync(recovery).ConfigureAwait(false);
                    continue;
                }
                CheckProbeDeadline();
                recovery?.SawRx(datagram.Length >= 7 ? datagram[6] : byte.MaxValue);
                if (evidence is not null)
                    evidence.RecordBytes(EvidenceKind.Rx, ++rxId, 0, 0, datagram);
                Trace?.Invoke("datagram", datagram);
                long assemblyStarted = AssemblyObserved is null ? 0 : Stopwatch.GetTimestamp();
                TimeSpan arrived = watch.Elapsed;
                PacketResult result = protocol.Accept(datagram, arrived, ready, evidence is null ? null : rxId);
                if (RecoverBit80 && (protocol.Native80LastVideoAt == arrived ||
                    datagram.Length >= 7 && datagram[6] == 2 && result.Video is not null))
                    Interlocked.Exchange(ref native80LastVideo, Stopwatch.GetTimestamp());
                AssemblyObserved?.Invoke(assemblyStarted);
                if (result.Video is not null)
                {
                    started = true;
                    recovery?.AcceptedVideo();
                }
                if (result.Rejected)
                {
                    evidence?.RecordRejected(rxId, result.RejectionReason);
                    Trace?.Invoke("packet_rejected", default);
                }
                if (result.Duplicate) Trace?.Invoke("packet_duplicate", default);
                if (recovery?.Active == true && (result.Duplicate || result.Rejected))
                    Journal?.Write("r1_filtered_rx", result.RejectionReason ?? "duplicate_or_fenced", a: rxId);
                if (result.HandshakeConfirmed)
                {
                    recovery?.Note(4, "r1_confirmation", sessionId);
                    Trace?.Invoke("session_confirmed", default);
                    Journal?.Write("subscription_confirmed");
                    Log?.Invoke("LiveView session confirmed.");
                }
                if (result.Acknowledgement != null)
                {
                    Trace?.Invoke("ack_generated", default);
                    await send(result.Acknowledgement, token).ConfigureAwait(false);
                    evidence?.RecordBytes(EvidenceKind.Ack, rxId, 0, 0, result.Acknowledgement);
                    Journal?.Write("tx_ack", a: result.Acknowledgement.Length,
                        b: System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(result.Acknowledgement.AsSpan(8)));
                    Trace?.Invoke("ack_sent", result.Acknowledgement);
                }
                if (ExperimentalAccessUnits && AccessDiscontinuity is { } discontinuity &&
                    (result.Duplicate || result.Rejected && result.RejectionReason != "session" && datagram.Length >= 7 && datagram[6] == 2))
                    await discontinuity("ambiguous_transport_fragment", token).ConfigureAwait(false);
                CurrentGroup = result.CompletedGroup;
                await DeliverAsync(rxId).ConfigureAwait(false);
                CurrentGroup = null;
                double now = watch.Elapsed.TotalSeconds;
                if (now - lastStats >= 1)
                {
                    Bitrate?.Invoke((protocol.VideoBytes - lastBytes) * 8 / (now - lastStats) / 1_000_000);
                    lastStats = now; lastBytes = protocol.VideoBytes;
                }
            }
        }
        finally
        {
            recovery?.End(token.IsCancellationRequested ? "cancelled" : "transport_ended");
            protocol.Close(ready);
        }

        void CheckProbeDeadline()
        {
            if (recovery?.TryTimeout() == true)
                throw new IOException("Subscription probe expired before verified presentation.");
        }

        async ValueTask ProbeAsync(SubscriptionRecovery probe)
        {
            bool Link() => ProbeLinkPresent?.Invoke() ?? replay is not null;
            bool Buffered() => hasPendingRx?.Invoke() == true || boundary?.EndOfCapture == true;
            TimeSpan left = ProbeRemaining?.Invoke() ?? TimeSpan.Zero;
            if (evidence is not null && !evidence.Covers(probe.Window)) left = TimeSpan.Zero;
            if (!await probe.TryPrepareAsync(started, left, Link, Buffered, token).ConfigureAwait(false)) return;
            token.ThrowIfCancellationRequested();
            if (Buffered())
            {
                probe.End("rx_before_send");
                return;
            }
            if (ProbeRemaining?.Invoke() < probe.Window || evidence is not null && !evidence.Covers(probe.Window))
            {
                probe.End("insufficient_time");
                return;
            }
            if (probe.IsIntegrated && (!Link() || probe.CommitDecoder is null || !probe.ReadyToSend))
            {
                probe.End("preconditions_changed");
                return;
            }
            token.ThrowIfCancellationRequested();
            if (probe.IsIntegrated && Buffered())
            {
                probe.End("rx_before_send");
                return;
            }
            if (probe.IsAdaptive && protocol.HasIncompleteGroups)
            {
                probe.End("retained_incomplete_transport_group");
                if (AccessDiscontinuity is { } invalidate)
                    await invalidate("retained_incomplete_transport_group", token).ConfigureAwait(false);
                return;
            }
            if (replay is not null && (probe.AssistedEnabled || probe.AutomaticEnabled)) probe.OfflineBeforeCommit?.Invoke(probe);
            if (!probe.TryBegin(sessionId, probe.IsIntegrated ? () => 0 : protocol.FencePendingForProbe,
                () => (replay is not null || Journal?.IsPhysicalBatteryCapture == true) && Link() &&
                    ProbeRemaining?.Invoke() >= probe.Window && evidence?.Covers(probe.Window) == true &&
                    (!probe.IsAdaptive || !protocol.HasIncompleteGroups) && probe.CommitDecoder is not null &&
                    !token.IsCancellationRequested && !Buffered())) return;
            if (probe.Mode == SubscriptionRecoveryMode.Repeat)
            {
                Journal?.Write("r1_tx_requested", Convert.ToHexString(handshake), a: sessionId);
                using var sendLimit = CancellationTokenSource.CreateLinkedTokenSource(token);
                sendLimit.CancelAfter(probe.IsAdaptive ? AdaptiveRetention.MinimumProbeBudget : probe.Window);
                try { await SendSubscriptionAsync(sendLimit.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    if (probe.AssistedEnabled) probe.TraceAssistedTxUncertain();
                    if (probe.AutomaticEnabled) Journal?.Write("r1_automatic_tx_uncertain", "no_retry");
                    probe.End("send_timeout");
                    throw new IOException("Subscription probe send timed out.");
                }
                catch (Exception error) when ((probe.AssistedEnabled || probe.AutomaticEnabled) &&
                                              error is IOException or OperationCanceledException or SocketException)
                {
                    if (probe.AssistedEnabled) probe.TraceAssistedTxUncertain();
                    if (probe.AutomaticEnabled) Journal?.Write("r1_automatic_tx_uncertain", "no_retry");
                    probe.End("uncertain_after_commit");
                    throw;
                }
                probe.Sent();
                Journal?.Write("r1_tx", Convert.ToHexString(handshake), a: sessionId);
                if (probe.IsIntegrated)
                {
                    int fenced = protocol.FencePendingForProbe();
                    Journal?.Write("integrated_r1_fenced_groups", a: fenced);
                    await probe.CommitDecoder!(token).ConfigureAwait(false);
                }
            }
        }

        async ValueTask SendSubscriptionAsync(CancellationToken sendToken)
        {
            await send(handshake, sendToken).ConfigureAwait(false);
            evidence?.RecordBytes(EvidenceKind.Subscription, 0, 0, 0, handshake);
            Journal?.Write("tx_subscription", a: handshake.Length, b: sessionId);
            Trace?.Invoke("subscription_sent", handshake);
        }

        async ValueTask DeliverAsync(long trigger = 0)
        {
            if (evidence is not null) evidence.TriggeringRx = trigger;
            for (int index = 0; index < ready.Count; index++)
            {
                if (protocol.NeedsReferenceReset(index) && ResetNativeReferences is { } reset)
                    await reset(token).ConfigureAwait(false);
                byte[] unit = ready[index];
                Trace?.Invoke("annex_b_unit", unit);
                await receiveVideo(unit, token).ConfigureAwait(false);
            }
            ready.Clear();
        }
    }
    internal Action<long>? AssemblyObserved { get; set; }
}

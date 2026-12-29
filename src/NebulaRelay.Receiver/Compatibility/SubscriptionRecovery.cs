using System.Diagnostics;

namespace NebulaRelay.Receiver;

public enum SubscriptionRecoveryMode { Repeat, Passive }

/// <summary>One manual probe per receiver attempt. Only the receive pump can send it.</summary>
public sealed partial class SubscriptionRecovery
{
    private const int Idle = 0, Requested = 1, Observing = 2, Finished = 3;
    private readonly NativeAttemptJournal? journal;
    private readonly TimeSpan onDelay, silence, window;
    private long markedOn = -1, lastRx = -1, lastVideoRx = -1, began, lastOff = -1;
    private int state, milestones, programBlack, initiallyPresented, sent, returnedVideo;
    private long retiredAt = -1, retiredGeneration;
    private IntegratedSession? authority;

    internal static SubscriptionRecovery ForIntegrated(NativeAttemptJournal journal, TimeSpan? delay = null,
        TimeSpan? quiet = null, TimeSpan? observation = null, bool adaptive = false, bool assistedEnabled = false, bool automaticEnabled = false) => new(SubscriptionRecoveryMode.Repeat, journal,
            delay ?? TimeSpan.FromSeconds(5), quiet ?? TimeSpan.FromSeconds(3),
            observation ?? TimeSpan.FromSeconds(8)) { IsIntegrated = true, IsAdaptive = adaptive, AssistedEnabled = assistedEnabled, AutomaticEnabled = automaticEnabled };

    internal bool IsIntegrated { get; private init; }
    internal bool IsAdaptive { get; private init; }
    private long holdDeadline;
    internal TimeSpan HoldRemaining => TimeSpan.FromSeconds(
        (Interlocked.Read(ref holdDeadline) - Stopwatch.GetTimestamp()) / (double)Stopwatch.Frequency);
    private bool HasHoldDeadline => Interlocked.Read(ref holdDeadline) > 0;
    internal bool InitialPresented => Volatile.Read(ref initiallyPresented) != 0;
    internal void BeginHold(long deadline, long owner)
    {
        Interlocked.Exchange(ref holdDeadline, deadline);
        DecoderRetired("picture_silence", owner);
    }
    internal void EndHold(string reason)
    {
        if (AssistedEnabled && authority is { } owner)
        {
            owner.WithRecoverySnapshot(_ => { EndHoldCore(reason); return true; });
            return;
        }
        EndHoldCore(reason);
    }

    private void EndHoldCore(string reason)
    {
        Interlocked.Exchange(ref holdDeadline, 0);
        if (Pending || Active) End(reason);
    }
    internal void ExperimentalPresented(long owner)
    {
        if (IsAdaptive && Active && Remaining > TimeSpan.Zero &&
            owner == Interlocked.Read(ref retiredGeneration) &&
            Interlocked.CompareExchange(ref state, Finished, Observing) == Observing)
            journal?.Write("r1_end", "compatible_unverified", a: owner);
    }
    internal void Bind(IntegratedSession session) => authority = session;
    internal Func<CancellationToken, ValueTask>? CommitDecoder { get; set; }

    internal enum ObservationPhase { Idle, Requested, Committed, Sent, Finished }

    internal readonly record struct Observation(Block Confirm, Block Renew, ObservationPhase Phase,
        bool Initial, bool Evidence, bool Sent, long CameraAt, long HoldUntil);

    internal Observation ObserveRecovery()
    {
        int current = Volatile.Read(ref state);
        bool transmitted = Volatile.Read(ref sent) != 0;
        var phase = current switch
        {
            Requested => ObservationPhase.Requested,
            Observing => transmitted ? ObservationPhase.Sent : ObservationPhase.Committed,
            Finished => ObservationPhase.Finished,
            _ => ObservationPhase.Idle
        };
        return new(GogglesBlock(), RenewalBlock(), phase, InitialPresented, EvidenceAvailable,
            transmitted, Interlocked.Read(ref markedOn), Interlocked.Read(ref holdDeadline));
    }

    internal enum Block
    {
        Ready, Inactive, AttemptUsed, ProgramNotProtected, AwaitingInitialPicture, AwaitingDecoderRetirement,
        TransportNotEligible, VideoReturned, EvidenceUnavailable, GogglesAlreadyConfirmed, AwaitingGogglesConfirmation,
        ConfirmationDelay, RxNotQuiet, InsufficientRetention
    }

    private Block IntegratedGate()
    {
        if (Volatile.Read(ref programBlack) == 0) return Block.ProgramNotProtected;
        if (Volatile.Read(ref initiallyPresented) == 0) return Block.AwaitingInitialPicture;
        long retired = Interlocked.Read(ref retiredAt);
        if (retired < 0) return Block.AwaitingDecoderRetirement;
        if (IsAdaptive && HasHoldDeadline && HoldRemaining < AdaptiveRetention.MinimumProbeBudget)
            return Block.InsufficientRetention;
        if (authority?.CanRenewSubscription != true) return Block.TransportNotEligible;
        if (authority.AfterSpontaneousDependent)
        {
            long rx = Interlocked.Read(ref lastRx);
            // Establish a fresh quiet window after the last observed datagram, not a new timer.
            if (rx < 0 || Stopwatch.GetElapsedTime(rx) < silence) return Block.RxNotQuiet;
        }
        else if (Interlocked.Read(ref lastVideoRx) > retired) return Block.VideoReturned;
        return EvidenceAvailable ? Block.Ready : Block.EvidenceUnavailable;
    }

    internal Block GogglesBlock() => !IsIntegrated || AutomaticEnabled ? Block.Inactive : Volatile.Read(ref state) != Idle ? Block.AttemptUsed :
        Interlocked.Read(ref markedOn) >= 0 ? Block.GogglesAlreadyConfirmed : IntegratedGate();

    internal Block RenewalBlock() => !IsIntegrated ? Block.Inactive : Volatile.Read(ref state) != Idle
        ? Block.AttemptUsed : IntegratedRenewalGate();

    public bool CanConfirmGogglesCamera => GogglesBlock() == Block.Ready;

    internal bool EvidenceAvailable => journal is { Lost: 0 } && journal.Evidence?.Covers(Window) == true;

    public bool ConfirmGogglesCamera()
    {
        if (!CanConfirmGogglesCamera || Interlocked.CompareExchange(ref markedOn, Stopwatch.GetTimestamp(), -1) != -1)
            return false;
        journal?.Write("r1_battery_camera_return_confirmed", "operator_goggles");
        return true;
    }

    internal void SetProgramBlack(bool enabled)
    {
        if (!IsIntegrated) return;
        if ((AssistedEnabled || AutomaticEnabled) && authority is { } owner)
        {
            owner.WithRecoverySnapshot(_ => { SetProgramBlackCore(enabled); return true; });
            return;
        }
        SetProgramBlackCore(enabled);
    }

    private void SetProgramBlackCore(bool enabled)
    {
        int next = enabled ? 1 : 0;
        if (Interlocked.Exchange(ref programBlack, next) != next)
            journal?.Write("integrated_r1_program_protection", enabled ? "black_latched" : "unlatched");
    }

    internal void DecoderRetired(string reason, long generation)
    {
        if (!IsIntegrated || reason != "picture_silence") return;
        Interlocked.Exchange(ref retiredGeneration, generation);
        Interlocked.Exchange(ref retiredAt, Stopwatch.GetTimestamp());
    }

    internal bool ReadyToSend => !IsIntegrated || Pending && Quiet();
    internal string DisplayState => Volatile.Read(ref state) switch
    {
        Requested => "R1Requested",
        Observing when Volatile.Read(ref returnedVideo) != 0 => "R1AwaitAccess",
        Observing when Volatile.Read(ref sent) != 0 => "R1Sent",
        Observing => "R1Requested",
        Finished when VerifiedPicture => "R1SourceRecovered",
        Finished when Volatile.Read(ref returnedVideo) != 0 => "R1VideoReturned",
        Finished => "R1Finished",
        _ when Interlocked.Read(ref markedOn) >= 0 => "R1GogglesConfirmed",
        _ => "R1Interrupted"
    };

    internal bool VerifiedPicture { get; private set; }

    internal void Sent()
    {
        // The replay may wait for the archived TX instant. The observation starts at actual send.
        if (IsIntegrated) Interlocked.Exchange(ref began, Stopwatch.GetTimestamp());
        Volatile.Write(ref sent, 1);
    }

    internal void AcceptedVideo()
    {
        if (!IsIntegrated || !Active || Volatile.Read(ref sent) == 0) return;
        Volatile.Write(ref returnedVideo, 1);
        Note(8, "integrated_r1_accepted_video");
    }

    public SubscriptionRecovery(SubscriptionRecoveryMode mode, NativeAttemptJournal? journal)
        : this(mode, journal, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8)) { }

    internal SubscriptionRecovery(SubscriptionRecoveryMode mode, NativeAttemptJournal? journal,
        TimeSpan onDelay, TimeSpan silence, TimeSpan window)
    {
        Mode = mode;
        this.journal = journal;
        this.onDelay = onDelay;
        this.silence = silence;
        this.window = window;
    }

    public SubscriptionRecoveryMode Mode { get; }
    public bool Available => Volatile.Read(ref state) == Idle && Quiet();
    internal bool Pending => Volatile.Read(ref state) == Requested;
    internal bool Active => Volatile.Read(ref state) == Observing;
    internal TimeSpan Window => IsAdaptive && HasHoldDeadline && HoldRemaining < window ? HoldRemaining : window;
    internal TimeSpan Remaining
    {
        get
        {
            var remaining = window - Stopwatch.GetElapsedTime(Interlocked.Read(ref began));
            return IsAdaptive && HasHoldDeadline && HoldRemaining < remaining ? HoldRemaining : remaining;
        }
    }
    internal Func<CancellationToken, ValueTask<bool>>? PrepareDecoder { get; set; }

    public void Mark(bool on)
    {
        if (IsIntegrated || Volatile.Read(ref state) != Idle) return;
        if (!on) Interlocked.Exchange(ref lastOff, Stopwatch.GetTimestamp());
        Interlocked.Exchange(ref markedOn, on && Interlocked.Read(ref lastOff) >= 0 ? Stopwatch.GetTimestamp() : -1);
    }

    public bool Request()
    {
        if (!Quiet() || Interlocked.CompareExchange(ref state, Requested, Idle) != Idle) return false;
        journal?.Write("r1_requested", Mode.ToString(), a: 1);
        return true;
    }

    private Block IntegratedRenewalGate()
    {
        var gate = IntegratedGate();
        if (gate != Block.Ready) return gate;
        long on = Interlocked.Read(ref markedOn), rx = Interlocked.Read(ref lastRx);
        if (on < 0) return Block.AwaitingGogglesConfirmation;
        if (Interlocked.Read(ref lastVideoRx) > on) return Block.VideoReturned;
        if (Stopwatch.GetElapsedTime(on) < onDelay) return Block.ConfirmationDelay;
        return rx >= 0 && Stopwatch.GetElapsedTime(rx) < silence ? Block.RxNotQuiet : Block.Ready;
    }

    private bool Quiet()
    {
        if (AutomaticEnabled) return AutomaticQuiet();
        if (IsIntegrated) return IntegratedRenewalGate() == Block.Ready;
        long on = Interlocked.Read(ref markedOn), rx = Interlocked.Read(ref lastRx);
        return on >= 0 && Stopwatch.GetElapsedTime(on) >= onDelay &&
            Interlocked.Read(ref lastVideoRx) <= on &&
            (rx < 0 || Stopwatch.GetElapsedTime(rx) >= silence);
    }

    internal void SawRx(byte type)
    {
        long at = Stopwatch.GetTimestamp();
        Interlocked.Exchange(ref lastRx, at);
        if (type == 2) Interlocked.Exchange(ref lastVideoRx, at);
        if (AssistedEnabled && authority?.AfterSpontaneousDependent == true)
            RevokeAssisted("strict_rx_before_commit");
        if (Pending) End("rx_before_send");
        if (type == 1) Note(1, "r1_rx_control");
        if (type == 2) Note(2, "r1_rx_video");
    }

    internal async ValueTask<bool> TryPrepareAsync(bool started, TimeSpan remaining, Func<bool> link,
        Func<bool> buffered, CancellationToken token)
    {
        if (!Pending) return false;
        token.ThrowIfCancellationRequested();
        if (!started || !Quiet() || remaining < Window || !link() ||
            PrepareDecoder is not { } prepare || !await prepare(token).ConfigureAwait(false))
        {
            End("preconditions");
            return false;
        }
        token.ThrowIfCancellationRequested();
        if (buffered())
        {
            End("rx_before_send");
            return false;
        }
        return true;
    }

    internal bool TryBegin(ushort session, Func<int> fence, Func<bool> stillEligible) =>
        AutomaticEnabled ? CommitAutomatic(session, stillEligible) :
        AssistedEnabled ? CommitAssisted(session, stillEligible) : BeginProbe(session, fence);

    private bool BeginProbe(ushort session, Func<int> fence)
    {
        Interlocked.Exchange(ref began, Stopwatch.GetTimestamp());
        if (Interlocked.CompareExchange(ref state, Observing, Requested) != Requested) return false;
        journal?.Write("r1_begin", Mode.ToString(), a: session, b: 1, c: fence());
        return true;
    }

    internal void Note(int bit, string code, long? value = null)
    {
        if (Active && (Interlocked.Or(ref milestones, bit) & bit) == 0)
            journal?.Write(code, a: value);
    }

    public void Presented(long generation)
    {
        if (IsIntegrated) Volatile.Write(ref initiallyPresented, 1);
        if (!Active || Remaining <= TimeSpan.Zero ||
            IsIntegrated && (Volatile.Read(ref sent) == 0 || generation <= Interlocked.Read(ref retiredGeneration))) return;
        if (Interlocked.CompareExchange(ref state, Finished, Observing) == Observing)
        {
            journal?.Write("r1_end", "verified_picture", a: generation, b: Volatile.Read(ref milestones));
            if (IsIntegrated) VerifiedPicture = true;
        }
    }

    internal bool TryTimeout()
    {
        if (!Active || Remaining > TimeSpan.Zero ||
            Interlocked.CompareExchange(ref state, Finished, Observing) != Observing) return false;
        journal?.Write("r1_end", "timeout", b: Volatile.Read(ref milestones));
        return true;
    }

    internal void End(string reason)
    {
        int prior = Interlocked.Exchange(ref state, Finished);
        if (prior is Requested or Observing) journal?.Write("r1_end", reason, b: Volatile.Read(ref milestones));
    }
}

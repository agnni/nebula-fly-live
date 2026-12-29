namespace NebulaLab;

internal enum Policy { Manual, Assisted, Shadow }
internal enum Life { Idle, Opening, Active, Closing, Closed }
internal enum Trust { Unknown, AwaitingOutput, CompatibleUnverified, IndependentVerified }
internal enum Route { Strict, Adaptive }
internal enum Probe { Idle, Requested, Committed, Sent, Aborted, Uncertain, Finished }
internal enum EndCause { OperatorCancelled, ReplayEnded, UsbLost, DecoderFailure, SessionLimit, ObservationTimeout, TxUncertain, OpenFailed }
internal enum ActionKind { Open, Stop, ConfirmGoggles, RequestR1 }
internal enum OperatorKind { Connect, Cancel, ConfirmGoggles, RequestR1, Assist, ResumeProgram }
internal enum Reason
{
    Observed, InvalidClock, Obsolete, Closing, Duplicate, WrongPolicy, GuardBlocked,
    ConsentGranted, ConsentRevoked, ConsentConsumed, Requested,
    PortAccepted, PortRejected, ShadowOnly, ProgramBlocked
}

[Flags]
internal enum Block
{
    None = 0, Link = 1, Program = 2, InitialImage = 4, Recovery = 8, Used = 16,
    Evidence = 32, Camera = 64, ConfirmationDelay = 128, RxQuiet = 256,
    VideoReturned = 512, Retention = 1024
}

internal readonly record struct Identity(Guid Attempt, long Transport, long Epoch, long Decoder)
{
    internal bool SameAttempt(Identity other) => Attempt == other.Attempt && Transport == other.Transport;
}
internal readonly record struct Scope(Identity Identity, long Episode);
internal readonly record struct Copy(Identity Identity, Route Route, long At);
internal readonly record struct Guards(Block Confirm, Block Renew);

internal sealed record Facts(
    Scope Scope, long Revision, Life Life, bool Device, bool Confirmed, bool Black,
    bool HasInitialStrict, bool OwnerEligible, bool Evidence, bool Held, long? HoldUntil, long? RecoveryAt,
    long? CameraAt, long? RxAt, long? VideoAt, long? LastVclAt,
    Probe Probe, bool Access, Trust Trust, Copy? Copy, bool Transitioning, EndCause? Terminal)
{
    public long? RandomAccessWaitAt { get; init; }
}

internal abstract record Input(long At);
internal sealed record Observation(long At, Facts Facts, Guards Guards) : Input(At);
internal sealed record Operator(long At, OperatorKind Kind, Scope Scope, long Revision) : Input(At);
internal sealed record Reply(long At, long Id, bool Accepted) : Input(At);
internal sealed record Intent(long Id, ActionKind Kind, Scope Scope, long Revision, long? CancelOpenId = null);
internal sealed record State(Policy Policy, Facts Facts, Guards Guards, long At, long ObservedAt,
    Scope? Consent = null, Intent? Pending = null, bool Closing = false, long Serial = 0,
    Scope? LastHypothesis = null);
internal sealed record Decision(State State, Reason Reason, Intent? Effect = null,
    ActionKind? Hypothesis = null, Reason? ConsentChange = null);

internal static class RecoveryTime
{
    internal const long Warning = 500, Freshness = 1000, AccessNotice = 3000, VclSilence = 1000;
    internal const long Hold = 35000, ConfirmationDelay = 5000, Quiet = 3000, Send = 1000, Observe = 8000;
    internal const long Session = 180000, Evidence = 190000;

    internal static bool Fresh(long now, long at, long interval) => now >= at && now - at < interval;
}

// The reducer reads guard verdicts from the owner. It has no sockets, timers or output ports.
internal static class RecoveryCore
{
    internal static Decision Step(State state, Input input)
    {
        if (input.At < state.At) return new(state, Reason.InvalidClock);
        var next = state with { At = input.At };
        return input switch
        {
            Observation observation => Observe(next, observation),
            Operator command => Command(next, command),
            Reply reply => Acknowledge(next, reply),
            _ => throw new ArgumentOutOfRangeException(nameof(input))
        };
    }

    private static Decision Observe(State state, Observation input)
    {
        Facts old = state.Facts, current = input.Facts;
        Identity prior = old.Scope.Identity, identity = current.Scope.Identity;
        bool sameAttempt = prior.SameAttempt(identity);
        if (sameAttempt)
        {
            if (current.Revision < old.Revision || (current.Revision == old.Revision && current != old) ||
                identity.Epoch < prior.Epoch || identity.Decoder < prior.Decoder || current.Scope.Episode < old.Scope.Episode ||
                old.Life == Life.Closed && current.Life != Life.Closed)
                return new(state, Reason.Obsolete);
        }
        else if (old.Life is not (Life.Closed or Life.Idle) ||
                 !(current.Life == Life.Opening || state.Closing && state.Pending?.CancelOpenId is not null &&
                   current.Life is Life.Closing or Life.Closed) || identity.Attempt == prior.Attempt ||
                 identity.Transport <= prior.Transport)
            return new(state, Reason.Obsolete);

        bool scopeChanged = old.Scope != current.Scope;
        var pending = state.Pending;
        bool stopOwnsOpening = pending?.CancelOpenId is not null;
        bool closing = (sameAttempt || stopOwnsOpening) && state.Closing && current.Life != Life.Closed;
        if (pending is not null && (scopeChanged && (pending.Kind != ActionKind.Stop || !sameAttempt && !stopOwnsOpening) ||
                                    ReflectedInFacts(pending.Kind, current)))
            pending = null;

        // RX video revokes unsent consent. RX of any type aborts an accepted probe through its owner.
        bool revoke = state.Consent.HasValue && (scopeChanged || closing || current.Life != Life.Active ||
            !current.Device || !current.Black || !current.OwnerEligible ||
            current.Probe is not Probe.Idle || current.HoldUntil is { } deadline && input.At >= deadline ||
            current.VideoAt is { } video && (old.VideoAt is null || video > old.VideoAt.Value));
        state = state with
        {
            Facts = current, Guards = input.Guards, ObservedAt = input.At, Pending = pending, Closing = closing,
            Consent = revoke ? null : state.Consent
        };
        if (revoke) return new(state, Reason.ConsentRevoked);
        if (closing || current.Life != Life.Active) return new(state, Reason.Observed);
        if (state.Policy == Policy.Shadow && input.Guards.Renew == Block.None && state.LastHypothesis != current.Scope)
            return new(state with { LastHypothesis = current.Scope }, Reason.ShadowOnly, Hypothesis: ActionKind.RequestR1);
        if (state.Policy == Policy.Assisted && state.Consent == current.Scope &&
            input.Guards.Renew == Block.None && state.Pending is null)
            return Emit(state with { Consent = null }, ActionKind.RequestR1, Reason.Requested, Reason.ConsentConsumed);
        return new(state, Reason.Observed);
    }

    private static bool ReflectedInFacts(ActionKind kind, Facts current) => kind switch
    {
        ActionKind.Open => current.Life == Life.Opening,
        ActionKind.Stop => current.Life is Life.Closing or Life.Closed,
        ActionKind.ConfirmGoggles => current.CameraAt is not null,
        ActionKind.RequestR1 => current.Probe != Probe.Idle,
        _ => false
    };

    private static Decision Command(State state, Operator input)
    {
        Facts f = state.Facts;
        if (input.Kind == OperatorKind.Cancel)
        {
            // Stop targets the entire attempt, even if its reception epoch just advanced.
            if (!input.Scope.Identity.SameAttempt(f.Scope.Identity)) return new(state, Reason.Obsolete);
            if (state.Closing || f.Life is Life.Closing or Life.Closed ||
                f.Life == Life.Idle && state.Pending?.Kind != ActionKind.Open) return new(state, Reason.Closing);
            // A delayed Open command gets superseded as well.
            return Emit(state with { Consent = null, Closing = true }, ActionKind.Stop, Reason.Closing,
                state.Consent.HasValue ? Reason.ConsentRevoked : null,
                state.Pending?.Kind == ActionKind.Open ? state.Pending.Id : null);
        }
        if (input.Kind == OperatorKind.ResumeProgram) return new(state, Reason.ProgramBlocked);
        if (state.Closing || f.Life == Life.Closing) return new(state, Reason.Closing);
        if (input.Scope != f.Scope || input.Revision != f.Revision || state.ObservedAt != input.At)
            return new(state, Reason.Obsolete);
        if (state.Pending is not null) return new(state, Reason.Duplicate);
        if (input.Kind == OperatorKind.Connect)
            return f.Device && f.Life is Life.Idle or Life.Closed
                ? Emit(state, ActionKind.Open, Reason.Requested) : new(state, Reason.GuardBlocked);
        if (state.Policy == Policy.Shadow) return new(state, Reason.ShadowOnly);
        if (input.Kind == OperatorKind.Assist && state.Policy == Policy.Assisted)
        {
            if (state.Consent.HasValue) return new(state, Reason.Duplicate);
            if (state.Guards.Confirm != Block.None) return new(state, Reason.GuardBlocked);
            return Emit(state with { Consent = f.Scope }, ActionKind.ConfirmGoggles, Reason.Requested, Reason.ConsentGranted);
        }
        if (state.Policy != Policy.Manual) return new(state, Reason.WrongPolicy);
        return input.Kind switch
        {
            OperatorKind.ConfirmGoggles when state.Guards.Confirm == Block.None =>
                Emit(state, ActionKind.ConfirmGoggles, Reason.Requested),
            OperatorKind.RequestR1 when state.Guards.Renew == Block.None =>
                Emit(state, ActionKind.RequestR1, Reason.Requested),
            _ => new(state, Reason.GuardBlocked)
        };
    }

    private static Decision Acknowledge(State state, Reply input)
    {
        if (state.Pending is not { } pending || pending.Id != input.Id) return new(state, Reason.Obsolete);
        if (input.Accepted) return new(state, Reason.PortAccepted);
        bool revoke = pending.Kind == ActionKind.ConfirmGoggles && state.Consent.HasValue;
        return new(state with { Pending = null, Consent = revoke ? null : state.Consent },
            Reason.PortRejected, ConsentChange: revoke ? Reason.ConsentRevoked : null);
    }

    private static Decision Emit(State state, ActionKind kind, Reason reason, Reason? consentChange = null, long? cancelOpenId = null)
    {
        var effect = new Intent(state.Serial + 1, kind, state.Facts.Scope, state.Facts.Revision, cancelOpenId);
        return new(state with { Serial = effect.Id, Pending = effect }, reason, effect, ConsentChange: consentChange);
    }

    internal static string View(State state)
    {
        Facts f = state.Facts;
        if (state.Closing || f.Life == Life.Closing) return "Closing";
        if (f.Life is Life.Idle or Life.Closed)
        {
            if (!f.Device) return "NoDevice";
            return f.Terminal is null or EndCause.OperatorCancelled or EndCause.ReplayEnded ? "Available" : "Retry";
        }
        if (f.Life == Life.Opening || !f.Confirmed) return "Connecting";
        if (f.Transitioning) return "TransitionToStrict";
        if (f.Copy is { } copy && copy.Identity == f.Scope.Identity && RecoveryTime.Fresh(state.At, copy.At, RecoveryTime.Freshness))
        {
            if (copy.Route == Route.Strict && f.Access && f.Trust == Trust.IndependentVerified)
                return state.At - copy.At < RecoveryTime.Warning ? "StrictFresh" : "StrictDelayed";
            if (copy.Route == Route.Adaptive && f.Trust == Trust.CompatibleUnverified)
                return state.At - copy.At < RecoveryTime.Warning ? "AdaptiveUnverified" : "AdaptiveDelayedUnverified";
        }
        if (f.Probe is Probe.Requested or Probe.Committed or Probe.Sent) return "Recovering";
        if (f.Held) return "Holding";
        if (f.Access) return "WaitingFirstStrictCopy";
        return "WaitingIndependentAccess";
    }

    internal static bool AccessNotice(State state) => !state.Closing && state.Facts.Life == Life.Active &&
        state.Facts.Confirmed && !state.Facts.Access && state.Facts.RandomAccessWaitAt is long started &&
        state.At >= started && state.At - started >= RecoveryTime.AccessNotice &&
        state.Facts.VideoAt is long video && RecoveryTime.Fresh(state.At,video,RecoveryTime.Freshness);
}

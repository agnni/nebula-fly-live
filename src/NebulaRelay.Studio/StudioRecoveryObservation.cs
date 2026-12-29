using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Automation;
using NebulaLab;
using NebulaRelay.Receiver;
using NebulaRelay.Output;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private static readonly JsonSerializerOptions PassiveJson = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };
    private State? passiveShadow, passiveAssisted;
    private SessionSnapshot? passiveOwnerSnapshot;
    private Facts? passiveEarlierEpoch;
    private object? passiveLastRecord;
    private (string Key, Probe Probe, ActionKind? Pending, bool Consent, long Epoch)? passiveRendered;
    private long passiveRevision, passiveEpisode;
    private long? passiveRecoveryAt;
    private long passiveClockOrigin;
    private long passiveAttemptOffset;
    private int passiveLateRejected;
    private const int PassiveTraceCapacity = 512;
    private readonly List<string> passiveTrace = [];
    private int passiveTraceOmitted;
    private ReceiverStopReason? passiveOwnerStop;

    private void BeginPassive(CompatibilityEngine active)
    {
        if (!options.RecoveryLab || active.Integrated is not { } owner) return;
        passiveClockOrigin = Stopwatch.GetTimestamp() - (long)(active.Elapsed.TotalSeconds * Stopwatch.Frequency);
        passiveAttemptOffset = passiveShadow is { } previous ? previous.At + 1 : 0;
        passiveOwnerStop = null;
        passiveOwnerSnapshot = null;
        assistedTicket = null;
        passiveRevision = passiveEpisode = 0;
        passiveRecoveryAt = null;
        passiveLastRecord = null;
        passiveRendered = null;
        passiveEarlierEpoch = null;
        passiveLateRejected = 0;
        var generation = owner.Read().Generation;
        // TryStart has already accepted this attempt. The first active value comes from the owner.
        var idle = IdleFacts();
        passiveShadow ??= new(Policy.Shadow, idle, new(Block.Link, Block.Link), 0, 0);
        passiveAssisted ??= new(Policy.Assisted, idle, new(Block.Link, Block.Link), 0, 0);
        var opening = idle with { Scope = new(ToIdentity(generation), 0), Life = Life.Opening,
            Revision = ++passiveRevision, Black = PassiveProgramBlack };
        ObservePassiveFacts(opening, new(Block.Link, Block.Link), passiveAttemptOffset, null, null);
    }

    private bool PassiveProgramBlack => signal.ProgramHeld && signal.ManualProgramMode == OutputMode.Black;

    private bool PassiveDeviceReady => options.Capture is not null || available;

    private Facts IdleFacts() => new(default, 0, Life.Idle, PassiveDeviceReady, false, PassiveProgramBlack,
        false, false, false, false, null, null, null, null, null, null, Probe.Idle, false,
        Trust.Unknown, null, false, null);

    private static Identity ToIdentity(SessionGeneration id) => new(id.Attempt.Value, id.Transport, id.Reception, id.Decoder);

    private long? Milliseconds(TimeSpan? at) => at is { } stamp ?
        passiveAttemptOffset + (long)stamp.TotalMilliseconds : null;

    private long? PassiveClock(long stamp) => stamp <= 0 ? null :
        passiveAttemptOffset + (long)((stamp - passiveClockOrigin) * (1000.0 / Stopwatch.Frequency));

    private void RefreshPassive(IReceiverSession? source, SessionView? view, TimeSpan now, bool closed = false)
    {
        if (!options.RecoveryLab) return;
        if (source is CompatibilityEngine active && view is not null && active.Integrated is { } owner &&
            subscriptionProbe is { } subscription && passiveShadow is not null)
        {
            var (snapshot, retained, eligible, lastAdmittedVcl, decoderOwner) = owner.ObserveRecovery();
            passiveOwnerSnapshot = snapshot;
            var probe = subscription.ObserveRecovery();
            var identity = ToIdentity(snapshot.Generation);
            var time = Math.Max(passiveShadow.At, passiveAttemptOffset + (long)now.TotalMilliseconds);
            bool strictRecovery = snapshot.Cause == InvalidationCause.SpontaneousDependent;
            if (snapshot.Cause is InvalidationCause.SignalSilence or InvalidationCause.SpontaneousDependent &&
                passiveShadow.Facts.Scope.Identity.Epoch != identity.Epoch)
            {
                passiveEpisode = identity.Epoch;
                passiveRecoveryAt = time;
            }

            Trust trust = snapshot.Reference switch
            {
                ReferenceConfidence.IndependentVerified => Trust.IndependentVerified,
                ReferenceConfidence.CompatibleUnverified => Trust.CompatibleUnverified,
                ReferenceConfidence.AwaitingOutput => Trust.AwaitingOutput,
                _ => Trust.Unknown
            };
            Copy? copy = null;
            if (trust == Trust.IndependentVerified && bitmap is not null &&
                integratedPresented?.Generation == snapshot.Generation && Milliseconds(view.PresentationAt) is { } strictAt)
                copy = new(identity, Route.Strict, strictAt);
            if (trust == Trust.CompatibleUnverified && AdaptiveSourceImage.Source is not null &&
                adaptivePresented?.Generation == snapshot.Generation && Milliseconds(experimentalCopyAt) is { } adaptiveAt)
                copy = new(identity, Route.Adaptive, adaptiveAt);

            Life life = closed ? Life.Closed : stopping || closing ? Life.Closing :
                snapshot.TransportOpen ? Life.Active : Life.Opening;
            if (closed) passiveOwnerStop = active.EndReason;
            var facts = new Facts(new(identity, passiveEpisode), ++passiveRevision, life, PassiveDeviceReady,
                snapshot.TransportReady, PassiveProgramBlack, probe.Initial,
                eligible && (!strictRecovery || probe.Renew is not (SubscriptionRecovery.Block.RxNotQuiet or
                    SubscriptionRecovery.Block.ProgramNotProtected or SubscriptionRecovery.Block.VideoReturned)),
                probe.Evidence, retained,
                PassiveClock(probe.HoldUntil), passiveRecoveryAt, PassiveClock(probe.CameraAt),
                Milliseconds(view.RxAt), Milliseconds(view.VideoRxAt), PassiveClock(lastAdmittedVcl),
                probe.Phase switch
                {
                    SubscriptionRecovery.ObservationPhase.Requested => Probe.Requested,
                    SubscriptionRecovery.ObservationPhase.Committed => Probe.Committed,
                    SubscriptionRecovery.ObservationPhase.Sent => Probe.Sent,
                    SubscriptionRecovery.ObservationPhase.Finished => Probe.Finished,
                    _ => Probe.Idle
                }, snapshot.Access is not null, trust, copy,
                view.Retirement?.Reason == "new_independent_access" && view.DecoderGeneration == 0,
                closed ? PassiveEnd(active, view) : null)
            {
                RandomAccessWaitAt = view.Sync is { Stage: NativeSyncStage.RandomAccess } wait ? Milliseconds(wait.At) : null
            };
            bool uiConfirm = CanConfirmGogglesCamera(view), uiRenew = CanProbe(view);
            var guards = new Guards(MapBlock(probe.Confirm, uiConfirm), MapBlock(probe.Renew, uiRenew));
            var authority = new
            {
                snapshot.Revision, snapshot.Cause, snapshot.TransportOpen, snapshot.VideoReady, snapshot.Reference,
                Confirm = probe.Confirm, Renew = probe.Renew, uiConfirm, uiRenew, probe.Phase, probe.Sent,
                ActiveDecoder = decoderOwner, StrictDecoder = view.DecoderGeneration, view.State, Sync = view.Sync?.Stage,
                AccessUnit = snapshot.Access?.Unit, Assembly = view.AssemblyAt.HasValue, Decoding = view.DecodeAt.HasValue,
                Window = connectionWindowId, StopReason = active.EndReason, ReplayDrained = active.ReplayDrained,
                ResumeEnabled = ResumeProgramButton.IsEnabled, ProgramCopies = programPresented,
                ExternalOutput = outputHost is { Simulated: false } external && external.Control.Active is not null,
                SimulatedConsumer = outputHost is { Simulated: true } simulation && simulation.Control.Active is not null
            };
            ObservePassiveFacts(facts, guards, time, authority, new
            {
                AssemblyAtMs = Milliseconds(view.AssemblyAt), DecodeAtMs = Milliseconds(view.DecodeAt),
                StrictCopyAtMs = Milliseconds(view.PresentationAt), AdaptiveCopyAtMs = Milliseconds(experimentalCopyAt),
                ObservedVclAtMs = Milliseconds(view.VideoAt)
            });
        }
        RenderPassive();
    }

    private static EndCause? PassiveEnd(CompatibilityEngine active, SessionView view) =>
        active.ReplayDrained || view.ReplayEnded ? EndCause.ReplayEnded : active.EndReason switch
        {
            ReceiverStopReason.CancellationRequested => EndCause.OperatorCancelled,
            ReceiverStopReason.DurationLimit => EndCause.SessionLimit,
            ReceiverStopReason.SynchronizationTimeout => EndCause.ObservationTimeout,
            _ when !view.Confirmed => EndCause.OpenFailed,
            _ => null // TerminalFailure alone does not identify the failing component.
        };

    private static NebulaLab.Block MapBlock(SubscriptionRecovery.Block block, bool uiReady) => block switch
    {
        SubscriptionRecovery.Block.Ready => uiReady ? Block.None : Block.Recovery,
        SubscriptionRecovery.Block.ProgramNotProtected => Block.Program,
        SubscriptionRecovery.Block.AwaitingInitialPicture => Block.InitialImage,
        SubscriptionRecovery.Block.TransportNotEligible or SubscriptionRecovery.Block.Inactive => Block.Link,
        SubscriptionRecovery.Block.AttemptUsed => Block.Used,
        SubscriptionRecovery.Block.VideoReturned => Block.VideoReturned,
        SubscriptionRecovery.Block.EvidenceUnavailable => Block.Evidence,
        SubscriptionRecovery.Block.AwaitingGogglesConfirmation or SubscriptionRecovery.Block.GogglesAlreadyConfirmed => Block.Camera,
        SubscriptionRecovery.Block.ConfirmationDelay => Block.ConfirmationDelay,
        SubscriptionRecovery.Block.RxNotQuiet => Block.RxQuiet,
        SubscriptionRecovery.Block.InsufficientRetention => Block.Retention,
        _ => Block.Recovery
    };

    private void ObservePassiveFacts(Facts facts, Guards guards, long at, object? authority, object? stages)
    {
        var input = new Observation(at, facts, guards);
        var shadow = RecoveryCore.Step(passiveShadow!, input);
        var assisted = RecoveryCore.Step(passiveAssisted!, input);
        passiveShadow = shadow.State;
        passiveAssisted = assisted.State;
        ObserveAssisted(assisted);
        if (facts.Trust == Trust.CompatibleUnverified && facts.Copy is not null && passiveEarlierEpoch is null)
            passiveEarlierEpoch = facts;
        if (passiveEarlierEpoch is { } old && passiveLateRejected == 0 && facts.Life == Life.Active &&
            facts.Trust == Trust.IndependentVerified && facts.Scope.Identity.Decoder > old.Scope.Identity.Decoder)
        {
            var late = RecoveryCore.Step(shadow.State, new Observation(at, old, guards));
            if (late.Reason == Reason.Obsolete && late.State == shadow.State) passiveLateRejected++;
            PassiveRecord("recovery_passive_stale_control", new { late.Reason, Old = old.Scope, Current = facts.Scope });
        }

        State display = IsAssisted ? passiveAssisted! : shadow.State;
        string projected = PassiveView(display);
        string action = PassiveAction(display);
        bool notice = RecoveryCore.AccessNotice(shadow.State);
        var signature = new { facts.Scope, projected, action, notice, guards, facts.Black, facts.Access, facts.Trust,
            facts.Life, facts.Probe, facts.Terminal, facts.Held, facts.Evidence, authority,
            EffectiveReason = IsAssisted ? assisted.Reason : Reason.Observed, ShadowReason = shadow.Reason, shadow.Hypothesis,
            display.Consent, Pending = display.Pending?.Kind };
        if (signature.Equals(passiveLastRecord)) return;
        passiveLastRecord = signature;
        PassiveRecord("recovery_passive_observation", new
        {
            AtMs = at, Observed = facts, Projected = projected, ButtonKey = action, Caption = text[action],
            Language = text.Culture.Name, AccessNotice = notice,
            Guards = guards, Authority = authority, StageTimes = stages,
            Policy = recoveryPolicy, Reason = signature.EffectiveReason, Consent = display.Consent,
            Pending = display.Pending?.Kind, Shadow = new { Policy = Policy.Shadow, shadow.Reason, shadow.Hypothesis },
            ShadowAuthorityResponse = "PassiveNoDispatch",
            AuthorityResponse = "ObservedOnly",
            Discrepancies = new
            {
                CopyOutsideTrust = facts.Copy?.Route switch
                {
                    Route.Adaptive => facts.Trust != Trust.CompatibleUnverified,
                    Route.Strict => facts.Trust != Trust.IndependentVerified,
                    _ => false
                },
                ProgramUnprotected = continuousProgramLab ? !signal.ProgramHeld && facts.Trust != Trust.IndependentVerified : !facts.Black
            }
        });
    }

    private bool StrictRecoveryScope(State state) => passiveOwnerSnapshot is
        { Cause: InvalidationCause.SpontaneousDependent } snapshot &&
        ToIdentity(snapshot.Generation) == state.Facts.Scope.Identity;

    private string PassiveView(State state)
    {
        if (AssistedInProgress(state) && state.Facts.Copy is null && !state.Facts.Transitioning)
            return "Recovering";
        if (IsAssisted && StrictRecoveryScope(state) && state.Facts.Life == Life.Active &&
            state.Facts.OwnerEligible && state.Guards.Confirm == Block.None)
            return "StrictRecoveryAvailable";
        return BasePassiveView(state);
    }

    private string BasePassiveView(State state) => state.Facts.Life == Life.Closed &&
        state.Facts.Terminal is null && passiveOwnerStop is ReceiverStopReason.TerminalFailure
            ? "Retry" : RecoveryCore.View(state);

    private string PassiveAction(State state)
    {
        string projected = PassiveView(state);
        if (AssistedInProgress(state)) return "PassiveCancelRecovery";
        return projected switch
        {
            "Available" or "NoDevice" => "PassiveConnect",
            "Retry" => "PassiveRetry",
            "StrictRecoveryAvailable" => "PassiveRecover",
            "Connecting" => "PassiveConnecting",
            "Recovering" or "TransitionToStrict" or "Holding" => state.Guards.Confirm == Block.None ||
                !IsAssisted && state.Guards.Renew == Block.None ? "PassiveRecover" : "PassiveCancelRecovery",
            "Closing" => "Stopping",
            "StrictFresh" or "StrictDelayed" or "AdaptiveUnverified" or "AdaptiveDelayedUnverified" => "PassiveDisconnect",
            _ => "PassiveSynchronizing"
        };
    }

    private bool AssistedInProgress(State state) => IsAssisted && !state.Closing && state.Facts.Life == Life.Active &&
        (state.Consent.HasValue || state.Pending?.Kind is ActionKind.ConfirmGoggles or ActionKind.RequestR1 ||
         state.Facts.Probe is Probe.Requested or Probe.Committed or Probe.Sent);

    private void RenderPassive()
    {
        if (Strategic) return;
        PassivePanel.Visibility = Visibility.Visible;
        var state = IsAssisted ? passiveAssisted : passiveShadow;
        string action = state is null ? "PassiveConnect" : PassiveAction(state);
        string label = text[productionPhase == ProductionPhase.Disabled ? action : ReceptionButtonName(action)];
        string detail = state is not null && PassiveView(state) is "Recovering" or "TransitionToStrict"
            ? text["PassiveRecovering"] + " · " : "";
        string key = !IsAssisted ? "PassiveHint" : state is { } displayed && PassiveAction(displayed) == "PassiveRecover"
            ? "AssistedConfirmHint" : state?.Consent.HasValue == true ? "AssistedWaitingHint"
            : state is not null && AssistedInProgress(state) ? "AssistedSubmittedHint" : "AssistedHint";
        if (IsAssisted && state is { Facts.Life: Life.Active } strict && StrictRecoveryScope(strict) &&
            !AssistedInProgress(strict) && strict.Facts.Probe == Probe.Idle)
            key = PassiveAction(strict) == "PassiveRecover" ? "StrictConfirmHint" : "StrictQuietHint";
        string hint = detail + text[key];
        PassiveManualCaption.Visibility = IsAssisted ? Visibility.Collapsed : Visibility.Visible;
        string tone = state is null ? "Soft" : PassiveView(state) switch
        {
            "Retry" => "LiveRed",
            "Connecting" => "ConnectingBlue",
            "StrictFresh" => "Green",
            "Available" or "NoDevice" or "Closing" => "Soft",
            _ => "Warning"
        };
        if (!Equals(PassiveConnectionButton.Tag, tone)) PassiveConnectionButton.Tag = tone;
        PassiveConnectionButton.IsEnabled = !closing && !stopping && state?.Facts.Life != Life.Closing &&
            (receiver is not null || PassiveDeviceReady && !PhysicalStartExhausted);
        if (!Equals(PassiveConnectionButton.Content, label)) PassiveConnectionButton.Content = label;
        if (PassiveConnectionHint.Text != hint) PassiveConnectionHint.Text = hint;
        if (AutomationProperties.GetName(PassiveConnectionButton) != label)
            AutomationProperties.SetName(PassiveConnectionButton, label);
        if (AutomationProperties.GetHelpText(PassiveConnectionButton) != hint)
            AutomationProperties.SetHelpText(PassiveConnectionButton, hint);
        if (state is not null && nativeJournal is { } journal)
        {
            var rendered = (action, state.Facts.Probe, state.Pending?.Kind, state.Consent.HasValue, state.Facts.Scope.Identity.Epoch);
            if (rendered != passiveRendered)
            {
                passiveRendered = rendered;
                journal.Write("recovery_button_rendered", JsonSerializer.Serialize(new
                {
                    Key = action, Caption = PassiveConnectionButton.Content, Name = AutomationProperties.GetName(PassiveConnectionButton),
                    PassiveConnectionButton.IsEnabled, Policy = recoveryPolicy, state.Facts.Scope, state.Facts.Probe,
                    Pending = state.Pending?.Kind, Consent = state.Consent.HasValue
                }, PassiveJson));
            }
        }
    }

    private void PreviewPassiveIntent(object sender, RoutedEventArgs args)
    {
        var state = passiveAssisted ?? new State(Policy.Assisted, IdleFacts(), new(Block.Link, Block.Link), 0, 0);
        string action = PassiveAction(state);
        var requested = action switch
        {
            "PassiveConnect" or "PassiveRetry" => OperatorKind.Connect,
            "PassiveRecover" => OperatorKind.Assist,
            _ => OperatorKind.Cancel
        };
        var decision = RecoveryCore.Step(state, new Operator(state.At, requested, state.Facts.Scope, state.Facts.Revision));
        // The preview never retains hypothetical consent or calls an authority.
        PassiveRecord("recovery_passive_preview", new { state.Policy, state.At, state.Facts.Scope, state.Facts.Revision,
            state.Guards, requested, decision.Reason, decision.Effect, decision.ConsentChange,
            HypotheticalConsent = decision.State.Consent, AuthorityResponse = "PassiveNoDispatch" });
    }

    private void ObserveManualAuthority(string action, bool accepted)
    {
        if (!options.RecoveryLab || passiveShadow is not { } state) return;
        PassiveRecord("recovery_passive_manual_result", new { Policy = Policy.Manual, state.At, state.Facts.Scope,
            state.Facts.Revision, state.Guards, Action = action, Consent = state.Consent,
            AuthorityResponse = accepted ? "Accepted" : "Rejected" });
    }

    private void PassiveRecord(string code, object data)
    {
        if (passiveTrace.Count >= PassiveTraceCapacity)
        {
            passiveTraceOmitted++;
            return;
        }
        int sequence = passiveTrace.Count + 1;
        passiveTrace.Add(JsonSerializer.Serialize(new { Sequence = sequence, Code = code, Linked = nativeJournal is not null, Data = data }, PassiveJson));
        nativeJournal?.Write(code, "passive_observations.jsonl", a: sequence);
    }

    private void SavePassiveTrace(string output) => File.WriteAllLines(
        Path.Combine(output, "passive_observations.jsonl"), passiveTrace);
}


using System.Windows;
using System.Windows.Input;
using NebulaLab;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private Policy recoveryPolicy = Policy.Manual;
    private SubscriptionRecovery.AssistedTicket? assistedTicket;
    private string recoveryFault = "";
    internal void SetPhysicalLabPolicy(Policy policy)
    {
        if (!options.PhysicalBatteryBench || receiver is not null || policy == Policy.Shadow)
            throw new InvalidOperationException("Physical recovery policy must be set before connecting.");
        recoveryPolicy = policy;
    }

    internal void SavePhysicalRecovery(string directory)
    {
        SavePassiveTrace(directory);
        var result = new
        {
            Window = connectionWindowId, Policy = recoveryPolicy.ToString(), ProgramBlack = PassiveProgramBlack,
            ProgramCopies = programPresented, ResumeEnabled = ResumeProgramButton.IsEnabled, ExternalOutput = outputHost is not null,
            TransportGenerations = integratedTransportGeneration, PassiveTraceOmitted = passiveTraceOmitted,
            ExperimentalCopies = adaptiveCopies, OwnerStop = passiveOwnerStop?.ToString(),
            Closed = receiver is null, ExitCode
        };
        System.IO.File.WriteAllText(System.IO.Path.Combine(directory, "result.json"),
            System.Text.Json.JsonSerializer.Serialize(result));
    }

    private bool IsAssisted => options.RecoveryLab && recoveryPolicy == Policy.Assisted;

    private void RejectRepeatedRecoveryKey(object sender, KeyEventArgs args)
    {
        if (IsAssisted && args.IsRepeat && args.Key is Key.Enter or Key.Space) args.Handled = true;
    }

    private bool MoveFocusBackToRecovery()
    {
        if (Keyboard.FocusedElement is not UIElement next || ReferenceEquals(next, PassiveConnectionButton)) return false;
        return next.MoveFocus(new(FocusNavigationDirection.Previous)) &&
            ReferenceEquals(Keyboard.FocusedElement, PassiveConnectionButton);
    }

    private async void InspectPassiveIntent(object sender, RoutedEventArgs args)
    {
        if (Strategic)
        {
            if (!CoreAvailable || !CoreSafe() || closing || stopping || WelcomeVisible) return;
            ChangeStrategicIntent(!strategicIntent.Connect);
            return;
        }
        State state = passiveAssisted ?? new(Policy.Assisted, IdleFacts(), new(Block.Link, Block.Link), 0, 0);
        if (!IsAssisted)
        {
            PreviewPassiveIntent(sender, args);
            return;
        }

        string action = PassiveAction(state);
        var requested = action switch
        {
            "PassiveConnect" or "PassiveRetry" => OperatorKind.Connect,
            "PassiveRecover" => OperatorKind.Assist,
            _ => OperatorKind.Cancel
        };
        var decision = RecoveryCore.Step(state, new Operator(state.At, requested, state.Facts.Scope, state.Facts.Revision));
        passiveAssisted = decision.State;
        switch (decision.Effect?.Kind)
        {
            case ActionKind.Open when receiver is null && !closing:
                TraceAssisted(decision, "StudioSession", true);
                await StartAsync();
                break;
            case ActionKind.Stop when receiver is not null && !closing:
                TraceAssisted(decision, "StudioSession", true);
                await StopAsync(StudioStopOrigin.Button);
                break;
            case ActionKind.ConfirmGoggles:
                DispatchAssisted(decision);
                Refresh();
                break;
            default:
                if (decision.Effect is not null) ReplyAssisted(decision, false);
                else TraceAssisted(decision, "NoEffect", false);
                break;
        }
    }

    private void DispatchAssisted(Decision decision)
    {
        if (!IsAssisted || decision.Effect is not { } intent ||
            intent.Kind is not (ActionKind.ConfirmGoggles or ActionKind.RequestR1)) return;

        var snapshot = passiveOwnerSnapshot;
        bool accepted = !closing && !stopping && receiver is not null &&
            subscriptionProbe is { AssistedEnabled: true } owner && snapshot.HasValue &&
            intent.Scope.Identity == ToIdentity(snapshot.Value.Generation) &&
            intent.Revision == decision.State.Facts.Revision &&
            DispatchToRecovery(owner, intent, snapshot.Value);
        ReplyAssisted(decision, accepted);
    }

    private bool DispatchToRecovery(SubscriptionRecovery owner, Intent intent, SessionSnapshot snapshot)
    {
        var ticket = new SubscriptionRecovery.AssistedTicket(snapshot.Generation, snapshot.Revision, intent.Scope.Episode);
        if (intent.Kind == ActionKind.ConfirmGoggles)
        {
            if (!CanConfirmGogglesCamera(current) || !owner.ConfirmAssisted(ticket)) return false;
            assistedTicket = ticket;
            return true;
        }
        if (assistedTicket == ticket && CanProbe(current) && owner.RequestAssisted(ticket)) return true;
        owner.RevokeAssisted("assisted_request_rejected");
        assistedTicket = null;
        return false;
    }

    private void ReplyAssisted(Decision decision, bool accepted)
    {
        TraceAssisted(decision, "SubscriptionRecovery", accepted);
        if (passiveAssisted is { } state && decision.Effect is { } intent)
            passiveAssisted = RecoveryCore.Step(state, new Reply(state.At, intent.Id, accepted)).State;
    }

    private void TraceAssisted(Decision decision, string authority, bool accepted)
    {
        PassiveRecord("recovery_assisted_decision", new
        {
            Policy = Policy.Assisted, decision.State.At, decision.State.Facts.Scope, decision.State.Facts.Revision,
            OwnerRevision = passiveOwnerSnapshot?.Revision, decision.State.Guards, decision.State.Consent,
            decision.Reason, decision.ConsentChange, decision.Effect, Authority = authority, Accepted = accepted
        });
    }

    private void ObserveAssisted(Decision decision)
    {
        if (!IsAssisted) return;
        if (decision.ConsentChange == Reason.ConsentRevoked || decision.Reason == Reason.ConsentRevoked)
        {
            subscriptionProbe?.RevokeAssisted("assisted_consent_revoked");
            assistedTicket = null;
            TraceAssisted(decision, "SubscriptionRecovery", false);
        }
        DispatchAssisted(decision);
    }

    private void CancelAssisted(string reason)
    {
        if (!IsAssisted) return;
        subscriptionProbe?.RevokeAssisted(reason);
        assistedTicket = null;
    }
}

using System.Windows.Controls;
using NebulaLab;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private static async Task RunStrictRegression(string name, StudioWindow window, EvidenceReplay tape,
        Action<Button> click, Func<Func<bool>, Task> until, Action<bool,string> require, Action protect)
    {
        if (name == "no-initial")
        {
            await until(() => tape.Exhausted);
            require(window.passiveAssisted is { Facts.HasInitialStrict: false } unverified &&
                window.PassiveAction(unverified) != "PassiveRecover" && window.current?.DecoderStarts == 0,
                "Acquisition without an IDR opened recovery or a decoder.");
            await window.StopAsync(StudioStopOrigin.Button);
            protect();
            return;
        }
        await until(() => window.lastVerified);
        protect();
        if (name == "cancel-retire")
        {
            await until(() => window.receiver is null);
            require(tape.Closed && tape.Subscriptions == 1, "Retirement cancellation reopened transport.");
            protect();
            return;
        }
        await until(() => window.current?.Retirement?.Reason == "video_before_renewal" &&
            window.current.PendingProcesses.IsEmpty && window.passiveAssisted?.Facts.Held == false);
        require(window.AdaptiveSourceImage.Source is null && window.bitmap is null,
            "An old frame survived the retired decoder.");
        if (name == "other-boundary")
        {
            window.Integrated!.Invalidate(InvalidationCause.AssemblyBoundary);
            await until(() => window.passiveOwnerSnapshot?.Cause == InvalidationCause.AssemblyBoundary);
        }
        if (name is "blocked" or "other-boundary" or "sustained")
        {
            await until(() => tape.Elapsed >= 24);
            require(window.passiveAssisted is { } waiting && window.PassiveAction(waiting) != "PassiveRecover" &&
                tape.Subscriptions == 1 && window.current?.DecoderStarts == 1, "An ineligible attempt offered recovery.");
            await window.StopAsync(StudioStopOrigin.Button);
            protect();
            return;
        }

        await until(() => window.passiveAssisted is { } ready && window.PassiveAction(ready) == "PassiveRecover");
        require(tape.Elapsed >= 22 - 0.1 && window.current?.DecoderGeneration == 0,
            "Strict recovery offered before quiet RX and retirement.");
        protect();
        if (name == "eligible")
        {
            await window.StopAsync(StudioStopOrigin.Button);
            protect();
            return;
        }

        click(window.PassiveConnectionButton);
        require(window.passiveAssisted?.Consent is not null, "No episode consent after contextual click.");
        if (name == "cancel-wait")
        {
            click(window.PassiveConnectionButton);
            await until(() => window.receiver is null);
            require(tape.Closed && tape.Subscriptions == 1, "Cancellation sent.");
            protect();
            return;
        }
        if (name == "program") window.subscriptionProbe!.SetProgramBlack(false);
        if (name == "return-during-consent") tape.ReleaseSpontaneousRx(video: false);
        if (name is "program" or "return-during-consent")
        {
            await until(() => window.passiveAssisted?.Consent is null);
            require(window.subscriptionProbe?.ObserveRecovery().Phase == SubscriptionRecovery.ObservationPhase.Idle &&
                tape.Subscriptions == 1, "Revoked consent reached the pump.");
            await window.StopAsync(StudioStopOrigin.Button);
            protect();
            return;
        }
        if (name is "buffered" or "revision")
        {
            await until(() => window.subscriptionProbe?.ObserveRecovery().Phase == SubscriptionRecovery.ObservationPhase.Finished);
            require(tape.Subscriptions == 1, "Pending RX or revision allowed TX.");
            await window.StopAsync(StudioStopOrigin.Button);
            protect();
            return;
        }
        if (name == "uncertain")
        {
            await until(() => window.receiver is null);
            require(tape.Closed && tape.Subscriptions == 1 &&
                window.passiveOwnerStop == ReceiverStopReason.TerminalFailure, "Uncertain TX did not terminate safely.");
            protect();
            return;
        }

        await until(() => tape.Subscriptions == 2);
        if (name == "idr")
        {
            await until(() => window.integratedPresented is { Generation.Decoder: 2 } && window.lastVerified);
            require(window.adaptiveCopies == 0 && window.current?.DecoderStarts == 2, "Two paths shared an active decoder.");
            protect();
            await until(() => tape.Exhausted);
            await window.StopAsync(StudioStopOrigin.Button);
        }
        else
        {
            if (name == "budget")
            {
                await until(() => window.subscriptionProbe?.ObserveRecovery().Phase == SubscriptionRecovery.ObservationPhase.Sent);
                require(window.subscriptionProbe!.ObserveRecovery().Renew == SubscriptionRecovery.Block.AttemptUsed,
                    "The probe budget became available again after TX.");
                var state = window.passiveAssisted!;
                var repeated = RecoveryCore.Step(state, new Operator(state.At, OperatorKind.Assist, state.Facts.Scope, state.Facts.Revision));
                require(repeated.Effect is null && window.PassiveAction(state) != "PassiveRecover",
                    "A second contextual recovery could be requested.");
            }
            await until(() => window.receiver is null);
            require(tape.Closed && tape.Subscriptions == 2 && window.adaptiveCopies == 0 &&
                window.passiveOwnerStop == ReceiverStopReason.TerminalFailure, "Strict wait failed to time out safely.");
        }
        protect();
    }
}

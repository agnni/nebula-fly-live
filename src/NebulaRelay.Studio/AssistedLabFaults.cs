using System.Windows.Threading;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private EvidenceReplay? validationTape;

    private void BindOfflineFault(SubscriptionRecovery probe)
    {
        if (validationTape is not { } tape) return;
        probe.OfflineBeforeCommit = owner =>
        {
            nativeJournal?.Write("assisted_lab_injection", recoveryFault);
            switch (recoveryFault)
            {
                case "rx-before":
                    tape.ReleaseSpontaneousRx(video: false);
                    break;
                case "cancel-commit":
                    owner.RevokeAssisted("lab_cancel_at_commit");
                    Dispatcher.InvokeAsync(() => { _ = StopAsync(StudioStopOrigin.Button); }, DispatcherPriority.Send);
                    break;
                case "epoch":
                    Integrated?.Invalidate(InvalidationCause.AssemblyBoundary);
                    break;
                case "strict-revision":
                    Integrated?.ObserveVideo();
                    break;
                case "usb":
                    tape.SimulateUsbLoss();
                    break;
            }
        };
    }
}

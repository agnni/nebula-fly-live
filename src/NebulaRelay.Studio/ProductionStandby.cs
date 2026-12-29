using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private enum ProductionPhase { Disabled, Ready, ClosingReception, Standby, StudioClosed }
    private ProductionPhase productionPhase;
    private Guid productionSession;
    private ContentControl? standbyMonitor;
    private int retiredCallbacks;
    private readonly List<ProductionTransition> productionTransitions = [];

    private sealed record ProductionTransition(long Tick, string State, string Reason, Guid Production,
        SessionGeneration? Reception, bool Consent, bool R1Pending, bool ProgramBlack);

    private void MoveProduction(ProductionPhase phase, string reason)
    {
        productionPhase = phase;
        var recovery = ObserveRecoveryCountdown();
        productionTransitions.Add(new(recovery.Tick, phase.ToString(), reason, productionSession,
            Integrated?.Read().Generation, recovery.Consent, recovery.Pending, PassiveProgramBlack));
    }

    private void OpenProductionStandbyLab()
    {
        if (!options.RecoveryLab || options.Capture is null || options.PhysicalBatteryBench || r1ValidationTransport is null)
            throw new InvalidOperationException("Production Standby requires an offline simulated transport.");
        productionSession = Guid.NewGuid();
        standbyMonitor = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch };
        signal.ProtectProgram(continuousProgramLab ? SelectedProgramProtection : OutputMode.Black);
        RefreshProgramProtectionVisual();
        var host = Output();
        if (!host.Simulated || !host.Control.Select(SimulatedDisplays.Secondary.Id) || !host.Start())
            throw new InvalidOperationException("The simulated destination is unavailable.");
        OpenProductionControls("lab_opened");
    }

    private void OpenProductionControls(string reason)
    {
        MoveProduction(ProductionPhase.Ready, reason);
        UpdateOutputView();
        ProductionConfigText.Visibility = DecodedRasterText.Visibility = Visibility.Visible;
        ProgramConfigured.Visibility = Visibility.Visible;
        RecoveryCountdownToggle.Visibility = Strategic ? Visibility.Collapsed : Visibility.Visible;
        ProgramRaster.SetResourceReference(MetricTile.LabelProperty, "AcquisitionEffectiveRaster");
        RecoveryCountdownToggle.IsChecked = preferences.ShowRecoveryCountdown;
        RefreshProductionStandby();
    }

    private async void EnterProductionStandby(object sender, RoutedEventArgs args)
    {
        if (productionPhase != ProductionPhase.Ready || closing) return;
        if (Strategic) ChangeStrategicIntent(false, stopReception: false);
        var settled = sessionSettled?.Task;
        MoveProduction(ProductionPhase.ClosingReception, "operator_requested_standby");
        if (continuousProgramLab && !signal.ProgramHeld && receiver is { } active)
            InvalidateSignal(active.Elapsed, "standby_requested");
        ClearVideo();
        nativeJournal?.Write("studio_production_standby_requested", productionSession.ToString());
        RefreshProductionStandby();
        if (receiver is not null)
        {
            await StopAsync(StudioStopOrigin.ProductionStandby);
            if (settled is not null) await settled;
        }
        if (productionPhase != ProductionPhase.ClosingReception || closing) return;
        MoveProduction(ProductionPhase.Standby, "reception_settled");
        RefreshProductionStandby();
    }

    private async void StartFromProductionStandby(object sender, RoutedEventArgs args)
    {
        if (productionPhase != ProductionPhase.Standby || receiver is not null || sessionSettled is not null ||
            closing || !Strategic && !ProductionLinkAvailable) return;
        MoveProduction(ProductionPhase.Ready, "operator_requested_acquisition");
        RefreshProductionStandby();
        if (Strategic) ChangeStrategicIntent(true);
        else await StartAsync();
    }

    private void RefreshProductionStandby()
    {
        if (productionPhase == ProductionPhase.Disabled) return;
        StandbyLabControls.Visibility = Visibility.Visible;
        bool pending = productionPhase == ProductionPhase.ClosingReception;
        bool standby = productionPhase == ProductionPhase.Standby;
        StandbyEnter.Visibility = standby ? Visibility.Collapsed : Visibility.Visible;
        StandbyEnter.IsEnabled = productionPhase == ProductionPhase.Ready && !closing && !stopping;
        StandbyEnter.Content = text[passiveAssisted is { } state && PassiveAction(state) is "PassiveRecover" or "PassiveCancelRecovery"
            ? "StandbyCancelAndEnter" : "StandbyEnter"];
        StandbyStart.Visibility = standby ? Visibility.Visible : Visibility.Collapsed;
        StandbyStart.IsEnabled = standby && receiver is null && sessionSettled is null && !closing && (Strategic || ProductionLinkAvailable);
        if (pending || standby) PassiveConnectionButton.IsEnabled = ConnectButton.IsEnabled = false;
        PassiveConnectionButton.Visibility = standby ? Visibility.Collapsed : Visibility.Visible;
        PassiveConnectionHint.Visibility = standby ? Visibility.Collapsed : Visibility.Visible;
        RenderProductionUx();
    }

    private readonly record struct CountdownObservation(long Tick, long Frequency, long? Deadline, bool Active,
        double? RemainingSeconds, bool Consent, bool Pending, bool Expired);

    private CountdownObservation ObserveRecoveryCountdown()
    {
        var recovery = subscriptionProbe?.ObserveRecovery();
        long tick = Stopwatch.GetTimestamp();
        long? deadline = recovery is { HoldUntil: > 0 } observation ? observation.HoldUntil : null;
        bool active = Integrated?.ObserveRecovery().Retained == true && deadline > tick;
        return new(tick, Stopwatch.Frequency, deadline, active,
            deadline is { } limit ? Math.Max(0, (limit - tick) / (double)Stopwatch.Frequency) : null,
            assistedTicket.HasValue, recovery?.Phase is SubscriptionRecovery.ObservationPhase.Requested or
                SubscriptionRecovery.ObservationPhase.Committed or SubscriptionRecovery.ObservationPhase.Sent,
            current?.Retirement?.Reason == "retention_expired" || deadline <= tick);
    }

    private bool RetiredStandbyCallback(IReceiverSession active)
    {
        if (productionPhase == ProductionPhase.Disabled || ReferenceEquals(active, receiver) && !stopping) return false;
        retiredCallbacks++;
        nativeJournal?.Write("studio_stale_reception_callback", "production_standby", a: retiredCallbacks);
        return true;
    }
}

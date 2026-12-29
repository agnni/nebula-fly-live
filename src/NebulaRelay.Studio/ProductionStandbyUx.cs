using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using NebulaRelay.Receiver;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private enum ReceptionView
    {
        Stopped, DeviceDetected, Starting, WaitingAccess, Strict, Retained, Consent, Requested,
        Committed, Sent, Adaptive, Expired, Closing, Standby, NewAcquisition, Terminal
    }

    private readonly record struct ReceptionFacts(bool Standby, bool Closing, bool Active, bool Device,
        bool Opening, bool NewAcquisition, bool Strict, bool Adaptive, bool Terminal,
        SubscriptionRecovery.ObservationPhase? Probe, CountdownObservation Retention);

    private static ReceptionView ProjectReception(ReceptionFacts facts)
    {
        if (facts.Standby) return ReceptionView.Standby;
        if (facts.Closing) return ReceptionView.Closing;
        if (facts.Terminal) return ReceptionView.Terminal;
        if (!facts.Active) return facts.Device ? ReceptionView.DeviceDetected : ReceptionView.Stopped;
        if (facts.Opening) return facts.NewAcquisition ? ReceptionView.NewAcquisition : ReceptionView.Starting;
        if (facts.Strict) return ReceptionView.Strict;
        if (facts.Adaptive) return ReceptionView.Adaptive;
        if (facts.Retention.Expired) return ReceptionView.Expired;
        return facts.Probe switch
        {
            SubscriptionRecovery.ObservationPhase.Requested => ReceptionView.Requested,
            SubscriptionRecovery.ObservationPhase.Committed => ReceptionView.Committed,
            SubscriptionRecovery.ObservationPhase.Sent => ReceptionView.Sent,
            _ when facts.Retention.Consent => ReceptionView.Consent,
            _ when facts.Retention.Active => ReceptionView.Retained,
            _ => ReceptionView.WaitingAccess
        };
    }

    private static int? CountdownSeconds(ReceptionView view, CountdownObservation reading, bool enabled) =>
        enabled && view == ReceptionView.Retained && reading.Active && !reading.Consent && !reading.Pending &&
        !reading.Expired && reading.Deadline > reading.Tick && reading.RemainingSeconds is > 0 and var remaining
            ? (int)Math.Floor(remaining) : null;

    private ReceptionView? uxView;
    private int? displayedCountdown;
    private int countdownUpdates;
    private string? countdownCulture;
    private (ProductionFormat Format, FramingMode Framing, bool Black, int Width, int Height, string Culture)? uxMetrics;

    private void RenderProductionUx()
    {
        var reading = ObserveRecoveryCountdown();
        var owner = Integrated?.ObserveRecovery();
        bool active = receiver is not null;
        bool standby = productionPhase == ProductionPhase.Standby;
        var probe = subscriptionProbe?.ObserveRecovery().Phase;
        var facts = new ReceptionFacts(standby, stopping || closing || productionPhase == ProductionPhase.ClosingReception,
            active, options.Capture is null && available, owner?.Snapshot.TransportOpen != true,
            productionTransitions[^1].Reason == "operator_requested_acquisition", active && bitmap is not null && lastVerified,
            diagnosticAdaptive && AdaptiveSourceImage.Source is not null,
            passiveOwnerStop == ReceiverStopReason.TerminalFailure && !active, probe, reading);
        var view = ProjectReception(facts);
        string label = text["ReceptionView" + view];
        string decoder = text[standby || !active && sessionSettled is null ? "ReceptionDecoderReleased" :
            owner?.DecoderOwner > 0 || current?.PendingProcesses.IsEmpty == false ? "ReceptionDecoderAllocated" : "ReceptionDecoderIdle"];
        bool retained = view == ReceptionView.Retained;
        if (!Strategic && WaitTitle.Text != label) WaitTitle.Text = label;
        string detail = standby ? text["ReceptionStoppedProtected"] + " · " + decoder :
            retained ? text["ReceptionRetentionHelp"] : text["ReceptionView" + view + "Help"];
        if (!Strategic && WaitDetail.Text != detail) WaitDetail.Text = detail;
        if (!Strategic && ConnectionState.Text != label) ConnectionState.Text = label;
        string state = standby ? text["StandbyReceptionStopped"] + " · " + decoder : label;
        if (standby && !ProductionLinkAvailable) state += " · " + text["AcquisitionUnavailable"];
        // The persistent path projects reception in the contextual connection caption.
        // Keep this separate surface for the production standby receipt.
        var captionVisibility = Strategic && !standby ? Visibility.Collapsed : Visibility.Visible;
        if (StandbyStatus.Visibility != captionVisibility) StandbyStatus.Visibility = captionVisibility;
        if (StandbyStatus.Text != state) StandbyStatus.Text = state;
        var tone = (System.Windows.Media.Brush)FindResource(view switch
        {
            ReceptionView.Strict => "Green", ReceptionView.Terminal => "LiveRed",
            ReceptionView.Starting or ReceptionView.NewAcquisition => "ConnectingBlue",
            ReceptionView.Retained or ReceptionView.Consent or ReceptionView.Requested or ReceptionView.Committed or
                ReceptionView.Sent or ReceptionView.Adaptive or ReceptionView.Expired => "Warning", _ => "Soft"
        });
        if (!Strategic)
        {
            SignalDot.Fill = ConnectionState.Foreground = tone;
            SignalDot.ToolTip = label;
        }

        int? seconds = Strategic ? null : CountdownSeconds(view, reading, preferences.ShowRecoveryCountdown);
        if (displayedCountdown != seconds || countdownCulture != text.Culture.Name)
        {
            bool visible = seconds.HasValue;
            RecoveryCountdown.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            RecoveryCountdown.Text = seconds switch
            {
                0 => text["ReceptionCountdownUnderSecond"],
                int value => string.Format(text.Culture, text["ReceptionCountdownSeconds"], value),
                _ => ""
            };
            displayedCountdown = seconds;
            countdownCulture = text.Culture.Name;
            if (visible)
            {
                countdownUpdates++;
                nativeJournal?.Write("studio_countdown_value", "whole_seconds_floor", a: seconds, b: reading.Tick, c: reading.Deadline);
            }
        }
        if (uxView != view)
        {
            nativeJournal?.Write("studio_reception_projection", view.ToString(), a: reading.Tick, b: reading.Deadline,
                c: reading.Consent ? 1 : 0, d: reading.Pending ? 1 : 0);
            uxView = view;
        }
        RenderProductionTelemetry(active && !facts.Closing);
        if (continuousProgramLab) UpdateContinuousProtection();
        else if (PassiveProgramBlack && ProgramRaster.Availability == MetricAvailability.Current)
            ProgramRaster.Show(MetricAvailability.Unknown);
    }

    private void RenderProductionTelemetry(bool active)
    {
        var settings = preferences.Framing;
        bool black = outputHost is { Simulated: true, PresentedMode: NebulaRelay.Output.OutputMode.Black } host &&
            host.Control.Active is not null;
        var outputMode = outputHost?.PresentedMode;
        if (continuousProgramLab) black = outputMode == NebulaRelay.Output.OutputMode.Black;
        var decoded = active && diagnosticAdaptive ? AdaptiveSourceImage.Source as System.Windows.Media.Imaging.WriteableBitmap : active ? bitmap : null;
        var view = (settings.Format, settings.Mode, black, decoded?.PixelWidth ?? 0, decoded?.PixelHeight ?? 0,
            text.Culture.Name + (continuousProgramLab ? outputMode?.ToString() : null));
        if (uxMetrics == view) return;
        uxMetrics = view;
        string format = settings.Format switch
        {
            ProductionFormat.FourThree => "4:3", ProductionFormat.SixteenNine => "16:9",
            ProductionFormat.NineSixteen => "9:16", _ => text["ReceptionNativeFormat"]
        };
        string framing = text["ReceptionFraming" + settings.Mode];
        string consumer = continuousProgramLab ? ContinuousConsumerLabel(outputMode) :
            text[black ? "ReceptionConsumerBlack" : "ReceptionConsumerInactive"];
        string size = decoded is null ? text["TelemetryUnknown"] : $"{decoded.PixelWidth} × {decoded.PixelHeight}";
        string summary = string.Format(text.Culture, text["ReceptionProductionSummary"], format, framing, consumer);
        if (ProductionConfigText.Text != summary) ProductionConfigText.Text = summary;
        ProgramConfigured.Text = string.Format(text.Culture, text["AcquisitionFormatFraming"], format, framing);
        string resolution = string.Format(text.Culture, text["ReceptionDecodedSize"], size);
        if (DecodedRasterText.Text != resolution) DecodedRasterText.Text = resolution;
    }

    private string ReceptionButtonName(string action) => action switch
    {
        "PassiveConnect" or "PassiveRetry" => "ReceptionStart",
        "PassiveDisconnect" or "PassiveCancelRecovery" or "PassiveSynchronizing" => "ReceptionStop",
        "PassiveRecover" => "ReceptionRecover",
        _ => action
    };

    private void RecoveryCountdownSetting(object sender, RoutedEventArgs args)
    {
        if (productionPhase == ProductionPhase.Disabled) return;
        preferences = preferences with { ShowRecoveryCountdown = RecoveryCountdownToggle.IsChecked == true };
        DeferSave();
        RefreshProductionStandby();
    }

    internal static int RunProductionUxBoundaries()
    {
        var hold = new CountdownObservation(250, 100, 3500, true, 32.5, false, false, false);
        var open = new ReceptionFacts(false, false, true, false, false, false, false, false, false, null, hold);
        var controls = new Dictionary<string, bool>
        {
            ["existing_budget"] = CountdownSeconds(ProjectReception(open), hold, true) == 32,
            ["last_tick"] = CountdownSeconds(ReceptionView.Retained, hold with { Tick = 3499, RemainingSeconds = 0.01 }, true) == 0,
            ["deadline"] = CountdownSeconds(ReceptionView.Retained, hold with { Tick = 3500, RemainingSeconds = 0 }, true) is null,
            ["after_deadline"] = CountdownSeconds(ReceptionView.Retained, hold with { Tick = 3501 }, true) is null,
            ["preference"] = CountdownSeconds(ReceptionView.Retained, hold, false) is null,
            ["confirmed"] = CountdownSeconds(ReceptionView.Retained, hold with { Consent = true }, true) is null,
            ["requested"] = ProjectReception(open with { Probe = SubscriptionRecovery.ObservationPhase.Requested }) == ReceptionView.Requested,
            ["committed"] = ProjectReception(open with { Probe = SubscriptionRecovery.ObservationPhase.Committed }) == ReceptionView.Committed,
            ["expiry_over_commit"] = ProjectReception(open with { Probe = SubscriptionRecovery.ObservationPhase.Committed,
                Retention = hold with { Expired = true } }) == ReceptionView.Expired,
            ["closed_over_expiry"] = ProjectReception(open with { Standby = true, Retention = hold with { Expired = true } }) == ReceptionView.Standby,
            ["detected_not_ready"] = ProjectReception(open with { Active = false, Device = true }) == ReceptionView.DeviceDetected,
            ["new_acquisition"] = ProjectReception(open with { Opening = true, NewAcquisition = true }) == ReceptionView.NewAcquisition,
            ["terminal"] = ProjectReception(open with { Active = false, Terminal = true }) == ReceptionView.Terminal,
            ["preventive_retirement"] = CountdownSeconds(ReceptionView.WaitingAccess, hold with { Active = false }, true) is null
        };
        Console.WriteLine(JsonSerializer.Serialize(controls));
        return controls.Values.All(pass => pass) ? 0 : 1;
    }
}

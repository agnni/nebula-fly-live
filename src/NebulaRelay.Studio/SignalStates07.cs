using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private enum Signal07 { NoDevice, Detected, Connecting, Synchronizing, Interrupted, Reconnecting,
        WaitingLiveView, LinkConfirmed, GogglesCheck, VideoWithoutPicture, AccessPending14, Compatible, Recovered, Synchronized, StrictRecovered, Stopped, Critical, ReplayComplete }
    private Signal07? lastSignal07;
    private SessionGeneration? priorStrict09;
    private bool strictRecovered09;
    private Guid? priorColdAttempt;
    private long priorColdEpoch, priorColdPresentation12;
    private bool motion07, everConnected07, stoppedByOperator07, fatal07;
    private int transportOrdinal07;
    private readonly ConnectionSupervisor07 supervisor07 = new();
    private readonly Stopwatch supervisorClock07 = Stopwatch.StartNew();
    private (Guid Attempt, long Epoch, long Fence, TimeSpan At, long Bytes, long Copies)? metricStart07;
    private (double Mb, double Fps)? metricSample07;

    private bool HasPersistentSource(PersistentReceiver.State current) =>
        current.Published && shownPersistentEpoch == current.Epoch && shownPersistentGeneration == current.PresentationGeneration && AdaptivePane.IsVisible &&
        persistentBitmapTick > 0 && Stopwatch.GetElapsedTime(persistentBitmapTick) < RecoveryWindow07.Freshness;

    private Signal07 ProjectSignal07(PersistentObservation12? observed = null)
    {
        if (closing || stoppedByOperator07 && !strategicIntent.Connect || productionPhase == ProductionPhase.Standby) return Signal07.Stopped;
        if (fatal07) return Signal07.Critical;
        if (supervisor07.ReplayComplete) return Signal07.ReplayComplete;
        if (!strategicAdapter.Available) return Signal07.NoDevice;
        if (!strategicIntent.Connect) return Signal07.Detected;
        if (receiver is PersistentReceiver persistent)
        {
            var current = observed?.State ?? persistent.Read();
            if (observed?.Picture ?? HasPersistentSource(current))
            {
                if (!current.IndependentSource) return current.Adaptive ? Signal07.Recovered : Signal07.Compatible;
                strictRecovered09 |= priorColdAttempt is { } previous && (previous != current.Attempt || priorColdEpoch != current.Epoch || priorColdPresentation12 != current.PresentationGeneration);
                priorColdAttempt = current.Attempt;
                priorColdEpoch = current.Epoch;
                priorColdPresentation12 = current.PresentationGeneration;
                return strictRecovered09 ? Signal07.StrictRecovered : Signal07.Synchronized;
            }
            if (persistent.AccessStalled && current.VideoRecent && !current.IndependentSource)
                return Signal07.VideoWithoutPicture;
            if (current.VideoRecent && current.ColdSync == DecodeSyncState.WaitingForRandomAccess)
                return SmartAcquisition14 && current.ConfirmedAgeSeconds >= 8 && current.Copies == 0
                    ? Signal07.AccessPending14 : Signal07.VideoWithoutPicture;
            if (current.VideoRecent) return current.Corrupt > 0 || current.Decoded > 0 && current.Copies == 0
                ? Signal07.VideoWithoutPicture : Signal07.Synchronizing;
            if (current.Renewals > 0 && !current.Confirmed) return Signal07.Reconnecting;
            if (current.Copies > 0 && !current.Confirmed) return Signal07.Interrupted;
            if (current.Copies > 0 && !current.VideoRecent && current.Renewals == 0) return Signal07.Interrupted;
            if (!current.Confirmed) return Signal07.Connecting;
            if (current.ConfirmedAgeSeconds < 1.5) return Signal07.LinkConfirmed;
            if (current.Renewals >= 2 && current.ConfirmedAgeSeconds >= 3) return Signal07.GogglesCheck;
            return Signal07.WaitingLiveView;
        }
        if (receiver is { } active && !stopping)
        {
            if (diagnosticAdaptive && AdaptivePane.IsVisible && AdaptiveSourceImage.Source is not null &&
                SignalFreshness.Recent(experimentalCopyAt, active.Elapsed, SignalFreshness.ExpireAfter)) return Signal07.Compatible;
            if (bitmap is not null && lastVerified && integratedPresented is { } stamp && Integrated?.Accepts(stamp) == true)
            {
                strictRecovered09 |= priorStrict09 is { } prior && prior != stamp.Generation;
                priorStrict09 = stamp.Generation;
                return strictRecovered09 ? Signal07.StrictRecovered : Signal07.Synchronized;
            }
            if (strategicStatus is "StrategicRenew" or "StrategicRetry") return Signal07.Reconnecting;
            if (current?.DecodeCount > 0 && strategicSawStrict) return Signal07.Interrupted;
            if (current?.Sync?.Stage == NativeSyncStage.RandomAccess) return Signal07.VideoWithoutPicture;
            if (current?.Confirmed == true) return current.AssemblyAt is null ? Signal07.WaitingLiveView : Signal07.Synchronizing;
        }
        return everConnected07 ? Signal07.Reconnecting : Signal07.Connecting;
    }

    private void UpdateSignal07(PersistentObservation12? observed = null)
    {
        if (!Strategic) return;
        Signal07 state = ProjectSignal07(observed);
        string key = state == Signal07.ReplayComplete ? "I12ReplayComplete" : "I07" + state;
        if (liveLink != null && state == Signal07.NoDevice)
            key = strategicIntent.Connect ? "LinkWaiting" : "LinkIdle";
        string label = text[key], detail = text[key + "Help"];
        if(state==Signal07.VideoWithoutPicture && receiver is PersistentReceiver { AccessStalled:true })
            detail=text["AccessWait4"];
        if (WaitTitle.Text != label) WaitTitle.Text = label;
        if (WaitDetail.Text != detail) WaitDetail.Text = detail;
        if (ConnectionState.Text != label) ConnectionState.Text = label;
        if (PassiveConnectionHint.Text != label) PassiveConnectionHint.Text = label;
        if (!Equals(ConnectionState.ToolTip, detail)) ConnectionState.ToolTip = detail;
        if (!Equals(PassiveConnectionHint.ToolTip, detail)) PassiveConnectionHint.ToolTip = detail;
        if (lastSignal07 != state)
            nativeJournal?.Write("studio_signal_projection_i09", state.ToString());
        var tone = (Brush)FindResource(state switch
        {
            Signal07.Synchronized or Signal07.StrictRecovered => "Green", Signal07.Critical => "LiveRed",
            Signal07.Connecting or Signal07.LinkConfirmed or Signal07.Synchronizing or Signal07.Reconnecting => "ConnectingBlue",
            Signal07.Interrupted or Signal07.WaitingLiveView or Signal07.Compatible or Signal07.Recovered or Signal07.GogglesCheck or Signal07.VideoWithoutPicture or Signal07.AccessPending14 => "Warning",
            _ => "Soft"
        });
        SignalDot.Fill = ConnectionState.Foreground = tone;
        SignalPlate08.Visibility = WaitOverlay.Visibility;
        SignalAccent08.Background = tone;
        if (SignalHeadline08.Text != text["I08SourceSignal"]) SignalHeadline08.Text = text["I08SourceSignal"];
        SignalHeadline08.Foreground = tone;
        string trust = text[state switch
        {
            Signal07.Recovered => "I07RecoveredHelp",
            Signal07.Synchronized or Signal07.StrictRecovered => "I10IndependentSource",
            _ => "AdaptiveUnverified"
        }];
        if (AdaptiveLabel08.Text != trust) AdaptiveLabel08.Text = trust;
        if (!Equals(SignalDot.ToolTip, detail)) SignalDot.ToolTip = detail;
        bool animate = Animate && SystemParameters.ClientAreaAnimation && WaitOverlay.IsVisible &&
            (state is Signal07.Connecting or Signal07.Synchronizing or Signal07.Reconnecting or Signal07.WaitingLiveView);
        if (motion07 != animate || lastSignal07 != state)
        {
            motion07 = animate;
            var breathing = animate ? new DoubleAnimation(.58, 1, TimeSpan.FromMilliseconds(
                state is Signal07.Reconnecting ? 850 : state is Signal07.WaitingLiveView ? 1500 : 1100))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever } : null;
            SignalMark07.BeginAnimation(OpacityProperty, breathing);
            if (animate && lastSignal07 != state) Fade(WaitTitle, .90);
            else WaitTitle.BeginAnimation(OpacityProperty, null);
        }
        lastSignal07 = state;
        RecoveryCountdown.Visibility = Visibility.Collapsed;
    }

    private sealed record PersistentObservation12(PersistentReceiver.State State, TimeSpan At, bool Picture)
    {
        internal (string Key, TelemetryTone Tone) Communication => State.Confirmed
            ? State.RxRecent ? ("Confirmed", TelemetryTone.Healthy) : ("I12HistoricalConfirmation", TelemetryTone.Neutral)
            : State.RxRecent ? ("I12ActiveIdentity", TelemetryTone.Connecting) : ("WaitingCommunication", TelemetryTone.Neutral);
        internal string Rx => State.RxRecent ? "I12Datagrams" : Missing(State.Rx);
        internal string Au => State.AuRecent ? "I12AccessUnits" : Missing(State.OrderedAu);
        internal string Decode => State.DecodeRecent
            ? State.ColdSync == DecodeSyncState.Synchronized ? "I12IndependentDecode" : "I12CompatibleDecode"
            : State.ColdSync == DecodeSyncState.WaitingForRandomAccess && State.AuRecent ? "I10WaitingIndependent" : Missing(State.Decoded);
        internal string Presentation => Picture
            ? State.IndependentSource ? "I12IndependentCopy" : "I12CompatibleCopy" : Missing(State.Copies);

        private static string Missing(long total) => total > 0 ? "TelemetryStale" : "TelemetryUnknown";
    }

    private PersistentObservation12 ObservePersistent12(PersistentReceiver active)
    {
        var view = active.Read();
        return new(view, active.Elapsed, HasPersistentSource(view));
    }

    private (Guid Attempt, long Epoch, long Fence, string Communication, string Rx, string Au, string Decode, string Presentation)? diagnostics12;
    private void RefreshPersistentMetrics07(PersistentObservation12 observed)
    {
        var view = observed.State;
        var now = observed.At;
        if (metricStart07 is not { } start || start.Attempt != view.Attempt || start.Epoch != view.Epoch ||
            start.Fence != view.PresentationGeneration)
        {
            metricStart07 = (view.Attempt, view.Epoch, view.PresentationGeneration, now, view.AnnexBytes, view.EpochCopies);
            metricSample07 = null;
        }
        else if ((now - start.At).TotalSeconds is >= 1 and var seconds)
        {
            metricSample07 = ((view.AnnexBytes - start.Bytes) * 8 / (seconds * 1_000_000), (view.EpochCopies - start.Copies) / seconds);
            metricStart07 = (view.Attempt, view.Epoch, view.PresentationGeneration, now, view.AnnexBytes, view.EpochCopies);
        }
        ShowRate(Fps, RateAvailability(true, SourceViewport.IsVisible, metricSample07.HasValue, observed.Picture), metricSample07?.Fps ?? 0, "F1");
        ShowRate(Bitrate, RateAvailability(true, SourceViewport.IsVisible, metricSample07.HasValue, view.AuRecent), metricSample07?.Mb ?? 0, "F2");
        Bitrate.Label = text["PolishAnnex"];
        if (Bitrate.ToolTip is null) Bitrate.SetResourceReference(ToolTipProperty, "PolishAnnexRateTip");
        ProgramFps.Show(MetricAvailability.NotApplicable);
        if (!observed.Picture) Raster.Show(view.Copies > 0 ? MetricAvailability.Stale : MetricAvailability.Unknown);
        ShowCount(PacketCount, view.Rx);
        ShowCount(DecodedCount, view.Decoded);
        DecodedCount.Label = text["DiagnosticSessionDecoded"];
        var (communication, communicationTone) = observed.Communication;
        Show(CommunicationStatus, communicationTone, communication);
        Show(ReceiveStatus, view.RxRecent ? TelemetryTone.Healthy : TelemetryTone.Neutral, observed.Rx);
        Show(AssemblyStatus, view.AuRecent ? TelemetryTone.Healthy : TelemetryTone.Neutral, observed.Au);
        Show(DecodeStatus, view.IndependentSource ? TelemetryTone.Healthy : view.DecodeRecent ? TelemetryTone.Warning : TelemetryTone.Neutral, observed.Decode);
        Show(PresentationStatus, observed.Picture ? view.IndependentSource ? TelemetryTone.Healthy : TelemetryTone.Warning : TelemetryTone.Neutral,
            observed.Presentation);
        if (DiagnosticRows.IsVisible)
        {
            bool independent = observed.Picture && view.IndependentSource;
            string access = independent ? "FinalAccessFresh" : observed.Picture ? "FinalAccessCompatible" :
                view.VideoRecent ? "DiagnosticWaitingIndependent" : view.Copies > 0 ? "FinalAccessStale" : "DiagnosticAccessPending";
            Show(AccessStatus, independent ? TelemetryTone.Healthy :
                observed.Picture ? TelemetryTone.Warning : TelemetryTone.Neutral, access);
            Show(ReferenceStatus, independent ? TelemetryTone.Healthy : observed.Picture ? TelemetryTone.Warning : TelemetryTone.Neutral,
                independent ? "DiagnosticStrict" : observed.Picture ? "AdaptiveUnverified" :
                view.Copies > 0 ? "TelemetryStale" : "TelemetryUnknown");
            Show(PublicationStatus, observed.Picture ? TelemetryTone.Healthy : TelemetryTone.Neutral, observed.Presentation);
        }
        var projection = (view.Attempt, view.Epoch, view.PresentationGeneration, communication, observed.Rx,
            observed.Au, observed.Decode, observed.Presentation);
        if (diagnostics12 != projection)
        {
            diagnostics12 = projection;
            nativeJournal?.Write("studio_i12_stage_projection",
                $"{communication}|{observed.Rx}|{observed.Au}|{observed.Decode}|{observed.Presentation}",
                a: view.Epoch, b: view.Owner, c: view.PresentationGeneration);
        }
        if (LinkDetails.IsExpanded)
        {
            SetText(Generation, $"{text["TransportGeneration"]} {transportOrdinal07} · {text["DecoderGeneration"]} {view.Owner} · E{view.Epoch}/P{view.PresentationGeneration}");
            SetText(TechnicalRaw, $"LiveView {view.LiveView} · ACK {view.Ack} · {text["I09LogicalRenewals"]} {view.Renewals} · {text["I07Dpb"]} {view.RetentionEligible}");
            SetText(DiagnosticFrameCounts, $"AU {view.OrderedAu} · {text["SignalDecode"]} {view.Decoded} · {text["DiagnosticPublication"]} {view.PublishedCount} · {text["SignalPresentation"]} {view.Copies} (E/P {view.EpochCopies})");
        }
    }

    private void CheckDiagnostics12(PersistentReceiver active, string expected)
    {
        var observed = ObservePersistent12(active);
        RefreshPersistentMetrics07(observed);
        UpdateStrategicConnection(observed);
        bool verified = expected == "verified";
        if (!observed.Picture || observed.Decode != (verified ? "I12IndependentDecode" : "I12CompatibleDecode") ||
            observed.Presentation != (verified ? "I12IndependentCopy" : "I12CompatibleCopy") ||
            observed.Rx != "I12Datagrams" || observed.Au != "I12AccessUnits" || observed.Communication.Key == "WaitingCommunication" ||
            lastSignal07 is not (Signal07.Synchronized or Signal07.StrictRecovered or Signal07.Recovered) ||
            DeviceName.Text != text["I12RecordedUsb"] || SourceTransport.Text != DeviceName.Text ||
            WaitTitle.Text != ConnectionState.Text || PassiveConnectionHint.Text != ConnectionState.Text ||
            RecoveryCountdown.IsVisible || WaitOverlay.IsVisible)
            throw new InvalidOperationException("Incoherent WPF persistent diagnostic projection: " + expected);
        diagnosticChecks12.Add(expected + ":" + text.Culture.Name);
    }
}

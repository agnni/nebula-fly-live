namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private bool hasRateWindow;
    private double sourceWindowRate, programWindowRate, ingressWindowRate;
    private TimeSpan rateWindowStart, sourceUnavailableAt, programUnavailableAt;
    private (TimeSpan At, MetricAvailability Source, MetricAvailability Program, MetricAvailability Ingress, string Culture)? rateDisplay;
    private SessionView? countView;
    private TimeSpan countAt;
    private string? countCulture;

    private void RefreshTelemetry(SessionView? activeView, TimeSpan now, string connection)
    {
        string culture = text.Culture.Name;
        bool sourceVisible = SourceViewport.IsVisible;
        bool programVisible = ProgramViewport.IsVisible && !signal.ProgramHeld;
        if (!sourceVisible) sourceUnavailableAt = now;
        if (!programVisible) programUnavailableAt = now;
        bool hasPresentation = bitmap is not null && SignalFreshness.Recent(activeView?.PresentationAt, now, SignalFreshness.ExpireAfter);
        if (options.RecoveryLab) hasPresentation = SignalFreshness.Recent(Stamp(diagnosticEpoch?.LastCopyMs), now, SignalFreshness.ExpireAfter);
        var sourceState = RateAvailability(activeView is not null, sourceVisible,
            options.RecoveryLab ? diagnosticEpoch?.CopyFps is not null : hasRateWindow && rateWindowStart >= sourceUnavailableAt,
            hasPresentation);
        var programState = RateAvailability(activeView is not null, programVisible,
            hasRateWindow && rateWindowStart >= programUnavailableAt, hasPresentation);
        var ingressState = RateAvailability(activeView is not null, sourceVisible,
            options.RecoveryLab ? ingressWindows.Annex is not null : hasRateWindow,
            SignalFreshness.Recent(activeView?.AssemblyAt, now, SignalFreshness.ExpireAfter));
        if (options.RecoveryLab && sourceVisible && activeView?.AssemblyAt is { } assemblyAt &&
            !SignalFreshness.Recent(assemblyAt, now, SignalFreshness.ExpireAfter)) ingressState = MetricAvailability.Stale;
        var display = (metricAt, sourceState, programState, ingressState, culture);
        RefreshDiagnosticRows(activeView, now);
        if (options.RecoveryLab || display != rateDisplay)
        {
            rateDisplay = display;
            ShowRate(Fps, sourceState, options.RecoveryLab ? diagnosticEpoch?.CopyFps ?? 0 : sourceWindowRate, "F1");
            ShowRate(ProgramFps, programState, programWindowRate, "F1");
            ShowRate(Bitrate, ingressState, options.RecoveryLab ? ingressWindows.Annex ?? 0 : ingressWindowRate, "F2");
            if (options.RecoveryLab) Bitrate.Label = text["DiagnosticAnnexRate"];
        }

        if (!ConnectionControls.IsVisible) return;
        if (countView != activeView || countCulture != culture || now - countAt >= TimeSpan.FromSeconds(1))
        {
            countView = activeView;
            countCulture = culture;
            countAt = now;
            ShowCount(PacketCount, activeView?.Packets);
            if (options.RecoveryLab) DecodedCount.Label = text["DiagnosticSessionDecoded"];
            ShowCount(DecodedCount, options.RecoveryLab ? diagnosticCounts?.Decoded : activeView?.DecodeCount);
        }

        if (connection == "Failed") Show(CommunicationStatus, TelemetryTone.Error, "Failed");
        else if (activeView is null) Show(CommunicationStatus, TelemetryTone.Neutral, "Waiting");
        else if (!activeView.Confirmed) Show(CommunicationStatus, TelemetryTone.Connecting, "WaitingCommunication");
        else if (!activeView.HasSignalTiming) Show(CommunicationStatus, TelemetryTone.Neutral, "Confirmed");
        else if (SignalFreshness.Recent(activeView.RxAt, now, SignalFreshness.ExpireAfter))
            Show(CommunicationStatus, TelemetryTone.Healthy, "Confirmed");
        else Show(CommunicationStatus, TelemetryTone.Warning, "TelemetryStale");

        bool timing = activeView?.HasSignalTiming != false;
        ShowObserved(ReceiveStatus, activeView?.RxAt, now, timing);
        ShowObserved(AssemblyStatus, activeView?.AssemblyAt, now, true,
            activeView?.Sync?.Stage == NebulaRelay.Receiver.NativeSyncStage.RandomAccess ? "WaitingIdr" : null);
        ShowObserved(DecodeStatus, options.RecoveryLab ? Stamp(diagnosticEpoch?.LastDecodeMs) : activeView?.DecodeAt, now, timing);
        if (options.RecoveryLab)
            ShowObserved(PresentationStatus, Stamp(diagnosticEpoch?.LastCopyMs), now, true,
                diagnosticEpoch?.Epoch.Adaptive == true ? "AdaptiveUnverified" : null);
        else if (bitmap is null && activeView?.PresentationAt is not null)
            Show(PresentationStatus, TelemetryTone.Warning, "TelemetryStale");
        else ShowObserved(PresentationStatus, activeView?.PresentationAt, now, true, lastVerified ? null : "Unverified");
        if (LinkDetails.IsVisible && LinkDetails.IsExpanded)
        {
            string? technical = activeView?.Technical ?? current?.Technical;
            SetText(TechnicalEvent, text[TechnicalLabel(technical, connection)]);
            SetText(TechnicalRaw, technical ?? "");
            SetText(Generation, options.RecoveryLab ? DiagnosticDecoderDetail() : activeView is { Generation: > 0 } observed
                ? $"{text["TransportGeneration"]} {observed.Generation} · {text["DecoderGeneration"]} " +
                  (observed.DecoderGeneration > 0 ? observed.DecoderGeneration.ToString(text.Culture) : text["DecoderInactive"])
                : "");
            SetText(DiagnosticFrameCounts, options.RecoveryLab ? DiagnosticCountDetail(now) : "");
        }
    }

    private string DiagnosticDecoderDetail()
    {
        if (lastDiagnosticView is not { } view) return "";
        string number = view.DecoderOwner > 0 ? view.DecoderOwner.ToString(text.Culture) :
            view.Decoder > 0 ? string.Format(text.Culture, text["DiagnosticLastDecoder"], view.Decoder) : "—";
        return $"{text["TransportGeneration"]} {view.Transport} · {text["DecoderGeneration"]} {number} · {text[view.DecoderState]}";
    }

    internal static MetricAvailability RateAvailability(bool active, bool visible, bool sampled, bool recent) =>
        !visible ? MetricAvailability.NotApplicable : !active || !sampled ? MetricAvailability.Unknown :
            recent ? MetricAvailability.Current : MetricAvailability.Stale;

    private void ShowRate(MetricTile tile, MetricAvailability state, double rate, string format) =>
        tile.Show(state, state == MetricAvailability.Current ? rate.ToString(format, text.Culture) : null);

    private void ShowCount(MetricTile tile, long? count) => tile.Show(count is null ? MetricAvailability.Unknown : MetricAvailability.Current,
        count?.ToString("N0", text.Culture));

    private void ShowObserved(StatusIndicator row, TimeSpan? at, TimeSpan now, bool instrumented, string? warning = null)
    {
        if (!instrumented) Show(row, TelemetryTone.Neutral, "TelemetryNotApplicable");
        else if (at is null) Show(row, TelemetryTone.Neutral, "TelemetryUnknown");
        else if (!SignalFreshness.Recent(at, now, SignalFreshness.ExpireAfter)) Show(row, TelemetryTone.Warning, "TelemetryStale");
        else Show(row, warning is null ? TelemetryTone.Healthy : TelemetryTone.Warning, warning ?? "SignalRecent");
    }

    private void Show(StatusIndicator row, TelemetryTone tone, string key) => row.Show(tone, text[key]);

    private static string TechnicalLabel(string? technical, string connection) => technical switch
    {
        "stopped" => "TechnicalStopped",
        "first_frame" => "SignalPresentation",
        "decoder_message" or "generation_failed" => "TelemetryTechnicalWarning",
        _ => connection
    };

    private static void SetText(System.Windows.Controls.TextBlock field, string value)
    {
        if (field.Text != value) field.Text = value;
    }
}

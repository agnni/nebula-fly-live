using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using NebulaRelay.Receiver;
using NebulaRelay.Output;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private SignalEpochDiagnostics.Snapshot[] diagnosticEpochs = [];
    private int diagnosticOmitted;
    private SignalEpochDiagnostics.SessionCounts diagnosticFinalCounts;
    private SignalEpochDiagnostics.SessionCounts? diagnosticCounts;
    private SessionSnapshot? diagnosticSession;
    private string? diagnosticDecoderState;
    private IngressWindows ingressWindows = new();
    private bool diagnosticAdaptive;
    private SignalEpochDiagnostics.Snapshot? diagnosticEpoch;
    private TimeSpan? experimentalCopyAt;
    private DiagnosticView? lastDiagnosticView;

    private readonly record struct DiagnosticView(long Transport, long Reception, long Decoder, long DecoderOwner,
        string DecoderState, bool StrictAccess, string Route,
        string Reference, int Width, int Height, bool RxRecent, bool PayloadRecent, bool AnnexRecent,
        bool DecodedRecent, bool PublishedRecent, bool CopiedRecent);

    private void ObserveDiagnostics(IReceiverSession? active, SessionView? view, TimeSpan now)
    {
        diagnosticAdaptive = false;
        diagnosticEpoch = null;
        diagnosticCounts = null;
        diagnosticSession = null;
        diagnosticDecoderState = null;
        if (!options.RecoveryLab || active is not CompatibilityEngine engine || stopping || view is null)
        {
            ingressWindows.Reset();
            if (lastDiagnosticView.HasValue)
            {
                nativeJournal?.Write("diagnostic_view_invalidated", "inactive", a: now.Ticks);
                lastDiagnosticView = null;
            }
            return;
        }
        var (state, owner, retained) = engine.Integrated!.ObserveDecoder();
        diagnosticSession = state;
        bool adaptive = state.Reference == ReferenceConfidence.CompatibleUnverified;
        diagnosticAdaptive = adaptive &&
            adaptivePresented?.Generation == state.Generation &&
            SignalFreshness.Recent(experimentalCopyAt, now, SignalFreshness.ExpireAfter);
        diagnosticDecoderState = retained ? "DecoderRetained" : adaptive ? "DecoderAdaptive" :
            state.Reference == ReferenceConfidence.IndependentVerified ? "DecoderStrict" :
            owner > 1 && state.Access is not null ? "DecoderRearmingNew" :
            owner > 0 && state.Access is not null ? "DecoderStarting" :
            owner > 0 ? "DecoderRetiring" :
            state.Generation.Decoder > 0 ? "DecoderRetired" : "DecoderInactive";
        if (engine.Integrated.SignalDiagnostics is { } diagnostics)
            (diagnosticEpoch, diagnosticCounts) = diagnostics.Read(state.Generation, adaptive);
        bool rxRecent = Recent(view.RxAt), payloadRecent = Recent(view.VideoRxAt), annexRecent = Recent(view.AssemblyAt);
        var bytes = view.ReadRxBytes();
        var rx = ingressWindows.Rx.Sample(now, bytes.Wire, bytes.Payload, rxRecent);
        var annex = ingressWindows.Assembly.Sample(now, view.Bytes, 0, annexRecent);
        if (rx is { } pair)
        {
            nativeJournal?.Write("diagnostic_rx_window", "elapsed_ticks|udp_bytes|video_payload_bytes",
                a: pair.Start.Ticks, b: pair.End.Ticks, c: pair.FirstBytes, d: pair.SecondBytes);
            if (diagnosticEpoch is { } epoch)
                nativeJournal?.Write("diagnostic_picture_window", JsonSerializer.Serialize(epoch),
                    a: pair.Start.Ticks, b: pair.End.Ticks);
        }
        if (annex is { } assembled)
            nativeJournal?.Write("diagnostic_annex_window", "elapsed_ticks|annex_bytes",
                a: assembled.Start.Ticks, b: assembled.End.Ticks, c: assembled.FirstBytes);

        var source = diagnosticAdaptive ? AdaptiveSourceImage.Source as WriteableBitmap : bitmap;
        string route = source is null ? "none" : diagnosticAdaptive ? "adaptive" : "strict";
        var observed = new DiagnosticView(state.Generation.Transport, state.Generation.Reception, state.Generation.Decoder,
            owner, diagnosticDecoderState, state.Access is not null, route, state.Reference.ToString(), source?.PixelWidth ?? 0, source?.PixelHeight ?? 0,
            rxRecent, payloadRecent, annexRecent, Recent(Stamp(diagnosticEpoch?.LastDecodeMs)),
            Recent(Stamp(diagnosticEpoch?.LastPublishMs)), Recent(Stamp(diagnosticEpoch?.LastCopyMs)));
        if (observed != lastDiagnosticView)
        {
            lastDiagnosticView = observed;
            nativeJournal?.Write("diagnostic_view_changed", JsonSerializer.Serialize(observed), a: now.Ticks);
        }
        bool Recent(TimeSpan? at) => SignalFreshness.Recent(at, now, SignalFreshness.ExpireAfter);
    }

    private void RefreshDiagnosticRows(SessionView? view, TimeSpan now)
    {
        DiagnosticRows.Visibility = options.RecoveryLab ? Visibility.Visible : Visibility.Collapsed;
        if (!options.RecoveryLab) return;
        var state = view is null ? null : diagnosticSession;
        var snapshot = diagnosticEpoch;
        ShowObserved(PublicationStatus, Stamp(snapshot?.LastPublishMs), now, true,
            diagnosticAdaptive ? "AdaptiveUnverified" : null);
        Show(AccessStatus, state?.Access is not null ? TelemetryTone.Healthy : TelemetryTone.Neutral,
            state?.Access is not null ? "DiagnosticAccessLinked" :
                state?.TransportReady == true ? "DiagnosticWaitingIndependent" : "DiagnosticAccessPending");
        var reference = state?.Reference;
        Show(ReferenceStatus, diagnosticAdaptive ? TelemetryTone.Warning : TelemetryTone.Neutral,
            diagnosticAdaptive ? "AdaptiveUnverified" : reference == ReferenceConfidence.IndependentVerified
                ? "DiagnosticStrict" : "TelemetryUnknown");
        Show(ProgramProtectionStatus, TelemetryTone.Neutral, continuousProgramLab ? EffectiveProgramProtection switch
        {
            null => "ContinuousProgramLive", OutputMode.Bars => "ContinuousProgramBars", _ => "DiagnosticProgramBlack"
        } : "DiagnosticProgramBlack");

        if (productionPhase == ProductionPhase.Disabled && diagnosticAdaptive && AdaptiveSourceImage.Source is WriteableBitmap frame)
        {
            Raster.Show(MetricAvailability.Current, $"{frame.PixelWidth} × {frame.PixelHeight}");
            Raster.Detail = text["DiagnosticAdaptiveSource"];
        }
        else if (bitmap is null)
        {
            Raster.Show(MetricAvailability.Unknown);
            Raster.Detail = null;
        }

        SetText(TransportRate, FormatRate("DiagnosticTransportRate", ingressWindows.Rx.Current?.FirstMbPerSecond,
            SignalFreshness.Recent(view?.RxAt, now, SignalFreshness.ExpireAfter)));
        SetText(PayloadRate, FormatRate("DiagnosticPayloadRate", ingressWindows.Rx.Current?.SecondMbPerSecond,
            SignalFreshness.Recent(view?.VideoRxAt, now, SignalFreshness.ExpireAfter)));
        Fps.Detail = text["DiagnosticBitmapFps"];
    }

    private string DiagnosticCountDetail(TimeSpan now)
    {
        if (diagnosticCounts is not { } totals) return "";
        string FormatCounts(SignalEpochDiagnostics.FrameCounts count) =>
            string.Format(text.Culture, text["DiagnosticCountValues"], count.Decoded, count.Published, count.Copied);
        string Current(long count, double? lastAt) => SignalFreshness.Recent(Stamp(lastAt), now, SignalFreshness.ExpireAfter)
            ? count.ToString("N0", text.Culture) : lastAt.HasValue ? text["TelemetryStale"] : text["TelemetryUnknown"];
        string epoch = diagnosticEpoch is { } sample
            ? $"{text[sample.Epoch.Adaptive ? "DiagnosticEpochAdaptive" : "DiagnosticEpochStrict"]} {sample.Epoch.Reception} · " +
                $"{Current(sample.Decoded, sample.LastDecodeMs)} / {Current(sample.Published, sample.LastPublishMs)} / {Current(sample.Copied, sample.LastCopyMs)}"
            : text["DiagnosticNoCurrentEpoch"];
        return $"{text["DiagnosticCountOrder"]}\n{epoch}\n" +
            $"{text["DiagnosticTotalStrict"]} · {FormatCounts(totals.Strict)}\n" +
            $"{text["DiagnosticTotalAdaptive"]} · {FormatCounts(totals.Adaptive)}\n" +
            string.Format(text.Culture, text["DiagnosticOmittedCount"], totals.OmittedEvents);
    }

    private string FormatRate(string label, double? value, bool fresh)
    {
        string rate = !fresh ? text["TelemetryStale"] : value is not double measured ? text["TelemetryUnknown"] :
            $"{measured.ToString("F2", text.Culture)} Mb/s";
        return $"{text[label]} · {rate}";
    }

    private static TimeSpan? Stamp(double? milliseconds) =>
        milliseconds is double t ? TimeSpan.FromMilliseconds(t) : null;

    private sealed class IngressWindows
    {
        internal readonly DiagnosticWindowSampler Rx = new(), Assembly = new();
        internal double? Annex => Assembly.Current?.FirstMbPerSecond;
        internal void Reset()
        {
            Rx.Reset();
            Assembly.Reset();
        }
    }
}

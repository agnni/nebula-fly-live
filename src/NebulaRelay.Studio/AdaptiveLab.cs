using System.Diagnostics;
using NebulaLab;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private PublicationStamp? adaptivePresented;
    private TimeSpan adaptiveAt;
    private int adaptiveCopies, staleProbeRejected, secondDecoderHashes;
    private bool cancelAtTransition;
    private PublicationStamp? oldAdaptiveStamp;

    private void ObserveTransition(ReceiverTrace trace)
    {
        if (cancelAtTransition && trace.Event is { RetiredDecoderGeneration: 1, Detail: "new_independent_access" })
        {
            nativeJournal?.Write("07d_cancel_requested", "during_retire");
            _ = session.StopAsync();
        }
    }

    private void ObserveStrictBitmap(DecodedFrame frame)
    {
        if (!options.RecoveryLab || frame.DecoderGeneration != 2 || !frame.SynchronizationVerified || secondDecoderHashes >= 12) return;
        secondDecoderHashes++;
        nativeJournal?.Write("07d_strict_bitmap_sha256", Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(frame.Pixels.Span)), a: frame.Sequence,
            b: frame.IntegratedStamp?.Generation.Reception, c: frame.DecoderGeneration);
    }

    private void ClearAdaptive()
    {
        adaptivePresented = null;
        experimentalCopyAt = null;
        AdaptivePane.Visibility = Visibility.Collapsed;
        AdaptiveSourceImage.Source = null;
        if(Internal18)UpdateGuide();
    }

    private void PresentAdaptive(CompatibilityEngine active)
    {
        if (RetiredStandbyCallback(active) || active.Integrated is not { } manager) return;
        if (adaptivePresented.HasValue)
        {
            using var current = manager.EnterExperimental(adaptivePresented);
            if (current is null || !SignalFreshness.Recent(adaptiveAt, active.Elapsed, SignalFreshness.ExpireAfter))
                ClearAdaptive();
        }
        if (!active.ExperimentalFrames.Frames.TryRead(out var frame)) return;
        using (frame)
        using (var permit = manager.EnterExperimental(frame.IntegratedStamp))
        {
            if (permit is null)
                manager.SignalDiagnostics?.Observe(frame, SignalEpochDiagnostics.Event.Discarded);
            if (permit is null && frame.Sequence == long.MaxValue)
            {
                staleProbeRejected++;
                nativeJournal?.Write("07d_stale_probe_rejected", "decoder_1_epoch", a: frame.DecoderGeneration);
            }
            if (permit is null || frame.SynchronizationVerified || !signal.ProgramHeld ||
                signal.ManualProgramMode != OutputMode.Black || !SignalFreshness.Recent(frame.DecodedAtHost, active.Elapsed, SignalFreshness.ExpireAfter))
                return;
            if (AdaptiveSourceImage.Source is not WriteableBitmap target ||
                target.PixelWidth != frame.Width || target.PixelHeight != frame.Height)
            {
                target = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
                AdaptiveSourceImage.Source = target;
            }
            if (ReferenceEquals(target, bitmap)) throw new InvalidOperationException("Source experiment aliases the shared Studio bitmap.");
            if (!System.Runtime.InteropServices.MemoryMarshal.TryGetArray(frame.Pixels, out ArraySegment<byte> data))
                throw new InvalidOperationException("Experimental frame lost its leased backing store.");
            long copyStarted = Stopwatch.GetTimestamp();
            target.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), data.Array!, frame.Stride, data.Offset);
            manager.SignalDiagnostics?.Observe(frame, SignalEpochDiagnostics.Event.Copied, Stopwatch.GetElapsedTime(copyStarted));
            experimentalCopyAt = active.Elapsed;
            adaptivePresented = frame.IntegratedStamp;
            oldAdaptiveStamp = frame.IntegratedStamp;
            adaptiveAt = frame.DecodedAtHost;
            AdaptivePane.Visibility = Visibility.Visible;
            adaptiveCopies++;
            if (adaptiveCopies == 1)
                nativeJournal?.Write("adaptive_first_bitmap", "compatible_unverified", a: frame.Sequence,
                    b: adaptivePresented?.Generation.Transport, c: adaptivePresented?.Generation.Reception, d: frame.DecoderGeneration);
            active.ExperimentalPresented(frame.DecoderGeneration);
        }
    }

    private sealed record RecoveryPlan(string Records, string Ffmpeg, string Output, bool Adaptive, bool Automated,
        string Language = "es", bool CancelOnHold = false, string TransitionCase = "positive",
        string RecoveryPolicy = "Manual", bool RelativeRenewal = false, string Fault = "", bool Keyboard = false, string StrictCase = "", LifecyclePlan? Lifecycle = null, string StandbyCase = "", AcquisitionPlan? Acquisition = null, string? Protection = null, string? ProtectionProfile = null);

    internal static int RunAdaptiveLab(string path)
    {
        var plan = JsonSerializer.Deserialize<RecoveryPlan>(File.ReadAllText(path)) ?? throw new InvalidDataException("Missing 07B plan.");
        string output = Path.GetFullPath(plan.Output);
        string root = Path.GetFullPath("artifacts/phase-08d.5/b0") + Path.DirectorySeparatorChar;
        if (!output.StartsWith(root, StringComparison.OrdinalIgnoreCase) || Directory.Exists(output))
            throw new ArgumentException("Use a new local output under artifacts/phase-08d.5/b0.");
        if (plan.StandbyCase == "" || plan.Lifecycle is null || plan.RecoveryPolicy != "Assisted")
            throw new ArgumentException("Production Standby requires an Assisted offline plan.");
        Directory.CreateDirectory(output);
        string evidenceRoot = Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(plan.Records).StartsWith(evidenceRoot, StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFullPath(plan.Ffmpeg).Equals(Path.GetFullPath("artifacts/phase-02c/runtime/ffmpeg/ffmpeg.exe"),
                StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use local archived records and the sealed portable FFmpeg.");
        if (!Enum.TryParse<Policy>(plan.RecoveryPolicy, out var policy) || !Enum.IsDefined(policy))
            throw new ArgumentException("Select Manual, Assisted or Shadow.");
        if (plan.Fault != "" && (!plan.Automated || policy != Policy.Assisted))
            throw new ArgumentException("Fault injection requires the automated Assisted lab.");
        if (plan.Acquisition is { } acquisition && (!plan.Automated || acquisition.Cycles is < 1 or > 20 ||
            acquisition.Tapes.Length == 0 || acquisition.IdleSeconds < 0 || acquisition.IdleSeconds > 60 ||
            acquisition.Tapes.Any(path => !Path.GetFullPath(path).StartsWith(evidenceRoot, StringComparison.OrdinalIgnoreCase))))
            throw new ArgumentException("Acquisition matrix requires local archived inputs and automated bounded cycles.");
        EvidenceReplay tape = plan.Acquisition is not null ? null! :
            new(plan.Records, plan.RelativeRenewal, plan.Fault, plan.StrictCase != "" || plan.Lifecycle is not null);
        var archives = new List<ArchiveReference>();
        var pinned = new List<EvidenceReplay>();
        var options = StudioOptions.Parse(["--offline", "artifacts/phase-05d-d/bench-01/fixtures/clean", "--engine", "native",
            "--language", plan.Language, "--workspace", "engineering", "--view", "dual", "--profile", "balanced",
            "--framing", "native", "--format", "native", "--ffmpeg", plan.Ffmpeg, "--manual-program-protection",
            "--native-trace", Path.Combine(output,"trace"), "--protocol-evidence", Path.Combine(output,"protocol"),
            "--preferences", Path.Combine(output,"studio.settings.json")]) with
        { IntegratedNative = true, IntegratedR1 = true, AccessUnitAssembler = true, AdaptiveRecovery = plan.Adaptive, RecoveryLab = true };
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var text = new StudioText(app);
        text.SetLanguage(plan.Language);
        if (plan.ProtectionProfile is { } profile && !Path.GetFullPath(profile).StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Protection preferences must come from the isolated bank.");
        var initial = plan.ProtectionProfile is { } saved ? StudioPreferences.Load(saved, text.Culture) :
            StudioPreferences.Defaults(text.Culture);
        var prefs = initial with
        { Language = plan.Language, Workspace = Workspace.Engineering, Engine = StudioEngine.Native,
            Layout = MonitorLayout.Dual, Profile = GlassProfile.Balanced, ReduceMotion = true };
        var window = new StudioWindow(options, prefs, text)
        { recoveryPolicy = policy, recoveryFault = plan.Fault, validationTape = tape,
            continuousProgramLab = plan.Protection is not null };
        int replayIndex = 0;
        window.r1ValidationTransport = () =>
        {
            if (plan.Acquisition is { } script)
            {
                if (tape is not null && !tape.Closed) throw new InvalidOperationException("Overlapping replay transport.");
                tape = new EvidenceReplay(script.Tapes[replayIndex++ % script.Tapes.Length], explicitStop: true);
                archives.Add(new(new WeakReference<EvidenceReplay>(tape), tape.ArchivePayloadBytes));
                if (script.PinArchives) pinned.Add(tape);
                window.validationTape = tape;
                return tape;
            }
            if (tape.Closed)
            {
                replayIndex++;
                string next = plan.StandbyCase == "O" && replayIndex % 2 == 0 ? plan.Records :
                    plan.Lifecycle?.SecondRecords ?? plan.Records;
                tape = new EvidenceReplay(next, plan.RelativeRenewal,
                    plan.Lifecycle?.SecondRecords is not null ? "" : plan.Fault, plan.StrictCase != "" || plan.Lifecycle is not null);
                window.validationTape = tape;
            }
            return tape;
        };
        window.OpenProductionStandbyLab();
        if (window.continuousProgramLab) window.OpenContinuousProgramControls();
        Button Connection() => window.IsAssisted ? window.PassiveConnectionButton : window.ConnectButton;
        window.cancelAtTransition = plan.TransitionCase == "cancel";
        if (plan.Automated && !plan.Keyboard)
        {
            window.ShowActivated = window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = window.Top = -16000;
        }
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loop = new DispatcherFrame();
        window.Closed += (_, _) => { closed.TrySetResult(); loop.Continue = false; };
        Exception? error = null;
        double[] measuredRates = [];
        bool keyboardFocus = false, keyboardFocusRetained = false, duplicateRejected = false;
        if (plan.Automated) window.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (plan.Lifecycle is { } lifecycle)
                {
                    if (plan.Protection is { } test)
                        await window.RunContinuousProgramAsync(test, lifecycle, output, () => tape, Connection(), Click);
                    else if (plan.Acquisition is { } script)
                        await window.RunNewAcquisitionAsync(script, lifecycle, output, () => tape, Connection(), Click, archives);
                    else await window.RunProductionStandbyAsync(plan.StandbyCase, lifecycle, output, () => tape, Connection(), Click);
                    return;
                }
                Click(Connection());
                window.LinkDetails.IsExpanded = true;
                if (plan.StrictCase != "")
                {
                    await RunStrictRegression(plan.StrictCase, window, tape, Click, Until, Require, CheckProtected);
                    return;
                }
                await Until(() => window.lastVerified && window.signal.ProgramHeld);
                CheckProtected();
                await Until(() => window.DecodedCount.Label == text["DiagnosticSessionDecoded"] &&
                    window.DiagnosticFrameCounts.Text.Contains(text["DiagnosticEpochStrict"], StringComparison.Ordinal));
                if (plan.Fault == "decoder")
                {
                    int pid = window.current!.PendingProcesses.Keys.Single();
                    using var ffmpeg = Process.GetProcessById(pid);
                    Require(Path.GetFullPath(ffmpeg.MainModule!.FileName).Equals(Path.GetFullPath(plan.Ffmpeg),
                        StringComparison.OrdinalIgnoreCase), "Fault injection must target this run's FFmpeg.");
                    ffmpeg.Kill();
                    await Until(() => window.receiver is null);
                    Require(tape.Closed && tape.Subscriptions == 1 && window.adaptiveCopies == 0, "Decoder exit leaked recovery.");
                    CheckProtected();
                    return;
                }
                if (plan.TransitionCase == "terminal")
                {
                    await Until(() => window.receiver is null);
                    Require(window.passiveOwnerStop == ReceiverStopReason.TerminalFailure &&
                        window.passiveShadow is { } terminal && window.PassiveAction(terminal) == "PassiveRetry",
                        "Confirmed terminal fault did not project Retry.");
                    Require(tape.Closed && !tape.Exhausted && tape.Subscriptions == 1, "Terminal control leaked the replay.");
                    CheckProtected();
                    return;
                }
                if (plan.TransitionCase == "expiry")
                {
                    await Until(() => window.current?.Retirement?.Reason == "retention_expired");
                    CheckProtected();
                    Require(window.bitmap is null && window.AdaptiveSourceImage.Source is null &&
                        !window.GogglesCameraReturnButton.IsEnabled && !window.SubscriptionProbeButton.IsEnabled,
                        "Retired decoder left an image or enabled renewal");
                    Click(Connection());
                    await Until(() => window.receiver is null);
                    CheckInactiveDiagnostics();
                    Require(tape.Closed && tape.Subscriptions == 1 && window.adaptiveCopies == 0, "Expiry sent or displayed video");
                    return;
                }
                if (plan.CancelOnHold)
                {
                    await Until(() => window.current?.DecoderGeneration == 0 && window.bitmap is null);
                    Require(window.Integrated?.CanRenewSubscription == true, "Cancellation must start while the decoder is retained.");
                    Click(Connection());
                    await Until(() => window.receiver is null);
                    Require(tape.Closed && tape.Subscriptions == 1 && window.adaptiveCopies == 0 &&
                        window.outputHost is null && window.programPresented == 0, "Cancelled hold leaked resources or output.");
                    return;
                }
                if (window.IsAssisted)
                {
                    await Until(() => (plan.Fault != "" || tape.Elapsed >= tape.RenewalAt - 5.72) &&
                        window.passiveAssisted is { } s && window.PassiveAction(s) == "PassiveRecover");
                    if (plan.Keyboard)
                    {
                        window.Activate();
                        window.PassiveConnectionButton.Focus();
                        window.PassiveConnectionButton.MoveFocus(new(System.Windows.Input.FocusNavigationDirection.Next));
                        keyboardFocus = window.MoveFocusBackToRecovery();
                    }
                    var original = window.passiveAssisted!;
                    if (original.Facts.Held)
                    {
                        Require(window.ConnectionState.Text == text["DecoderRetained"] &&
                            window.Generation.Text.Contains(text["DecoderRetained"], StringComparison.Ordinal) &&
                            window.DiagnosticFrameCounts.Text.Contains(text["DiagnosticNoCurrentEpoch"], StringComparison.Ordinal),
                            "WPF mislabeled the retained decoder or showed counters for an old epoch.");
                    }
                    Click(window.PassiveConnectionButton);
                    if (window.passiveAssisted?.Consent is not null)
                        Require(Equals(window.PassiveConnectionButton.Content, text["PassiveCancelRecovery"]),
                            "WPF did not project cancellation after consent.");
                    if (plan.Keyboard)
                        keyboardFocusRetained = ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, window.PassiveConnectionButton);
                    var present = window.passiveAssisted!;
                    var duplicate = RecoveryCore.Step(present, new Operator(present.At, OperatorKind.Assist,
                        original.Facts.Scope, original.Facts.Revision));
                    duplicateRejected = duplicate.Effect is null && duplicate.Reason is Reason.Duplicate or Reason.Obsolete;
                    Require(duplicateRejected, "Duplicate gesture obtained a second operator effect.");
                    if (plan.Fault == "wait-cancel")
                    {
                        Require(window.passiveAssisted?.Consent is not null, "Cancellation must revoke active episode consent.");
                        Click(window.PassiveConnectionButton);
                    }
                    if (plan.Fault == "rx-wait")
                    {
                        tape.ReleaseSpontaneousRx(video: true);
                        await Until(() => tape.InjectedRx == 1 && window.passiveAssisted?.Consent is null);
                        await window.StopAsync(StudioStopOrigin.Button);
                    }
                    if (plan.Fault != "" && plan.Fault != "wait-cancel" && plan.Fault != "rx-wait")
                    {
                        if (plan.Fault is "uncertain" or "usb" or "cancel-commit")
                            await Until(() => window.receiver is null);
                        else
                            await Until(() => window.receiver is null || window.subscriptionProbe?.ObserveRecovery().Phase ==
                                SubscriptionRecovery.ObservationPhase.Finished && (plan.Fault != "rx-before" || tape.InjectedRx == 1));
                        if (window.receiver is not null) await window.StopAsync(StudioStopOrigin.Button);
                    }
                    if (plan.Fault != "")
                    {
                        await Until(() => window.receiver is null);
                        Require(tape.Closed && tape.Subscriptions == 1 && window.adaptiveCopies == 0,
                            "Race control renewed, displayed experimental video or left the replay open.");
                        CheckProtected();
                        return;
                    }
                }
                else
                {
                await Until(() => tape.Elapsed >= tape.RenewalAt - 10 && window.GogglesCameraReturnButton.IsEnabled);
                Require(window.current?.DecoderGeneration == 0 && window.bitmap is null, "Stale strict Source survived the outage.");
                Require(window.diagnosticEpoch is null && window.ingressWindows.Annex is null,
                    "Image or assembly window remained current through the acquisition gap.");
                Click(window.PassiveConnectionButton);
                Require(!window.SubscriptionProbeButton.IsEnabled && tape.Subscriptions == 1,
                    "Passive preview committed consent or sent a renewal.");
                Click(window.GogglesCameraReturnButton);
                await Until(() => tape.Elapsed >= tape.RenewalAt - 0.50 && window.SubscriptionProbeButton.IsEnabled);
                    Click(window.SubscriptionProbeButton);
                }
                await Until(() => window.adaptiveCopies > 0);
                await Until(() => window.diagnosticAdaptive);
                Require(window.ConnectionState.Text == text["DiagnosticAdaptiveSource"] && window.bitmap is null &&
                    window.Integrated?.Read().Reference == ReferenceConfidence.CompatibleUnverified &&
                    window.FooterNote.Text == text["AdaptiveUnverified"] &&
                    window.Raster.Value == "1440 × 1080", "Adaptive route was shown with strict diagnostics.");
                await Until(() => window.Generation.Text.Contains(text["DecoderAdaptive"], StringComparison.Ordinal) &&
                    window.DiagnosticFrameCounts.Text.Contains(text["DiagnosticEpochAdaptive"], StringComparison.Ordinal));
                Require(window.DecodedCount.Label == text["DiagnosticSessionDecoded"] &&
                    window.DiagnosticFrameCounts.Text.Contains(text["DiagnosticTotalStrict"], StringComparison.Ordinal) &&
                    window.DiagnosticFrameCounts.Text.Contains(text["DiagnosticTotalAdaptive"], StringComparison.Ordinal),
                    "WPF switched session totals to current-epoch counters.");
                if (plan.TransitionCase == "adaptive-only")
                {
                    await Until(() => window.diagnosticAdaptive && window.Bitrate.Availability == MetricAvailability.Current &&
                        window.Fps.Availability == MetricAvailability.Current);
                    Require(window.ingressWindows.Rx.Current?.FirstMbPerSecond > 0 && window.ingressWindows.Rx.Current?.SecondMbPerSecond > 0 &&
                        window.ingressWindows.Annex > 0, "Ingress metrics depend on a strict bitmap.");
                    var paired = window.ingressWindows.Rx.Current!.Value;
                    Require(paired.FirstBytes >= paired.SecondBytes, "RX and video payload used different bounds.");
                    measuredRates = [paired.FirstMbPerSecond, paired.SecondMbPerSecond, window.ingressWindows.Annex!.Value];
                }
                CheckProtected();
                if (plan.TransitionCase == "positive")
                {
                    await Until(() => window.lastVerified && window.integratedPresented is { Generation.Decoder: 2 });
                    await Until(() => !window.diagnosticAdaptive);
                    CheckProtected();
                    var active = (CompatibilityEngine)window.receiver!;
                    Require(window.AdaptiveSourceImage.Source is null && !window.AdaptivePane.IsVisible && window.bitmap is not null,
                        "Adaptive bitmap survives the strict transition");
                    Require(window.oldAdaptiveStamp is not null, "No captured Decoder 1 stamp for the late test");
                    active.ExperimentalFrames.Publish(new DecodedFrame(1, long.MaxValue, active.Elapsed, 1, 1, 4,
                        FramePixelFormat.Bgra32, null, FrameIntegrity.CompatibilityUnverified, new byte[4])
                    { DecoderGeneration = 1, IntegratedStamp = window.oldAdaptiveStamp });
                    await Until(() => window.staleProbeRejected == 1 && window.passiveLateRejected == 1);
                    Require(window.AdaptiveSourceImage.Source is null && !window.AdaptivePane.IsVisible,
                        "The injected stale Decoder 1 frame reached Source");
                }
                await Until(() => window.receiver is null);
                CheckInactiveDiagnostics();
                Require(tape.Closed && tape.Subscriptions == 2 &&
                    (plan.TransitionCase is not ("positive" or "adaptive-only") || tape.Exhausted), "Replay was incomplete or renewed more than once.");
                Require(plan.TransitionCase == "positive" ? window.secondDecoderHashes > 0 : window.secondDecoderHashes == 0,
                    "Unexpected strict transition in a negative control");
                Require(window.signal.ProgramHeld && window.programPresented == 0 && !window.ResumeProgramButton.IsEnabled &&
                    window.outputHost is null, "Program or output escaped the lab.");
                Require(plan.Adaptive ? window.adaptiveCopies > 0 : window.adaptiveCopies == 0, "Unexpected experimental display count.");
            }
            catch (Exception failure) { error = failure; }
            finally
            {
                if (!window.closing && !closed.Task.IsCompleted) window.Close();
                await closed.Task;
            }
        }, DispatcherPriority.Background);
        window.Show();
        Dispatcher.PushFrame(loop);
        GC.KeepAlive(pinned);
        app.Shutdown();
        window.SavePassiveTrace(output);
        window.SaveProductionClosure(output);
        if (window.continuousProgramLab) window.SaveContinuousProgram(output);
        File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new
        {
            plan.Adaptive, plan.Automated, plan.CancelOnHold, SessionId = tape?.SessionId, Subscriptions = tape?.Subscriptions,
            Rx = tape?.Rx, Ack = tape?.Ack,
            RenewalSlip = tape?.RenewalSlip, Exhausted = tape?.Exhausted, Closed = tape?.Closed, Program = window.programPresented,
            EpochMetrics = window.diagnosticEpochs, MetricsOmitted = window.diagnosticOmitted,
            SessionMetrics = window.diagnosticFinalCounts, MeasuredRates = measuredRates,
            ExperimentalSource = window.adaptiveCopies, window.secondDecoderHashes, window.staleProbeRejected, plan.TransitionCase, Window = window.connectionWindowId,
            PassiveLateRejected = window.passiveLateRejected, PassiveEnd = window.passiveShadow?.Facts.Terminal?.ToString(),
            PassiveOwnerStop = window.passiveOwnerStop?.ToString(), PassiveTraceOmitted = window.passiveTraceOmitted,
            PassiveButton = window.passiveShadow is { } finalState ? window.PassiveAction(finalState) : null,
            PassiveFocus = System.Windows.Input.KeyboardNavigation.GetIsTabStop(window.PassiveConnectionButton),
            PassiveName = System.Windows.Automation.AutomationProperties.GetName(window.PassiveConnectionButton),
            plan.RecoveryPolicy, plan.Fault, plan.RelativeRenewal, InjectedRx = tape?.InjectedRx,
            keyboardFocus, keyboardFocusRetained, duplicateRejected,
            Error = error?.ToString()
        }));
        if (error is not null) throw new InvalidOperationException("07B replay failed.", error);
        return 0;

        void CheckInactiveDiagnostics()
        {
            Require(!window.diagnosticAdaptive && window.diagnosticEpoch is null &&
                window.ingressWindows.Annex is null && window.Raster.Availability != MetricAvailability.Current,
                "Closed or retired route retained current image diagnostics.");
        }
        void CheckProtected()
        {
            Require(window.signal.ProgramHeld && window.signal.ManualProgramMode == OutputMode.Black &&
                window.programPresented == 0 && !window.ResumeProgramButton.IsEnabled &&
                !window.OutputTab.IsEnabled && window.outputHost is null, "The experimental lab exposed Program or output");
        }
        static void Click(Button button)
        {
            Require(button.IsEnabled && button.IsVisible, $"Unavailable WPF button: {button.Name}");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static async Task Until(Func<bool> predicate)
        {
            var watch = Stopwatch.StartNew();
            while (!predicate() && watch.Elapsed.TotalSeconds < 52) await Task.Delay(20);
            Require(predicate(), "07B condition timed out.");
        }
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

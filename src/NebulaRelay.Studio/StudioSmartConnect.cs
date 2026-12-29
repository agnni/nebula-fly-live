using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private readonly SignalFreshness signal = new();
    private DecoderRetirement? handledRetirement;
    private ImageFreshness? loggedFreshness;
    private bool signalStopped;
    private TimeSpan? operatorOnAt;
    private SubscriptionRecovery? subscriptionProbe;
    private (SubscriptionRecovery.Block Goggles, SubscriptionRecovery.Block Renewal, bool ConfirmEnabled, bool RenewEnabled)? lastR1Activation;

    private void SynchronizeR1Protection(SubscriptionRecovery? probe) =>
        probe?.SetProgramBlack(signal.ProgramHeld && signal.ManualProgramMode == OutputMode.Black);
    private bool smartAssistOpened;
    private SmartConnectionSnapshot? lastSmartSnapshot;

    private bool SmartConnect => preferences.Engine is StudioEngine.Native or StudioEngine.Native80;

    private void BeginSignal()
    {
        signal.Begin();
        integratedPresented = null;
        if (options.IntegratedNative) signal.ProtectProgram(continuousProgramLab ? SelectedProgramProtection : OutputMode.Black);
        handledRetirement = null;
        loggedFreshness = null;
        signalStopped = false;
        operatorOnAt = null;
        smartAssistOpened = false;
        lastSmartSnapshot = null;
    }

    private void UpdateSignal(TimeSpan now, SessionView view)
    {
        if (view.Retirement is { } retirement && handledRetirement != retirement)
        {
            handledRetirement = retirement;
            InvalidateSignal(retirement.At, retirement.Reason, retirement: retirement.Frame);
        }
        if (integratedPresented is not null && Integrated is { } integrated &&
            !integrated.Accepts(integratedPresented))
            InvalidateSignal(now, "integrated_generation_closed");
        if (signal.HasExpired(now))
        {
            bool inputStale = !SignalFreshness.Recent(view.VideoAt, now, SignalFreshness.ExpireAfter);
            InvalidateSignal(now, inputStale ? "video_expired" : "presentation_expired", expired: true);
        }
    }

    private void InvalidateSignal(TimeSpan at, string reason, bool expired = false, OutputFrameId? retirement = null)
    {
        if(Internal18 && reason!="attempt_ended" && !stopping && !closing)
        {
            Interrupt17(reason);
            return;
        }
        signal.Invalidate(at, expired, retirement);
        if (continuousProgramLab)
        {
            signal.ProtectProgram(SelectedProgramProtection);
            SynchronizeR1Protection(subscriptionProbe);
            TrackProgram(reason, SelectedProgramProtection, SafeProgramRaster);
            UpdateContinuousProtection();
        }
        integratedPresented = null;
        nativeJournal?.Write("studio_signal_invalidated", reason, a: at.Ticks, b: retirement?.Session ?? signal.Last?.Session,
            c: retirement?.Decoder ?? signal.Last?.Decoder, d: signal.Last?.Sequence);
        outputHost?.ProtectProgram(signal.ProgramHeld, signal.ManualProgramMode);
        if (bitmap is not null) ClearVideo();
    }

    private void StopSignal(TimeSpan now)
    {
        if (!SmartConnect || signalStopped) return;
        signalStopped = true;
        EndAssist("attempt_ended", now);
        if (signal.Last is not null) InvalidateSignal(now, "attempt_ended");
    }

    private bool CanStartAssist(TimeSpan now, NativeProgress? sync, SessionView? view) =>
        (options.Capture is null || options.SmartConnectionExperimental) && SignalFreshness.OfferAssist(view?.Confirmed == true,
            sync is { Stage: NativeSyncStage.RandomAccess } ? sync.At : null, view?.VideoAt, now, options.NativeSyncNotice);

    private SmartConnectionSnapshot ReadSmartConnection(IReceiverSession? active, SessionView? view, TimeSpan now)
    {
        bool playing = active is not null;
        var progress = view?.Sync;
        bool hasAccess = playing && view is { DecoderGeneration: > 0 } &&
            progress?.Stage is NativeSyncStage.FirstFrame or NativeSyncStage.Streaming;
        bool presentedGeneration = hasAccess && signal.Last is { } frame && frame.Session == view!.Generation &&
            frame.Decoder == view.DecoderGeneration;
        var image = playing ? signal.At(now) : ImageFreshness.Waiting;
        var observed = presentedGeneration && image is ImageFreshness.Fresh or ImageFreshness.Delayed
            ? ConnectionContinuity.Observed : ConnectionContinuity.Unknown;
        var output = outputHost is { Control.Active: not null } host ? host.PresentedMode : null;
        return new(playing, stopping || closing, options.Capture is not null, available,
            playing && view?.Confirmed == true, playing && SignalFreshness.Recent(view?.VideoRxAt, now, SignalFreshness.ExpireAfter),
            hasAccess, image, observed, signal.ProgramHeld, output, view?.State, progress?.Stage,
            playing && CanStartAssist(now, progress, view), smartAssistOpened || signal.Assist != LiveViewAssist.None,
            progress is { Stage: NativeSyncStage.RandomAccess } && now - progress.At >= options.NativeSyncNotice,
            playing && signal.Last is not null, closingNote);
    }

    private SmartConnectionView RefreshSmartConnectionControl(IReceiverSession? active, SessionView? view, TimeSpan now)
    {
        var snapshot = ReadSmartConnection(active, view, now);
        var presentation = StudioConnection.Smart(snapshot);
        SmartConnectionHint.Visibility = Visibility.Visible;
        string hint = text[presentation.Hint];
        if (SmartConnectionHint.Text != hint)
        {
            SmartConnectionHint.Text = hint;
            FrameworkElementAutomationPeer.FromElement(SmartConnectionHint)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        string actionLabel = text[presentation.Button.Label];
        if (AutomationProperties.GetName(ConnectButton) != actionLabel)
            AutomationProperties.SetName(ConnectButton, actionLabel);
        if (AutomationProperties.GetHelpText(ConnectButton) != hint)
            AutomationProperties.SetHelpText(ConnectButton, hint);
        SmartCancelButton.Visibility = presentation.CanCancel ? Visibility.Visible : Visibility.Collapsed;
        if (presentation.CanCancel && ReferenceEquals(Keyboard.FocusedElement, ConnectButton) && !presentation.Button.Enabled)
            SmartCancelButton.Focus();

        if (lastSmartSnapshot != snapshot)
        {
            nativeJournal?.Write("studio_smart_connection", $"{presentation.State}|{presentation.Button.Label}|{snapshot.Continuity}|" +
                $"{snapshot.Freshness}|{snapshot.EffectiveOutput}", a: snapshot.Confirmed ? 1 : 0,
                b: snapshot.VideoRx ? 1 : 0, c: snapshot.Access ? 1 : 0, d: snapshot.ProgramProtected ? 1 : 0);
            lastSmartSnapshot = snapshot;
        }
        return presentation;
    }

    private void OpenSmartConnectionAssist()
    {
        smartAssistOpened = true;
        nativeJournal?.Write("studio_smart_assist_opened", "offline");
        Refresh();
        LiveViewMarkButton.Focus();
    }

    private async void CancelSmartConnection(object sender, RoutedEventArgs args)
    {
        if (!options.SmartConnectionExperimental ||
            !StudioConnection.Smart(ReadSmartConnection(receiver, current, receiver?.Elapsed ?? TimeSpan.Zero)).CanCancel) return;
        nativeJournal?.Write("studio_button", $"Stop|{text["SmartCancel"]}");
        await StopAsync(StudioStopOrigin.Button);
    }

    private void MarkLiveView(object sender, RoutedEventArgs args)
    {
        if (!SmartConnect || receiver is not { } active || stopping || closing) return;
        var now = active.Elapsed;
        if (signal.Assist == LiveViewAssist.OffMarked)
        {
            signal.MarkOn();
            operatorOnAt = now;
            subscriptionProbe?.Mark(true);
            nativeJournal?.Write("studio_liveview_mark", "on", a: now.Ticks, b: current?.Generation);
        }
        else if (signal.Assist == LiveViewAssist.None && CanStartAssist(now, current?.Sync, current))
        {
            signal.MarkOff();
            subscriptionProbe?.Mark(false);
            InvalidateSignal(now, "assisted_liveview_off");
            nativeJournal?.Write("studio_liveview_mark", "off", a: now.Ticks, b: current?.Generation);
        }
        Refresh();
    }

    private void MarkProtocol(object sender, RoutedEventArgs args)
    {
        if (nativeJournal is not { EvidenceDirectory: not null } journal || receiver is not { } active ||
            stopping || closing || sender is not FrameworkElement { Tag: string mark }) return;
        var now = active.Elapsed;
        operatorOnAt = mark == "on" ? now : null;
        subscriptionProbe?.Mark(mark == "on");
        journal.Write("studio_operator_mark", mark, a: now.Ticks, b: current?.Generation, c: current?.DecoderGeneration);
        Refresh();
    }

    private bool CanConfirmGogglesCamera(SessionView? view) =>
        receiver is not null && !stopping && !closing && view is { Confirmed: true, DecoderGeneration: 0 } &&
        signal.ManualProgramMode == OutputMode.Black && subscriptionProbe?.CanConfirmGogglesCamera == true;

    private void ConfirmGogglesCamera(object sender, RoutedEventArgs args)
    {
        if (IsAssisted) return;
        bool accepted = CanConfirmGogglesCamera(current) && subscriptionProbe?.ConfirmGogglesCamera() == true;
        ObserveManualAuthority("ConfirmGoggles", accepted);
        Refresh();
    }

    private bool CanProbe(SessionView? view) => receiver is not null && !stopping && !closing && preferences.Engine == StudioEngine.Native &&
        preferences.Workspace == Workspace.Engineering && view is { Confirmed: true, DecoderGeneration: 0 } &&
        subscriptionProbe?.Available == true;

    private void RunSubscriptionProbe(object sender, RoutedEventArgs args)
    {
        if (IsAssisted) return;
        if (!CanProbe(current) || receiver is not { } active || subscriptionProbe?.Request() != true)
        {
            ObserveManualAuthority("RequestR1", false);
            return;
        }
        ObserveManualAuthority("RequestR1", true);
        if (!options.IntegratedR1) InvalidateSignal(active.Elapsed, "subscription_probe_requested");
        Refresh();
    }

    private void EndAssist(string reason, TimeSpan now)
    {
        smartAssistOpened = false;
        if (signal.Assist == LiveViewAssist.None) return;
        signal.EndAssist();
        nativeJournal?.Write("studio_liveview_assist_ended", reason, a: now.Ticks, b: signal.Last?.Session,
            c: signal.Last?.Decoder, d: signal.Last?.Sequence);
    }

    private void ResumeProgram(object sender, RoutedEventArgs args)
    {
        if (Internal18) { Intent17(true); return; }
        if (SourceOnly || ProtectedPhysical08 || receiver is PersistentReceiver || options.RecoveryLab && !InternalProgramAuthorization || receiver is not { } active ||
            current is not { } view || stopping || closing || !SmartConnect) return;
        var now = active.Elapsed;
        UpdateSignal(now, view);
        var integrated = Integrated;
        using var publication = integrated?.EnterPublication(integratedPresented);
        if ((integrated is null || publication is not null) &&
            (!options.ManualProgramProtection || CurrentVideoReady(view, now)) &&
            signal.Resume(active.Elapsed, options.ManualProgramProtection))
        {
            SynchronizeR1Protection(subscriptionProbe);
            if (continuousProgramLab) TrackProgram("operator_resume", OutputMode.Live, lastPlan?.Output ?? SafeProgramRaster);
            nativeJournal?.Write("studio_program_resumed", "operator", a: now.Ticks, b: signal.Last?.Session,
                c: signal.Last?.Decoder, d: signal.Last?.Sequence);
            outputHost?.ProtectProgram(signal.ProgramHeld, signal.ManualProgramMode);
            ApplyFraming();
        }
        Refresh();
    }

    private void RefreshSmartConnect(SessionView? view, TimeSpan now, ImageFreshness image)
    {
        bool live = SmartConnect && receiver is not null && !stopping;
        if (!SourceOnly && !SmartConnect && outputHost?.Control.Active is null) signal.ReleaseProtection();
        outputHost?.ProtectProgram(signal.ProgramHeld, signal.ManualProgramMode);
        bool showAssist = !SourceOnly && live && (signal.Assist != LiveViewAssist.None ||
            (!options.SmartConnectionExperimental || smartAssistOpened) && CanStartAssist(now, view?.Sync, view));
        LiveViewAssistPanel.Visibility = productionPhase == ProductionPhase.Disabled && showAssist
            ? Visibility.Visible : Visibility.Collapsed;
        if (showAssist)
        {
            LiveViewAssistText.Text = text[signal.Assist switch
            {
                LiveViewAssist.OffMarked => options.SmartConnectionExperimental ? "SmartReplayMarkOn" : "LiveViewAssistOn",
                LiveViewAssist.OnMarked => options.SmartConnectionExperimental ? "SmartReplayWait" : "LiveViewAssistWaiting",
                _ => options.SmartConnectionExperimental ? "SmartReplayMarkOff" : "LiveViewAssistOff"
            }];
            LiveViewMarkButton.Content = text[signal.Assist == LiveViewAssist.OffMarked ? "MarkLiveViewOn" : "MarkLiveViewOff"];
            LiveViewMarkButton.Visibility = signal.Assist == LiveViewAssist.OnMarked ? Visibility.Collapsed : Visibility.Visible;
        }
        ResumeProgramButton.Visibility = signal.ProgramHeld ? Visibility.Visible : Visibility.Collapsed;
        ResumeProgramButton.IsEnabled = !ProtectedPhysical08 && receiver is not PersistentReceiver && (!options.RecoveryLab || InternalProgramAuthorization) && live && (!options.ManualProgramProtection || CurrentVideoReady(view, now)) &&
            signal.CanResume(now, options.ManualProgramProtection) &&
            (Integrated is not { } integrated || integrated.Accepts(integratedPresented));
        bool diagnostic = receiver is not null && !stopping && preferences.Engine.NativeRaster();
        ProtocolMarks.Visibility = diagnostic && preferences.Workspace == Workspace.Engineering && nativeJournal?.EvidenceDirectory is not null
            ? Visibility.Visible : Visibility.Collapsed;
        SubscriptionProbeButton.Visibility = !IsAssisted && diagnostic && subscriptionProbe is not null ? Visibility.Visible : Visibility.Collapsed;
        SubscriptionProbeButton.IsEnabled = CanProbe(view);
        GogglesCameraReturnButton.Visibility = !IsAssisted && diagnostic && options.IntegratedR1 ? Visibility.Visible : Visibility.Collapsed;
        GogglesCameraReturnButton.IsEnabled = CanConfirmGogglesCamera(view);
        R1Status.Visibility = diagnostic && options.IntegratedR1 &&
            (subscriptionProbe?.CanConfirmGogglesCamera == true || subscriptionProbe?.DisplayState != "R1Interrupted")
            ? Visibility.Visible : Visibility.Collapsed;
        if (subscriptionProbe is { IsIntegrated: true } integratedProbe)
        {
            var activation = (Goggles: integratedProbe.GogglesBlock(), Renewal: integratedProbe.RenewalBlock(),
                ConfirmEnabled: GogglesCameraReturnButton.IsEnabled, RenewEnabled: SubscriptionProbeButton.IsEnabled);
            if (lastR1Activation != activation)
            {
                lastR1Activation = activation;
                nativeJournal?.Write("studio_r1_activation", $"{activation.Goggles}|{activation.Renewal}",
                    a: activation.ConfirmEnabled ? 1 : 0, b: activation.RenewEnabled ? 1 : 0,
                    c: signal.ManualProgramMode == OutputMode.Black ? 1 : 0);
            }
            string status = text[integratedProbe.DisplayState];
            if (R1Status.Text != status) R1Status.Text = status;
        }
        if (subscriptionProbe is { } probe)
            SubscriptionProbeButton.Content = text[probe.Mode == SubscriptionRecoveryMode.Repeat ? "SubscriptionProbe" : "PassiveProbe"];
        SignalDetails.Visibility = diagnostic ? Visibility.Visible : Visibility.Collapsed;
        if (diagnostic && LinkDetails.IsVisible && LinkDetails.IsExpanded && view is not null)
        {
            string Status(TimeSpan? at) => text[SignalFreshness.Recent(at, now, SignalFreshness.ExpireAfter) ? "SignalRecent" : "SignalNone"];
            string video = SignalFreshness.Recent(view.VideoAt, now, SignalFreshness.ExpireAfter)
                ? text[view.Sync?.Stage == NativeSyncStage.RandomAccess ? "SignalVideoWaitingIdr" : "SignalRecent"]
                : text[view.VideoAt.HasValue ? "SignalVideoInterrupted" : "SignalNone"];
            string returned = operatorOnAt is { } mark
                ? $"\n{text["SignalAfterOn"]} · RX {text[view.RxAt > mark ? "SignalObserved" : "SignalNone"]}, " +
                  $"{text["SignalVideo"]} {text[view.VideoAt > mark ? "SignalObserved" : "SignalNone"]}" : "";
            string presentation = SmartConnect ? text[image switch
            {
                ImageFreshness.Fresh => "SignalRecent", ImageFreshness.Delayed => "ImageDelayed",
                ImageFreshness.Expired => "ImageExpired", _ => "SignalNone"
            }] : Status(view.PresentationAt);
            SignalDetails.Text = $"RX · {Status(view.RxAt)}\n" +
                $"{text["SignalVideoDatagrams"]} · {Status(view.VideoRxAt)}\n" +
                $"{text["SignalVideo"]} · {video}\n" +
                $"{text["SignalDecode"]} · {Status(view.DecodeAt)}\n" +
                $"{text["SignalPresentation"]} · {presentation}{returned}";
            if (options.SmartConnectionExperimental && lastSmartSnapshot is { } snapshot)
                SignalDetails.Text += $"\n{text["SmartAccess"]} · {text[snapshot.Access ? "Confirmed" : "NotConfirmed"]}\n" +
                    $"{text["SmartContinuity"]} · {text[snapshot.Continuity == ConnectionContinuity.Observed ? "SignalObserved" : "SmartUnknown"]}";
        }
        if (live && loggedFreshness != image)
        {
            loggedFreshness = image;
            nativeJournal?.Write("studio_signal_state", image.ToString(), a: now.Ticks,
                b: signal.Last?.Session, c: signal.Last?.Decoder, d: signal.Last?.Sequence);
        }
        RefreshManualProgramControls(view, now, live);
        UpdateSignalOverlays();
    }

    private void UpdateSignalOverlays()
    {
        bool clean = fullscreenMonitor is not null;
        bool persistentPicture = Strategic && receiver is PersistentReceiver persistent && HasPersistentSource(persistent.Read());
        WaitOverlay.Visibility = clean || bitmap is not null || persistentPicture ? Visibility.Collapsed : Visibility.Visible;
        ProgramWait.Text = text[signal.ProgramHeld ? "ProgramProtected" : "AwaitSource"];
        bool standby = preferences.Output.Fallback == OutputFallback.Standby;
        ProgramWait.Visibility = !clean && signal.ManualProgramMode is null &&
            (signal.ProgramHeld ? standby : bitmap is null) ? Visibility.Visible : Visibility.Collapsed;
    }
}

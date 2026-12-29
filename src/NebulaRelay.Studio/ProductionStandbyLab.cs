using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaRelay.Output;
using NebulaRelay.Receiver;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private async Task RunProductionStandbyAsync(string scenario, LifecyclePlan plan, string output,
        Func<EvidenceReplay> replay, Button connection, Action<Button> click)
    {
        var host = outputHost ?? throw new InvalidOperationException("Missing simulated consumer.");
        var surface = host.Surface;
        var destination = host.Control.Active;
        preferences = preferences with { Framing = new(FramingMode.Fit, ProductionFormat.SixteenNine) };
        var framing = preferences.Framing;
        LoadFraming();
        if (scenario == "Y-hide")
        {
            SelectOperatorTab(OperatorTab.Settings);
            Require(RecoveryCountdownToggle.IsVisible && RecoveryCountdownToggle.IsChecked == true,
                "Countdown setting did not initialize enabled.");
            RecoveryCountdownToggle.IsChecked = false;
            RecoveryCountdownToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            SavePreferences();
            Require(!StudioPreferences.Load(options.PreferencesPath, text.Culture).ShowRecoveryCountdown,
                "Countdown preference did not round-trip.");
            SelectOperatorTab(OperatorTab.Connection);
        }
        var samples = new List<object>();
        var processIds = new HashSet<int>();
        using var studio = Process.GetCurrentProcess();
        CompatibilityEngine? oldEngine = null;
        EvidenceReplay? firstReplay = null;
        PublicationStamp? oldStamp = null;
        string? failure = null;
        try
        {
            Sample("ready", pixels: true);
            if (scenario != "G")
            {
                click(connection);
                await Until(() => lastVerified && integratedPresented.HasValue && uxView == ReceptionView.Strict,
                    "initial strict image and projection");
                oldEngine = (CompatibilityEngine)receiver!;
                firstReplay = replay();
                oldStamp = integratedPresented;
                Sample("initial_strict", pixels: true);
                if (scenario == "A")
                {
                    long start = Stopwatch.GetTimestamp();
                    long initialCopies = sourcePresented;
                    while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(3))
                    {
                        CheckSafety();
                        Require(lastVerified && bitmap is not null && integratedPresented?.Generation == oldStamp?.Generation,
                            "A lost strict Source before the stable window completed.");
                        await Task.Delay(20);
                    }
                    Require(sourcePresented > initialCopies, "A had no advancing presentations in the stable window.");
                    Sample("stable_strict", pixels: true);
                }
                if (scenario is not ("A" or "H" or "J" or "L" or "O"))
                {
                    await Until(() => passiveAssisted?.Facts.Held == true, "retention");
                    Require(bitmap is null && AdaptiveSourceImage.Source is null, "Source survived invalidation.");
                    await Until(() => uxView == ReceptionView.Retained, "retention projection");
                    var reading = ObserveRecoveryCountdown();
                    Require(reading.Active && reading.Deadline is { } limit && reading.RemainingSeconds is > 0 and < 35 &&
                        Math.Abs(reading.RemainingSeconds.Value - (limit - reading.Tick) / (double)reading.Frequency) < 0.000001,
                        "Countdown did not use the retained decoder deadline.");
                    Require(RecoveryCountdown.IsVisible == (scenario != "Y-hide") &&
                        (scenario == "Y-hide" || displayedCountdown == CountdownSeconds(ReceptionView.Retained, reading, true) ||
                         displayedCountdown == CountdownSeconds(ReceptionView.Retained, reading, true) + 1),
                        "Countdown visibility or remaining seconds diverged from the authority.");
                    Sample("retained", pixels: scenario == "B");
                    if (scenario == "Y-hide") Require(countdownUpdates == 0, "Disabled countdown updated.");
                }
                switch (scenario)
                {
                    case "C":
                        await Until(CanRecover, "contextual eligibility");
                        Require(!ObserveRecoveryCountdown().Consent, "Consent appeared without a click.");
                        Sample("waiting_for_consent");
                        break;
                    case "X-retire":
                        await Until(() => current?.Retirement?.Reason == "video_before_renewal" &&
                            current.PendingProcesses.IsEmpty && uxView == ReceptionView.WaitingAccess,
                            "preventive retirement without waiting for the deadline");
                        Require(!ObserveRecoveryCountdown().Active && !ObserveRecoveryCountdown().Expired &&
                            !RecoveryCountdown.IsVisible && replay().Subscriptions == 1,
                            "Early retirement retained a countdown or transmitted.");
                        Sample("retired_before_deadline");
                        break;
                    case "P-expiry":
                        await Until(() => replay().Elapsed >= plan.LastRecordedVcl + 30.25 && CanRecover(), "late consent eligibility");
                        click(connection);
                        Require(ObserveRecoveryCountdown().Consent && !RecoveryCountdown.IsVisible,
                            "Late consent did not replace the countdown.");
                        Sample("consent_near_deadline");
                        await Until(() => current?.Retirement?.Reason == "retention_expired" &&
                            current.PendingProcesses.IsEmpty && uxView == ReceptionView.Expired, "expiry during consent");
                        Require(!RecoveryCountdown.IsVisible && replay().Subscriptions == 1 && productionPhase == ProductionPhase.Ready,
                            "Expiry was confused with Standby, a valid countdown or a renewal.");
                        Sample("expired_during_recovery");
                        break;
                    case "D-request":
                    case "D-commit":
                    case "Q-terminal":
                    case "E":
                    case "I":
                    case "K":
                        await Until(() => replay().Elapsed >= plan.TxAt!.Value - 5.55 && CanRecover(), "R1 eligibility");
                        if (scenario == "D-request")
                        {
                            subscriptionProbe!.OfflineBeforeCommit = probe => Dispatcher.Invoke(() =>
                            {
                                Require(probe.ObserveRecovery().Phase == SubscriptionRecovery.ObservationPhase.Requested,
                                    "The precommit control did not reach Requested.");
                                Sample("r1_requested");
                                click(StandbyEnter);
                            });
                        }
                        click(connection);
                        Require(ObserveRecoveryCountdown().Consent, "The Assisted action did not record consent.");
                        Require(!RecoveryCountdown.IsVisible && uxView == ReceptionView.Consent,
                            "Consent left the countdown visible or failed to replace it with recovery status.");
                        Sample("consent");
                        if (scenario == "Q-terminal")
                        {
                            await Until(() => receiver is null && uxView == ReceptionView.Terminal, "terminal outcome without video");
                            Require(!RecoveryCountdown.IsVisible && !ObserveRecoveryCountdown().Consent &&
                                replay().Subscriptions == 2 && adaptiveCopies == 0,
                                "Terminal failure leaked a countdown or an experimental frame.");
                            Sample("terminal_without_access", pixels: true);
                        }
                        else if (scenario == "D-request")
                            await Until(() => productionPhase != ProductionPhase.Ready, "Standby after request");
                        else if (scenario == "D-commit")
                        {
                            await Until(() => subscriptionProbe?.ObserveRecovery().Phase ==
                                SubscriptionRecovery.ObservationPhase.Committed, "R1 commit before simulated send");
                            Require(replay().Subscriptions == 1, "Commit control already sent R1.");
                            Sample("r1_committed_before_tx");
                        }
                        else
                        {
                            await Until(() => adaptiveCopies > 0 && diagnosticAdaptive, "adaptive copy");
                            Sample("adaptive_source", pixels: true);
                        }
                        break;
                    case "F":
                        await Until(() => current?.Retirement?.Reason == "retention_expired" &&
                            current.PendingProcesses.IsEmpty, "retention expiry and process exit");
                        Require(productionPhase == ProductionPhase.Ready && receiver is not null &&
                            !replay().Closed && bitmap is null && ObserveRecoveryCountdown().Expired,
                            "Retention expiry was incorrectly treated as Standby.");
                        Sample("expired_waiting_independent", pixels: true);
                        break;
                }
            }

            if (productionPhase == ProductionPhase.Ready) click(StandbyEnter);
            if (scenario == "L")
                StandbyEnter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => productionPhase == ProductionPhase.Standby, "confirmed receiver close");
            CheckStandby();
            long renderStart = RenderCallbacks();
            int subscriptionsAtStop = replay().Subscriptions;
            Sample("standby_effective", pixels: true);
            if (scenario == "H")
            {
                for (int interval = 1; interval <= 3; interval++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(12));
                    CheckStandby();
                    Sample($"standby_{interval * 12}s");
                }
            }
            else await Task.Delay(650);
            if (scenario == "L")
            {
                StandbyEnter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                connection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await StopAsync(StudioStopOrigin.ProductionStandby);
            }
            CheckStandby();
            Require(RenderCallbacks() > renderStart && replay().Subscriptions == subscriptionsAtStop,
                "Consumer stopped rendering or producer renewed in Standby.");
            Require(subscriptionsAtStop == (scenario == "G" ? 0 : scenario is "E" or "I" or "K" or "Q-terminal" ? 2 : 1),
                "Unexpected subscription count.");
            Require(productionTransitions.Count(entry => entry.State == "ClosingReception") == 1,
                "Standby was requested more than once.");
            Sample("standby_steady", pixels: true);

            if (scenario == "O")
            {
                var previous = oldStamp!.Value.Generation;
                var ids = new HashSet<Guid> { previous.Attempt.Value };
                for (int cycle = 1; cycle <= 3; cycle++)
                {
                    click(StandbyStart);
                    await Until(() => receiver is not null && integratedPresented is { } stamp &&
                        stamp.Generation.Attempt != previous.Attempt && lastVerified && bitmap is not null, "fresh acquisition");
                    var generation = integratedPresented!.Value.Generation;
                    Require(ids.Add(generation.Attempt.Value) && generation.Transport > previous.Transport &&
                        generation.Decoder == 1 && replay().Subscriptions == 1 && assistedTicket is null,
                        "Consecutive acquisition reused an attempt or recovery consent.");
                    previous = generation;
                    Sample($"reopen_{cycle}_strict", pixels: true);
                    click(StandbyEnter);
                    await Until(() => productionPhase == ProductionPhase.Standby, "consecutive receiver close");
                    CheckStandby();
                    Require(replay().Closed, "A reopened transport remained active.");
                    Sample($"reopen_{cycle}_standby", pixels: true);
                }
            }
            if (scenario is "I" or "K")
            {
                click(StandbyStart);
                await Until(() => integratedPresented is { Generation.Decoder: 1 } stamp && stamp != oldStamp && lastVerified,
                    "new independent acquisition");
                var generation = integratedPresented!.Value.Generation;
                Require(generation.Attempt != oldStamp!.Value.Generation.Attempt && generation.Transport > oldStamp.Value.Generation.Transport &&
                    generation.Reception == 1 && firstReplay?.SessionId != replay().SessionId && replay().Subscriptions == 1 &&
                    assistedTicket is null && AdaptiveSourceImage.Source is null, "New reception inherited retired state.");
                Sample("new_strict", pixels: true);
                if (scenario == "K")
                {
                    int rejectedBefore = retiredCallbacks;
                    PresentFrame(oldEngine!);
                    PresentAdaptive(oldEngine!);
                    using var strict = Integrated!.EnterPublication(oldStamp);
                    using var adaptive = Integrated.EnterExperimental(oldStamp);
                    Require(retiredCallbacks - rejectedBefore == 2 && strict is null && adaptive is null &&
                        integratedPresented.Value.Generation == generation && AdaptiveSourceImage.Source is null,
                        "A late callback or retired stamp reached the active surface.");
                    Sample("retired_generation_rejected");
                }
                await StopAsync(StudioStopOrigin.Button);
                await Until(() => receiver is null && sessionSettled is null, "second receiver close");
                Require(replay().Closed, "Second transport remained open.");
                Sample("new_reception_closed", pixels: true);
            }
        }
        catch (Exception error)
        {
            failure = error.ToString();
            throw;
        }
        finally
        {
            File.WriteAllText(Path.Combine(output, "standby.json"), JsonSerializer.Serialize(new
            {
                scenario, plan.Name, Production = productionSession, Window = connectionWindowId,
                InitialFraming = framing, Destination = destination, Samples = samples, Failure = failure,
                Transitions = productionTransitions.ToArray()
            }));
        }

        bool CanRecover() => passiveAssisted is { } state && PassiveAction(state) == "PassiveRecover";

        async Task Until(Func<bool> complete, string stage)
        {
            var timer = Stopwatch.StartNew();
            while (!complete())
            {
                CheckSafety();
                Require(timer.Elapsed < TimeSpan.FromSeconds(57), $"Timed out waiting for {stage}.");
                await Task.Delay(10);
            }
        }

        void CheckSafety()
        {
            Require(PassiveProgramBlack && programPresented == 0 && !ResumeProgramButton.IsEnabled &&
                !OutputTab.IsEnabled && host.Simulated && !host.IsHdmi && host.Control.Active == destination &&
                ReferenceEquals(host.Surface, surface) && host.PresentedMode == OutputMode.Black && host.Control.Depth == 0 &&
                host.PresentedFrame is null, "Program or simulated destination escaped protection.");
        }

        void CheckStandby()
        {
            CheckSafety();
            Require(receiver is null && sessionSettled is null && bitmap is null && AdaptiveSourceImage.Source is null &&
                current?.PendingProcesses.IsEmpty != false && processIds.All(pid => !IsAlive(pid)) &&
                (firstReplay is null || firstReplay.Closed && oldEngine!.Dispatcher.Frames.Completion.IsCompleted &&
                 oldEngine.ExperimentalFrames.Frames.Completion.IsCompleted) && assistedTicket is null &&
                preferences.Framing == framing && StandbyStart.IsEnabled && !connection.IsEnabled && !StandbyEnter.IsEnabled &&
                !StandbyEnter.IsVisible && !connection.IsVisible && !RecoveryCountdown.IsVisible && uxView == ReceptionView.Standby &&
                Raster.Availability != MetricAvailability.Current && Fps.Availability != MetricAvailability.Current &&
                Bitrate.Availability != MetricAvailability.Current && ProductionConfigText.Text.Contains("16:9", StringComparison.Ordinal) &&
                ProductionConfigText.Text.Contains(text["ReceptionFramingFit"], StringComparison.Ordinal) &&
                OutputFooter.Text == text["ReceptionConsumerBlack"] && WaitDetail.Text.Contains(text["ReceptionDecoderReleased"], StringComparison.Ordinal),
                "Standby retains reception resources or changed configuration.");
        }

        long RenderCallbacks() => JsonSerializer.SerializeToElement(host.Statistics()).GetProperty("renderCallbacks").GetInt64();

        void Sample(string kind, bool pixels = false)
        {
            CheckSafety();
            Require(preferences.Framing == framing, "Production framing changed.");
            var probes = new List<ProcessSample>();
            if (current is { } sessionView && receiver is not null)
            {
                foreach (int pid in sessionView.PendingProcesses.Keys)
                {
                    processIds.Add(pid);
                    try
                    {
                        using var child = Process.GetProcessById(pid);
                        probes.Add(ReadResources(child));
                    }
                    catch (ArgumentException) { /* The sampled process already exited. */ }
                    catch (InvalidOperationException) { /* The sampled process exited during the read. */ }
                }
            }
            var recovery = ObserveRecoveryCountdown();
            samples.Add(new
            {
                Event = kind, Production = productionSession, Phase = productionPhase.ToString(),
                Owner = Integrated?.Read().Generation, Countdown = recovery,
                Replay = new { replay().SessionId, replay().Subscriptions, replay().Rx, replay().Ack, replay().Closed },
                Studio = ReadResources(studio), Ffmpeg = probes, ResourcesStillAlive = processIds.Where(IsAlive).ToArray(),
                Opens = current?.Opens, Closes = current?.Closes, DecoderStarts = current?.DecoderStarts,
                DecoderExits = current?.DecoderExits, Retirement = current?.Retirement?.Reason,
                SourceCopies = sourcePresented, AdaptiveCopies = adaptiveCopies, ProgramCopies = programPresented,
                Pending = assistedTicket.HasValue, Black = PassiveProgramBlack, Consumer = host.Statistics(),
                Button = StandbyEnter.Content?.ToString(), StartEnabled = StandbyStart.IsEnabled,
                Caption = StandbyStatus.Text, RetiredCallbacks = retiredCallbacks,
                Projection = uxView?.ToString(), Title = WaitTitle.Text, Detail = WaitDetail.Text,
                CountdownVisible = RecoveryCountdown.IsVisible, CountdownText = RecoveryCountdown.Text,
                CountdownValue = displayedCountdown, CountdownUpdates = countdownUpdates,
                CountdownEnabled = preferences.ShowRecoveryCountdown, ProductionConfig = ProductionConfigText.Text,
                DecodedSize = DecodedRasterText.Text, ExternalStatus = OutputFooter.Text,
                NativeAvailability = Raster.Availability.ToString(), SourceFpsAvailability = Fps.Availability.ToString(),
                PixelEvidence = pixels ? CaptureSafePixels(output, kind, host) : null
            });
            nativeJournal?.Write("studio_production_standby_sample", kind, a: recovery.Tick,
                b: recovery.Deadline, c: replay().Subscriptions, d: RenderCallbacks());
        }
    }

    private object CaptureSafePixels(string output, string label, OutputHost host)
    {
        var size = new Size(320, 180);
        standbyMonitor!.Measure(size);
        standbyMonitor.Arrange(new Rect(size));
        standbyMonitor.UpdateLayout();
        Require(ProgramProtectionPattern.IsVisible && host.Surface is not null, "Safe visual is unavailable.");
        return new { Program = Capture(ProgramViewport, "program"), Consumer = Capture(host.Surface!, "simulated") };

        object Capture(FrameworkElement visual, string target)
        {
            visual.UpdateLayout();
            int width = (int)visual.ActualWidth, height = (int)visual.ActualHeight;
            Require(width > 0 && height > 0, "No composed bitmap.");
            var local = new DrawingVisual();
            using (var drawing = local.RenderOpen())
                drawing.DrawRectangle(new VisualBrush(visual), null, new Rect(0, 0, width, height));
            var result = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            result.Render(local);
            int stride = result.PixelWidth * 4;
            byte[] pixels = new byte[stride * result.PixelHeight];
            result.CopyPixels(pixels, stride, 0);
            for (int i = 0; i < pixels.Length; i += 4)
                Require(pixels[i] == 0 && pixels[i + 1] == 0 && pixels[i + 2] == 0 && pixels[i + 3] == 255,
                    $"{target} did not compose opaque black.");
            OutputHost.SaveBitmap(result, Path.Combine(output, $"{label}.{target}.png"));
            return new { result.PixelWidth, result.PixelHeight, Sha256 = Convert.ToHexString(SHA256.HashData(pixels)).ToLowerInvariant() };
        }
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
    }

    private void SaveProductionClosure(string output)
    {
        File.WriteAllText(Path.Combine(output, "production-close.json"), JsonSerializer.Serialize(new
        {
            Production = productionSession, Phase = productionPhase.ToString(), Transitions = productionTransitions,
            Closed = receiver is null && sessionSettled is null, DestinationClosed = outputHost?.Control.Active is null,
            ConsumerReleased = outputHost?.Surface is null && standbyMonitor?.Content is null,
            Cleanup = outputHost?.Statistics(), RetiredCallbacks = retiredCallbacks, CountdownUpdates = countdownUpdates
        }));
    }
}

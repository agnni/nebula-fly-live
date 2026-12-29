using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private readonly List<PersistentReplay> persistentTapes = [];
    private readonly List<PersistentReceiver> persistentRuns = [];
    private CheckBox? persistentOption;
    private bool physicalPersistent;
    private readonly Stopwatch coldFixtureClock = new();
    private const double ColdFixtureReturnSeconds = 64;
    private long shownPersistentEpoch, shownPersistentGeneration;
    private bool intentWhenClosing12;
    private readonly List<string> diagnosticChecks12 = [];
    private long persistentSourceCopies;
    private long persistentBitmapTick;
    private long persistentRateTick, lastPersistentRateCopies;
    private bool PersistentRequested => true;

    private void SetupPersistentOption()
    {
        persistentOption = new CheckBox { Margin = new Thickness(0, 8, 0, 0), IsChecked = physicalPersistent };
        persistentOption.SetResourceReference(ContentControl.ContentProperty, "I04PersistentBackend");
        EngineeringPanel.Children.Add(persistentOption);
    }

    private PersistentReceiver.DecoderHandoff? sourceBridge;
    private PersistentReceiver CreatePersistent(NativeAttemptJournal journal, Action<ReceiverTrace> observer)
    {
        if (persistentRuns.Count > 0 && !persistentRuns[^1].Read().Closed)
            throw new InvalidOperationException("A persistent receiver still owns the transport.");
        var Open = BindTransport(journal);

        signal.ProtectProgram(suspended17 ? LossMode : SelectedProgramProtection);
        outputHost?.ProtectProgram(true, signal.ManualProgramMode);
        UpdateContinuousProtection();
        string? key = liveLink!=null && strategicIntent.Connect && strategicAdapter.Available
            ? strategicAdapter.BindingKey : null;
        if(sourceBridge?.Key!=key) {sourceBridge?.Dispose();sourceBridge=null;}
        if(!string.IsNullOrWhiteSpace(key))sourceBridge??=new(key);
        var attempt = new PersistentReceiver(Open, journal, observer, permissive: true, coldAccess: true)
        { Handoff=sourceBridge, TransportKey=key };
        if (persistentRuns.Count == 16) persistentRuns.RemoveAt(0);
        if (persistentTapes.Count == 16) persistentTapes.RemoveAt(0);
        persistentRuns.Add(attempt);
        return attempt;
    }

    private void RefreshPersistentUi()
    {
        if (persistentOption is null) return;
        persistentOption.IsEnabled = !physicalPersistent && strategicPlan?.ForegroundReview != true && this.receiver is null && sessionSettled is null &&
            !closing && !strategicIntent.Connect;
    }

    private void ObservePersistentStatus(PersistentReceiver receiver)
    {
        var view = receiver.Read();
        strategicHadHealthyFrame |= view.Published && view.Copies >= 20;
        SetStrategicStatus(PersistentStatus(view));
        RefreshPersistentUi();
    }

    private static string PersistentStatus(PersistentReceiver.State view) =>
        view.Published ? view.IndependentSource ? "I07Synchronized" : view.Adaptive ? "I04PersistentAdaptive" : "I04PersistentCompatible"
        : view.VideoRecent && view.ColdSync == DecodeSyncState.WaitingForRandomAccess ? "I10WaitingIndependent"
        : view.VideoRecent ? "I04PersistentVideo" : view.Confirmed ? "I04PersistentWaiting"
        : view.Renewals >= 2 ? "StrategicExternal" : "I04PersistentTransport";

    private void RenderPersistent(PersistentReceiver active)
    {
        if (RetiredStandbyCallback(active)) return;
        var view = active.Read();
        ProbeRetiredEpoch(active, view);
        Sample18(active);
        bool preview = view.Adaptive && view.Published && view.Confirmed && view.VideoRecent &&
            !view.IndependentSource && !view.Closed && strategicIntent.Connect && !stopping;
        if ((!view.IndependentSource && !preview) || shownPersistentEpoch != view.Epoch || shownPersistentGeneration != view.PresentationGeneration || !view.Published ||
            (persistentBitmapTick > 0 && Stopwatch.GetElapsedTime(persistentBitmapTick) >= TimeSpan.FromMilliseconds(750)))
        {
            if (shownPersistentEpoch != 0)
            {
                nativeJournal?.Write("persistent_source_invalidated", a: shownPersistentEpoch, b: view.Epoch);
                Interrupt17("source_fence");
                ClearAdaptive();
            }
            shownPersistentEpoch = shownPersistentGeneration = 0;
            persistentBitmapTick = 0;
            persistentRateTick = 0;
            if (WaitOverlay.Visibility != Visibility.Visible)
            {
                Raster.Show(MetricAvailability.Unknown);
                Fps.Show(MetricAvailability.Unknown);
            }
            WaitOverlay.Visibility = Visibility.Visible;
        }
        if (!active.Dispatcher.Frames.TryRead(out var frame))
        {
            if (freezeProbe) freezeEmpty++;
            return;
        }
        using (frame)
        {
            if ((!frame.SynchronizationVerified && !preview) || !CleanRaster.Valid(frame.Width,frame.Height,frame.Stride,frame.Pixels.Length) || !CoreSafe() || closing || !System.Runtime.InteropServices.MemoryMarshal.TryGetArray(frame.Pixels, out ArraySegment<byte> data))
                return;
            bool changedEpoch = false;
            active.CopyIfCurrent(frame, () =>
            {
                bool epochFirst = shownPersistentEpoch != frame.Generation || shownPersistentGeneration != frame.DecoderGeneration;
                changedEpoch = epochFirst;
                if (AdaptiveSourceImage.Source is not WriteableBitmap surface ||
                    surface.PixelWidth != frame.Width || surface.PixelHeight != frame.Height)
                {
                    surface = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
                    AdaptiveSourceImage.Source = surface;
                    UpdateGuide();
                    Raster.Show(MetricAvailability.Current, $"{frame.Width} × {frame.Height}");
                }
                var probeStart = freezeProbe ? Stopwatch.GetTimestamp() : 0;
                surface.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), data.Array!, frame.Stride, data.Offset);
                if (freezeProbe) FreezeCopy(probeStart, active.Elapsed - frame.DecodedAtHost);
                shownPersistentEpoch = frame.Generation;
                shownPersistentGeneration = frame.DecoderGeneration;
                persistentBitmapTick = Stopwatch.GetTimestamp();
                experimentalCopyAt = active.Elapsed;
                AdaptivePane.Visibility = Visibility.Visible;
                WaitOverlay.Visibility = Visibility.Collapsed;
                persistentSourceCopies++;
                ObserveCoreCopy(active, frame);
                Present18(active,frame);
                if (epochFirst)
                {
                    nativeJournal?.Write("persistent_first_bitmap", frame.SynchronizationVerified ? "cold_independent" : view.Adaptive ? "compatible_compared" : "compatible_unverified",
                        a: frame.Generation, b: frame.DecoderGeneration, c: frame.Width, d: frame.Height);
                    persistentRateTick = persistentBitmapTick;
                    lastPersistentRateCopies = persistentSourceCopies;
                }
                else if (persistentRateTick > 0 && Stopwatch.GetElapsedTime(persistentRateTick).TotalSeconds is >= 1 and var seconds)
                {
                    Fps.Show(MetricAvailability.Current, ((persistentSourceCopies - lastPersistentRateCopies) / seconds)
                        .ToString("F1", text.Culture));
                    persistentRateTick = persistentBitmapTick;
                    lastPersistentRateCopies = persistentSourceCopies;
                }
            });
            if (changedEpoch) UpdateSignal07();
        }
    }

    private async Task CheckColdLaboratory(string scenario, PersistentReceiver initial, Func<Func<bool>, string, Task> until)
    {
        await until(() => initial.Read() is { IndependentSource: true, Copies: >= 4 } &&
            shownPersistentEpoch == initial.Read().Epoch, "initial verified Source");
        Guid firstAttempt = initial.Read().Attempt;
        if (scenario == "persistent-cold-usb")
        {
            SetStrategicAdapter(default);
            await until(() => initial.Read().Closed && receiver is null && sessionSettled is null, "USB loss releases owner");
            Require(strategicIntent.Connect && ProjectSignal07() == Signal07.NoDevice, "connection intent survives USB absence");
            SetStrategicAdapter(new(1, 44));
        }
        else if (scenario == "persistent-cold-goggles")
        {
            persistentTapes[0].SimulateUnplug();
        }
        else
        {
            await until(() => initial.Read().Closed, "expiry and complete close of the original context");
            Require(initial.Read() is { Owner: 0, RetentionEligible: false } && strategicIntent.Connect &&
                persistentTapes[0].Closed && coldFixtureClock.Elapsed.TotalSeconds < ColdFixtureReturnSeconds,
                "original references retired before simulated camera return");
            await until(() => coldFixtureClock.Elapsed.TotalSeconds >= ColdFixtureReturnSeconds &&
                receiver is PersistentReceiver owner && owner.Read().Attempt != firstAttempt && owner.Read().VideoRecent,
                "video after controlled 60 second interruption");
        }
        if (scenario == "persistent-cold-dependent")
        {
            await until(() => receiver is PersistentReceiver owner && owner.Read() is
                { VideoRecent: true, OrderedAu: >= 12, ColdSync: DecodeSyncState.WaitingForRandomAccess, Copies: 0 },
                "new linked parameters and P without an independent access");
            Require(!AdaptivePane.IsVisible && !lastVerified, "no presentation of dependent cold access");
        }
        else
        {
            await until(() => receiver is PersistentReceiver owner && owner.Read().Attempt != firstAttempt &&
                owner.Read() is { IndependentSource: true, Copies: >= 4 } && lastSignal07 == Signal07.StrictRecovered,
                "new strict Source epoch with verified access");
            Require(AdaptiveLabel08.Text == text["I10IndependentSource"] && !WaitOverlay.IsVisible,
                "Source independent label");
            if (scenario is "persistent-cold-usb" or "persistent-cold-goggles")
                Require(AdaptiveSourceImage.Source is WriteableBitmap { PixelWidth: 1920, PixelHeight: 1080 }, "fresh raster");
        }
        Require(signal.ProgramHeld && EffectiveProgramProtection == NebulaRelay.Output.OutputMode.Black &&
            programPresented == 0 && outputHost is null && spout is null && strategicRecorder is null &&
            !ResumeProgramButton.IsEnabled && !ProgramProtectionPicker.IsEnabled && strategicIntent.Connect &&
            persistentTapes.Take(persistentTapes.Count - 1).All(tape => tape.Closed),
            "Program fixed Black and single owner");
    }

    private static bool PersistentCase(string value) => value.StartsWith("persistent-", StringComparison.Ordinal);

    private async Task CheckPersistentScenario(string scenario, Func<Func<bool>, string, Task> until)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await until(() => receiver is PersistentReceiver, "persistent backend open");
        var active = (PersistentReceiver)receiver!;
        if (SmartAcquisition14)
        {
            await CheckSmartAcquisition14(scenario, active, until);
            return;
        }
        if (scenario == "persistent-field-short")
        {
            await until(() => active.Read() is { IndependentSource: true, Copies: >= 4 }, "initial strict Source with the field evidence budget");
            CheckDiagnostics12(active, "verified");
            Guid attempt = active.Read().Attempt;
            await until(() => active.Read() is { Adaptive: true, IndependentSource: false, Epoch: 3, Decoder: 1, Renewals: 2 } &&
                shownPersistentEpoch == 3, "short archived return with the 35 second retention");
            CheckDiagnostics12(active, "compatible");
            Require(active.Read().Attempt == attempt && persistentTapes is [{ Remapped: 0, Subscriptions: 3 }] &&
                signal.ProgramHeld && programPresented == 0 && outputHost is null && spout is null &&
                strategicRecorder is null && !ResumeProgramButton.IsEnabled, "same field owner and no production consumers");
        }
        else if (scenario == "persistent-short-spontaneous")
        {
            await until(() => active.Read() is { IndependentSource: true, Copies: >= 4 }, "initial strict Source before a short gap");
            CheckDiagnostics12(active, "verified");
            await until(() => active.Read() is { Published: true, Adaptive: true, IndependentSource: false, Epoch: 2, Decoder: 1, Renewals: 0 } &&
                shownPersistentEpoch == 2, "spontaneous dependent video revokes strict trust without a renewal");
            CheckDiagnostics12(active, "compatible");
            Require(signal.ProgramHeld && programPresented == 0 && persistentTapes is [{ Subscriptions: 1 }],
                "spontaneous path does not renew or authorize Program");
        }
        else if (scenario == "persistent-review-end")
        {
            await until(() => active.Read() is { IndependentSource: true, Copies: >= 4 }, "verified replay picture");
            CheckDiagnostics12(active, "verified");
            await until(() => active.Read().Closed && receiver is null && supervisor07.ReplayComplete, "natural replay completion");
            Require(strategicIntent.Connect && persistentRuns.Count == 1 && lastSignal07 == Signal07.ReplayComplete &&
                !AdaptivePane.IsVisible && signal.ProgramHeld && programPresented == 0, "natural EOF is not source failure or a replay loop");
        }
        else if (LongRecoveryLab)
        {
            await until(() => active.Read() is { IndependentSource: true, Copies: >= 4 }, "initial strict Source");
            CheckDiagnostics12(active, "verified");
            Guid attempt = active.Read().Attempt;
            await until(() => active.Elapsed.TotalSeconds >= 65 && active.Read() is { Decoder: 1, Owner: 1, RetentionEligible: true, Published: false },
                "retained decoder beyond the standard lease without a stale bitmap");
            await until(() => active.Read() is { Adaptive: true, Decoder: 1, Published: true, Epoch: 3, Copies: >= 5 } &&
                shownPersistentEpoch == 3 && lastSignal07 == Signal07.Recovered, "compatible Source after long retention");
            Require(active.Read().Attempt == attempt && persistentTapes is [{ Remapped: 0, Subscriptions: 3 }] &&
                !lastVerified && signal.ProgramHeld && programPresented == 0 && outputHost is null && spout is null &&
                strategicRecorder is null && !ResumeProgramButton.IsEnabled, "same owner, compatible only and Program Black");
            CheckDiagnostics12(active, "compatible");
            if (scenario == "persistent-transition-lab")
            {
                long priorGeneration = active.Read().PresentationGeneration;
                await until(() => active.Read() is { IndependentSource: true, Decoder: 1, Epoch: 3 } next &&
                    next.PresentationGeneration > priorGeneration && shownPersistentGeneration == next.PresentationGeneration,
                    "linked IDR fences compatible publication in the same transport");
                Require(active.Read().Attempt == attempt && !lastVerified && signal.ProgramHeld &&
                    programPresented == 0 && !ResumeProgramButton.IsEnabled, "independent Source cannot bypass the production authority");
                CheckDiagnostics12(active, "verified");
            }
        }
        else if (ColdLaboratory)
        {
            await CheckColdLaboratory(scenario, active, until);
        }
        else if (scenario == "persistent-foreign")
        {
            await until(() => active.Read() is { LiveView: 20000, Renewals: 1, VideoRecent: true }, "delayed video on the confirmed LiveView ID");
            Require(active.Read().ForeignIdentity == 364 && active.Read().Copies == 0 && persistentTapes[0].Remapped == 0,
                "foreign session fenced; confirmed late video retained with original bytes");
        }
        else if (scenario is "persistent-dependent" or "persistent-physical-dependent")
        {
            await until(() => active.Read().Corrupt >= 10, "permissive corrupt frames decoded");
            Require(persistentSourceCopies == 0 && active.Read().Copies == 0, "corrupt frames never copied");
        }
        else
        {
            await until(() => persistentSourceCopies >= 4, "experimental WPF bitmap");
            if (scenario == "persistent-i08-return")
            {
                await until(() => active.Read() is { Adaptive: true, Epoch: 3, Renewals: 2, Decoder: 1, Published: true } &&
                    shownPersistentEpoch == 3 && lastSignal07 == Signal07.Recovered, "archived physical return on retained decoder");
                var recovered = active.Read();
                Require(recovered.LiveView == 47728 && persistentTapes[0].Remapped == 0 &&
                    active.Read().Copies > 0 && !lastVerified && signal.ProgramHeld && programPresented == 0 &&
                    !ResumeProgramButton.IsEnabled, "compatible Source cannot reach Program");
                // A full refresh used to show the idle plate on top of a current compatible picture.
                Refresh();
                Require(PassiveConnectionHint.Text == ConnectionState.Text &&
                    WaitTitle.Text == ConnectionState.Text && AdaptiveLabel08.Text == text["I07RecoveredHelp"],
                    "all Source labels retain the recovered classification after refresh");
                Require(WaitOverlay.Visibility == Visibility.Collapsed && SignalPlate08.Visibility == Visibility.Collapsed &&
                    !motion07, "current adaptive bitmap suppresses the waiting plate and animation");
            }
            if (scenario == "persistent-evidence")
            {
                await until(() => active.Elapsed.TotalSeconds >= 3, "time beyond the binary evidence budget");
                Require(!ResumeProgramButton.IsEnabled && recordButton?.IsEnabled == false &&
                    spout is null && outputHost is { Simulated: true }, "physical profile production guards");
                ResumeProgram(this, new RoutedEventArgs());
                Require(signal.ProgramHeld && programPresented == 0, "program authorization is blocked at its authority");
                var before = active.Read();
                await until(() => active.Read().Copies >= before.Copies + 10, "copies after evidence cutoff");
                var after = active.Read();
                Require(!after.Closed && after.Attempt == before.Attempt && after.LiveView == before.LiveView &&
                    after.Decoder == before.Decoder && after.Epoch == before.Epoch && after.Renewals == 0,
                    "evidence cutoff cannot close or replace a healthy receiver");
            }
            if (scenario == "persistent-renew")
            {
                long first = active.Read().Decoder;
                ushort id = (ushort)active.Read().LiveView;
                await until(() => active.Read() is { Adaptive: true, Renewals: 1, Published: true } &&
                    shownPersistentEpoch == active.Read().Epoch, "same-decoder logical renewal displayed");
                Require(active.Read().Decoder == first && active.Read().LiveView == PersistentReceiver.NextLiveView(id) &&
                    persistentTapes is [{ Subscriptions: 2, Remapped: > 0 }], "decoder retained while LiveView identity renewed");
            }
            if (scenario == "persistent-silence")
            {
                await until(() => active.Read().Closed, "bounded logical renewals abandoned silent capture");
                Require(active.Read().Renewals == 2 && persistentTapes[0].Subscriptions == 3 &&
                    !active.Read().Published, "silent attempt closed without promoting a retained bitmap");
            }
            if (scenario == "persistent-handover")
            {
                var prior = persistentRuns[0].Read();
                Require(prior.Copies >= 4 && prior.Published, "first interface had a compatible picture");
                SetStrategicAdapter(default);
                await until(() => receiver is null && sessionSettled is null && active.Read().Closed, "removed link closes its owners");
                Require(strategicIntent.Connect && ProjectSignal07() == Signal07.NoDevice, "persistent intent without USB or Goggles");
                int sockets = persistentTapes.Count;
                await Task.Delay(300);
                Require(persistentTapes.Count == sockets, "no retries while link is unavailable");
                SetStrategicAdapter(new(1, 42));
                await until(() => persistentRuns.Count == 2 && persistentRuns[1].Read().Copies >= 4, "return on a different interface");
                Require(persistentTapes[0].Closed && persistentRuns[1].Read().Attempt != prior.Attempt &&
                    AdaptiveSourceImage.Source is WriteableBitmap { PixelWidth: 1920 }, "new owner and raster without old surface");
            }
            if (scenario == "persistent-reconnect")
            {
                persistentTapes[0].SimulateUnplug();
                await until(() => persistentRuns.Count == 2 && persistentTapes[0].Closed &&
                    persistentRuns[1].Read().Copies >= 4, "automatic reconnect with new exclusive owner");
                Require(persistentRuns[0].Read().Attempt != persistentRuns[1].Read().Attempt, "unique attempts");
            }
        }
        Require(signal.ProgramHeld && !ResumeProgramButton.IsEnabled && strategicRecorder is null &&
            strategicProgramBitmap is null && (outputHost?.PresentedMode is null or NebulaRelay.Output.OutputMode.Black),
            "persistent output isolation");
        Require(!RecoveryCountdown.IsVisible, "countdown stays in engineering evidence");
        if (scenario == "persistent-order") Require(active.Read().Gaps == 0, "reordering avoids a false gap");
        if (scenario == "persistent-gap") Require(active.Read().Gaps >= 1 && active.Read().Epoch > 1, "gap invalidates stale epoch");
        Click(StandbyEnter);
        await until(() => receiver is null && sessionSettled is null && persistentRuns.All(run => run.Read().Closed), "persistent resources settled");
        Require(persistentTapes.All(tape => tape.Closed) && persistentTapes.Any(tape => tape.Acks > 0), "ACK profile and closure");
    }
}

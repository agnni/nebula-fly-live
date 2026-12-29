using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaRelay.Output;
using NebulaRelay.Receiver;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal partial class StudioWindow : Window
{
    private readonly StudioOptions options;
    private readonly StudioText text;
    private readonly StudioSession session = new();
    private readonly Guid connectionWindowId = Guid.NewGuid();
    private readonly DispatcherTimer uiTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private StudioPreferences preferences;
    private IReceiverSession? receiver;
    private SessionView? current;
    private WriteableBitmap? bitmap;
    private string? deviceState;
    private string? closingNote;
    private readonly Border caption;
    private bool initialized, detecting, closing, canClose, snapshotSaved, preferencesWarning;
    private bool available, stopping, lastVerified;
    private long presented, sourcePresented, programPresented, lastSourceCount, lastProgramCount, lastByteCount;
    private TimeSpan metricAt;
    private VideoGeometry? decodedGeometry;
    private H264Format? inputFormat;
    private ReceiverPerformance? performance;
    private StudioMeasurement? measurement;
    private StudioPresentationLab? presentationLab;
    private NativeAttemptJournal? nativeJournal;
    private TaskCompletionSource? sessionSettled;
    private (string State, string Button, string Label, string Hint, bool Enabled)? lastConnectionUi;

    private readonly bool cleanShell;
    public StudioWindow(StudioOptions options, StudioPreferences preferences, StudioText text, bool showWelcome = false, bool conventionalStartup = false)
    {
        this.options = options;
        signal.ProtectProgram(OutputMode.Black);
        this.preferences = preferences;
        this.text = text;
        InitializeComponent();
        Content = null;
        fitViewport = new WorkspaceViewport(Shell);
        caption = StudioChrome.Apply(this, fitViewport, resizable: true);
        SourceScreen.ShowRasterFrame(true);
        ProgramScreen.ShowRasterFrame(true);
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(text.Culture.Name);
        WorkspacePicker.SelectedIndex = (int)preferences.Workspace;
        LanguagePicker.SelectedIndex = preferences.Language == "es" ? 0 : 1;
        EnginePicker.SelectedIndex = EngineIndex(preferences.Engine);
        LayoutPicker.SelectedIndex = (int)preferences.Layout;
        cleanShell=conventionalStartup;
        LoadFraming();
        DiagnosticExpander.Expanded += (_, _) => FillDiagnosticPaths();
        DiagnosticExpander.Collapsed += (_, _) => FillDiagnosticPaths();
        GuideEnabled.IsChecked = preferences.ShowFramingGuide;
        GuideShade.IsChecked = preferences.DimOutsideGuide;
        GuideShade.IsEnabled = preferences.ShowFramingGuide;
        DetectButton.Visibility = options.Capture is null ? Visibility.Visible : Visibility.Collapsed;
        panelCollapsed = preferences.InspectorCollapsed;
        SideWidth.Width = new GridLength(preferences.ConnectionWidth);
        ApplyWorkspace();
        SelectOperatorTab(OperatorTab.Connection);
        if (options.PrivatePresentationBench)
        {
            OutputTab.IsEnabled = false;
            LayoutPicker.IsEnabled = false;
            SettingsTab.IsEnabled = HelpTab.IsEnabled = FeedbackTab.IsEnabled = false;
        }
        if (options.CrossoverOrder.HasValue) FramingTab.IsEnabled = false;
        if (options.PhysicalProgramProtection is not null || options.RecoveryLab)
        {
            OutputTab.IsEnabled = LayoutPicker.IsEnabled = WorkspacePicker.IsEnabled = false;
            SourceClean.IsEnabled = ProgramClean.IsEnabled = false;
        }
        ApplyGlass();
        if (options.PresentationLab == PresentationLabMode.Maximized) WindowState = WindowState.Maximized;
        initialized = true;
        if (conventionalStartup)
        {
            ProgramScreen.BlackWhenEmpty = true;
            foreach (var tab in new[] { StrategicToolsTab, LensLabTab, MotionLabTab, RecorderTab, StreamingTab })
            {
                tab.IsEnabled = false;
                tab.SetResourceReference(ToolTipProperty, "ConventionalLabOnly");
                tab.SetResourceReference(System.Windows.Automation.AutomationProperties.HelpTextProperty, "ConventionalLabOnly");
                ToolTipService.SetShowOnDisabled(tab, true);
            }
        }
        if (showWelcome) ShowWelcome();
        Loaded += async (_, _) =>
        {
            CompositionTarget.Rendering += Render;
            uiTimer.Start();
            AttachButtonAnimations(Root);
            if (WelcomeVisible) return;
            Refresh();
            if (!conventionalStartup && options.Capture is null) await DetectAsync();
            if (options.Snapshot is not null || options.Benchmark is not null) await StartAsync();
        };
        Closed += (_, _) =>
        {
            CompositionTarget.Rendering -= Render;
            uiTimer.Stop();
            outputHost?.Dispose();
            if (productionPhase != ProductionPhase.Disabled) MoveProduction(ProductionPhase.StudioClosed, "studio_closed");
            if (saveTimer.IsEnabled) SavePreferences();
        };
        uiTimer.Tick += (_, _) =>
        {
            if (WelcomeVisible) return;
            measurement?.Sample(preferences.Engine == StudioEngine.Compatibility ? current?.PendingProcesses.Keys : null);
            Refresh();
        };
        saveTimer.Tick += (_, _) => SavePreferences();
    }

    public int ExitCode { get; private set; }
    private bool physicalBatteryStarted;

    private void PreferencesChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || WorkspacePicker.SelectedIndex < 0 || LanguagePicker.SelectedIndex < 0 ||
            EnginePicker.SelectedIndex < 0 || LayoutPicker.SelectedIndex < 0) return;
        var next = preferences with
        {
            Language = LanguagePicker.SelectedIndex == 0 ? "es" : "en",
            Workspace = (Workspace)WorkspacePicker.SelectedIndex,
            Layout = (MonitorLayout)LayoutPicker.SelectedIndex,
            Engine = EnginePicker.SelectedIndex switch
            {
                0 => StudioEngine.Native, 1 => StudioEngine.Compatibility,
                3 when WorkspacePicker.SelectedIndex == (int)Workspace.Engineering => StudioEngine.Native40,
                4 when WorkspacePicker.SelectedIndex == (int)Workspace.Engineering => StudioEngine.Native80,
                3 or 4 => StudioEngine.Native, _ => StudioEngine.Advanced
            }
        };
        if (next.Language != preferences.Language)
        {
            text.SetLanguage(next.Language);
            Language = System.Windows.Markup.XmlLanguage.GetLanguage(text.Culture.Name);
            if (DiagnosticExpander.IsExpanded) FillDiagnosticPaths();
            if (inspectorPage is { } page)
            {
                inspectorPage = null;
                SelectOperatorTab(page);
            }
            ApplyFraming();
        }
        if (next.Workspace != preferences.Workspace) Fade(Sidebar);
        preferences = next;
        DeferSave();
        ApplyWorkspace();
        Refresh();
    }

    private void ApplyWorkspace()
    {
        EngineeringPanel.Visibility = preferences.Workspace == Workspace.Engineering ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticExpander.Visibility = EngineeringPanel.Visibility;
        if (DiagnosticExpander.Visibility == Visibility.Collapsed) DiagnosticExpander.IsExpanded = false;
        Native40Option.Visibility = EngineeringPanel.Visibility;
        Native80Option.Visibility = EngineeringPanel.Visibility;
        if (EnginePicker.SelectedIndex is 3 or 4 && !preferences.Engine.Experimental())
            EnginePicker.SelectedIndex = 0;
        EngineHint.Visibility = preferences.Workspace == Workspace.Essential ? Visibility.Collapsed : Visibility.Visible;
        ApplyLayout();
    }

    private async void DetectAdapter(object sender, RoutedEventArgs e) => await DetectAsync();

    private async Task DetectAsync()
    {
        if (SourceOnly || options.Capture is not null || detecting || receiver is not null) return;
        detecting = true;
        Refresh();
        try
        {
            var adapters = await Task.Run(DeviceDiscovery.FindConfigured);
            available = adapters.Count == 1;
            deviceState = available ? "AdapterFound" : adapters.Count == 0 ? "AdapterUnavailable" : "AdapterMultiple";
            DeviceAddress.Text = available ? $"{adapters[0].Name} · {adapters[0].Address}" : "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Net.NetworkInformation.NetworkInformationException)
        {
            available = false;
            deviceState = "AdapterError";
            DeviceAddress.Text = "";
        }
        finally
        {
            detecting = false;
            Refresh();
        }
    }

    private ConnectionButton ConnectionControl() => options.SmartConnectionExperimental
        ? StudioConnection.Smart(ReadSmartConnection(receiver, current, receiver?.Elapsed ?? TimeSpan.Zero)).Button
        : StudioConnection.Button(receiver is not null, stopping, options.Capture is not null, available, closingNote);

    private void ConnectionMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount > 1) e.Handled = true;
    }

    private async void ConnectClick(object sender, RoutedEventArgs e)
    {
        ConnectionButton button = ConnectionControl();
        if (!button.Enabled || closing) return;
        if (button.Action == ConnectionAction.Stop)
        {
            nativeJournal?.Write("studio_button", $"{button.Action}|{text[button.Label]}");
            await StopAsync(StudioStopOrigin.Button);
        }
        else if (button.Action == ConnectionAction.Assist) OpenSmartConnectionAssist();
        else await StartAsync(button);
    }

    private async Task StartAsync(ConnectionButton? action = null)
    {
        if (productionPhase is ProductionPhase.ClosingReception or ProductionPhase.Standby ||
            WelcomeVisible || receiver is not null || closing || (options.Capture is null && !available) ||
            sessionSettled is not null || PhysicalStartExhausted) return;
        var physical = options.PhysicalBenchmark;
        if (physical is not null && (action is not { Action: ConnectionAction.Start or ConnectionAction.Retry } ||
            preferences.Engine != StudioEngine.Native || preferences.Workspace != Workspace.Engineering)) return;
        if (!CoreAvailable || !CoreSafe() || !strategicIntent.Connect || !PersistentRequested)
        {
            closingNote = "DecoderUnavailable";
            Refresh();
            if (Automated || physical is not null) { ExitCode = 1; Close(); }
            return;
        }

        closingNote = null;
        outputLastDecoded = 0;
        outputSourceFps = 0;
        presented = sourcePresented = programPresented = 0;
        lastSourceCount = lastProgramCount = lastByteCount = 0;
        hasRateWindow = false;
        rateDisplay = null;
        metricAt = TimeSpan.Zero;
        rateWindowStart = sourceUnavailableAt = programUnavailableAt = TimeSpan.Zero;
        lastVerified = false;
        BeginSignal();
        ClearVideo();
        bool native = preferences.Engine.NativeRaster();
        var strategicBudget = StrategicEvidenceBudget();
        await using var journal = !native ? null : options.ProtocolEvidenceDirectory is { } evidenceRoot &&
            (!ColdLaboratory || strategicBudget.HasValue)
            ? new NativeAttemptJournal(options.NativeTraceDirectory ?? evidenceRoot, connectionWindowId, evidenceRoot,
                strategicBudget ?? (options.Capture is not null && (options.AccessUnitAssembler || options.LabActions)
                    ? TimeSpan.FromSeconds(65) : options.ProtocolEvidenceDuration),
                extendedOfflineCapture: strategicBudget.HasValue || options.Capture is not null && (options.AccessUnitAssembler || options.LabActions),
                physicalBatteryCapture: ColdLaboratory || options.PhysicalBatteryBench, fieldReadinessCapture: FieldEvidence13)
            : options.NativeTraceDirectory is { } directory ? new NativeAttemptJournal(directory, connectionWindowId) : null;
        if (ColdLaboratory && strategicBudget is null) journal?.Write("studio_evidence_not_started", "run_budget_exhausted");
        if (action is { } button) journal?.Write("studio_button", $"{button.Action}|{text[button.Label]}");
        else journal?.Write("studio_start", physicalPersistent ? Scope : options.PhysicalBatteryBench ? "physical_operator" : "offline_automation");
        bool collect = options.Benchmark is not null || journal is not null || physical is not null;
        performance = collect ? new ReceiverPerformance() : null;
        measurement = collect ? new StudioMeasurement() : null;
        var lab = options.PrivatePresentationBench ? new StudioPresentationLab(PresentationLabMode.Window, this) :
            options.PresentationLab is { } labMode ? new StudioPresentationLab(labMode) : null;
        lab?.ReadEnvironment(this);
        presentationLab = lab;
        var observation = new SessionView(preferences.Engine == StudioEngine.Compatibility, measurement,
            countVcl: options.Benchmark is not null || physical is not null, watchSignal: native, lab, options.RecoveryLab);
        bool alternatives = PersistentRequested;
        var probe = !alternatives && options.IntegratedR1 ? SubscriptionRecovery.ForIntegrated(journal!, adaptive: options.AdaptiveRecovery,
            assistedEnabled: IsAssisted && (r1ValidationTransport is not null ||
                options.PhysicalBatteryBench && journal!.IsPhysicalBatteryCapture),
            automaticEnabled: Strategic) :
            options.SubscriptionProbe is { } mode && preferences.Engine == StudioEngine.Native && preferences.Workspace == Workspace.Engineering
            ? new SubscriptionRecovery(mode, journal) : null;
#if !PHYSICAL_PROGRAM_PROTECTION
        if (probe is { AssistedEnabled: true } && r1ValidationTransport is not null && recoveryFault == "strict-retire")
            probe.OfflineBeforeRetirement = () => Dispatcher.InvokeAsync(() =>
            {
                _ = StopAsync(StudioStopOrigin.Button);
            }).Task;
#endif
        if (probe is { AutomaticEnabled: true } &&
            strategicPlan?.Case is "revoke" or "uncertain" or "protect-loss" or "spontaneous")
            probe.OfflineBeforeCommit = InjectStrategicCommitProbe;
        SynchronizeR1Protection(probe);
        lastR1Activation = null;
        void ObserveAttempt(ReceiverTrace trace)
        {
            observation.Observe(trace);
#if !PHYSICAL_PROGRAM_PROTECTION
            if (options.RecoveryLab) ObserveTransition(trace);
#endif
        }
        if (journal is null) throw new InvalidOperationException("Missing local trace.");
        IReceiverSession active = CreatePersistent(journal, ObserveAttempt);
        if (!session.TryStart(active, out Task done)) return;
        if (options.PhysicalBatteryBench) physicalBatteryStarted = true;
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sessionSettled = settled;
        current = observation;
        receiver = active;
        if (Strategic) { ++transportOrdinal07; everConnected07 = true; }
        var switching = options.CrossoverOrder is { } order ? new PresentationCrossover(order) : null;
        crossover = switching;
        bool coalesced = switching is null && (options.Schedule == PresentationSchedule.Coalesced || arrival06 && !alternatives);
        using var labStop = lab is not null || coalesced ? new CancellationTokenSource() : null;
        var labTasks = labStop is null ? Task.CompletedTask : Task.Run(() => Task.WhenAll(
            lab?.SampleDispatcherAsync(Dispatcher, active, labStop.Token) ?? Task.CompletedTask,
            lab?.DrainOnly == true ? lab.DrainAsync(active, labStop.Token) :
                coalesced ? SchedulePresentationAsync(active, labStop.Token) : Task.CompletedTask));
        nativeJournal = journal;
        var crossoverTask = switching is null ? Task.CompletedTask :
            RunCrossoverAsync(active, observation, switching, labStop!.Token);
        subscriptionProbe = probe;
#if !PHYSICAL_PROGRAM_PROTECTION
        if (probe is { AssistedEnabled: true } && recoveryFault != "") BindOfflineFault(probe);
#endif
        if (active is CompatibilityEngine passiveEngine) BeginPassive(passiveEngine);
        lastConnectionUi = null;
        using var physicalStop = physical is null ? null : new CancellationTokenSource();
        var deadline = physical is null ? Task.FromResult<TimeSpan?>(null) :
            RunPhysicalDeadlineAsync(observation, active, physical.Duration, physicalStop!.Token);
        Refresh();
        if (options.Benchmark is not null) _ = RunBenchmarkAsync(observation);
        var labProtectTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        int labAction = 0;
        int labScreenshot = 0;
        (double Seconds, string Name)[] labScreens = [(12, "camera-protected"), (20, "waiting-composition"),
            (30.0, "black-with-osd"), (41, "camera-return-protected"), (43, "confirmed-still-protected"), (48, "explicitly-resumed")];
        bool isAttemptA = Path.GetFileName(options.Capture) == "A";
        labProtectTimer.Tick += (_, _) =>
        {
            if (options.LabVisual && labScreenshot < labScreens.Length &&
                active.Elapsed.TotalSeconds >= labScreens[labScreenshot].Seconds && options.Benchmark is { } labReport)
            {
                var shot = labScreens[labScreenshot++];
                SaveSnapshot(Path.Combine(Path.GetDirectoryName(labReport)!, $"studio-{shot.Name}.png"));
                nativeJournal?.Write("lab_visual", shot.Name, a: signal.ProgramHeld ? 1 : 0,
                    b: ResumeProgramButton.IsEnabled ? 1 : 0, c: signal.Last?.Sequence);
            }
            if (options.IntegratedNative)
            {
                var seconds = active.Elapsed.TotalSeconds;
                if ((labAction == 0 || labAction == 3) && ConfirmCameraButton.IsEnabled)
                {
                    ConfirmCamera(ConfirmCameraButton, new RoutedEventArgs());
                    labAction++;
                }
                else if ((labAction == 1 && seconds >= 2 || labAction == 4 && seconds >= 6) && ResumeProgramButton.IsEnabled)
                {
                    ResumeProgram(ResumeProgramButton, new RoutedEventArgs());
                    labAction++;
                }
                else if (labAction == 2 && seconds >= 4)
                {
                    SetManualProgramProtection();
                    labAction++;
                }
                return;
            }
            if (labAction == 0)
            {
                if (isAttemptA && active.Elapsed.TotalSeconds < 9.474) return;
                ProgramProtectionPicker.SelectedIndex = 0;
                SetManualProgramProtection();
                labAction++;
                if (!options.AccessUnitAssembler || !isAttemptA) labProtectTimer.Stop();
            }
            else if (labAction == 1 && active.Elapsed.TotalSeconds >= 42 && ConfirmCameraButton.IsEnabled)
            {
                nativeJournal?.Write("lab_confirm_action", "separate control invocation");
                ConfirmCamera(ConfirmCameraButton, new RoutedEventArgs());
                labAction++;
            }
            else if (labAction == 2 && active.Elapsed.TotalSeconds >= 46 && ResumeProgramButton.IsEnabled)
            {
                nativeJournal?.Write("lab_resume_action", "separate control invocation");
                ResumeProgram(ResumeProgramButton, new RoutedEventArgs());
                if (!options.LabVisual) labProtectTimer.Stop();
            }
        };
        if (options.LabActions) labProtectTimer.Start();
        try
        {
            await done;
            closingNote = StudioConnection.EndHint(active.EndReason, observation.ReplayEnded);
        }
        catch (Exception error)
        {
            observation.Technical = error.Message;
            closingNote = "SessionFailed";
        }
        finally
        {
            stopping = true;
            labProtectTimer.Stop();
            physicalStop?.Cancel();
            TimeSpan? deadlineStop = await deadline;
            if (labStop is not null)
            {
                await labStop.CancelAsync();
                await Task.WhenAll(labTasks, crossoverTask);
            }
            long replaced = active.Dispatcher.Dropped;
            var source = decodedGeometry;
            var sourceInput = inputFormat;
            var plan = lastPlan;
            StopSignal(active.Elapsed);
            ClearCoreSource();
            Refresh();
            var stats = performance?.Snapshot();
            var resources = measurement?.Complete(journal);
            if ((active as CompatibilityEngine)?.Integrated?.SignalDiagnostics is { } metrics)
            {
                (diagnosticEpochs, diagnosticOmitted) = metrics.Report();
                diagnosticFinalCounts = metrics.Totals();
                foreach (var epoch in diagnosticEpochs)
                {
                    journal?.Write("signal_epoch_summary", epoch.Epoch.Adaptive ? "adaptive" : "strict",
                        a: epoch.Epoch.Reception, b: epoch.Epoch.Decoder, c: epoch.Published, d: epoch.Copied);
                    journal?.Write("diagnostic_epoch_final", JsonSerializer.Serialize(epoch));
                }
                journal?.Write("diagnostic_epoch_omissions", a: diagnosticOmitted);
                journal?.Write("diagnostic_session_final", JsonSerializer.Serialize(new
                {
                    Counts = diagnosticFinalCounts, EpochSummaries = diagnosticEpochs.Length, OmissionSummaryEvents = 1
                }));
            }
            if (journal is not null)
            {
                double elapsed = active.Elapsed.TotalSeconds;
                journal.Write("studio_frames", a: observation.DecodeCount, b: presented, c: replaced, d: stats?.PendingFramesCleared);
                journal.Write("studio_fps", "milli_fps", a: (long)(1000 * observation.DecodeCount / elapsed),
                    b: (long)(1000 * presented / elapsed), c: (long)(1000 * elapsed));
                if (stats is not null)
                    journal.Write("studio_presentation_timing", "microseconds", a: Micros(stats.WritePixels.MeanMs),
                        b: Micros(stats.WritePixels.P95UpperMs), c: Micros(stats.RenderingInterval.P95UpperMs), d: stats.WritePixels.Count);
                ConnectionButton idle = StudioConnection.Button(false, false, options.Capture is not null, available, closingNote);
                if (options.SmartConnectionExperimental)
                {
                    var snapshot = ReadSmartConnection(null, null, TimeSpan.Zero) with { Stopping = false };
                    var idleView = StudioConnection.Smart(snapshot);
                    RecordConnectionUi(journal, idleView.State,
                        idleView.Button with { Enabled = idleView.Button.Enabled && !closing }, idleView.Hint);
                }
                else RecordConnectionUi(journal, StudioConnection.State(false, false, false, closingNote, null, null),
                    idle with { Enabled = idle.Enabled && !closing }, closingNote);
            }
            if (productionPhase != ProductionPhase.Disabled && assistedTicket.HasValue)
                CancelAssisted("reception_settled");
            RefreshPassive(active, observation, active.Elapsed, closed: true);
            nativeJournal = null;
            subscriptionProbe = null;
            if (journal is not null)
            {
                await journal.DisposeAsync();
                if (journal.Failure is { } failure) observation.Technical = failure;
            }
            FinishCoreAttempt((PersistentReceiver)active, journal!, observation.Technical);
            receiver = null;
            stopping = false;
            measurement = null;
            ClearVideo();
            Refresh();
            sessionSettled = null;
            settled.TrySetResult();
            if (Automated || physical is not null)
            {
                if (ExitCode == 0 && options.ExerciseOutput && options.OutputSnapshot is { } evidence)
                {
                    try { await ExerciseAfterEofAsync(observation, evidence); }
                    catch (Exception error) { exerciseResult = error.Message; ExitCode = 1; }
                }
                outputHost?.Stop();
                if ((options.Snapshot is not null && !snapshotSaved) || observation.PendingProcesses.Count != 0 ||
                    observation.Opens != 1 || observation.Closes != 1 || observation.DecodeCount == 0 ||
                    active.EndReason != ReceiverStopReason.CancellationRequested) ExitCode = 1;
                var result = new
                {
                    captured = snapshotSaved, language = preferences.Language, engine = preferences.Engine.ToString(),
                    layout = preferences.Layout.ToString(), profile = preferences.Profile.ToString(), framing = preferences.Framing.Mode.ToString(),
                    presented, sourcePresented, programPresented, decoded = observation.DecodeCount, vcl = observation.Vcl,
                    firstFrameMs = observation.FirstFrameMs, datagrams = observation.Packets, ack = observation.Acks,
                    units = observation.Units, errors = observation.Errors, diagnostic = observation.LastDiagnostic,
                    source, sourceInput, program = plan, replaced, synchronized = lastVerified, endReason = active.EndReason?.ToString(),
                    transportOpens = observation.Opens, transportCloses = observation.Closes,
                    decoderStarts = observation.DecoderStarts, decoderExits = observation.DecoderExits,
                    decoderPidsWithoutExit = observation.PendingProcesses.Keys.ToArray(), replayEnded = observation.ReplayEnded, stats, resources, exercise = exerciseResult,
                    output = outputHost?.Statistics(), outputExercise = outputExerciseResult,
                    nativeTrace = journal is null ? null : new { journal.FilePath, journal.Lost, journal.Failure, journal.EvidenceDirectory },
                    physicalBenchmark = physical is null ? null : new
                    {
                        requestedSeconds = physical.Duration.TotalSeconds, elapsedMs = active.Elapsed.TotalMilliseconds,
                        deadlineStopMs = deadlineStop?.TotalMilliseconds, firstPresentedMs = lab?.FirstPresentedMs,
                        copy = options.CopyRoute.ToString(), schedule = options.Schedule.ToString()
                    }
                };
                if (options.Snapshot is { } png) WriteResult(png + ".json", result);
                if ((physical?.ResultPath ?? options.Benchmark) is { } report)
                {
                    WriteResult(report, result);
                    if (lab is not null) WriteResult(report + ".presentation.json", lab.Result());
                    if (switching is not null) WriteResult(report + ".crossover.json", new
                    {
                        order = options.CrossoverOrder.ToString(), windows = switching.Windows
                    });
                }
                presentationLab = null;
                crossover = null;
                if (!closing) Close();
            }
        }

        static long? Micros(double? ms) => ms is { } value ? (long)Math.Round(value * 1000) : null;
    }

    private async Task<TimeSpan?> RunPhysicalDeadlineAsync(SessionView observation, IReceiverSession active,
        TimeSpan duration, CancellationToken cancellation)
    {
        var remaining = duration - active.Elapsed;
        try
        {
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining, cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return null; }
        if (cancellation.IsCancellationRequested || stopping || !ReferenceEquals(current, observation) ||
            !ReferenceEquals(receiver, active)) return null;
        var at = active.Elapsed;
        await StopAsync(StudioStopOrigin.Benchmark);
        return at;
    }

    private async Task DrainAsync(SessionView observation)
    {
        await Task.Delay(options.AccessUnitAssembler ? 4000 : 800);
        if (receiver is null || !ReferenceEquals(current, observation)) return;
        observation.ReplayEnded = true;
        await StopAsync(StudioStopOrigin.ReplayEnd);
    }

    private async Task StopAsync(StudioStopOrigin origin)
    {
        if (receiver is null) return;
        if (!stopping)
        {
            if(Internal18 && origin!=StudioStopOrigin.ReplayEnd) Black17("explicit_stop");
            InvalidateBinding();
            nativeJournal?.Write("studio_cancel_requested", origin.ToString());
            stopping = true;
            CancelAssisted("operator_cancelled");
            StopSignal(receiver.Elapsed);
            ClearCoreSource();
            Refresh();
        }
        try { await session.StopAsync(); }
        catch (Exception error) { if (current is not null) current.Technical = error.Message; }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        InvalidateBinding();
        if (canClose || receiver is null && strategicAvWork?.IsCompleted != false && recorderObserved?.IsCompleted != false && spout is null && spoutClosing?.IsCompleted != false) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        outputHost?.Stop();
        StopStrategicRecording("studio_closed");
        var spoutFinished = StopSpout05();
        Task? settled = sessionSettled?.Task;
        await StopAsync(StudioStopOrigin.Window);
        if (settled is not null) await settled;
        strategicLease?.Revoke();
        if (strategicAvWork is { } worker) await worker;
        DisposeStrategicGpu();
        if (recorderObserved is { } recording) await recording;
        await spoutFinished;
        HidePreview06();
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Normal);
        canClose = true;
        Close();
    }

    private void Render(object? sender, EventArgs e)
    {
        var active = receiver;
        if (active is not null && !stopping) performance?.RenderingTick();
        var lab = presentationLab;
        if (active is not null && !stopping && lab is not null && e is RenderingEventArgs rendering)
            lab.Render(active.Elapsed, rendering);
        if (lab?.DrainOnly == true || active is null || stopping ||
            (crossover?.Schedule ?? options.Schedule) == PresentationSchedule.Coalesced)
            return;
        if (options.RecoveryLab && integratedPresented is { } previous && Integrated?.Accepts(previous) == false)
        {
            if (continuousProgramLab) InvalidateSignal(active.Elapsed, "render_generation_fence");
            else
            {
                integratedPresented = null;
                ClearVideo();
            }
        }
        if (arrival06 && active is not PersistentReceiver)
        {
            if (options.RecoveryLab && active is CompatibilityEngine adaptive) PresentAdaptive(adaptive);
            return;
        }
        if (active is PersistentReceiver persistent)
        {
            if (freezeProbe) FreezeRender(e);
            RenderPersistent(persistent);
            return;
        }
        if (renderingSample && strategicPlan!.Case.StartsWith("perf-decode-", StringComparison.Ordinal))
        {
            if (active.Dispatcher.Frames.TryRead(out var sample)) sample.Dispose();
            return;
        }
        PresentFrame(active);
        if (options.RecoveryLab && active is CompatibilityEngine engine) PresentAdaptive(engine);
    }

    private async Task SchedulePresentationAsync(IReceiverSession active, CancellationToken cancellation)
    {
        bool running = true;
        long postedAt = 0;
        Action consume = () =>
        {
            running = !cancellation.IsCancellationRequested && !stopping && ReferenceEquals(receiver, active);
            if (!running) return;
            presentationLab?.Scheduled(active.Elapsed, Stopwatch.GetElapsedTime(postedAt));
            if (WindowState == WindowState.Minimized || !IsVisible)
            {
                if (active.Dispatcher.Frames.TryRead(out var suppressed)) suppressed.Dispose();
                return;
            }
            if (renderingSample && strategicPlan!.Case == "perf-fastdecode-1920")
            {
                if (active.Dispatcher.Frames.TryRead(out var decodedOnly)) decodedOnly.Dispose();
                return;
            }
            PresentFrame(active);
        };
        try
        {
            while (running && await active.Dispatcher.Frames.WaitToReadAsync(cancellation).ConfigureAwait(false))
            {
                postedAt = Stopwatch.GetTimestamp();
                // The sole producer of dispatch requests waits for completion before posting the next.
                await Dispatcher.InvokeAsync(consume, DispatcherPriority.Background, cancellation).Task.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    private readonly SourceId integratedSource = new(Guid.NewGuid());
    private long integratedTransportGeneration = 0;
    private PublicationStamp? integratedPresented;

    private IntegratedSession? Integrated => (receiver as CompatibilityEngine)?.Integrated;

    private void PresentFrame(IReceiverSession active)
    {
        if (RetiredStandbyCallback(active) || !active.Dispatcher.Frames.TryRead(out DecodedFrame? frame)) return;
        var integrated = (active as CompatibilityEngine)?.Integrated;
        using var publication = integrated?.EnterPublication(frame.IntegratedStamp);
        if (integrated is not null && publication is null)
        {
            integrated.SignalDiagnostics?.Observe(frame, SignalEpochDiagnostics.Event.Discarded);
            frame.Dispose();
            return;
        }
        var lab = presentationLab;
        var frameTaken = lab is null ? TimeSpan.Zero : active.Elapsed;
        bool transferred = false;
        try
        {
            var view = current;
            if (view?.State is ReceiverState.Recovering or ReceiverState.WaitingForAdapter or ReceiverState.Stopping or ReceiverState.Stopped)
                return;
            if (frame.Generation < view?.Generation) return;
            OutputFrameId id = new(frame.Generation, frame.DecoderGeneration, frame.Sequence);
            if (SmartConnect && view is not null)
            {
                var now = active.Elapsed;
                UpdateSignal(now, view);
                if (!signal.Accepts(id, frame.DecodedAtHost, now, frame.SynchronizationVerified)) return;
            }
            if (frame.Width is < 1 or > 4096 || frame.Height is < 1 or > 2160 ||
                frame.Stride != frame.Width * 4 || frame.Pixels.Length != frame.Stride * frame.Height)
            {
                if (SmartConnect) InvalidateSignal(active.Elapsed, "invalid_frame_buffer");
                else ClearVideo();
                if (view is not null) view.Technical = "invalid_frame_buffer";
                return;
            }
            var incoming = frame.InputFormat ?? current?.LegacyFormat;
            int sarN = frame.InputFormat?.SampleAspect?.Numerator ?? 1, sarD = frame.InputFormat?.SampleAspect?.Denominator ?? 1;
            var geometry = new VideoGeometry(frame.Width, frame.Height, sarN, sarD);
            bool geometryChanged = decodedGeometry != geometry || inputFormat != incoming;
            var target = bitmap;
            if (target is null || target.PixelWidth != frame.Width || target.PixelHeight != frame.Height)
                target = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
            bool arrayBacked = MemoryMarshal.TryGetArray(frame.Pixels, out ArraySegment<byte> segment) && segment.Offset == 0;
            byte[] pixels = arrayBacked
                ? segment.Array! : frame.Pixels.ToArray();
            var copyRoute = crossover?.Copy ?? options.CopyRoute;
            bool experimental = copyRoute != PresentationCopy.Original;
            long copyStarted = Stopwatch.GetTimestamp();
            if (experimental)
            {
                var remaining = SignalFreshness.ExpireAfter - (active.Elapsed - frame.DecodedAtHost);
                var copy = PresentationBitmap.Copy(target, pixels, frame.Stride, copyRoute, remaining);
                lab?.Copy(active.Elapsed, copy);
                if (copy.Outcome != CopyOutcome.Committed) return;
            }
            else
            {
                if (Strategic && !LegacyPerformance)
                {
                    if (!TryCopyBackBuffer(ref target, ref spareSource, pixels, frame.Width, frame.Height, frame.Stride))
                    {
                        sourceBusy++;
                        return;
                    }
                }
                else target.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), pixels, frame.Stride, 0);
                bitmap = target;
                if (lab is not null)
                    lab.Copy(active.Elapsed, new(CopyOutcome.Committed, Stopwatch.GetElapsedTime(copyStarted).TotalMilliseconds, 0, 0, 0, 0));
            }
            if (renderingSample) sourceWrite.Add(Stopwatch.GetElapsedTime(copyStarted).TotalMilliseconds);
            TimeSpan diagnosticCopy = options.RecoveryLab ? Stopwatch.GetElapsedTime(copyStarted) : default;
            var writeDuration = lab is null ? TimeSpan.Zero : Stopwatch.GetElapsedTime(copyStarted);
            if (SmartConnect)
            {
                if (view is not null && (experimental ||
                    view.Retirement is { } retirement && retirement != handledRetirement))
                {
                    var now = active.Elapsed;
                    UpdateSignal(now, view);
                    if ((!experimental && bitmap is null) || !signal.Accepts(id, frame.DecodedAtHost, now, frame.SynchronizationVerified))
                    {
                        if (experimental && ReferenceEquals(bitmap, target))
                            InvalidateSignal(now, "presentation_copy_expired", expired: true);
                        return;
                    }
                    geometryChanged |= bitmap is null;
                }
                signal.Presented(id, frame.DecodedAtHost);
                integratedPresented = frame.IntegratedStamp;
                EndAssist("fresh_image", active.Elapsed);
            }
            bitmap = target;
            integrated?.SignalDiagnostics?.Observe(frame, SignalEpochDiagnostics.Event.Copied, diagnosticCopy);
            ObserveStrictBitmap(frame);
            nativeJournal?.Presented(frame.Sequence, frame.Generation, frame.DecoderGeneration);
            if (frame.SynchronizationVerified) subscriptionProbe?.Presented(frame.DecoderGeneration);
            view?.RecordPresentation(active.Elapsed);
            performance?.Presented(frame.Sequence, Stopwatch.GetElapsedTime(copyStarted));
            lastVerified = frame.SynchronizationVerified;
            decodedGeometry = geometry;
            inputFormat = incoming;
            if (geometryChanged) ApplyFraming();
            if (presented == 0)
            {
                metricAt = active.Elapsed;
                lastByteCount = current?.Bytes ?? 0;
            }
            WaitOverlay.Visibility = Visibility.Collapsed;
            if (Strategic && lastVerified && integratedPresented is { } picture && priorStrict09 != picture.Generation)
                UpdateSignal07();
            if (!signal.ProgramHeld) ProgramWait.Visibility = Visibility.Collapsed;
            presented++;
            if (SourcePanel.IsVisible) sourcePresented++;
            if (ProgramPanel.IsVisible && !signal.ProgramHeld) programPresented++;
            lab?.Presented(active.Elapsed, frame, frameTaken - frame.DecodedAtHost, writeDuration,
                SourcePanel.IsVisible, ProgramPanel.IsVisible && !signal.ProgramHeld, !arrayBacked);
            if (frame.SynchronizationVerified) crossover?.FirstPicture.TrySetResult();
            if (StrategicAvActive) QueueStrategicAv(frame, active);
            else if (publication is not null && frame.SynchronizationVerified)
            {
                OfferStrategicRecording(frame.Pixels.Span, frame.Width, frame.Height, frame.Stride, frame.DecodedAtHost, active, frame.Lease);
                if (spout is not null && frame.Lease is { } lease && lastPlan is { } program)
                    PublishSpoutProgram(lease, frame.Width, frame.Height, frame.Stride, active, frame.DecodedAtHost, program);
            }
            if (!StrategicAvActive && outputHost?.WantFrame == true && (integrated is null || !signal.ProgramHeld))
            {
                outputHost.Publish(frame, active.Elapsed);
                transferred = true;
            }
            if (options.Snapshot is { } path && !snapshotSaved && presented >= 45)
            {
                try
                {
                    Refresh();
                    SaveSnapshot(path);
                    snapshotSaved = true;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine(error);
                    ExitCode = 1;
                }
                if (options.Benchmark is null || ExitCode != 0) _ = StopAsync(StudioStopOrigin.Benchmark);
            }
        }
        finally
        {
            if (!transferred) frame.Dispose();
        }
    }

    private void ClearVideo()
    {
        StopStrategicRecording("production_invalidated");
        spareSource = spareProgram = null;
        ProtectSpout05();
        if (StrategicAvActive) ClearStrategicAv();
        ClearCoreSource();
        outputHost?.Invalidate();
        outputSourceFps = 0;
        bitmap = null;
        decodedGeometry = null;
        inputFormat = null;
        lastPlan = null;
        UpdateGuide();
        SourceScreen.Show(null, default);
        ProgramScreen.Show(null, default);
        if (productionPhase != ProductionPhase.Disabled) RefreshProgramProtectionVisual();
        UpdateSignalOverlays();
        Raster.Detail = CropStatus.Detail = null;
        Raster.Show(MetricAvailability.Unknown);
        if (continuousProgramLab) UpdateContinuousProtection();
        else ProgramRaster.Show(MetricAvailability.Unknown);
        CropStatus.Show(MetricAvailability.Unknown);
    }

    private void Refresh()
    {
        var active = receiver;
        var view = current;
        bool replay = options.Capture is not null;
        var now = active?.Elapsed ?? TimeSpan.Zero;
        if (SmartConnect && active is not null && view is not null && !stopping) UpdateSignal(now, view);
        var image = SmartConnect && active is not null && !stopping ? signal.At(now) : ImageFreshness.Waiting;
        if (active is not null && bitmap is not null &&
            view?.State is (ReceiverState.Recovering or ReceiverState.WaitingForAdapter or ReceiverState.Stopping or ReceiverState.Stopped or ReceiverState.Synchronizing))
            ClearVideo();
        ObserveDiagnostics(active, view, now);
        NativeProgress? sync = view?.Sync;
        string state = StudioConnection.State(active is not null, stopping, bitmap is not null, closingNote, view?.State, sync?.Stage);
        if (image == ImageFreshness.Delayed && bitmap is not null) state = "ImageDelayed";
        if (image == ImageFreshness.Expired && sync?.Stage is null or NativeSyncStage.Streaming) state = "ImageExpired";
        string hintKey = active is null && closingNote is not null ? closingNote
            : state == "Waiting" && replay ? "ReplayHelp" : state + "Help";
        if (state == "WaitingIdr" && active is not null && sync is not null &&
            active.Elapsed - sync.At >= options.NativeSyncNotice)
            hintKey = "WaitingIdrLongHelp";
        SmartConnectionView? smart = options.SmartConnectionExperimental ? RefreshSmartConnectionControl(active, view, now) : null;
        if (smart is { } presentation)
        {
            state = presentation.State;
            hintKey = presentation.Hint;
        }
        if (diagnosticAdaptive)
        {
            state = "DiagnosticAdaptiveSource";
            hintKey = "AdaptiveUnverified";
        }
        else if (state != "Failed" && diagnosticDecoderState is "DecoderRetained" or "DecoderRetiring" or "DecoderRearmingNew")
        {
            state = diagnosticDecoderState;
            hintKey = state + "Help";
        }
        else if (state is "WaitingParameters" or "WaitingIdr" or "RearmingDecoder" && diagnosticDecoderState == "DecoderAdaptive")
        {
            state = "DecoderAdaptiveWaiting";
            hintKey = state + "Help";
        }
        else if (state == "RearmingDecoder" && diagnosticDecoderState is not null)
        {
            state = "DiagnosticWaitingIndependent";
            hintKey = state + "Help";
        }
        if (!Strategic && productionPhase == ProductionPhase.Disabled)
        {
            if (ConnectionState.Text != text[state]) Fade(ConnectionState);
            ConnectionState.Text = WaitTitle.Text = text[state];
            WaitDetail.Text = text[hintKey];
        }
        string tone = ConnectionTone(state);
        if (!Strategic)
        {
            SignalDot.Fill = ConnectionState.Foreground = (Brush)FindResource(tone);
            SignalDot.ToolTip = text[state];
        }
        SourceTransport.Text = text[replay && !physicalPersistent ? "TransportReplay" : "TransportUsb"];
        FooterNote.Text = preferencesWarning ? text["PrefsWarning"] : Strategic ? "" : diagnosticAdaptive ? text["AdaptiveUnverified"] : bitmap is not null ? text[lastVerified ? "Verified" : "Unverified"] : "";
        DeviceName.Text = replay ? text["TransportReplay"] : text[deviceState ?? "AdapterNotDetected"];
        if (replay) DeviceAddress.Text = text["LocalReady"];
        else if (deviceState is null) DeviceAddress.Text = text["PhysicalReady"];
        DetectButton.IsEnabled = !detecting && active is null;
        WelcomeButton.IsEnabled = CanReturnToWelcome;
        EnginePicker.IsEnabled = active is null && !options.PrivatePresentationBench &&
            !options.SmartConnectionExperimental && !options.ManualProgramProtection;
        WorkspacePicker.IsEnabled = !options.PrivatePresentationBench && options.PhysicalProgramProtection is null &&
            (active is null || !preferences.Engine.Experimental());
        ConnectionButton button = smart?.Button ?? ConnectionControl();
        ConnectButton.IsEnabled = button.Enabled && !closing &&
            (!PhysicalStartExhausted || active is not null);
        ConnectButton.Content = text[button.Label];
        ConnectButton.Visibility = IsAssisted ? Visibility.Collapsed : Visibility.Visible;
        ConnectButton.Tag = tone;
        if (nativeJournal is { } journal) RecordConnectionUi(journal, state, button with { Enabled = ConnectButton.IsEnabled }, hintKey);
        RefreshPassive(active, view, now);
        EngineHint.Text = text[preferences.Engine switch
        {
            StudioEngine.Native => "NativeHelp", StudioEngine.Native40 => "Native40Help",
            StudioEngine.Native80 => "Native80Help",
            StudioEngine.Compatibility => "LegacyHelp", _ => "AdvancedHelp"
        }];
        ProfileLabel.Text = text[ProfileKey(preferences.Profile)];

        if (active is not null && view is not null && bitmap is not null)
        {
            double seconds = (now - metricAt).TotalSeconds;
            if (seconds >= 1)
            {
                long bytes = view.Bytes;
                outputSourceFps = (view.DecodeCount - outputLastDecoded) / seconds;
                outputLastDecoded = view.DecodeCount;
                sourceWindowRate = (sourcePresented - lastSourceCount) / seconds;
                programWindowRate = (programPresented - lastProgramCount) / seconds;
                if (!options.RecoveryLab) ingressWindowRate = (bytes - lastByteCount) * 8.0 / seconds / 1_000_000;
                hasRateWindow = true;
                rateWindowStart = metricAt;
                metricAt = now;
                lastSourceCount = sourcePresented;
                lastProgramCount = programPresented;
                lastByteCount = bytes;
            }
        }
        var projection12 = active is PersistentReceiver persistent07 && !stopping ? ObservePersistent12(persistent07) : null;
        if (projection12 is { } metrics12) RefreshPersistentMetrics07(metrics12);
        else RefreshTelemetry(active is not null && !stopping ? view : null, now, state);
        RefreshSmartConnect(view, now, image);
        RefreshOutputControls();
        RefreshProductionStandby();
        UpdateStrategicConnection(projection12);
        RefreshStrategicRecorder();
        RefreshGpu06();
        RefreshPersistentUi();
        RefreshSpout05();
        LockCoreControls();
    }

    private void SaveSnapshot(string path)
    {
        if (Content is not FrameworkElement surface) return;
        surface.UpdateLayout();
        var rendered = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth), (int)Math.Ceiling(surface.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rendered.Render(surface);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(rendered));
        using var file = new FileStream(path, FileMode.CreateNew);
        png.Save(file);
    }

    private void RecordConnectionUi(NativeAttemptJournal journal, string state, ConnectionButton button, string? hint)
    {
        string label = text[button.Label];
        var currentUi = (state, button.Label, label, hint ?? state + "Help", button.Enabled);
        if (lastConnectionUi == currentUi) return;
        lastConnectionUi = currentUi;
        journal.Write("studio_ui", $"{state}|{button.Label}|{label}|{currentUi.Item4}", a: button.Enabled ? 1 : 0);
    }

    private sealed record NativeProgress(NativeSyncStage Stage, TimeSpan At);
    private sealed record DecoderRetirement(TimeSpan At, OutputFrameId Frame, string Reason);

    private sealed class SessionView(bool legacy, StudioMeasurement? measurement, bool countVcl, bool watchSignal,
        StudioPresentationLab? lab, bool diagnostics = false)
    {
        public readonly ConcurrentDictionary<int, byte> PendingProcesses = new();
        private readonly H264Synchronizer? legacyGeometry = legacy ? new() : null;
        private LegacyRaster? legacyRaster;
        private NativeProgress? sync;
        public NativeProgress? Sync => Volatile.Read(ref sync);
        private long packets, bytes, generation, acks, units, vcl, decodeCount, firstFrameTicks, errors;
        private long videoAt = -1, decodeAt = -1, rxAt = -1, videoRxAt = -1, presentationAt = -1, assemblyAt = -1, activeDecoder;
        public bool HasSignalTiming => watchSignal;
        public TimeSpan? AssemblyAt => ReadTime(ref assemblyAt);
        private DecoderRetirement? retirement;
        public TimeSpan? VideoAt => ReadTime(ref videoAt);
        public TimeSpan? DecodeAt => ReadTime(ref decodeAt);
        public TimeSpan? RxAt => ReadTime(ref rxAt);
        public TimeSpan? VideoRxAt => ReadTime(ref videoRxAt);
        public TimeSpan? PresentationAt => ReadTime(ref presentationAt);
        public long DecoderGeneration => Interlocked.Read(ref activeDecoder);
        public DecoderRetirement? Retirement => Volatile.Read(ref retirement);
        private int state = (int)ReceiverState.Disconnected, confirmed;
        public long Packets => Interlocked.Read(ref packets);
        private readonly object rxCounters = new();
        private long wireBytes, payloadBytes;
        public (long Wire, long Payload) ReadRxBytes()
        {
            lock (rxCounters) return (wireBytes, payloadBytes);
        }
        public long Bytes => Interlocked.Read(ref bytes);
        public long Acks => Interlocked.Read(ref acks);
        public long Units => Interlocked.Read(ref units);
        public long Vcl => Interlocked.Read(ref vcl);
        public long DecodeCount => Interlocked.Read(ref decodeCount);
        public long Errors => Interlocked.Read(ref errors);
        public double FirstFrameMs => TimeSpan.FromTicks(Interlocked.Read(ref firstFrameTicks)).TotalMilliseconds;
        public H264Format? LegacyFormat => Volatile.Read(ref legacyRaster)?.Format;
        public long Generation => Interlocked.Read(ref generation);
        public ReceiverState State => (ReceiverState)Volatile.Read(ref state);
        public bool Confirmed => Volatile.Read(ref confirmed) != 0;
        public volatile string Technical = "—";
        public volatile string? LastDiagnostic;
        public bool ReplayEnded { get; set; }
        public int Opens { get; private set; }
        public int Closes { get; private set; }
        public int DecoderStarts { get; private set; }
        public int DecoderExits { get; private set; }

        public void RecordPresentation(TimeSpan at) => Interlocked.Exchange(ref presentationAt, at.Ticks);

        public void Observe(ReceiverTrace trace)
        {
            if (trace.Code == "datagram")
            {
                Interlocked.Increment(ref packets);
                if (diagnostics)
                {
                    int length = trace.Payload.Length;
                    lock (rxCounters)
                    {
                        wireBytes += length;
                        if (length >= 20 && trace.Payload.Span[6] == 2) payloadBytes += length - 20;
                    }
                }
                if (watchSignal)
                {
                    Interlocked.Exchange(ref rxAt, trace.Elapsed.Ticks);
                    if (trace.Payload.Length >= 7 && trace.Payload.Span[6] == 2)
                        Interlocked.Exchange(ref videoRxAt, trace.Elapsed.Ticks);
                }
                return;
            }
            if (trace.Code == "ack_sent") { Interlocked.Increment(ref acks); return; }
            if (trace.Code == "decoded_frame")
            {
                if (Interlocked.Increment(ref decodeCount) == 1) Interlocked.Exchange(ref firstFrameTicks, trace.Elapsed.Ticks);
                if (watchSignal) Interlocked.Exchange(ref decodeAt, trace.Elapsed.Ticks);
                lab?.ObserveDecoded(trace.Elapsed, trace.Width, trace.Height);
                return;
            }
            if (trace.Code == "annex_b_unit")
            {
                Interlocked.Exchange(ref assemblyAt, trace.Elapsed.Ticks);
                Interlocked.Increment(ref units);
                Interlocked.Add(ref bytes, trace.Payload.Length);
                bool hasVcl = (countVcl || watchSignal) && H264AnnexB.Enumerate(trace.Payload).Any(nal => nal.Type is 1 or 5);
                if (hasVcl)
                {
                    if (countVcl) Interlocked.Increment(ref vcl);
                    if (watchSignal) Interlocked.Exchange(ref videoAt, trace.Elapsed.Ticks);
                }
                lab?.ObserveUnit(trace.Elapsed, trace.Payload.Length, hasVcl);
                if (legacyGeometry?.Inspect(trace.Payload).Format is { } format && LegacyFormat != format)
                    Volatile.Write(ref legacyRaster, new LegacyRaster(format));
                return;
            }
            lab?.ObserveLifecycle(trace);
            if (trace.Code == "transport_opened") Opens++;
            if (trace.Code == "transport_closed") Closes++;
            if (trace.Process is { } process)
            {
                measurement?.SampleDecoder(process);
                if (process.Code == "decoder_process_started") { PendingProcesses.TryAdd(process.Pid, 0); DecoderStarts++; }
                if (process.Code == "decoder_process_exited") { PendingProcesses.TryRemove(process.Pid, out _); DecoderExits++; }
            }
            if (trace.Event?.State is { } nextState)
            {
                Volatile.Write(ref state, (int)nextState);
                Interlocked.Exchange(ref generation, trace.Generation);
                if (nextState == ReceiverState.Subscribing) Volatile.Write(ref confirmed, 0);
                if (nextState == ReceiverState.Stopped) Interlocked.Exchange(ref activeDecoder, 0);
                Technical = trace.Code;
            }
            if (watchSignal && trace.Event?.RetiredDecoderGeneration is { } decoder)
            {
                Interlocked.Exchange(ref activeDecoder, 0);
                Volatile.Write(ref retirement, new(trace.Elapsed, new(trace.Generation, decoder, long.MaxValue), trace.Event.Detail!));
            }
            if (trace.Event?.StartedDecoderGeneration is { } started) Interlocked.Exchange(ref activeDecoder, started);
            if (trace.Event?.NativeStage is { } stage) Volatile.Write(ref sync, new(stage, trace.Elapsed));
            if (trace.Code == "session_confirmed") Volatile.Write(ref confirmed, 1);
            if (trace.Code is "generation_failed" or "decoder_message")
            {
                Interlocked.Increment(ref errors);
                Technical = LastDiagnostic = trace.Event?.Detail ?? trace.Code;
            }
        }

        private static TimeSpan? ReadTime(ref long storage)
        {
            long ticks = Interlocked.Read(ref storage);
            return ticks < 0 ? null : TimeSpan.FromTicks(ticks);
        }

        private sealed record LegacyRaster(H264Format Format);
    }
}

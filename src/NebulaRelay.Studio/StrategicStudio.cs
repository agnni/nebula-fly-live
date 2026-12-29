using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NebulaRelay.Output;
using NebulaRelay.Receiver;
using NebulaRelay.StrategicLab;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private sealed record StrategicPlan(string Output, string Case = "interactive", string Language = "es",
        string? PreferencesRoot = null, bool Inventory = true, bool OwnerAuthorized = false, string? RunId = null, bool ReduceMotion = true, string? CandidateSha256 = null, string? FieldProfile = null, bool ForegroundReview = false);
    private sealed record PersistentIntent(bool Connect, bool AutomaticR1);
    private sealed record StrategicEvent(long Tick, string State, long Transport, string? Detail);
    private StrategicPlan? strategicPlan;
    private bool LongRecoveryLab => strategicPlan?.Case is "persistent-long-lab" or "persistent-long-review" or "persistent-transition-lab";
    private bool SmartAcquisition14 => strategicPlan?.Case.StartsWith("persistent-smart-", StringComparison.Ordinal) == true;
    private bool SingleReplay12 => SmartAcquisition14 || strategicPlan?.Case is "persistent-long-review" or "persistent-review-end";
    private bool FieldEvidence13 => CoreAvailable || physicalPersistent || strategicPlan?.Case == "persistent-field-short";
    private bool FieldAv13 => strategicPlan?.Case is "field-av" or "field-av-proof";
    private bool ColdLaboratory => FieldEvidence13 || LongRecoveryLab || physicalPersistent || SingleReplay12 || strategicPlan?.Case == "persistent-short-spontaneous" || strategicPlan?.Case.StartsWith("persistent-cold-", StringComparison.Ordinal) == true;
    private bool ProtectedPhysical08 => ColdLaboratory || strategicPlan?.Case is "persistent-evidence" or "persistent-i08-return";
    private long physicalEvidenceStart;
    private int physicalEvidenceAttempts;

    private TimeSpan? StrategicEvidenceBudget()
    {
        if (strategicPlan?.Case == "persistent-evidence") return TimeSpan.FromSeconds(2);
        if (!ColdLaboratory) return null;
        if (physicalEvidenceStart == 0) physicalEvidenceStart = Stopwatch.GetTimestamp();
        var remaining = TimeSpan.FromSeconds(FieldEvidence13 ? BatteryBenchLimits.FieldEvidenceSeconds : 180) - Stopwatch.GetElapsedTime(physicalEvidenceStart);
        return ++physicalEvidenceAttempts <= 16 && remaining > TimeSpan.FromMilliseconds(100) ? remaining : null;
    }
    private PersistentIntent strategicIntent = new(false, false);
    private string? strategicIntentFile;
    private SubscriptionRecovery.AutomaticRecoveryLease? strategicLease;
    private DispatcherTimer? strategicTimer;
    private AdapterObservation strategicAdapter;
    private readonly List<StrategicEvent> strategicEvents = [];
    private readonly List<EvidenceReplay> strategicTapes = [];
    private long strategicLastInventory, strategicRetentionStarted;
    private bool strategicBusy, strategicSawStrict, strategicHadHealthyFrame, strategicInventoryBusy, strategicFinished;
    private string? strategicStatus;
    private CheckBox? strategicAutomaticCheckbox;
    private bool Strategic => CoreAvailable || strategicPlan is not null;
    private bool PersistStrategicIntent => strategicPlan?.Case is "interactive" or "intent" or "field-av";
    private bool StrategicAutomatic => Strategic && strategicIntent.AutomaticR1 && strategicIntent.Connect;
    private bool StrategicAdaptive => IsAdaptiveCase(strategicPlan?.Case);
    private static bool IsAdaptiveCase(string? name) => name is "renewal" or "revoke" or "uncertain" or "protect-loss" or "spontaneous" or "interactive";

    internal static int RunStrategic(string planPath, bool physical = false)
    {
        string bank = Path.GetFullPath(Portable05 ? PrivateLab : "artifacts/phase-strategic-native/bench-14") + Path.DirectorySeparatorChar;
        var plan = JsonSerializer.Deserialize<StrategicPlan>(File.ReadAllText(planPath))
            ?? throw new InvalidDataException("Missing Studio plan.");
        string output = Path.GetFullPath(plan.Output);
        if (physical || plan.Inventory || !SmartReplayAllowed14(plan.Case))
            throw new ArgumentException("Integration 14 accepts only the isolated Smart Acquisition replays.");
        if (physical)
        {
            if (!plan.OwnerAuthorized || !plan.Inventory || plan.Case != "interactive" || plan.PreferencesRoot is not null ||
                !Guid.TryParseExact(plan.RunId, "N", out var runId) || plan.FieldProfile is not ("short" or "cold"))
                throw new ArgumentException("Cold physical launch requires explicit authorization and a preflight run.");
            string run = Path.Combine(bank, "physical", $"i13-{runId:N}");
            if (!Path.GetFullPath(planPath).Equals(Path.Combine(run, "launch.json"), StringComparison.OrdinalIgnoreCase) ||
                !output.Equals(Path.Combine(run, "studio"), StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(Path.Combine(run, "preflight.json")))
                throw new ArgumentException("Physical run identity does not match its preflight.");
            using var receipt = JsonDocument.Parse(File.ReadAllText(Path.Combine(run, "preflight.json")));
            var checkedPlan = receipt.RootElement;
            var preflightAt = checkedPlan.GetProperty("utc").GetDateTimeOffset();
            var age = DateTimeOffset.UtcNow - preflightAt;
            string manifest = Path.Combine(AppContext.BaseDirectory, "..", "release.sha256");
            string actualSeal = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(manifest)));
            if (!checkedPlan.GetProperty("readyForPhysical").GetBoolean() || checkedPlan.GetProperty("profile").GetString() != plan.FieldProfile ||
                checkedPlan.GetProperty("runId").GetString() != plan.RunId || age < TimeSpan.Zero || age > TimeSpan.FromMinutes(3) ||
                !actualSeal.Equals(plan.CandidateSha256, StringComparison.OrdinalIgnoreCase) ||
                !actualSeal.Equals(checkedPlan.GetProperty("candidateSha256").GetString(), StringComparison.OrdinalIgnoreCase) ||
                checkedPlan.GetProperty("captureSeconds").GetInt32() != BatteryBenchLimits.FieldEvidenceSeconds ||
                checkedPlan.GetProperty("retentionSeconds").GetInt32() != (int)RecoveryWindow07.Retention.TotalSeconds ||
                checkedPlan.GetProperty("adapters").GetArrayLength() != 1 ||
                !Path.Combine(checkedPlan.GetProperty("candidate").GetString()!, "studio").Equals(
                    AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Connected preflight must identify the exact candidate.");
        }
        if (!output.StartsWith(bank, StringComparison.OrdinalIgnoreCase) || Directory.Exists(output) ||
            !PersistentCase(plan.Case) && !plan.Case.StartsWith("perf-", StringComparison.Ordinal) && plan.Case is not ("spout" or "spout-extended" or "sustained-1440" or "sustained-1920" or "interactive" or "intent" or "cycle" or "renewal" or "revoke" or "uncertain" or "protect-loss" or "spontaneous" or "av" or "gpu" or "gpu-fault" or "recorder" or "recorder-protect" or "recorder-close" or "output" or "field-av" or "field-av-proof") ||
            plan.Language is not ("es" or "en") || (plan.Case is "field-av" or "field-av-proof") && plan.FieldProfile is not ("1440" or "1920") || physical && (plan.Case != "interactive" || !plan.Inventory))
            throw new ArgumentException("Use a new offline Studio session and a supported case.");
        string config = Path.GetFullPath(plan.PreferencesRoot ?? Path.Combine(output, "config"));
        if (!config.StartsWith(bank, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Preferences must remain in the isolated laboratory.");
        Directory.CreateDirectory(output);
        Directory.CreateDirectory(config);
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var translation = new StudioText(app);
        translation.SetLanguage(plan.Language);
        string ffmpeg = Path.GetFullPath(Portable05 ? Path.Combine(AppContext.BaseDirectory, "sealed-decoder", "ffmpeg.exe") : "artifacts/phase-02c/runtime/ffmpeg/ffmpeg.exe");
        var options = StudioOptions.Parse(["--offline", Portable05 ? Path.Combine(PrivateLab, "fixtures") : "artifacts/phase-05d-d/bench-01/fixtures/clean", "--engine", "native",
            "--language", plan.Language, "--workspace", "engineering", "--view", "dual", "--profile", "balanced",
            "--framing", "native", "--format", "native", "--ffmpeg", ffmpeg, "--manual-program-protection",
            "--native-trace", Path.Combine(output, "trace"), "--protocol-evidence", Path.Combine(output, "protocol"),
            "--preferences", Path.Combine(config, "studio.settings.json")]) with
        {
            IntegratedNative = true, IntegratedR1 = true, AdaptiveRecovery = IsAdaptiveCase(plan.Case),
            AccessUnitAssembler = true, RecoveryLab = true, NativeSyncLimit = plan.Case == "cycle" ? TimeSpan.FromSeconds(3) : null
        };
        var prefs = StudioPreferences.Load(options.PreferencesPath, translation.Culture) with
        {
            Language = plan.Language, Workspace = Workspace.Engineering, Engine = StudioEngine.Native,
            Layout = MonitorLayout.Dual, ReduceMotion = plan.ReduceMotion, SafeProgramPattern = OutputMode.Black,
            Framing = new()
        };
        var window = new StudioWindow(options, prefs, translation, showWelcome: false)
        {
            strategicPlan = plan, physicalPersistent = physical, continuousProgramLab = true, strategicIntentFile = Path.Combine(config, "connection-intent.json")
        };
        if (!physical && window.PersistStrategicIntent && File.Exists(window.strategicIntentFile))
        {
            try { window.strategicIntent = JsonSerializer.Deserialize<PersistentIntent>(File.ReadAllText(window.strategicIntentFile!)) ?? new(false, false); }
            catch (JsonException) { window.strategicIntent = new(false, false); }
            if (plan.Case is "interactive" or "field-av") window.strategicIntent = window.strategicIntent with { Connect = false };
        }
        window.r1ValidationTransport = () => window.CreateStrategicReplay();
        if (window.ColdLaboratory)
        {
            window.productionSession = Guid.NewGuid();
            window.signal.ProtectProgram(OutputMode.Black);
            window.OpenProductionControls("cold_black_only");
            window.UpdateContinuousProtection();
        }
        else
        {
            window.OpenProductionStandbyLab();
            window.OpenContinuousProgramControls();
            if (window.FieldAv13) window.outputHost?.Stop();
        }
        window.InstallStrategicControls();
        if (window.PersistStrategicIntent && !plan.Inventory)
            window.SetStrategicAdapter(new(1, -1));
        if (plan.ForegroundReview && plan.Case is not ("persistent-review-end" or "persistent-field-short"))
            throw new ArgumentException("Foreground review requires a designated offline fixture.");
        if (plan.ForegroundReview)
        {
            window.persistentOption!.IsChecked = true;
            window.SetStrategicAdapter(new(1, -1));
        }
        bool manual = plan.ForegroundReview || plan.Case is "interactive" or "persistent-long-review" or "field-av";
        if (window.LongRecoveryLab && manual)
        {
            window.persistentOption!.IsChecked = true;
            window.SetStrategicAdapter(new(1, 44));
        }
        bool success = manual;
        string? failure = null;
        if (!manual)
        {
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.Loaded += async (_, _) =>
            {
                try
                {
                    await window.CheckStrategicScenario(plan.Case);
                    success = true;
                }
                catch (Exception error)
                {
                    failure = error.ToString();
                }
                finally { window.Close(); }
            };
        }
        app.Run(window);
        window.SaveProductionClosure(output);
        window.SaveFreezeProbe(output);
        File.WriteAllText(Path.Combine(output, "RESULTS.json"), JsonSerializer.Serialize(new
        {
            Success = success && window.strategicTapes.All(tape => tape.Closed),
            Failure = failure, plan.Case, plan.Language, window.strategicEvents,
            Transports = window.strategicTapes.Select(tape => new { tape.SessionId, tape.Rx, tape.Ack, tape.Closed, tape.Subscriptions }),
            Window = window.connectionWindowId, ProgramHeld = window.signal.ProgramHeld, window.adaptiveCopies,
            ProgramMode = window.EffectiveProgramProtection?.ToString(), ProgramCopies = window.programPresented,
            ResumeEnabled = window.ResumeProgramButton.IsEnabled, ProtectedPhysical08 = window.ProtectedPhysical08, ColdLaboratory = window.ColdLaboratory,
            ActualExternalOutput = window.outputHost is { Simulated: false } external && external.Control.Active is not null,
            Processed = window.StrategicAvReceipt(), Recorder = window.recorderReceipt,
            Simulated = window.outputHost?.Statistics(), Ui = window.sprintUi, ExternalOutput = false,
            Persistent = window.persistentRuns.Select(run => run.Read()),
            ReplayComplete = window.strategicEvents.Any(row => row.State == "I12ReplayComplete"),
            ConnectionIntentAtExit = window.intentWhenClosing12, FieldProfile = plan.FieldProfile,
            ProductionSession = window.productionSession,
            DiagnosticChecks = window.diagnosticChecks12,
            PersistentReplay = window.persistentTapes.Select(tape => new { tape.Copies, tape.Subscriptions, tape.Acks, tape.Remapped, tape.Closed }),
            Sustained = window.studio04Sustained, Performance = window.studio05Performance, Gpu06 = window.GpuReceipt06(), Spout = window.spoutReceipt, SpoutChecks = window.spoutChecks,
            RetryPolicy = "persistent_intent_bounded_backoff", PhysicalTransportEnabled = physical
        }, new JsonSerializerOptions { WriteIndented = true }));
        return success && window.strategicTapes.All(tape => tape.Closed) &&
            window.persistentRuns.All(attempt => attempt.Read() is { Closed: true, Owner: 0 }) ? 0 : 1;
    }

    private EvidenceReplay CreateStrategicReplay()
    {
        if (strategicTapes.Count > 0 && !strategicTapes[^1].Closed)
            throw new InvalidOperationException("Overlapping Studio transport.");
        var selected = strategicPlan!.Case switch
        {
            "cycle" => new[] { "strict.bin", "dependent.bin", "strict-return-1.bin", "strict-return-2.bin" },
            "renewal" or "revoke" or "uncertain" or "protect-loss" or "spontaneous" => ["b5-1-assisted.bin"],
            "av" or "gpu" or "gpu-fault" or "recorder" or "recorder-protect" or "recorder-close" or "output" => ["strict.bin"],
            _ => new[] { "strict.bin", "strict-return-1.bin", "strict-return-2.bin" }
        };
        string file = Path.Combine("artifacts/phase-strategic-native/bench-01/candidate-06/fixtures",
            selected[strategicTapes.Count % selected.Length]);
        if (strategicPlan.Case is "sustained-1440" or "sustained-1920")
            file = Path.Combine("artifacts/phase-strategic-native/bench-04/sustained-inputs", strategicPlan.Case[10..] + ".bin");
        if (Portable05) file = Replay05(Path.GetFileName(file), file);
        if (FieldAv13)
            file = Path.Combine("artifacts/phase-strategic-native/bench-04/sustained-inputs", strategicPlan.FieldProfile + ".bin");
        if (PerformanceCase)
            file = Path.Combine("artifacts/phase-strategic-native/bench-05/inputs", strategicPlan.Case.Split('-')[^1] + ".bin");
        var tape = new EvidenceReplay(file, relativeRenewal: StrategicAdaptive,
            fault: strategicPlan.Case == "uncertain" ? "uncertain" : "", explicitStop: true);
        strategicTapes.Add(tape);
        validationTape = tape;
        return tape;
    }

    private void InstallStrategicControls()
    {
        strategicAutomaticCheckbox = null;
        strategicTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(75) };
        strategicTimer.Tick += (_, _) => TickStrategic();
        Closed += (_, _) =>
        {
            intentWhenClosing12 = strategicIntent.Connect;
            strategicFinished = true;
            strategicTimer.Stop();
            strategicLease?.Revoke();
            ChangeStrategicIntent(false, stopReception: false);
        };
        strategicTimer.Start();
    }

    private void ChangeStrategicIntent(bool connect, bool? automatic = null, bool stopReception = true)
    {
        var next = new PersistentIntent(connect, automatic ?? strategicIntent.AutomaticR1);
        if (next == strategicIntent) return;
        if (connect && !strategicIntent.Connect && SourceOnly)
        {
            if (!CoreAvailable || !CoreSafe() || WelcomeVisible || strategicBusy || sessionSettled is not null) return;
            if (liveLink == null) coreTapeIndex = 0;
            coreStarts++;
        }
        if (connect != strategicIntent.Connect)
        {
            supervisor07.Reset();
            stoppedByOperator07 = !connect;
            priorStrict09 = null;
            strictRecovered09 = false;
            priorColdAttempt = null;
            priorColdEpoch = 0;
            fatal07 = false;
        }
        if (!next.Connect && liveLink != null)
        {
            sourceBridge?.Dispose();sourceBridge=null;
            InvalidateBinding();
            if(Internal18) { Black17("disconnect"); ContinuityChoice.IsChecked=false; }
            available = false;
            strategicAdapter = default;
        }
        strategicIntent = next;
        if (strategicAutomaticCheckbox is not null) strategicAutomaticCheckbox.IsChecked = next.AutomaticR1;
        strategicLease?.Revoke();
        strategicLease = next is { Connect: true, AutomaticR1: true } ? new() : null;
        if (PersistStrategicIntent)
        {
            try
            {
                string staging = strategicIntentFile! + ".tmp";
                File.WriteAllText(staging, JsonSerializer.Serialize(next));
                File.Move(staging, strategicIntentFile!, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                preferencesWarning = true;
                SetStrategicStatus("StrategicStandby", error.GetType().Name);
            }
        }
        if (!connect && stopReception && receiver is not null && !stopping) _ = StopAsync(StudioStopOrigin.Button);
        Refresh();
    }

    private async void TickStrategic()
    {
        if (closing || strategicFinished) return;
        sourceBridge?.Expire();
        if (liveLink is { } link && strategicIntent.Connect)
        {
            if (strategicInventoryBusy) return;
            if (strategicLastInventory == 0 || Stopwatch.GetElapsedTime(strategicLastInventory) >= TimeSpan.FromSeconds(1))
                await RefreshStandardLink(link);
        }
        if (closing || strategicFinished) return;
        if (!strategicIntent.Connect || productionPhase != ProductionPhase.Ready)
        {
            SetStrategicStatus("StrategicStandby");
            return;
        }
        if (!strategicAdapter.Available)
        {
            SetStrategicStatus("StrategicLink");
            return;
        }
        if (receiver is null && sessionSettled is null)
        {
            if (strategicBusy || supervisor07.ReplayComplete) return;
            if (!supervisor07.Ready(supervisorClock07.Elapsed, strategicIntent.Connect, strategicAdapter.Available, sessionSettled is null) || fatal07)
            {
                SetStrategicStatus(supervisor07.Cooling || supervisor07.PausedAfterBurst ? "StrategicExternal" : "StrategicRetry");
                return;
            }
            strategicBusy = true;
            strategicSawStrict = strategicHadHealthyFrame = false;
            strategicRetentionStarted = 0;
            strategicLease?.Revoke();
            strategicLease = StrategicAutomatic ? new() : null;
            SetStrategicStatus("StrategicAcquire");
            _ = RunStrategicAttempt();
            return;
        }
        if (receiver is PersistentReceiver alternative && !stopping)
        {
            ObservePersistentStatus(alternative);
            return;
        }
        if (receiver is not { } active || Integrated is not { } authority || stopping) return;
        if (FieldAv13 && validationTape?.Exhausted == true)
        {
            _ = StopAsync(StudioStopOrigin.ReplayEnd);
            return;
        }
        var facts = authority.ObserveRecovery();
        var state = facts.Snapshot;
        if (state.Reference == ReferenceConfidence.IndependentVerified && bitmap is not null)
        {
            strategicSawStrict = true;
            strategicHadHealthyFrame |= sourcePresented >= 20;
            SetStrategicStatus("StrategicStrict");
            return;
        }
        if (state.Reference == ReferenceConfidence.CompatibleUnverified && diagnosticAdaptive)
        {
            SetStrategicStatus("AdaptiveUnverified");
            return;
        }
        if (facts.Retained && strategicRetentionStarted == 0) strategicRetentionStarted = Stopwatch.GetTimestamp();
        if (StrategicAutomatic && strategicLease is { } lease && subscriptionProbe is { } probe &&
            state.Reference == ReferenceConfidence.Unknown && probe.RequestAutomatic(lease))
            SetStrategicStatus("StrategicRenew");
        else if (strategicSawStrict && subscriptionProbe?.Pending != true && subscriptionProbe?.Active != true &&
                 facts.LastAdmittedVcl > 0 && Stopwatch.GetElapsedTime(facts.LastAdmittedVcl) > TimeSpan.FromSeconds(2.5) &&
                 (!StrategicAutomatic || strategicRetentionStarted > 0 && !facts.Retained))
            _ = StopAsync(StudioStopOrigin.ReplayEnd);
        else if (subscriptionProbe?.Pending != true && subscriptionProbe?.Active != true)
            SetStrategicStatus(state.TransportReady ? "StrategicAccess" : "StrategicAcquire");
    }

    private async Task RunStrategicAttempt()
    {
        // StartAsync is the only owner which opens StudioSession.
        long ticket = supervisor07.Revision;
        Task attempt;
        try { attempt = StartAsync(); }
        catch (Exception error)
        {
            fatal07 = error is DllNotFoundException or BadImageFormatException or UnauthorizedAccessException;
            supervisor07.Finished(ticket, supervisorClock07.Elapsed, false, strategicIntent.Connect);
            SetStrategicStatus("StrategicRetry", error.GetType().Name);
            strategicBusy = false;
            return;
        }
        try { await attempt; }
        catch (Exception error)
        {
            if (ticket == supervisor07.Revision)
                fatal07 = error is DllNotFoundException or BadImageFormatException or UnauthorizedAccessException;
            SetStrategicStatus("StrategicRetry", error.GetType().Name);
        }
        finally { strategicBusy = false; }
        if (ticket == supervisor07.Revision && strategicIntent.Connect &&
            liveLink == null && coreTapeIndex >= coreTapes.Length)
        {
            supervisor07.CompleteReplay();
            SetStrategicStatus("I12ReplayComplete");
        }
        else
            supervisor07.Finished(ticket, supervisorClock07.Elapsed, strategicHadHealthyFrame, strategicIntent.Connect);
    }

    private void SetStrategicAdapter(AdapterObservation observation)
    {
        if (strategicAdapter == observation) return;
        strategicAdapter = observation;
        if(observation.CompatibleCount!=0 && observation.BindingKey!=sourceBridge?.Key)
        {sourceBridge?.Dispose();sourceBridge=null;}
        if (grantedLink!=null && continuityGrant.HasValue && !LinkGranted) Black17("different_link");
        available = observation.Available;
        simulatedAcquisitionAvailable = observation.Available;
        strategicLease?.Revoke();
        supervisor07.Reset();
        if (receiver is not null && !stopping) _ = StopAsync(StudioStopOrigin.ReplayEnd);
        if (IsLoaded) Refresh();
    }

    private void SetStrategicStatus(string key, string? detail = null)
    {
        if (strategicStatus == key && detail is null) return;
        strategicStatus = key;
        if (strategicEvents.Count < 512)
            strategicEvents.Add(new(Stopwatch.GetTimestamp(), key, transportOrdinal07, detail));
        UpdateStrategicConnection();
    }

    private void UpdateStrategicConnection(PersistentObservation12? observed = null)
    {
        if (!Strategic) return;
        PassivePanel.Visibility = Visibility.Visible;
        PassiveManualCaption.Visibility = Visibility.Collapsed;
        DetectButton.Visibility = ConnectButton.Visibility = Visibility.Collapsed;
        PassiveConnectionButton.Visibility = productionPhase == ProductionPhase.Standby ? Visibility.Collapsed : Visibility.Visible;
        PassiveConnectionButton.IsEnabled = CoreAvailable && !closing && !stopping && productionPhase == ProductionPhase.Ready &&
            (strategicIntent.Connect || !strategicBusy && sessionSettled is null);
        string action = text[strategicIntent.Connect ? "StrategicDisconnect" : "PassiveConnect"];
        if (!Equals(PassiveConnectionButton.Content, action)) PassiveConnectionButton.Content = action;
        if (System.Windows.Automation.AutomationProperties.GetName(PassiveConnectionButton) != action)
            System.Windows.Automation.AutomationProperties.SetName(PassiveConnectionButton, action);
        UpdateSignal07(observed);
        string help = (string)PassiveConnectionHint.ToolTip;
        if (System.Windows.Automation.AutomationProperties.GetHelpText(PassiveConnectionButton) != help)
            System.Windows.Automation.AutomationProperties.SetHelpText(PassiveConnectionButton, help);
        if (liveLink != null)
        {
            SourceTransport.Text = DeviceName.Text = text["TransportUsb"];
            DeviceAddress.Text = strategicAdapter.Available ? "192.168.60.1" :
                text[strategicAdapter.CompatibleCount > 1 ? "AdapterMultiple" : "AdapterNotDetected"];
        }
        else
        {
            string link = text[CoreAvailable ? "I12RecordedUsb" : "SourceOnly"];
            SourceTransport.Text = DeviceName.Text = link;
            DeviceAddress.Text = strategicAdapter.Available ? "" : text["AdapterNotDetected"];
        }
    }

    private async Task CheckStrategicScenario(string scenario)
    {
        var watch = Stopwatch.StartNew();
        async Task Until(Func<bool> found, string label)
        {
            while (!found() && watch.Elapsed.TotalSeconds < (ColdLaboratory ? 120 : 54)) await Task.Delay(25);
            if (!found()) throw new InvalidOperationException($"Studio control not reached: {label}.");
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Present(int count, int index) => SetStrategicAdapter(AdapterObservation.FromConfigured(
            Enumerable.Range(0, count).Select(i => new GogglesAdapter("Replay", System.Net.IPAddress.Loopback, i + index))));
        void Protect() => Require(PassiveProgramBlack && !ResumeProgramButton.IsEnabled, "Black and Resume disabled");
        if (scenario == "gpu") Require(CheckColor06(), "CPU/GPU nominal temperature, tint and bypass");
        if (PersistentCase(scenario)) persistentOption!.IsChecked = true;
        if (IsAdaptiveCase(scenario))
            ChangeStrategicIntent(false, true);
        if (scenario == "intent")
            Require(strategicIntent.Connect && !strategicIntent.AutomaticR1, "saved operator intent reloaded");
        else
        {
            Click(PassiveConnectionButton);
            Present(2, 2);
            await Task.Delay(300);
            Require(strategicTapes.Count == 0, "ambiguous adapter did not start transport");
            Present(1, 11);
        }
        if (PersistentCase(scenario))
        {
            await CheckPersistentScenario(scenario, Until);
            return;
        }
        await Until(() => bitmap is not null && lastVerified, "strict initial picture");
        Protect();
        if (scenario == "field-av-proof")
        {
            Require(outputHost is { Simulated: true } simulated && simulated.Control.Active is null &&
                signal.ProgramHeld && programPresented == 0 && strategicRecorder is null && spout is null,
                "manual AV profile starts with protected Program and destinations stopped");
            await Until(() => supervisor07.ReplayComplete && receiver is null, "finite AV profile closes at replay end");
            Require(strategicIntent.Connect && strategicTapes is [{ Closed: true, Subscriptions: 1 }] &&
                signal.ProgramHeld && programPresented == 0 && outputHost?.Control.Active is null,
                "finite AV profile cannot reconnect automatically or publish unauthorized Program");
            return;
        }
        if (scenario == "intent")
        {
            Require(strategicTapes.Count == 1, "saved intent opened one replay automatically");
            Require(Math.Abs(strategicSliders["StrategicBrightness"].Value - 0.07) < 0.0001 &&
                strategicAvBypass!.IsChecked == true, "saved look loaded with safe bypass");
            strategicSliders["StrategicBrightness"].Value = 0.08;
            Require(JsonSerializer.Deserialize<SprintProfile>(File.ReadAllText(sprintProfileFile!)) is { } saved &&
                Math.Abs(saved.Sliders["StrategicBrightness"] - 0.08) < 0.0001, "WPF look modification persisted");
        }
        else if (scenario is "spout" or "spout-extended") await CheckStudio05Spout(Until);
        else if (PerformanceCase)
            await CheckStudio05Performance(scenario, Until);
        else if (scenario is "sustained-1440" or "sustained-1920")
            await CheckStudio04Sustained(scenario, Until);
        else if (scenario is "recorder" or "recorder-protect" or "recorder-close" or "output")
        {
            await CheckStrategicProduction(scenario, Until);
            if (scenario == "recorder-close") return;
        }
        else if (scenario is "av" or "gpu" or "gpu-fault")
        {
            EnableStrategicAvForTest(scenario is "gpu" or "gpu-fault");
            await Until(() => ConfirmCameraButton.IsEnabled, "explicit camera confirmation available");
            Click(ConfirmCameraButton);
            await Until(() => ResumeProgramButton.IsEnabled, "three fresh frames and explicit confirmation");
            Click(ResumeProgramButton);
            if (scenario == "gpu-fault")
            {
                await Until(() => signal.ProgramHeld && strategicAvDiscarded > 0, "GPU fault protects Program");
                Require(StrategicAvFrames == 0, "failed GPU work never reached Program");
            }
            else
            {
                await Until(() => StrategicAvFrames >= (scenario == "gpu" ? 12 : 3), "processed authorized Program bitmap");
                if (scenario == "gpu") Require(strategicGpuFrames >= 12, "real GPU processing in Program");
                Require(!signal.ProgramHeld && !ReferenceEquals(bitmap, strategicProgramBitmap), "independent processed surface");
                SetManualProgramProtection();
            }
            await Task.Delay(250);
            Protect();
            Require(strategicProgramBitmap is null, "processing revoked after protection");
        }
        else if (scenario == "cycle")
        {
            await Until(() => strategicTapes.Count == 3 && strategicTapes[1].Closed && bitmap is not null && lastVerified, "readmission after dependent-only attempt");
            Present(0, 0);
            await Until(() => receiver is null && strategicTapes[2].Closed, "unplug resource closure");
            await Task.Delay(TimeSpan.FromSeconds(36));
            Require(receiver is null && strategicTapes.Count == 3 && strategicIntent.Connect,
                "prolonged link loss keeps connection intent without an owner");
            Present(1, 21);
            await Until(() => strategicTapes.Count == 4 && bitmap is not null && lastVerified &&
                lastSignal07 == Signal07.StrictRecovered, "new acquisition and strict projection without button");
            Require(PassiveConnectionHint.Text == ConnectionState.Text &&
                ConnectionState.Text == text["I07StrictRecovered"] && !motion07 && !WaitOverlay.IsVisible,
                "strict recovery is displayed coherently on first copy without waiting for another state tick");
        }
        else if (scenario == "renewal")
        {
            await Until(() => adaptiveCopies > 0, "adaptive recovery through automatic R1");
            Require(strategicTapes is [{ Subscriptions: 2 }], "single R1");
            Protect();
        }
        else
        {
            await Until(() => strategicEvents.Any(entry => entry.Detail == "commit_revoked_or_uncertain"), "fault injection at commit");
            await Task.Delay(550);
            Require(strategicTapes[0].Subscriptions == 1, "no committed successful TX in negative replay");
            Protect();
        }
        Click(StandbyEnter);
        await Until(() => productionPhase == ProductionPhase.Standby && receiver is null && sessionSettled is null, "voluntary Production Standby");
        int attempts = strategicTapes.Count;
        await Task.Delay(600);
        Require(attempts == strategicTapes.Count && !strategicIntent.Connect && strategicTapes.All(tape => tape.Closed), "Standby remains without owners");
        if (scenario == "intent")
            Require(JsonSerializer.Deserialize<PersistentIntent>(File.ReadAllText(strategicIntentFile!)) is { Connect: false },
                "voluntary Standby clears saved connection intent");
        Protect();

        static void Require(bool fine, string label)
        {
            if (!fine) throw new InvalidOperationException(label);
        }
    }

    private void InjectStrategicCommitProbe(SubscriptionRecovery owner)
    {
        switch (strategicPlan?.Case)
        {
            case "revoke": strategicLease?.Revoke(); break;
            case "protect-loss": owner.SetProgramBlack(false); break;
            case "spontaneous": validationTape?.ReleaseSpontaneousRx(video: false); break;
        }
        _ = Dispatcher.InvokeAsync(() => SetStrategicStatus("StrategicRenew", "commit_revoked_or_uncertain"));
    }
}

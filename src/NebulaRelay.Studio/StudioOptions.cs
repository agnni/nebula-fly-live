using System.Globalization;
using System.IO;
using System.Text.Json;
using NebulaRelay.Output;
using NebulaRelay.Receiver;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal enum Workspace { Essential, Studio, Engineering }
internal enum StudioEngine { Advanced, Compatibility, Native, Native40, Native80 }
internal static class StudioEngines
{
    internal static bool Experimental(this StudioEngine engine) => engine is StudioEngine.Native40 or StudioEngine.Native80;
    internal static bool NativeRaster(this StudioEngine engine) => engine == StudioEngine.Native || engine.Experimental();
}
internal enum MonitorLayout { Dual, Source, Program }
internal enum GlassProfile { Balanced, Ultra, Performance }
internal enum StartupExperience { Welcome, Studio, LastWorkspace }
internal enum PresentationLabMode { Window, Maximized, Drain }

internal sealed record StudioOptions(string? Capture, string Ffmpeg, string PreferencesPath,
    string? Language, Workspace? Workspace, string? Snapshot, bool SelfTest)
{
    public StudioEngine? Engine { get; init; }
    public MonitorLayout? Layout { get; init; }
    public GlassProfile? Profile { get; init; }
    public FramingMode? Framing { get; init; }
    public ProductionFormat? Format { get; init; }
    public string? Benchmark { get; init; }
    public PhysicalPresentationBenchmark? PhysicalBenchmark { get; init; }
    public bool Exercise { get; init; }
    public bool SimulateOutput { get; init; }
    public bool ExerciseOutput { get; init; }
    public string? OutputSnapshot { get; init; }
    public string? NativeTraceDirectory { get; init; }
    public string? ProtocolEvidenceDirectory { get; init; }
    public SubscriptionRecoveryMode? SubscriptionProbe { get; init; }
    public TimeSpan ProtocolEvidenceDuration { get; init; } = TimeSpan.FromSeconds(45);
    public bool BenchmarkToEof { get; init; }
    public PresentationLabMode? PresentationLab { get; init; }
    public PresentationCopy CopyRoute { get; init; }
    public PresentationSchedule Schedule { get; init; }
    public PresentationCrossoverOrder? CrossoverOrder { get; init; }
    public bool PrivatePresentationBench => PhysicalBenchmark is not null || CrossoverOrder.HasValue;
    public TimeSpan? NativeSyncLimit { get; init; }
    public TimeSpan NativeSyncNotice { get; init; } = TimeSpan.FromSeconds(3);
    public bool SmartConnectionExperimental { get; init; }
    public bool ManualProgramProtection { get; init; }
    public PhysicalProgramProtectionRun? PhysicalProgramProtection { get; init; }
    public bool AccessUnitAssembler { get; init; }
    public bool IntegratedNative { get; init; }
    public bool IntegratedR1 { get; init; }
    public bool AdaptiveRecovery { get; init; }
    public bool RecoveryLab { get; init; }
    public bool IntegratedObserve { get; init; }
    public bool PhysicalBatteryBench { get; init; }
    public bool LabActions { get; init; }
    public bool LabVisual { get; init; }
    public string? SmartConnectionFixtures { get; init; }

    public static StudioOptions Parse(string[] args)
    {
        string? capture = null, language = null, preferences = null, ffmpeg = null, snapshot = null;
        Workspace? workspace = null;
        bool selfTest = false;
        bool smartConnection = false;
        bool manualProgramProtection = false;
        string? physicalProgramProtectionPath = null;
        string? smartFixtures = null;
        bool exercise = false;
        bool benchmarkToEof = false;
        bool simulateOutput = false, exerciseOutput = false;
        string? outputSnapshot = null;
        string? benchmark = null;
        string? physicalRun = null;
        int? physicalSeconds = null;
        PresentationLabMode? presentationLab = null;
        PresentationCopy copyRoute = PresentationCopy.Original;
        PresentationSchedule schedule = PresentationSchedule.Rendering;
        PresentationCrossoverOrder? crossoverOrder = null;
        string? nativeTrace = null;
        string? protocolEvidence = null;
        SubscriptionRecoveryMode? probe = null;
        int? evidenceSeconds = null;
        int? syncLimit = null;
        int syncNotice = 3;
        StudioEngine? engine = null;
        MonitorLayout? layout = null;
        GlassProfile? profile = null;
        FramingMode? framing = null;
        ProductionFormat? format = null;
        for (int index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--offline": capture = Path.GetFullPath(Value()); break;
                case "--ffmpeg": ffmpeg = Path.GetFullPath(Value()); break;
                case "--preferences": preferences = Path.GetFullPath(Value()); break;
                case "--snapshot": snapshot = Path.GetFullPath(Value()); break;
                case "--language": language = Value() switch { "es" => "es", "en" => "en", _ => throw Usage() }; break;
                case "--workspace": workspace = Value() switch
                {
                    "essential" => Studio.Workspace.Essential, "studio" => Studio.Workspace.Studio,
                    "engineering" => Studio.Workspace.Engineering, _ => throw Usage()
                }; break;
                case "--self-test": selfTest = true; break;
                case "--smart-connect-experimental": smartConnection = true; break;
                case "--manual-program-protection": manualProgramProtection = true; break;
                case "--manual-program-protection-physical": physicalProgramProtectionPath = Path.GetFullPath(Value()); break;
                case "--smart-connect-fixtures": smartFixtures = Path.GetFullPath(Value()); break;
                case "--engine": engine = Choice<StudioEngine>(Value()); break;
                case "--native-trace": nativeTrace = Path.GetFullPath(Value()); break;
                case "--protocol-evidence": protocolEvidence = Path.GetFullPath(Value()); break;
                case "--subscription-probe":
                    probe = Value() switch
                    {
                        "r1" => SubscriptionRecoveryMode.Repeat,
                        "passive" => SubscriptionRecoveryMode.Passive,
                        _ => throw Usage()
                    };
                    break;
                case "--protocol-evidence-seconds":
                    if (!int.TryParse(Value(), NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) || seconds is < 1 or > 60)
                        throw Usage();
                    evidenceSeconds = seconds;
                    break;
                case "--native-sync-limit": syncLimit = Seconds(Value()); break;
                case "--native-sync-notice": syncNotice = Seconds(Value()); break;
                case "--view": layout = Choice<MonitorLayout>(Value()); break;
                case "--profile": profile = Choice<GlassProfile>(Value()); break;
                case "--framing": framing = Choice<FramingMode>(Value()); break;
                case "--format": format = Value() switch
                {
                    "native" => ProductionFormat.Native, "4:3" => ProductionFormat.FourThree,
                    "16:9" => ProductionFormat.SixteenNine, "9:16" => ProductionFormat.NineSixteen, _ => throw Usage()
                }; break;
                case "--benchmark": benchmark = Path.GetFullPath(Value()); break;
                case "--physical-presentation-bench": physicalRun = Path.GetFullPath(Value()); break;
                case "--physical-bench-seconds":
                    if (!int.TryParse(Value(), NumberStyles.None, CultureInfo.InvariantCulture, out int duration) ||
                        duration is < 15 or > 55) throw Usage();
                    physicalSeconds = duration;
                    break;
                case "--benchmark-to-eof": benchmarkToEof = true; break;
                case "--presentation-lab": presentationLab = Choice<PresentationLabMode>(Value()); break;
                case "--presentation-copy": copyRoute = Choice<PresentationCopy>(Value()); break;
                case "--presentation-schedule": schedule = Choice<PresentationSchedule>(Value()); break;
                case "--presentation-crossover": crossoverOrder = Value() switch
                {
                    "aba" => PresentationCrossoverOrder.Aba, "bab" => PresentationCrossoverOrder.Bab, _ => throw Usage()
                }; break;
                case "--exercise": exercise = true; break;
                case "--simulate-output": simulateOutput = true; break;
                case "--output-exercise": exerciseOutput = true; break;
                case "--output-snapshot": outputSnapshot = Path.GetFullPath(Value()); break;
                default: throw Usage();
            }
            string Value() => ++index < args.Length ? args[index] : throw Usage();
        }
        if (capture is not null && !File.Exists(Path.Combine(capture, "udp-datagrams.bin"))) throw Usage();
        if (manualProgramProtection && (capture is null || engine != StudioEngine.Native || physicalRun is not null ||
            probe.HasValue || smartConnection || crossoverOrder.HasValue || copyRoute != PresentationCopy.Original ||
            schedule != PresentationSchedule.Rendering)) throw Usage();
        PhysicalProgramProtectionRun? physicalProtection = null;
        if (physicalProgramProtectionPath is not null)
        {
            if (!PhysicalProgramProtectionRun.Enabled || capture is not null || engine != StudioEngine.Native ||
                workspace != Studio.Workspace.Engineering || manualProgramProtection || physicalRun is not null ||
                nativeTrace is not null || protocolEvidence is not null || preferences is not null || evidenceSeconds.HasValue ||
                probe.HasValue || syncLimit.HasValue || smartConnection || crossoverOrder.HasValue ||
                copyRoute != PresentationCopy.Original || schedule != PresentationSchedule.Rendering ||
                selfTest || simulateOutput || exercise || exerciseOutput || benchmark is not null ||
                benchmarkToEof || presentationLab.HasValue || snapshot is not null || outputSnapshot is not null ||
                layout is not (null or MonitorLayout.Dual) || profile is not (null or GlassProfile.Balanced) ||
                framing is not (null or FramingMode.Native) || format is not (null or ProductionFormat.Native)) throw Usage();
            physicalProtection = new(physicalProgramProtectionPath);
            layout = MonitorLayout.Dual;
            profile = GlassProfile.Balanced;
            framing = FramingMode.Native;
            format = ProductionFormat.Native;
        }
        if (smartConnection && (capture is null || engine != StudioEngine.Native || physicalRun is not null ||
            copyRoute != PresentationCopy.Original || schedule != PresentationSchedule.Rendering ||
            crossoverOrder.HasValue || probe.HasValue)) throw Usage();
        if (smartFixtures is not null && (!smartConnection || !selfTest ||
            !File.Exists(Path.Combine(smartFixtures, "rx-no-idr", "udp-datagrams.bin")) ||
            !File.Exists(Path.Combine(smartFixtures, "rearm", "udp-datagrams.bin")))) throw Usage();
        if ((snapshot is not null || selfTest || benchmark is not null || exercise) && capture is null) throw Usage();
        if (exercise && benchmark is null) throw Usage();
        if (benchmarkToEof && benchmark is null) throw Usage();
        if (presentationLab.HasValue && (benchmark is null || engine?.NativeRaster() != true ||
            exercise || exerciseOutput || snapshot is not null || outputSnapshot is not null || selfTest ||
            presentationLab == PresentationLabMode.Drain && simulateOutput)) throw Usage();
        if (physicalRun is null && (copyRoute != PresentationCopy.Original || schedule != PresentationSchedule.Rendering) &&
            (capture is null || engine is not (StudioEngine.Native or StudioEngine.Native80) ||
             workspace != Studio.Workspace.Engineering || presentationLab == PresentationLabMode.Drain ||
             copyRoute == PresentationCopy.Lock && presentationLab is null || selfTest)) throw Usage();
        if (engine?.Experimental() == true && workspace != Studio.Workspace.Engineering) throw Usage();
        if (protocolEvidence is not null && (engine?.NativeRaster() != true ||
            workspace != Studio.Workspace.Engineering) || evidenceSeconds.HasValue && protocolEvidence is null) throw Usage();
        if (syncLimit.HasValue && (engine != StudioEngine.Native || syncLimit.Value <= syncNotice)) throw Usage();
        if (probe.HasValue && (engine != StudioEngine.Native || workspace != Studio.Workspace.Engineering ||
            protocolEvidence is null || syncLimit.HasValue)) throw Usage();
        if (simulateOutput && capture is null || (exerciseOutput || outputSnapshot is not null) &&
            (!simulateOutput || benchmark is null || exercise)) throw Usage();
        if (physicalSeconds.HasValue && physicalRun is null) throw Usage();
        PhysicalPresentationBenchmark? physical = null;
        if (physicalRun is not null)
        {
            if (!PhysicalPresentationBenchmark.Enabled || capture is not null || selfTest || benchmark is not null ||
                presentationLab.HasValue || snapshot is not null || outputSnapshot is not null ||
                exercise || exerciseOutput || simulateOutput || benchmarkToEof || preferences is not null ||
                nativeTrace is not null || protocolEvidence is not null || probe.HasValue || syncLimit.HasValue ||
                syncNotice != 3 || engine != StudioEngine.Native || workspace != Studio.Workspace.Engineering ||
                layout is not (null or MonitorLayout.Dual) || profile is not (null or GlassProfile.Balanced) ||
                framing is not (null or FramingMode.Native) || format is not (null or ProductionFormat.Native) ||
                !PhysicalPresentationBenchmark.Allows(copyRoute, schedule)) throw Usage();
            physical = new(physicalRun, TimeSpan.FromSeconds(physicalSeconds ?? 30));
            preferences = physical.PreferencesPath;
            nativeTrace = physical.TracePath;
            layout = MonitorLayout.Dual;
            profile = GlassProfile.Balanced;
            framing = FramingMode.Native;
            format = ProductionFormat.Native;
        }
        if (crossoverOrder.HasValue)
        {
            bool offlineBench = capture is not null && benchmark is not null && benchmarkToEof &&
                presentationLab == PresentationLabMode.Window && nativeTrace is not null;
            if (!PresentationCrossover.Enabled || engine != StudioEngine.Native || workspace != Studio.Workspace.Engineering ||
                layout != MonitorLayout.Dual || profile != GlassProfile.Balanced || framing != FramingMode.Native ||
                format != ProductionFormat.Native || copyRoute != PresentationCopy.Original ||
                schedule != PresentationSchedule.Rendering || selfTest || simulateOutput || exercise || exerciseOutput ||
                snapshot is not null || outputSnapshot is not null || probe.HasValue || syncLimit.HasValue ||
                syncNotice != 3 || !(offlineBench || physical?.Duration == TimeSpan.FromSeconds(45))) throw Usage();
        }
        if (physicalProtection is not null)
        {
            preferences = physicalProtection.PreferencesPath;
            nativeTrace = physicalProtection.TracePath;
            protocolEvidence = physicalProtection.ProtocolPath;
            evidenceSeconds = PhysicalProgramProtectionRun.EvidenceSeconds;
        }
        var portable = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
#if !HYBRID_PORTABLE
        if (!File.Exists(portable)) portable = Path.GetFullPath("artifacts/phase-02c/runtime/ffmpeg/ffmpeg.exe");
#endif
        return new(capture, ffmpeg ?? portable,
            preferences ?? Path.Combine(AppContext.BaseDirectory, "settings", "studio.json"), language, workspace, snapshot, selfTest)
        { Engine = engine, Layout = layout, Profile = profile, Framing = framing, Format = format, Benchmark = benchmark, Exercise = exercise,
            PhysicalBenchmark = physical,
            SimulateOutput = simulateOutput, ExerciseOutput = exerciseOutput, OutputSnapshot = outputSnapshot,
            NativeTraceDirectory = nativeTrace, BenchmarkToEof = benchmarkToEof,
            ProtocolEvidenceDirectory = protocolEvidence, ProtocolEvidenceDuration = TimeSpan.FromSeconds(evidenceSeconds ?? 45),
            SubscriptionProbe = probe,
            NativeSyncLimit = syncLimit.HasValue ? TimeSpan.FromSeconds(syncLimit.Value) : null,
            NativeSyncNotice = TimeSpan.FromSeconds(syncNotice), PresentationLab = presentationLab,
            CopyRoute = copyRoute, Schedule = schedule, CrossoverOrder = crossoverOrder,
            SmartConnectionExperimental = smartConnection, SmartConnectionFixtures = smartFixtures,
            ManualProgramProtection = manualProgramProtection || physicalProtection is not null,
            PhysicalProgramProtection = physicalProtection };
    }

    private static int Seconds(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) && seconds is >= 1 and <= 55
            ? seconds : throw Usage();
    private static T Choice<T>(string value) where T : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out T item) && Enum.IsDefined(item) && char.IsLetter(value[0]) ? item : throw Usage();

    private static ArgumentException Usage() => new(
        "NebulaRelay.Studio [--offline <capture>] [--ffmpeg <exe>] [--language es|en] " +
        "[--workspace essential|studio|engineering] [--engine native|compatibility|advanced|native40|native80] [--native-trace <dir>] [--view dual|source|program] " +
        "[--native-sync-notice <1..55 s>] [--native-sync-limit <1..55 s, Native>] " +
        "[--protocol-evidence <dir> [--protocol-evidence-seconds <1..60>], Engineering Native/Native40/Native80] " +
        "[--subscription-probe r1|passive, Engineering Native with protocol evidence] " +
        "[--profile balanced|ultra|performance] [--framing native|fit|crop|stretch|custom] [--format native|4:3|16:9|9:16] " +
        "[--preferences <file>] [--snapshot <png>] [--self-test] [--benchmark <json> [--exercise] [--benchmark-to-eof]] " +
        "[--smart-connect-experimental, offline Native] [--smart-connect-fixtures <dir>, experimental self-test] " +
        "[--manual-program-protection, offline Native] " +
        (PhysicalProgramProtectionRun.Enabled ? "[--manual-program-protection-physical <empty run dir>, Engineering Native] " : "") +
        "[--simulate-output [--output-exercise] [--output-snapshot <png>]] " +
        "[--presentation-lab window|maximized|drain, offline Native benchmark] " +
        "[--presentation-copy original|lock|try0|try1|try2] [--presentation-schedule rendering|coalesced]" +
        (PhysicalPresentationBenchmark.Enabled
            ? " [--physical-presentation-bench <empty dir> [--physical-bench-seconds <15..55 s>], Engineering Native]"
            : "") +
        (PresentationCrossover.Enabled ? " [--presentation-crossover aba|bab, Native Dual Balanced benchmark]" : ""));
}

internal sealed record StudioPreferences(string Language, Workspace Workspace, StudioEngine Engine)
{
    public FramingSettings Framing { get; init; } = new();
    public MonitorLayout Layout { get; init; }
    public GlassProfile Profile { get; init; }
    public bool ReduceMotion { get; init; }
    public bool ShowRecoveryCountdown { get; init; } = true;
    public OutputMode SafeProgramPattern { get; init; } = OutputMode.Black;
    public StartupExperience? Startup { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? ShowLaunch { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public StartupExperience StartupMode => Startup is { } mode && Enum.IsDefined(mode) ? mode :
        ShowLaunch is false ? StartupExperience.Studio : StartupExperience.Welcome;
    public bool InspectorCollapsed { get; init; }
    public double ConnectionWidth { get; init; } = 288;
    public OutputPreferences Output { get; init; } = new();
    public bool ShowFramingGuide { get; init; }
    public bool DimOutsideGuide { get; init; }
    public static StudioPreferences Defaults(CultureInfo culture) => new(
        culture.TwoLetterISOLanguageName == "es" ? "es" : "en", Studio.Workspace.Studio, StudioEngine.Native);

    public static StudioPreferences Load(string path, CultureInfo culture)
    {
        StudioPreferences fallback = Defaults(culture);
        try
        {
            using var input = File.OpenRead(path);
            var saved = JsonSerializer.Deserialize<StudioPreferences>(input);
            if (saved is not null && saved.Language is "es" or "en" && Enum.IsDefined(saved.Workspace) && Enum.IsDefined(saved.Engine))
                return saved with
                {
                    Framing = (saved.Framing ?? new()).Normalize(),
                    Engine = saved.Engine.Experimental() ? StudioEngine.Native : saved.Engine,
                    Layout = Enum.IsDefined(saved.Layout) ? saved.Layout : MonitorLayout.Dual,
                    Profile = Enum.IsDefined(saved.Profile) ? saved.Profile : GlassProfile.Balanced,
                    ConnectionWidth = double.IsFinite(saved.ConnectionWidth) ? Math.Clamp(saved.ConnectionWidth, 224, 440) : 288,
                    Output = (saved.Output ?? new()).Normalize()
                };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return fallback;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew)) JsonSerializer.Serialize(output, this);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

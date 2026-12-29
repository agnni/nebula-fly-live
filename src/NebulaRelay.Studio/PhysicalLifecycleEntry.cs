using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using NebulaRelay.Receiver;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal static class PhysicalLifecycleEntry
{
    internal static int Run(string[] args)
    {
        if (args is not [("--08d5b0-physical" or "--08d5b0-reserve-only"), var directory, "assisted"])
            throw new InvalidOperationException("08D.5-B0 requires its explicit Assisted bench entry.");
        string path = Path.GetFullPath(directory);
        string candidate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        string allowed = Path.Combine(candidate, "physical");
        if (!string.Equals(Path.GetDirectoryName(path), allowed, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Evidence must be a new immediate child of the sealed candidate's physical folder.");
        foreach (string location in new[] { candidate, allowed, path })
        {
            var info = new DirectoryInfo(location);
            if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Evidence requires an ordinary local directory.");
        }
        if (!PhysicalProgramProtectionRun.Enabled)
            throw new InvalidOperationException("The physical entry is disabled in this build.");
        bool reserveOnly = args[0] == "--08d5b0-reserve-only";
        var protection = new PhysicalProgramProtectionRun(path, BatteryAccessUnits: true, IntegratedR1: true,
            AdaptiveRecovery: true, OrchestratorPolicy: "Assisted", InternalProgram: true);
        protection.Reserve();
        var options = new StudioOptions(null, Path.GetFullPath("artifacts/phase-02c/runtime/ffmpeg/ffmpeg.exe"),
            protection.PreferencesPath, "es", Workspace.Engineering, null, false)
        {
            Engine = StudioEngine.Native, Layout = MonitorLayout.Dual, Profile = GlassProfile.Balanced,
            Framing = FramingMode.Native, Format = ProductionFormat.Native,
            CopyRoute = PresentationCopy.Original, Schedule = PresentationSchedule.Rendering,
            ManualProgramProtection = true, PhysicalProgramProtection = protection,
            NativeTraceDirectory = protection.TracePath, ProtocolEvidenceDirectory = protection.ProtocolPath,
            IntegratedNative = true, IntegratedR1 = true, AdaptiveRecovery = true, RecoveryLab = true,
            PhysicalBatteryBench = true, AccessUnitAssembler = true,
            ProtocolEvidenceDuration = TimeSpan.FromSeconds(BatteryBenchLimits.EvidenceSeconds)
        };
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var text = new StudioText(app);
        text.SetLanguage("es");
        var preferences = StudioPreferences.Load(options.PreferencesPath, CultureInfo.CurrentUICulture) with
        {
            Language = "es", Workspace = Workspace.Engineering, Engine = StudioEngine.Native,
            Layout = MonitorLayout.Dual, Profile = GlassProfile.Balanced,
            SafeProgramPattern = NebulaRelay.Output.OutputMode.Black
        };
        preferences = preferences with
        {
            Framing = preferences.Framing with { Mode = FramingMode.Native, Format = ProductionFormat.Native }
        };
        var window = new StudioWindow(options, preferences, text, showWelcome: false);
        window.OpenPhysicalLifecycle();
        if (reserveOnly)
        {
            // Loaded and Run are deliberately skipped. No device detection, receiver or socket is started.
            window.VerifyPhysicalOutputBoundary();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                mode = "reserve-only", policy = "Assisted", internalProgram = true, externalOutput = false,
                resumeInitiallyEnabled = false, initialProgram = "Black",
                evidenceSeconds = BatteryBenchLimits.EvidenceSeconds, sessionSeconds = BatteryBenchLimits.SessionSeconds,
                wireBytes = BatteryBenchLimits.WireBytes, annexBytes = BatteryBenchLimits.AnnexBytes
            }));
            return 0;
        }
        app.Run(window);
        window.SavePhysicalLifecycle(path);
        return window.ExitCode;
    }
}

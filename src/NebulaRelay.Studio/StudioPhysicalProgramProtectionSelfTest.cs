using System.IO;
using NebulaRelay.Output;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    internal static void VerifyPhysicalProgramProtectionGuards(StudioOptions offline, StudioText text)
    {
        string run = offline.PreferencesPath + ".physical-reservation";
        string[] manualBench = ["--manual-program-protection-physical", run];
        string[] nativeEngineering = ["--engine", "native", "--workspace", "engineering"];
        Require(!StudioOptions.Parse(nativeEngineering).ManualProgramProtection, "No implicit physical opt-in");
        Reject([.. nativeEngineering, "--manual-program-protection"]);
        Reject([.. manualBench, "--engine", "native", "--workspace", "studio"]);
        Reject([.. manualBench, "--engine", "native40", "--workspace", "engineering"]);
        Reject([.. manualBench, "--engine", "native80", "--workspace", "engineering"]);
        Reject([.. manualBench, .. nativeEngineering, "--offline", offline.Capture!]);
        Reject([.. manualBench, .. nativeEngineering, "--subscription-probe", "r1"]);
        Reject([.. manualBench, .. nativeEngineering, "--simulate-output"]);
        Reject([.. manualBench, .. nativeEngineering, "--preferences", offline.PreferencesPath]);
        Reject([.. manualBench, .. nativeEngineering, "--native-trace", run]);
        Reject([.. manualBench, .. nativeEngineering, "--protocol-evidence", run]);
        Reject([.. manualBench, .. nativeEngineering, "--protocol-evidence-seconds", "55"]);
        Reject([.. manualBench, .. nativeEngineering, "--presentation-copy", "try1"]);
        Reject([.. manualBench, .. nativeEngineering, "--manual-program-protection"]);
        if (!PhysicalProgramProtectionRun.Enabled)
        {
            Reject([.. manualBench, .. nativeEngineering]);
            return;
        }

        var parsed = StudioOptions.Parse([.. manualBench, .. nativeEngineering]);
        Require(parsed.ManualProgramProtection && parsed.Capture is null && !parsed.SimulateOutput &&
            parsed.SubscriptionProbe is null && parsed.ProtocolEvidenceDuration == TimeSpan.FromSeconds(60) &&
            parsed.Layout == MonitorLayout.Dual && parsed.CopyRoute == PresentationCopy.Original &&
            parsed.Schedule == PresentationSchedule.Rendering, "Only the declared physical profile is accepted");
        var reservation = parsed.PhysicalProgramProtection ?? throw new InvalidOperationException("Missing reservation");
        reservation.Reserve();
        try
        {
            reservation.Reserve();
            throw new InvalidOperationException("The run directory was reused.");
        }
        catch (IOException) { }
        Require(File.Exists(Path.Combine(run, "launch.json")) && File.Exists(Path.Combine(run, "marcas-operador.tsv")),
            "Isolated launch metadata and operator marks");

        // Keep the fixture assigned: these are window guards, without adapter detection or a receiver start.
        var prefs = StudioPreferences.Defaults(text.Culture) with { Engine = StudioEngine.Native, Workspace = Workspace.Engineering };
        var window = new StudioWindow(offline with
        {
            PhysicalProgramProtection = reservation, ManualProgramProtection = true,
            PreferencesPath = reservation.PreferencesPath
        }, prefs, text);
        Require(!window.OutputTab.IsEnabled && !window.SourceClean.IsEnabled && !window.ProgramClean.IsEnabled &&
            !window.LayoutPicker.IsEnabled && !window.WorkspacePicker.IsEnabled, "Bench keeps HDMI and full screen controls unavailable");
        window.ShowOutputPanel();
        window.SetFullscreen(MonitorLayout.Program);
        Require(window.outputHost is null && window.fullscreenMonitor is null, "No HDMI host or full screen");
        window.Close();
        Console.WriteLine("PASS 05D-P physical opt-in, isolation, capture paths and blocked HDMI controls (no hardware)");

        static void Reject(string[] args)
        {
            try { StudioOptions.Parse(args); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Unsupported protection options were accepted.");
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}

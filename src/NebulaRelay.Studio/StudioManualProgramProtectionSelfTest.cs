using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NebulaRelay.Output;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    internal static void VerifyManualProgramProtection(StudioOptions options, StudioText text)
    {
        var gate = new SignalFreshness();
        var time = TimeSpan.FromMilliseconds(20);
        gate.ProtectProgram(OutputMode.Bars);
        gate.Presented(new(1, 1, 1), time);
        Require(gate.ConfirmCamera(time), "Operator can confirm a fresh source");
        gate.Invalidate(time, retirement: new(1, 1, 1));
        Require(!gate.Accepts(new(1, 1, 2), time, time, true) && !gate.CameraReady(time) &&
            gate.ManualProgramMode == OutputMode.Bars, "Retired generation fenced; protection remains");
        gate.Begin();
        Require(gate.ProgramHeld && !gate.CameraReady(time) && !gate.Resume(time), "Reopen keeps hold and clears confirmation");
        Require(!StudioOptions.Parse(["--offline", options.Capture!]).ManualProgramProtection, "Opt-in is disabled by default");
        try
        {
            StudioOptions.Parse(["--engine", "native", "--manual-program-protection"]);
            throw new InvalidOperationException("Physical opt-in must be rejected.");
        }
        catch (ArgumentException) { }

        text.SetLanguage(options.Language ?? "es");
        var prefs = StudioPreferences.Defaults(text.Culture) with
        {
            Language = options.Language ?? "es",
            Engine = StudioEngine.Native,
            Layout = MonitorLayout.Dual,
            Workspace = Workspace.Engineering,
            ReduceMotion = true
        };
        var window = new StudioWindow(options, prefs, text) { ShowActivated = false };
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        var dispatcherFrame = new DispatcherFrame();
        Exception? error = null;
        window.Dispatcher.InvokeAsync(async () =>
        {
            try { await Exercise(); }
            catch (Exception failure) { error = failure; }
            finally
            {
                try
                {
                    window.Close();
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(6));
                }
                catch (Exception failure) { error ??= failure; }
                dispatcherFrame.Continue = false;
            }
        });
        window.Show();
        Dispatcher.PushFrame(dispatcherFrame);
        if (error is not null) throw new InvalidOperationException("Manual Program protection replay", error);

        var journal = Directory.GetFiles(options.NativeTraceDirectory!, "native-attempt-*.jsonl").Single();
        var counts = new Dictionary<string, int>();
        foreach (var line in File.ReadLines(journal))
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("code", out var property) && property.GetString() is { } code)
                counts[code] = counts.GetValueOrDefault(code) + 1;
        }
        Require(counts.GetValueOrDefault("replay_transport_opened") == 1 &&
            counts.GetValueOrDefault("replay_transport_closed") == 1 &&
            counts.GetValueOrDefault("decoder_process_started") == 2 &&
            counts.GetValueOrDefault("decoder_process_exited") == 2 &&
            counts.GetValueOrDefault("decoder_input_saturated") == 0 &&
            counts.GetValueOrDefault("journal_closed") == 1, "One transport, two decoders, clean cooperative closure");
        Require(counts.GetValueOrDefault("studio_program_resumed") == 1 &&
            counts.GetValueOrDefault("studio_camera_confirmed") == 2, "Only explicit operator actions were accepted");
        Console.WriteLine("PASS manual Program protection: three patterns, continuous Source, simulated output, " +
            "camera confirmation and explicit resume after decoder 2, closed processes and transport");

        async Task Exercise()
        {
            var host = window.Output();
            Require(host.Simulated && host.Control.Select(SimulatedDisplays.Secondary.Id) && host.Start(),
                "Open only the simulated Program destination");
            Click(window.ConnectButton);
            await Wait(() => window.signal.Last is { Decoder: 1 } && window.sourcePresented >= 5, "Initial verified Source");
            string expected = options.Language == "en" ? "Protect Program" : "Proteger Programa";
            Require((string)window.ProtectProgramButton.Content == expected, "Localized accessible action");
            long source = window.sourcePresented;
            long program = window.programPresented;
            Click(window.ProtectProgramButton);
            for (int index = 0; index < ProgramSafetyPatterns.Length; index++)
            {
                window.ProgramProtectionPicker.SelectedIndex = index;
                var mode = ProgramSafetyPatterns[index];
                await Wait(() => host.PresentedMode == mode && window.ProgramProtectionPattern.IsVisible,
                    $"Matching Program patterns {mode}");
                await Dispatcher.Yield(DispatcherPriority.Background);
                Require(OutputHost.Capture(window.ProgramProtectionPattern) is { } raster &&
                    PatternIsVisible(raster, mode), $"Local pattern {mode}");
            }
            await Wait(() => window.sourcePresented >= source + 12 && window.ConfirmCameraButton.IsEnabled,
                "Source continues during hold");
            Require(window.programPresented == program && !window.ResumeProgramButton.IsEnabled, "Program cannot resume with unconfirmed camera");
            Click(window.ConfirmCameraButton);
            Require(window.signal.CameraReady(window.receiver!.Elapsed), "Initial manual camera confirmation");
            window.SaveSnapshot(options.PreferencesPath + ".protected.png");
            await Wait(() => window.handledRetirement is not null && !window.ConfirmCameraButton.IsEnabled, "Decoder 1 retires");
            Require(window.signal.ProgramHeld && !window.ResumeProgramButton.IsEnabled &&
                host.PresentedMode == OutputMode.Bars, "Protection remains through the interruption");
            await Wait(() => window.signal.Last is { Decoder: 2 } && window.ConfirmCameraButton.IsEnabled, "Fresh Decoder 2");
            Require(window.signal.ProgramHeld && window.programPresented == program &&
                !window.ResumeProgramButton.IsEnabled && host.PresentedMode == OutputMode.Bars, "No automatic resume after recovery");
            Click(window.ConfirmCameraButton);
            await Wait(() => window.ResumeProgramButton.IsEnabled, "Manual camera confirmation plus three fresh frames");
            Click(window.ResumeProgramButton);
            await Wait(() => !window.signal.ProgramHeld && window.programPresented > program &&
                host.PresentedMode == OutputMode.Live, "Resume both Program destinations");
            window.SaveSnapshot(options.PreferencesPath + ".resumed.png");
        }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        static async Task Wait(Func<bool> condition, string message)
        {
            var clock = Stopwatch.StartNew();
            while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(15)) await Task.Delay(20);
            Require(condition(), message);
        }
    }
}

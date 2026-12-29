using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal static partial class StudioSelfTest
{
    private static void VerifySmartProjection(StudioOptions options, StudioText text)
    {
        var idle = new SmartConnectionSnapshot(false, false, false, false, false, false, false,
            ImageFreshness.Waiting, ConnectionContinuity.Unknown, true, null, null, null, false, false, false, false, null);
        var waiting = idle with { Active = true, Replay = true, Confirmed = true, VideoRx = true, Stage = NativeSyncStage.RandomAccess };
        Require(StudioConnection.Smart(idle).Button is { Label: "SmartOffline", Enabled: false }, "No source");
        Require(StudioConnection.Smart(idle with { Replay = true }).Button is { Label: "SmartStart", Enabled: true }, "Start replay");
        Require(StudioConnection.Smart(waiting with { Confirmed = false }) is { CanCancel: true, Button.Label: "Connecting" }, "Cancel while opening");
        Require(StudioConnection.Smart(waiting) is { CanCancel: true, Hint: "WaitingIdrHelp", Button.Enabled: false }, "RX without IDR");
        Require(StudioConnection.Smart(waiting with { CanAssist = true }) is { CanCancel: true, Button.Action: ConnectionAction.Assist },
            "Assistance is explicitly chosen");
        Require(StudioConnection.Smart(waiting with { HadImage = true, EffectiveOutput = OutputMode.Black }).Button.Label == "SmartRecover",
            "Retired picture presents recovery");
        var picture = waiting with { Access = true, Freshness = ImageFreshness.Fresh, Continuity = ConnectionContinuity.Observed };
        var receiving = StudioConnection.Smart(picture);
        Require(receiving.Button is { Label: "Disconnect", Enabled: true } &&
            receiving == StudioConnection.Smart(picture with { EffectiveOutput = OutputMode.Live, ProgramProtected = false }),
            "Connection action independent of Program and effective output");
        Require(StudioConnection.Smart(picture with { Stopping = true }).Button.Enabled == false, "Closing input fenced");
        Require(StudioConnection.Smart(idle with { Replay = true, EndHint = "SyncTimeout" }).Button.Action == ConnectionAction.Retry, "Explicit retry");
        Require(text["SmartStart"] == "Start" || text["SmartStart"] == "Iniciar", "Localized projection");
        var defaultOptions = StudioOptions.Parse(["--offline", options.Capture!]);
        Require(!defaultOptions.SmartConnectionExperimental, "Default is unchanged");
        Reject(["--engine", "native", "--smart-connect-experimental"]);
        Reject(["--offline", options.Capture!, "--engine", "native80", "--smart-connect-experimental"]);
        Reject(["--offline", options.Capture!, "--engine", "native", "--smart-connect-experimental", "--presentation-copy", "try1"]);
        Console.WriteLine("PASS smart connection projection, restrictions, cancellation, retry, independent visible output");

        static void Reject(string[] args)
        {
            try { StudioOptions.Parse(args); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Experimental CLI combination was accepted.");
        }
    }

    private static void VerifySmartReplays(StudioOptions options, StudioText text, string fixtures)
    {
        RunWindow("rx-no-idr", async (window, button, cancel) =>
        {
            Click(button);
            await WaitAsync(() => cancel.IsVisible && cancel.IsEnabled, "Cancellation during synchronization");
            await WaitAsync(() => (string)button.Content == "Recuperar señal" && button.IsEnabled, "RX with waiting IDR offers recovery");
            Click(button);
            var marker = (Button)window.FindName("LiveViewMarkButton");
            Require(marker.IsVisible, "Recovery opens existing LiveView assistance");
            Click(marker);
            Require(marker.IsVisible, "Second manual mark remains available");
            Click(marker);
            Require(!marker.IsVisible && cancel.IsEnabled, "Assistance keeps cancellation available");
            Click(cancel);
            await WaitAsync(() => button.IsEnabled && (string)button.Content == "Iniciar", "Voluntary cancel returns to Start");
        });
        RunWindow("rx-no-idr", async (window, button, cancel) =>
        {
            Click(button);
            await WaitAsync(() => (string)button.Content == "Reintentar" && button.IsEnabled,
                "Real synchronization deadline permits retry after closing");
            Require(!cancel.IsVisible, "Finished attempt has no cancel action");
        }, TimeSpan.FromSeconds(3));
        RunWindow("rearm", async (window, button, cancel) =>
        {
            Click(button);
            var resume = (Button)window.FindName("ResumeProgramButton");
            await WaitAsync(() => (string)button.Content == "Desconectar", "Verified image before pause");
            await WaitAsync(() => (string)button.Content == "Recuperar señal" && cancel.IsVisible,
                "Same replay shows recovery during the interruption");
            Require(resume.Visibility == Visibility.Visible && !resume.IsEnabled, "Program held during retirement");
            await WaitAsync(() => (string)button.Content == "Desconectar" && resume.IsEnabled, "Fresh image allows explicit Program resume");
            Require(resume.IsVisible, "Program remains protected without operator confirmation");
            Click(resume);
            Require(!resume.IsVisible, "Operator confirmation releases Program");
        });

        void RunWindow(string fixture, Func<StudioWindow, Button, Button, Task> exercise, TimeSpan? deadline = null)
        {
            string tag = options.PreferencesPath + "." + fixture + (deadline.HasValue ? "-deadline" : "");
            var testOptions = options with
            {
                Capture = Path.Combine(fixtures, fixture), PreferencesPath = tag + ".json",
                NativeTraceDirectory = tag + "-journal", NativeSyncNotice = TimeSpan.FromSeconds(1),
                NativeSyncLimit = deadline,
                Benchmark = null, Snapshot = null, SimulateOutput = true,
            };
            text.SetLanguage("es");
            var user = StudioPreferences.Defaults(CultureInfo.GetCultureInfo("es-MX")) with
                { Workspace = Workspace.Engineering, ReduceMotion = true };
            var window = new StudioWindow(testOptions, user, text) { ShowActivated = false };
            var button = (Button)window.FindName("ConnectButton");
            var cancel = (Button)window.FindName("SmartCancelButton");
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            var frame = new DispatcherFrame();
            Exception? error = null;
            window.Dispatcher.InvokeAsync(async () =>
            {
                try { await exercise(window, button, cancel); }
                catch (Exception failure) { error = failure; }
                finally
                {
                    try
                    {
                        window.Close();
                        await closed.Task.WaitAsync(TimeSpan.FromSeconds(6));
                    }
                    catch (Exception failure) { error ??= failure; }
                    frame.Continue = false;
                }
            });
            window.Show();
            Dispatcher.PushFrame(frame);
            if (error is not null) throw new InvalidOperationException($"Smart replay fixture {fixture}", error);
            var journal = Directory.GetFiles(testOptions.NativeTraceDirectory!, "*.jsonl").Single();
            var events = ReadEvents(journal);
            Require(events.Count(code => code == "replay_transport_opened") == 1 &&
                    events.Count(code => code == "replay_transport_closed") == 1 &&
                    events.Contains("journal_closed", StringComparer.Ordinal), "Single replay transport closed");
            int decoders = fixture == "rearm" ? 2 : 0;
            Require(events.Count(code => code == "decoder_process_started") == decoders &&
                    events.Count(code => code == "decoder_process_exited") == decoders, "Decoder lifecycle for the fixture");
            if (deadline.HasValue)
                Require(!events.Contains("h264_idr", StringComparer.Ordinal) &&
                    File.ReadLines(journal).Any(line => line.Contains("SynchronizationTimeout", StringComparison.Ordinal)),
                    "No IDR and a real synchronization deadline");
            else if (fixture == "rx-no-idr")
                Require(!events.Contains("h264_idr", StringComparer.Ordinal) && events.Count(code => code == "studio_liveview_mark") == 2 &&
                        events.Contains("studio_cancel_requested", StringComparer.Ordinal), "No IDR, marks and cooperative cancellation");
            else
                Require(events.Contains("decoder_retired", StringComparer.Ordinal) &&
                        events.Contains("studio_program_resumed", StringComparer.Ordinal), "Retirement and explicit Program resume");
            Console.WriteLine($"PASS smart WPF {fixture}, decoder starts/exits {decoders}/{decoders}, closed transport");
        }

        static string?[] ReadEvents(string journal) => File.ReadLines(journal).Select(line =>
        {
            using var row = JsonDocument.Parse(line);
            return row.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
        }).ToArray();

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static async Task WaitAsync(Func<bool> predicate, string label)
        {
            var clock = Stopwatch.StartNew();
            while (!predicate() && clock.Elapsed < TimeSpan.FromSeconds(12)) await Task.Delay(25);
            Require(predicate(), label);
        }
    }
}

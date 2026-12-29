using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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

internal static partial class StudioSelfTest
{
    public static async Task<int> RunAsync(StudioOptions options)
    {
        var text = new StudioText(new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown });
        var es = StudioText.Load("es");
        var en = StudioText.Load("en");
        Require(es.Keys.Cast<string>().ToHashSet().SetEquals(en.Keys.Cast<string>()), "Translation keys");
        Require(es.Values.Cast<string>().All(value => !string.IsNullOrWhiteSpace(value)) &&
            en.Values.Cast<string>().All(value => !string.IsNullOrWhiteSpace(value)), "Translation text");
        text.SetLanguage("es");
        string connect = text["Connect"];
        text.SetLanguage("en");
        Require(connect == "Conectar" && text["Connect"] == "Connect" && text.Culture.Name == "en-US", "Language switch");
        Console.WriteLine($"PASS ES/EN resources ({en.Count} keys each), Space Grotesk installed: " +
            Fonts.SystemFontFamilies.Any(font => font.Source == "Space Grotesk"));
        StudioWindow.VerifyPhysicalProgramProtectionGuards(options, text);
        if (options.ManualProgramProtection)
        {
            StudioWindow.VerifyManualProgramProtection(options, text);
            return 0;
        }

        string path = options.PreferencesPath;
        Require(!File.Exists(path), "Use a fresh --preferences path for self-test");
        var systemEs = CultureInfo.GetCultureInfo("es-MX");
        var systemEn = CultureInfo.GetCultureInfo("en-US");
        Require(StudioPreferences.Load(path, systemEs).Language == "es", "System Spanish fallback");
        Require(StudioPreferences.Load(path, systemEn).Engine == StudioEngine.Native, "Studio default engine");
        new StudioPreferences("en", Workspace.Engineering, StudioEngine.Native40).Save(path);
        Require(StudioPreferences.Load(path, systemEn).Engine == StudioEngine.Native, "Experimental profile requires a fresh opt-in");
        var saved = new StudioPreferences("en", Workspace.Engineering, StudioEngine.Advanced)
        {
            Layout = MonitorLayout.Program, Framing = new(FramingMode.Custom, ProductionFormat.NineSixteen, 2, -.2, .3, 1.1, .9, false),
            Profile = GlassProfile.Ultra, ReduceMotion = true, ConnectionWidth = 340,
            ShowFramingGuide = true, DimOutsideGuide = true,
            Output = new("valid-id", OutputFeed.Source, OutputFallback.Standby)
        };
        saved.Save(path);
        Require(StudioPreferences.Load(path, systemEs) == saved, "Saved preferences");
        File.WriteAllText(path, "{");
        Require(StudioPreferences.Load(path, systemEs) == StudioPreferences.Defaults(systemEs), "Damaged preference fallback");
        saved.Save(path);
        Console.WriteLine("PASS system culture, preference persistence and damaged file fallback");
        VerifyFraming();
        OutputSelfTest.Run();
        VerifyConnectionPresentation(text);
        VerifySignalFreshness();
        VerifySmartProjection(options, text);
        VerifyWindowLifecycle(options, text);
        VerifyPresentationCopy();
        if (!options.SmartConnectionExperimental)
            VerifyWindowLifecycle(options with
            {
                PreferencesPath = options.PreferencesPath + ".bounded",
                CopyRoute = PresentationCopy.Try1, Schedule = PresentationSchedule.Coalesced
            }, text);
        VerifyPhysicalBenchmark(options, text);
        VerifyRefinement(options, text);
        if (options.SmartConnectionFixtures is { } fixtures)
            VerifySmartReplays(options, text, fixtures);

        var session = new StudioSession();
        await VerifyReplayAsync(options, session, StudioEngine.Compatibility).ConfigureAwait(false);
        await VerifyReplayAsync(options, session, StudioEngine.Advanced).ConfigureAwait(false);
        await VerifyReplayAsync(options, session, StudioEngine.Native).ConfigureAwait(false);
        await VerifyReplayAsync(options, session, StudioEngine.Native40).ConfigureAwait(false);
        await VerifyReplayAsync(options, session, StudioEngine.Native80).ConfigureAwait(false);
        return 0;
    }

    private static void VerifyPhysicalBenchmark(StudioOptions options, StudioText text)
    {
        string root = options.PreferencesPath + ".physical-bench";
        string[] common = ["--physical-presentation-bench", root, "--engine", "native", "--workspace", "engineering"];
        string[] bounded = ["--presentation-copy", "try1", "--presentation-schedule", "coalesced"];
        var production = StudioOptions.Parse([]);
        Require(production.PhysicalBenchmark is null && production.CopyRoute == PresentationCopy.Original &&
            production.Schedule == PresentationSchedule.Rendering, "Original remains the default presentation");
        Reject(["--engine", "native", "--workspace", "engineering", .. bounded]);
        if (!PhysicalPresentationBenchmark.Enabled)
        {
            Reject(common);
            Reject([.. common, "--physical-bench-seconds", "45", "--view", "dual", "--profile", "balanced",
                "--framing", "native", "--format", "native", "--presentation-crossover", "bab"]);
            Console.WriteLine("PASS regular build rejects opt-in physical benchmark");
            return;
        }
        foreach (string[] suffix in new string[][]
        {
            ["--engine", "native80"], ["--engine", "native40"], ["--engine", "advanced"],
            ["--workspace", "studio"], ["--subscription-probe", "r1"], ["--native-sync-limit", "10"],
            ["--offline", options.Capture!], ["--benchmark", "other.json"], ["--benchmark-to-eof"],
            ["--protocol-evidence", "other"], ["--simulate-output"], ["--profile", "performance"],
            ["--presentation-copy", "try1"], ["--presentation-schedule", "coalesced"],
            ["--physical-bench-seconds", "60"]
        })
            Reject([.. common, .. suffix]);
        var original = StudioOptions.Parse(common);
        var alternate = StudioOptions.Parse([.. common, .. bounded, "--physical-bench-seconds", "45"]);
        Require(original.PhysicalBenchmark?.Duration.TotalSeconds == 30 &&
            alternate.PhysicalBenchmark?.Duration.TotalSeconds == 45 && original.Benchmark is null &&
            alternate.Benchmark is null && original.Engine == alternate.Engine &&
            alternate.CopyRoute == PresentationCopy.Try1 && alternate.Schedule == PresentationSchedule.Coalesced,
            "Physical modes share Native and leave the automatic replay path disabled");
        VerifyTimedBench(original, "original");
        VerifyTimedBench(alternate, "bounded");
        if (PresentationCrossover.Enabled)
        {
            string[] switching = [.. common, "--physical-bench-seconds", "45", "--view", "dual",
                "--profile", "balanced", "--framing", "native", "--format", "native", "--presentation-crossover", "bab"];
            Reject([.. switching, .. bounded]);
            Reject([.. switching, "--physical-bench-seconds", "30"]);
            Reject([.. switching, "--view", "source"]);
            Reject([.. switching, "--engine", "native80"]);
            VerifyTimedBench(StudioOptions.Parse(switching), "crossover-cancel");
            Console.WriteLine("PASS crossover isolation and cancellation while Bounded is active");
        }
        Console.WriteLine("PASS physical option isolation, empty directory reservation and manual start/deadline on both offline fixtures");

        void VerifyTimedBench(StudioOptions parsed, string strategy)
        {
            // This injected capture is available only to the self-test and uses the replay transport.
            var run = new PhysicalPresentationBenchmark(Path.Combine(root, strategy), TimeSpan.FromSeconds(3));
            run.Reserve(["self-test", strategy]);
            try
            {
                run.Reserve(["collision"]);
                throw new InvalidOperationException("Benchmark directory reservation was overwritten");
            }
            catch (IOException) { }
            var replay = parsed with { Capture = options.Capture!, Ffmpeg = options.Ffmpeg,
                PhysicalBenchmark = run, PreferencesPath = run.PreferencesPath, NativeTraceDirectory = run.TracePath };
            text.SetLanguage("es");
            var preferences = StudioPreferences.Defaults(CultureInfo.GetCultureInfo("es-MX")) with { Workspace = Workspace.Engineering };
            var window = new StudioWindow(replay, preferences, text) { ShowActivated = false };
            var connect = (Button)window.FindName("ConnectButton");
            var output = (Button)window.FindName("OutputTab");
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            var pump = new DispatcherFrame();
            Exception? failure = null;
            window.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await Task.Delay(150);
                    Require(connect.IsEnabled && (string)connect.Content == "Reproducir" && !output.IsEnabled &&
                        !Directory.Exists(run.TracePath), "Benchmark awaits manual connect with external output disabled");
                    connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(12));
                    using var summary = JsonDocument.Parse(File.ReadAllText(run.ResultPath));
                    using var presentation = JsonDocument.Parse(File.ReadAllText(run.ResultPath + ".presentation.json"));
                    var result = summary.RootElement;
                    var bench = result.GetProperty("physicalBenchmark");
                    Require(window.ExitCode == 0 && bench.GetProperty("deadlineStopMs").GetDouble() is > 2500 and < 7000 &&
                        bench.GetProperty("firstPresentedMs").GetDouble() > 0 &&
                        result.GetProperty("transportOpens").GetInt32() == 1 &&
                        result.GetProperty("transportCloses").GetInt32() == 1 &&
                        result.GetProperty("decoderPidsWithoutExit").GetArrayLength() == 0 &&
                        presentation.RootElement.GetProperty("windowSamples").GetArrayLength() > 0,
                        $"Timed benchmark result and resource cleanup ({strategy})");
                    if (parsed.CrossoverOrder.HasValue)
                    {
                        using var switching = JsonDocument.Parse(File.ReadAllText(run.ResultPath + ".crossover.json"));
                        var windows = switching.RootElement.GetProperty("windows");
                        Require(windows.GetArrayLength() > 0 && windows[0].GetProperty("Strategy").GetString() == "B" &&
                            !windows[windows.GetArrayLength() - 1].GetProperty("Completed").GetBoolean() &&
                            result.GetProperty("decoderStarts").GetInt32() == result.GetProperty("decoderExits").GetInt32(),
                            "Cancellation fences the active Bounded worker and preserves partial measurements");
                    }
                }
                catch (Exception error) { failure = error; window.Close(); }
                finally { pump.Continue = false; }
            });
            window.Show();
            Dispatcher.PushFrame(pump);
            if (failure is not null) throw new InvalidOperationException($"Physical benchmark self-test failed ({strategy})", failure);
        }

        static void Reject(string[] arguments)
        {
            try { StudioOptions.Parse(arguments); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException($"Unsafe benchmark option combination: {string.Join(' ', arguments)}");
        }
    }

    private static void VerifySignalFreshness()
    {
        var signal = new SignalFreshness();
        var first = new OutputFrameId(1, 1, 1);
        var repeatedScene = first with { Sequence = 2 };
        var started = TimeSpan.FromSeconds(1);
        var later = started + TimeSpan.FromMilliseconds(490);
        Require(signal.At(started) == ImageFreshness.Waiting && !signal.CanResume(started), "RX without a frame cannot make an image fresh");
        var notice = TimeSpan.FromSeconds(3);
        var waiting = started + notice;
        Require(SignalFreshness.OfferAssist(true, started, waiting, waiting, notice) &&
            !SignalFreshness.OfferAssist(true, started, null, waiting, notice) &&
            !SignalFreshness.OfferAssist(false, started, waiting, waiting, notice) &&
            !SignalFreshness.OfferAssist(true, null, waiting, waiting, notice) &&
            !SignalFreshness.OfferAssist(true, started, later, later, notice), "Assistance requires sustained waiting for IDR with confirmed live video");
        Require(!signal.Accepts(first, started, started, verified: false), "Unverified picture rejected");
        Require(signal.Accepts(first, started, started, verified: true), "Verified initial frame accepted");
        signal.Presented(first, started);
        Require(!signal.Accepts(first, later, later, verified: true), "Duplicate sequence cannot renew freshness");
        Require(signal.Accepts(repeatedScene, later, later, verified: true), "Static scene with a new sequence is fresh");
        signal.Presented(repeatedScene, later);
        var stale = later + SignalFreshness.ExpireAfter;
        Require(signal.At(later + SignalFreshness.WarnAfter) == ImageFreshness.Delayed && signal.HasExpired(stale),
            "500 ms warning and 1 s expiry follow the monotonic frame time");
        signal.Invalidate(stale, signalExpired: true, retirement: repeatedScene);
        Require(signal.ProgramHeld && signal.At(stale) == ImageFreshness.Expired &&
            !signal.Accepts(repeatedScene with { Sequence = 3 }, stale.Add(TimeSpan.FromMilliseconds(1)),
                stale.Add(TimeSpan.FromMilliseconds(1)), verified: true), "Retired decoder cannot republish");

        var recovered = new OutputFrameId(1, 2, 4);
        Require(signal.Accepts(recovered, stale, stale, verified: true),
            "A fresh replacement already queued before Studio sees retirement is accepted");
        var now = stale + TimeSpan.FromMilliseconds(40);
        for (int i = 0; i < 3; i++)
        {
            var frame = recovered with { Sequence = recovered.Sequence + i * 2 };
            Require(signal.Accepts(frame, now, now, verified: true), "New generation accepted");
            signal.Presented(frame, now);
            Require(signal.ProgramHeld && signal.CanResume(now) == (i == 2), "Require three fresh presentations and explicit release");
            now += TimeSpan.FromMilliseconds(34);
        }
        Require(signal.Resume(now) && !signal.ProgramHeld, "Explicit Program return");
        signal.Invalidate(now);
        var resumed = recovered with { Sequence = 10 };
        now += TimeSpan.FromMilliseconds(33);
        Require(signal.Accepts(resumed, now, now, verified: true), "Presentation-only stall can resume the intact decoder");
        signal.MarkOff();
        Require(signal.Assist == LiveViewAssist.OffMarked, "Manual OFF mark");
        signal.MarkOn();
        Require(signal.Assist == LiveViewAssist.OnMarked, "Manual ON mark");
        signal.Begin();
        Require(signal.Assist == LiveViewAssist.None && signal.ProgramHeld && !signal.CanResume(now), "Cancellation clears marks and preserves Program protection");
        Console.WriteLine("PASS Smart Connect monotonic warning and expiry, sequence and generation fences, strict image, manual marks and explicit Program rearm");
    }

    private static void VerifyConnectionPresentation(StudioText text)
    {
        string ended = StudioConnection.EndHint(ReceiverStopReason.CancellationRequested, false);
        Require(StudioConnection.State(false, false, false, ended, null, null) == "Waiting", "Voluntary stop is idle");
        Require(StudioConnection.Button(false, false, false, true, ended) == new ConnectionButton("Connect", ConnectionAction.Start, true),
            "Voluntary stop goes back to Connect");
        Require(!StudioConnection.Button(false, false, false, false, ended).Enabled, "Idle without adapter disables Connect");
        Require(StudioConnection.Button(true, true, false, true, null) == new ConnectionButton("Disconnect", ConnectionAction.Stop, false),
            "Closing disables Disconnect");
        foreach (var result in new[] { ReceiverStopReason.SynchronizationTimeout, ReceiverStopReason.DurationLimit, ReceiverStopReason.TerminalFailure })
            Require(StudioConnection.Button(false, false, false, true, StudioConnection.EndHint(result, false)).Label == "Retry",
                "Only expiry and failure yield Retry");
        foreach (var (stage, key) in new[]
        {
            (NativeSyncStage.Communication, "WaitingCommunication"), (NativeSyncStage.ParameterSets, "WaitingParameters"),
            (NativeSyncStage.RandomAccess, "WaitingIdr"), (NativeSyncStage.FirstFrame, "WaitingFrame"),
            (NativeSyncStage.Rearming, "RearmingDecoder")
        })
            Require(StudioConnection.State(true, false, false, null, null, stage) == key, $"Visible stage {key}");
        text.SetLanguage("es");
        Require(text["Retry"] == "Reintentar" && text["WaitingIdr"] == "Esperando acceso IDR", "Spanish state and action");
        text.SetLanguage("en");
        Require(text["Retry"] == "Retry" && text["WaitingIdr"] == "Waiting for an IDR", "English state and action");
        Console.WriteLine("PASS physical action mapping, adapter availability, cancellation, timeout/failure and synchronization labels ES/EN");
    }

    private static void VerifyPresentationCopy()
    {
        foreach (var (width, height) in new[] { (47, 19), (64, 36) })
        {
            var pixels = new byte[width * height * 4];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i % 239);
            byte[] observed = new byte[pixels.Length];
            var bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            foreach (var route in new[] { PresentationCopy.Lock, PresentationCopy.Try0, PresentationCopy.Try1, PresentationCopy.Try2 })
            {
                var result = PresentationBitmap.Copy(bitmap, pixels, width * 4, route, TimeSpan.FromSeconds(1));
                Require(result.Outcome == CopyOutcome.Committed, $"WriteableBitmap acquisition {route}");
                bitmap.CopyPixels(observed, width * 4, 0);
                Require(observed.SequenceEqual(pixels), $"BGRA and stride {width}x{height}, {route}");
            }
            Array.Clear(observed);
            for (int ms = 0; ms <= 2; ms++)
            {
                int calls = 0;
                var route = (PresentationCopy)((int)PresentationCopy.Try0 + ms);
                var result = PresentationBitmap.Copy(bitmap, observed, width * 4, route, TimeSpan.FromSeconds(1), timeout =>
                {
                    calls++;
                    Require(timeout.TimeSpan == TimeSpan.FromMilliseconds(ms), "TryLock receives the configured budget");
                    return false;
                });
                Require(calls == 1 && result.Outcome == CopyOutcome.Busy && result.TransferMs == 0,
                    "Contended acquisition transfers zero bytes and makes a single attempt");
            }
            var expired = PresentationBitmap.Copy(bitmap, observed, width * 4, PresentationCopy.Try0, TimeSpan.Zero,
                _ => throw new InvalidOperationException("An expired frame touched the back buffer."));
            Require(expired.Outcome == CopyOutcome.Expired, "Expired frame is refused before acquisition");
            bitmap.CopyPixels(observed, width * 4, 0);
            Require(observed.SequenceEqual(pixels), "Rejected writes preserve the last committed raster");
        }
        Console.WriteLine("PASS bounded bitmap, BGRA and raster changes, three contention budgets, one acquisition and expired-frame rejection");
    }

    private static void VerifyWindowLifecycle(StudioOptions options, StudioText text)
    {
        string prefix = options.PreferencesPath + ".window-test";
        var testOptions = options with
        {
            PreferencesPath = prefix + ".json", NativeTraceDirectory = prefix + "-journal",
            Snapshot = null, Benchmark = null, SimulateOutput = true, NativeSyncLimit = null
        };
        text.SetLanguage("es");
        var preferences = StudioPreferences.Defaults(CultureInfo.GetCultureInfo("es-MX"));
        var window = new StudioWindow(testOptions, preferences, text) { ShowActivated = false };
        var button = (Button)window.FindName("ConnectButton");
        var state = (TextBlock)window.FindName("ConnectionState");
        var languages = (ComboBox)window.FindName("LanguagePicker");
        var resume = (Button)window.FindName("ResumeProgramButton");
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        var frame = new DispatcherFrame();
        Exception? failure = null;
        window.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                string start = options.SmartConnectionExperimental ? "Iniciar" : "Reproducir";
                string stop = options.SmartConnectionExperimental ? "Desconectar" : "Detener";
                Require((string)button.Content == start && button.IsEnabled, "Idle replay action");
                Click();
                var duplicate = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
                // WPF assigns ClickCount itself for real input. Set it on the synthetic preview event.
                typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(duplicate, 2);
                button.RaiseEvent(duplicate);
                Require(duplicate.Handled, "Second mouse press does not toggle the active session");
                await UntilAsync(() => state.Text == "Imagen disponible", "First image");
                var welcomeButton = (Button)window.FindName("WelcomeButton");
                welcomeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!welcomeButton.IsEnabled && !((FrameworkElement)window.FindName("WelcomeHost")).IsVisible,
                    "Active replay blocks return to Welcome");
                Click();
                Require(!button.IsEnabled && (string)button.Content == stop, "Stop locked while teardown runs");
                await UntilAsync(() => button.IsEnabled && (string)button.Content == start, "Return to replay action");
                languages.SelectedIndex = 1;
                Require((string)button.Content == (options.SmartConnectionExperimental ? "Start" : "Play"), "Language switch in the same window");
                Click();
                await UntilAsync(() => state.Text == "Picture available", "Image after reopening same window");
                await UntilAsync(() => resume.IsVisible && resume.IsEnabled, "Protected Program can be confirmed after fresh frames");
                resume.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!resume.IsVisible, "Confirmed Program rearm releases the hold");
                window.Close();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(6));
                var paths = Directory.GetFiles(testOptions.NativeTraceDirectory!, "*.jsonl");
                Require(paths.Length == 2, "Two separate journals for one Studio window");
                var headers = paths.Select(path => System.Text.Json.JsonDocument.Parse(File.ReadLines(path).First())).ToArray();
                try
                {
                    Require(headers.Select(h => h.RootElement.GetProperty("windowId").GetGuid()).Distinct().Count() == 1 &&
                        headers.Select(h => h.RootElement.GetProperty("attemptId").GetGuid()).Distinct().Count() == 2,
                        "One window ID, two attempt IDs");
                }
                finally { foreach (var header in headers) header.Dispose(); }
                string[] logs = paths.Select(File.ReadAllText).ToArray();
                Require(logs.Any(log => log.Contains("\"detail\":\"Button\"", StringComparison.Ordinal)) &&
                        logs.Any(log => log.Contains("\"detail\":\"Window\"", StringComparison.Ordinal)) &&
                        logs.Any(log => log.Contains("studio_program_resumed", StringComparison.Ordinal)) &&
                        logs.All(log => log.Contains("journal_closed", StringComparison.Ordinal) &&
                            log.Contains("decoder_process_exited", StringComparison.Ordinal) &&
                            log.Contains("studio_frames", StringComparison.Ordinal) &&
                            log.Contains("studio_resources", StringComparison.Ordinal)),
                    "Independent stop origin, complete journals and decoder teardown");
                Console.WriteLine($"PASS {options.CopyRoute}/{options.Schedule}, one WPF window, stop, reopen, manual Program rearm and cooperative close");
            }
            catch (Exception error) { failure = error; window.Close(); }
            finally { frame.Continue = false; }
        });
        window.Show();
        Dispatcher.PushFrame(frame);
        if (failure is not null) throw new InvalidOperationException("WPF connection lifecycle failed.", failure);

        void Click() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        static async Task UntilAsync(Func<bool> condition, string message)
        {
            var limit = Stopwatch.StartNew();
            while (!condition() && limit.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(25);
            Require(condition(), message);
        }
    }

    private static async Task VerifyReplayAsync(StudioOptions options, StudioSession session, StudioEngine kind)
    {
        var events = new ConcurrentQueue<ReceiverTrace>();
        IReceiverSession receiver = StudioSession.Create(options, kind, trace =>
        {
            if (trace.Code is "transport_opened" or "transport_closed" || trace.Process is not null) events.Enqueue(trace);
        }, () => { });

        Require(session.TryStart(receiver, out Task completion), "First session starts");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try
        {
            Require(!session.TryStart(receiver, out Task existing) && ReferenceEquals(completion, existing), "Exclusive session");
            using var frame = await receiver.Dispatcher.Frames.ReadAsync(deadline.Token).ConfigureAwait(false);
            Require(frame.Width > 0 && frame.Height > 0 && frame.Stride == frame.Width * 4 && frame.Pixels.Length == frame.Stride * frame.Height,
                $"Decoded BGRA: {frame.Width} × {frame.Height}, stride {frame.Stride}, bytes {frame.Pixels.Length}");
            if (kind == StudioEngine.Compatibility)
                Require(frame.Width == 1920 && frame.Height == 1080, "Compatibility raster");
            else
                Require(frame.InputFormat?.Width == frame.Width && frame.InputFormat?.Height == frame.Height, "Native raster retention");
            Require(frame.SynchronizationVerified == (kind != StudioEngine.Compatibility), "Frame provenance");
            Console.WriteLine($"{kind} raster: {frame.Width} × {frame.Height}");
        }
        finally { await session.StopAsync().ConfigureAwait(false); }

        Require(receiver.EndReason == ReceiverStopReason.CancellationRequested, "Clean operator stop");
        Require(events.Count(e => e.Code == "transport_opened") == 1 && events.Count(e => e.Code == "transport_closed") == 1,
            "Replay transport disposed");
        var processes = events.Select(e => e.Process).OfType<DecoderProcessSample>().ToArray();
        int[] starts = processes.Where(e => e.Code == "decoder_process_started").Select(e => e.Pid).ToArray();
        int[] exits = processes.Where(e => e.Code == "decoder_process_exited").Select(e => e.Pid).ToArray();
        Require(starts.Length == 1 && starts.SequenceEqual(exits), "FFmpeg exit observed");
        try
        {
            using var process = Process.GetProcessById(starts[0]);
            Require(process.HasExited, $"FFmpeg PID {starts[0]} still running");
        }
        catch (ArgumentException) { }
        Console.WriteLine($"PASS {kind} UDP offline, BGRA, exclusive session, transport closed and FFmpeg PID {starts[0]} exited");
    }

    private static void VerifyFraming()
    {
        var source = new VideoGeometry(1440, 1080);
        var native = FramingLayout.Calculate(source, new());
        Require(native.Output == source && native.Image == new FramingRect(0, 0, 1, 1), "Native identity");
        Require(FramingLayout.Calculate(new(1920, 1080), new()).Output == new VideoGeometry(1920, 1080), "Full HD native");
        var fit = FramingLayout.Calculate(source, new(FramingMode.Fit, ProductionFormat.SixteenNine));
        Require(fit.Output.Width == 1920 && Math.Abs(fit.Image.X - .125) < 1e-8 && fit.CropWidthFraction == 0, "Fit 240px each");
        var crop = FramingLayout.Calculate(source, new(FramingMode.Crop, ProductionFormat.SixteenNine, Y: 1));
        Require(Math.Abs(crop.CropHeightFraction - .25) < 1e-8 && crop.Image.Y == 0, "Crop vertical and pan");
        var stretch = FramingLayout.Calculate(source, new(FramingMode.Stretch, ProductionFormat.SixteenNine));
        Require(stretch.Image == new FramingRect(0, 0, 1, 1) && Math.Abs(stretch.GeometryRatio - 4d / 3) < 1e-8, "Stretch historical geometry");
        var portrait = FramingLayout.Calculate(source, new(FramingMode.Crop, ProductionFormat.NineSixteen, X: -1));
        Require(portrait.Output == new VideoGeometry(1080, 1920) && portrait.CropWidthFraction > .5 && portrait.Image.X < 0, "Portrait pan");
        var custom = FramingLayout.Calculate(source, new(FramingMode.Custom, ProductionFormat.FourThree, 10, 2, -3, 1, 2, true));
        Require(custom.Image.Width == 4 && custom.Image.Height == 4 && !custom.Distorted, "Custom clamps and lock");
        var unlocked = FramingLayout.Calculate(source, new(FramingMode.Custom, ProductionFormat.FourThree, 1, ScaleX: 1, ScaleY: 2, LockAspect: false));
        Require(unlocked.Distorted && Math.Abs(unlocked.GeometryRatio - .5) < 1e-8, "Independent Custom scales");
        var anamorphic = FramingLayout.Calculate(new(1440, 1080, 4, 3), new(FramingMode.Fit, ProductionFormat.SixteenNine));
        Require(anamorphic.Image == new FramingRect(0, 0, 1, 1) && !anamorphic.Distorted, "Non-square pixel DAR");
        VerifyGuide(native, new(0, 0, 1, 1));
        VerifyGuide(fit, new(0, 0, 1, 1));
        VerifyGuide(stretch, new(0, 0, 1, 1));
        VerifyGuide(crop, new(0, 0, 1, .75));
        VerifyGuide(portrait, new(1 - 27d / 64, 0, 27d / 64, 1));
        VerifyGuide(unlocked, new(0, .25, 1, .5));
        VerifyGuide(FramingLayout.Calculate(source, new(FramingMode.Custom, ProductionFormat.FourThree, 2, -.5, .5)),
            new(.375, .125, .5, .5));
        Console.WriteLine("PASS local guide inversion in Native, Fit, Crop, Stretch and Custom, including portrait and independent axes");
        try { FramingLayout.Calculate(new(4097, 1080), new()); throw new InvalidOperationException("Unbounded source accepted."); }
        catch (ArgumentOutOfRangeException) { }

        var grid = new byte[144 * 108 * 4];
        for (int y = 0; y < 108; y++)
            for (int x = 0; x < 144; x++)
            {
                int i = (y * 144 + x) * 4;
                grid[i] = grid[i + 1] = x % 12 == 0 || y % 12 == 0 ? (byte)90 : (byte)12;
                grid[i + 2] = (x - 72) * (x - 72) + (y - 54) * (y - 54) <= 20 * 20 ? (byte)255 : (byte)12;
                grid[i + 3] = 255;
            }
        var bmp = new WriteableBitmap(144, 108, 96, 96, PixelFormats.Bgra32, null);
        bmp.WritePixels(new(0, 0, 144, 108), grid, 144 * 4, 0);
        var nativeCircle = RenderCircle(bmp, native);
        var fittedCircle = RenderCircle(bmp, fit);
        var croppedCircle = RenderCircle(bmp, FramingLayout.Calculate(source, new(FramingMode.Crop, ProductionFormat.SixteenNine)));
        var stretchedCircle = RenderCircle(bmp, stretch);
        Require(Math.Abs(nativeCircle.Width - nativeCircle.Height) <= 2 && Math.Abs(fittedCircle.Width - fittedCircle.Height) <= 2 &&
            Math.Abs(croppedCircle.Width - croppedCircle.Height) <= 2 && stretchedCircle.Width > stretchedCircle.Height * 1.25,
            $"Rendered circle extents native={nativeCircle}, fit={fittedCircle}, crop={croppedCircle}, stretch={stretchedCircle}");
        var original = new byte[grid.Length];
        bmp.CopyPixels(original, 144 * 4, 0);
        Require(original.AsSpan().SequenceEqual(grid), "Framing leaves shared source pixels intact");
        Console.WriteLine($"PASS framing formats, crop/scale/pan limits, aspect lock, SAR, shared source and WPF circle render ({stretchedCircle.Width}×{stretchedCircle.Height} Stretch)");
    }

    private static void VerifyGuide(FramingPlan plan, FramingRect expected)
    {
        var actual = FramingGuide.VisibleSource(plan);
        Require(Math.Abs(actual.X - expected.X) < 1e-8 && Math.Abs(actual.Y - expected.Y) < 1e-8 &&
            Math.Abs(actual.Width - expected.Width) < 1e-8 && Math.Abs(actual.Height - expected.Height) < 1e-8,
            $"Guide inverse expected {expected}, actual {actual}");
    }

    private static Int32Rect RenderCircle(WriteableBitmap bmp, FramingPlan plan)
    {
        var monitor = new VideoMonitor();
        monitor.Show(bmp, plan);
        monitor.Measure(new(192, 108));
        monitor.Arrange(new(0, 0, 192, 108));
        var output = new RenderTargetBitmap(192, 108, 96, 96, PixelFormats.Pbgra32);
        output.Render(monitor);
        var pixels = new byte[192 * 108 * 4];
        output.CopyPixels(pixels, 192 * 4, 0);
        int left = 192, right = 0, top = 108, bottom = 0;
        for (int y = 0; y < 108; y++)
            for (int x = 0; x < 192; x++)
                if (pixels[(y * 192 + x) * 4 + 2] > 190)
                {
                    left = Math.Min(left, x); right = Math.Max(right, x);
                    top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                }
        Require(left < right && top < bottom, "Synthetic circle rendered");
        return new(left, top, right - left + 1, bottom - top + 1);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

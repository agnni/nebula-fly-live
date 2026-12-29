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
    private async Task RunContinuousProgramAsync(string scenario, LifecyclePlan plan, string output,
        Func<EvidenceReplay> replay, Button connection, Action<Button> click)
    {
        var host = outputHost ?? throw new InvalidOperationException("Missing simulated consumer.");
        object? identity = host.ConsumerIdentity;
        var target = host.Control.Active;
        var data = new List<object>();
        var modes = new List<string>();
        host.Changed += ObserveMode;
        ObserveMode();
        var canonical = new Dictionary<(OutputMode, VideoGeometry), string>();
        using var process = Process.GetCurrentProcess();
        string? failure = null;
        try
        {
            Capture("initial_black", OutputMode.Black);
            if (scenario is "patterns" or "idle")
            {
                if (scenario == "idle") await ProfileIdle("profile_black", OutputMode.Black);
                SelectPattern(1);
                Capture("local_bars", OutputMode.Bars);
                Require(lastAuthorizedProgramRaster is null && SafeProgramRaster == DeclaredFallbackRaster, "Missing fallback contract.");
                SavePreferences();
                Require(StudioPreferences.Load(options.PreferencesPath, text.Culture).SafeProgramPattern == OutputMode.Bars,
                    "Bars preference did not round-trip.");
                click(StandbyEnter);
                await Settle();
                simulatedAcquisitionAvailable = false;
                Refresh();
                Require(!StandbyStart.IsEnabled && receiver is null, "Absent device started reception.");
                simulatedAcquisitionAvailable = true;
                Refresh();
                Require(StandbyStart.IsEnabled && receiver is null, "Returning device started automatically.");
                long count = Callbacks();
                int builds = plateBuilds;
                var watch = Stopwatch.StartNew();
                if (scenario == "idle")
                {
                    await ProfileIdle("profile_bars", OutputMode.Bars);
                    await Task.Delay(TimeSpan.FromSeconds(24));
                    Capture("standby_36s", OutputMode.Bars);
                }
                else await Task.Delay(450);
                Require(Callbacks() > count && plateBuilds == builds, "Idle rendering stalled or rebuilt the bar pattern.");
                data.Add(new { Event = "idle_interval", Seconds = watch.Elapsed.TotalSeconds, AddedCallbacks = Callbacks() - count,
                    PatternBuilds = plateBuilds - builds });
                SelectPattern(0);
                Capture("local_black", OutputMode.Black);
                click(OutputStopButton);
                long stopped = Callbacks();
                await Task.Delay(250);
                Require(Callbacks() == stopped && host.Control.Active is null && host.Surface is null,
                    "Stopping the consumer left it active.");
                Capture("consumer_stopped", OutputMode.Black, consumerStopped: true);
                return;
            }

            click(connection);
            await StrictPicture();
            Capture("first_strict_protected", OutputMode.Black);
            await Authorize("initial_live");
            var firstReceiver = (CompatibilityEngine)receiver!;
            var firstGeneration = integratedPresented!.Value.Generation;
            var firstStamp = integratedPresented;
            var initialRaster = lastAuthorizedProgramRaster;
            var oldTape = replay();

            OutputMode expected = OutputMode.Black;
            if (scenario is "bars-cycle" or "raster" or "no-idr")
            {
                SelectPattern(1);
                expected = OutputMode.Bars;
                Require(!signal.ProgramHeld && host.PresentedMode == OutputMode.Live, "Preset selection interrupted live Program.");
            }
            if (scenario == "active-toggle")
            {
                click(ProtectProgramButton);
                Capture("manual_black_receiving", OutputMode.Black);
                SelectPattern(1);
                Capture("manual_bars_receiving", OutputMode.Bars);
                SelectPattern(0);
                Capture("manual_black_again", OutputMode.Black);
                await Authorize("live_after_manual_protection");
            }

            if (scenario is "black-cycle" or "bars-cycle" or "adaptive" or "strict-return" or "expiry" or "terminal")
            {
                await Until(() => passiveAssisted?.Facts.Held == true && signal.ProgramHeld && host.PresentedMode == expected,
                    "protection on silence and decoder retention");
                Require(!ResumeProgramButton.IsEnabled && !signal.CameraReady(receiver!.Elapsed), "Old authorization survived loss.");
                Capture("automatic_protection", expected);
                if (expected == OutputMode.Bars)
                {
                    await Until(() => subscriptionProbe?.ObserveRecovery().Confirm == SubscriptionRecovery.Block.ProgramNotProtected,
                        "original Black-only R1 guard");
                    Require(replay().Subscriptions == 1 && PassiveAction(passiveAssisted!) != "PassiveRecover",
                        "Bars bypassed the R1 guard.");
                    Capture("bars_r1_blocked", OutputMode.Bars);
                }
                if (scenario is "adaptive" or "strict-return" or "terminal")
                {
                    await Until(() => replay().Elapsed >= plan.TxAt!.Value - 5.55 && passiveAssisted is { } ready &&
                        PassiveAction(ready) == "PassiveRecover", "Assisted eligibility");
                    click(connection);
                    if (scenario == "terminal")
                    {
                        await Until(() => receiver is null && uxView == ReceptionView.Terminal, "terminal no response");
                        Require(replay().Closed && replay().Subscriptions == 2 && assistedTicket is null,
                            "Terminal did not close or carried consent.");
                        Capture("terminal_protected", OutputMode.Black);
                    }
                    else
                    {
                        await Until(() => adaptiveCopies > 0 && diagnosticAdaptive, "adaptive Source");
                        Require(replay().Subscriptions == 2 && !ConfirmCameraButton.IsEnabled && !ResumeProgramButton.IsEnabled,
                            "Adaptive Source authorized Program.");
                        ResumeProgramButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Capture("adaptive_source_black_program", OutputMode.Black);
                        if (scenario == "strict-return")
                        {
                            await Until(() => integratedPresented is { Generation.Decoder: 2 } && uxView == ReceptionView.Strict,
                                "independent access on the retained transport");
                            Require(ReferenceEquals(firstReceiver, receiver) && replay().Subscriptions == 2 && signal.ProgramHeld,
                                "Strict return reopened transport or lifted protection.");
                            Capture("independent_return_protected", OutputMode.Black);
                            await Authorize("post_recovery_live");
                        }
                    }
                }
                else if (scenario == "expiry")
                {
                    await Until(() => current?.Retirement?.Reason == "retention_expired" && current.PendingProcesses.IsEmpty,
                        "retention expiry and decoder exit");
                    Require(receiver is not null && !replay().Closed, "Decoder expiry closed the consumer or transport.");
                    Capture("expired_protected", OutputMode.Black);
                }
            }

            click(StandbyEnter);
            await Settle();
            Require(oldTape.Closed && lastAuthorizedProgramRaster == initialRaster, "Standby lost the last authorized raster.");
            Capture("standby_protected", expected);
            if (scenario is "black-cycle" or "bars-cycle" or "no-idr" or "raster")
            {
                click(StandbyStart);
                await Until(() => receiver is not null && !ReferenceEquals(replay(), oldTape) && replay().Subscriptions == 1,
                    "new reception subscription");
                if (scenario == "no-idr")
                {
                    await Until(() => current?.Confirmed == true && replay().Ack > 0, "parameters-only reception");
                    await Task.Delay(350);
                    Require(current?.DecoderStarts == 0 && Integrated?.Read().Access is null && !ResumeProgramButton.IsEnabled,
                        "Parameters without IDR authorized a picture.");
                    Capture("reacquired_without_idr", expected);
                }
                else
                {
                    await StrictPicture();
                    var generation = integratedPresented!.Value.Generation;
                    Require(generation.Attempt != firstGeneration.Attempt && generation.Transport > firstGeneration.Transport &&
                        generation.Decoder == 1 && !signal.CameraReady(receiver!.Elapsed), "Reacquisition reused authorized state.");
                    PresentFrame(firstReceiver);
                    PresentAdaptive(firstReceiver);
                    using (var stale = Integrated!.EnterPublication(firstStamp)) Require(stale is null, "Retired stamp entered new reception.");
                    Require(retiredCallbacks == 2 && signal.ProgramHeld, "Late callbacks passed or lifted protection.");
                    if (scenario == "raster")
                        Require(bitmap?.PixelWidth == 1920 && SafeProgramRaster.Width == 1440,
                            "Source raster replaced the retained production raster before authorization.");
                    Capture("new_strict_still_protected", expected);
                    await Authorize("new_live");
                    if (scenario == "raster")
                    {
                        Require(lastAuthorizedProgramRaster?.Width == 1920, "Authorized new raster missing.");
                        FramingPicker.SelectedIndex = (int)FramingMode.Fit;
                        FormatPicker.SelectedIndex = (int)ProductionFormat.FourThree;
                        await Until(() => lastAuthorizedProgramRaster?.Width == 1440, "authorized production format change");
                        Capture("framing_changed_live", OutputMode.Live);
                    }
                }
                click(StandbyEnter);
                await Settle();
                Capture("new_reception_closed", expected);
            }
            if (scenario == "bars-cycle")
                Require(modes.SequenceEqual(new[] { "Black", "Live", "Bars", "Live", "Bars" }),
                    "Consumer inserted unselected output or a false live transition during Bars protection.");
        }
        catch (Exception error) { failure = error.ToString(); throw; }
        finally
        {
            host.Changed -= ObserveMode;
            File.WriteAllText(Path.Combine(output, "protection.json"), JsonSerializer.Serialize(new
            {
                Scenario = scenario, Window = connectionWindowId, Production = productionSession, Samples = data,
                Failure = failure, Timeline = programTimeline, ConsumerModes = modes, Builds = plateBuilds
            }));
        }

        void ObserveMode()
        {
            string mode = host.PresentedMode?.ToString() ?? "Stopped";
            if (modes.Count == 0 || modes[^1] != mode) modes.Add(mode);
        }

        async Task Until(Func<bool> passed, string stage)
        {
            var elapsed = Stopwatch.StartNew();
            while (!passed())
            {
                Require(elapsed.Elapsed.TotalSeconds < 70, $"Protection timed out: {stage}");
                await Task.Delay(12);
            }
        }
        Task StrictPicture() => Until(() => bitmap is not null && integratedPresented.HasValue && lastVerified &&
            ConfirmCameraButton.IsEnabled, "strict picture and fresh camera confirmation opportunity");
        async Task Settle()
        {
            await Until(() => productionPhase == ProductionPhase.Standby && sessionSettled is null, "Standby resource release");
            Require(receiver is null && bitmap is null && AdaptiveSourceImage.Source is null && current?.PendingProcesses.IsEmpty != false,
                "Receiver resources remained in Standby.");
        }
        async Task Authorize(string name)
        {
            int previous = programTimeline.Count(row => row.Reason == "operator_resume");
            Require(signal.ProgramHeld && !ResumeProgramButton.IsEnabled, "Program resumed or consent survived before confirmation.");
            ResumeProgramButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(signal.ProgramHeld, "Unconfirmed Program resumed.");
            await Until(() => ConfirmCameraButton.IsEnabled, "camera confirmation");
            click(ConfirmCameraButton);
            Require(signal.ProgramHeld, "Camera confirmation alone resumed Program.");
            await Until(() => ResumeProgramButton.IsEnabled, "fresh-frame reauthorization guard");
            click(ResumeProgramButton);
            ResumeProgramButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => host.PresentedMode == OutputMode.Live && host.PresentedFrame.HasValue, "live simulated copy");
            Require(programTimeline.Count(row => row.Reason == "operator_resume") == previous + 1, "Resume was duplicated.");
            Capture(name, OutputMode.Live);
        }
        void SelectPattern(int selection)
        {
            Require(ProgramProtectionPicker.IsEnabled, "Protection selector is blocked.");
            ProgramProtectionPicker.SelectedIndex = selection;
            Refresh();
        }
        long Callbacks() => JsonSerializer.SerializeToElement(host.Statistics()).GetProperty("renderCallbacks").GetInt64();

        async Task ProfileIdle(string name, OutputMode mode)
        {
            long before = GC.GetTotalAllocatedBytes();
            long callback = Callbacks();
            int builds = plateBuilds;
            var watch = Stopwatch.StartNew();
            var cpu = process.TotalProcessorTime;
            await Task.Delay(TimeSpan.FromSeconds(12));
            var elapsed = watch.Elapsed;
            long bytes = GC.GetTotalAllocatedBytes() - before;
            process.Refresh();
            Require(plateBuilds == builds && Callbacks() > callback && host.PresentedMode == mode,
                "Static protection failed allocation control.");
            data.Add(new { Event = name, Seconds = elapsed.TotalSeconds, AllocatedBytes = bytes,
                CpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds, AddedCallbacks = Callbacks() - callback,
                PatternBuilds = plateBuilds - builds });
        }

        void Capture(string name, OutputMode mode, bool verifyPixels = true, bool consumerStopped = false)
        {
            Require(host.Simulated && !host.IsHdmi && (consumerStopped || ReferenceEquals(identity, host.ConsumerIdentity) && host.Control.Active == target) &&
                (consumerStopped || host.PresentedMode == mode) && signal.ProgramHeld == (mode != OutputMode.Live),
                $"Surface state mismatch in {name}.");
            if (mode != OutputMode.Live) Require(host.PresentedFrame is null && host.Control.Depth == 0, "Protected consumer retained a live picture.");
            data.Add(new
            {
                Event = name, Tick = Stopwatch.GetTimestamp(), Effective = mode.ToString(), Selected = SelectedProgramProtection.ToString(),
                Raster = mode == OutputMode.Live ? lastAuthorizedProgramRaster : SafeProgramRaster, RasterOrigin = SafeRasterOrigin,
                ProgramCopies = programPresented, Consumer = host.Statistics(), Production = productionSession,
                Reception = Integrated?.Read().Generation, Frame = host.PresentedFrame, Adaptive = adaptiveCopies,
                CurrentDecoderPids = current?.PendingProcesses.Keys.ToArray(), RetiredCallbacks = retiredCallbacks,
                Confirmed = receiver is { } owner && signal.CameraReady(owner.Elapsed), Builds = plateBuilds,
                Studio = ReadResources(process), Managed = GC.GetTotalMemory(false),
                Pixels = verifyPixels ? CapturePair(name, mode, consumerStopped) : null
            });
        }
        object CapturePair(string name, OutputMode mode, bool stopped)
        {
            var size = new Size(640, 360);
            standbyMonitor!.Measure(size);
            standbyMonitor.Arrange(new Rect(size));
            standbyMonitor.UpdateLayout();
            VideoGeometry raster = mode == OutputMode.Live ? lastAuthorizedProgramRaster!.Value : SafeProgramRaster;
            string? exact = null;
            if (mode != OutputMode.Live)
            {
                if (!canonical.TryGetValue((mode, raster), out exact))
                {
                    exact = VerifyCanonical(safePlate!, output, name);
                    canonical.Add((mode, raster), exact);
                }
            }
            return new { Canonical = exact, Program = Inspect(ProgramViewport, name + ".program", mode, raster),
                Consumer = stopped ? null : Inspect(host.Surface!, name + ".consumer", mode, raster) };
        }
        object Inspect(FrameworkElement visual, string name, OutputMode mode, VideoGeometry raster)
        {
            visual.UpdateLayout();
            int width = (int)visual.ActualWidth, height = (int)visual.ActualHeight;
            Require(width > 0 && height > 0, $"No pixels in {name}.");
            var local = new DrawingVisual();
            using (var drawing = local.RenderOpen())
                drawing.DrawRectangle(new VisualBrush(visual), null, new Rect(0, 0, width, height));
            var capture = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            capture.Render(local);
            byte[] bytes = new byte[width * height * 4];
            capture.CopyPixels(bytes, width * 4, 0);
            OutputHost.SaveBitmap(capture, Path.Combine(output, name + ".png"));
            if (mode == OutputMode.Black)
            {
                for (int offset = 0; offset < bytes.Length; offset += 4)
                    if (Pixel(bytes, offset) != 0xFF000000u) throw new InvalidOperationException($"{name} is not opaque black.");
            }
            else if (mode == OutputMode.Bars)
            {
                Rect viewport = VideoMonitor.GetViewport(new Size(width, height), raster.DisplayAspect);
                var columns = new int[width];
                var skip = new bool[width];
                const double clearance = 2.5;
                double dx = clearance * raster.Width / viewport.Width, dy = clearance * raster.Height / viewport.Height;
                for (int x = 0; x < width; x++)
                {
                    double px = (x + .5 - viewport.X) / viewport.Width * raster.Width;
                    columns[x] = (int)Math.Floor(px);
                    double edge = Math.Round(px * 7 / raster.Width) * raster.Width / 7;
                    skip[x] = Math.Abs(px - edge) <= dx + 1;
                }
                for (int y = 1; y < height - 1; y++)
                {
                    double py = (y + .5 - viewport.Y) / viewport.Height * raster.Height;
                    if (Math.Abs(py) < dy || Math.Abs(py - raster.Height * 4 / 5) < dy || Math.Abs(py - raster.Height) < dy)
                        continue;
                    for (int x = 1; x < width - 1; x++)
                    {
                        if (!skip[x] && Pixel(bytes, (y * width + x) * 4) != ExpectedPixel(mode, raster, columns[x], (int)Math.Floor(py)))
                            throw new InvalidOperationException($"{name} bars differ at {x},{y}.");
                    }
                }
            }
            else
            {
                var shades = new HashSet<uint>();
                for (int offset = 0; offset < bytes.Length && shades.Count < 16; offset += 28)
                    shades.Add(Pixel(bytes, offset));
                Require(shades.Count >= 16, $"{name} did not contain a live image.");
            }
            return new { Width = width, Height = height, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() };
        }
    }

    private static string VerifyCanonical(ProgramPlate plate, string output, string name)
    {
        int width = plate.Raster.Width, height = plate.Raster.Height;
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen()) context.DrawDrawing(plate.Drawing);
        var capture = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        capture.Render(drawing);
        byte[] bytes = new byte[width * height * 4];
        capture.CopyPixels(bytes, width * 4, 0);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                Require(Pixel(bytes, (y * width + x) * 4) == ExpectedPixel(plate.Mode, plate.Raster, x, y), "Canonical raster differed.");
        OutputHost.SaveBitmap(capture, Path.Combine(output, name + ".canonical.png"));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static uint Pixel(byte[] bytes, int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4));
    private static readonly uint[] ExpectedPalette = [0xFFFFFFFFu, 0xFFFFFF00u, 0xFF00FFFFu, 0xFF00FF00u,
        0xFFFF00FFu, 0xFFFF0000u, 0xFF0000FFu];
    private static uint ExpectedPixel(OutputMode mode, VideoGeometry raster, int x, int y)
    {
        if (mode == OutputMode.Black || x < 0 || x >= raster.Width || y < 0 || y >= raster.Height * 4 / 5)
            return 0xFF000000u;
        int bar = ((x + 1) * 7 - 1) / raster.Width;
        return ExpectedPalette[bar];
    }

    private void SaveContinuousProgram(string output)
    {
        File.WriteAllText(Path.Combine(output, "protection-close.json"), JsonSerializer.Serialize(new
        {
            Production = productionSession, Timeline = programTimeline, PatternBuilds = plateBuilds, LastRaster = lastAuthorizedProgramRaster,
            Closed = receiver is null, OutputClosed = outputHost?.Control.Active is null, Resources = outputHost?.Statistics()
        }));
    }
}

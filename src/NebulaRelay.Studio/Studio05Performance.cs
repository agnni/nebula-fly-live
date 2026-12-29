using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaRelay.Output;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private object? studio05Performance;
    private Spent sourceWrite = new(), programWrite = new(), recordingOffer = new(), outputOffer = new(),
        readbackWait = new(), gpuPixelCopy = new(), gpuDispatch = new(), inputStage = new(), dispatchWait = new(), endToEnd = new();
    private bool renderingSample;
    private WriteableBitmap? spareSource, spareProgram;
    private long sourceBusy, programBusy;
    private bool PerformanceCase => strategicPlan?.Case.StartsWith("perf-", StringComparison.Ordinal) == true;
    private bool LegacyPerformance => strategicPlan?.Case.Contains("-legacy-", StringComparison.Ordinal) == true;
    private sealed class Spent
    {
        private readonly List<double> samples = [];
        internal void Add(double ms) { if (samples.Count < 4096) samples.Add(ms); }
        internal object Result() => Summarize(samples);
    }

    private static bool TryCopyBackBuffer(ref WriteableBitmap target, ref WriteableBitmap? reserve,
        byte[] pixels, int width, int height, int stride)
    {
        var span = new Int32Rect(0, 0, width, height);
        if (!target.TryLock(new Duration(TimeSpan.Zero)))
        {
            if (reserve is null || reserve.PixelWidth != width || reserve.PixelHeight != height)
                reserve = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            if (!reserve.TryLock(new Duration(TimeSpan.Zero))) return false;
            (target, reserve) = (reserve, target);
        }
        try { target.WritePixels(span, pixels, stride, 0); }
        finally { target.Unlock(); }
        return true;
    }

    private async Task CheckStudio05Performance(string scenario, Func<Func<bool>, string, Task> until)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string[] parts = scenario.Split('-');
        int width = parts[^1] == "1440" ? 1440 : 1920;
        string mode = parts[1].StartsWith("fast", StringComparison.Ordinal) ? parts[1][4..] : parts[1];
        bool useGpu = mode is "gpu" or "sim" or "all" or "legacy" or "spout" or "dxgi" or "dxgiall" or "pairall" or "nvenc" or "hw" or "qsv";
        bool useRecorder = mode is "all" or "legacy" or "record" or "portrait" or "dxgiall" or "pairall" or "nvenc" or "hw" or "qsv";
        bool useSimulated = mode is "all" or "legacy" or "sim" or "dxgiall" or "pairall";
        bool useSpout = mode is "spout" or "dxgiall" or "pairall";
        bool useProgram = mode is not ("source" or "decode");
        Require(decodedGeometry is { Height: 1080 } shape && shape.Width == width, "native input raster");
        if (useGpu || mode == "cpu") EnableStrategicAvForTest(useGpu);
        if (!useSimulated) outputHost?.Stop();
        if (useProgram)
        {
            await until(() => ConfirmCameraButton.IsEnabled, "operator confirmation available");
            Click(ConfirmCameraButton);
            await until(() => ResumeProgramButton.IsEnabled, "program guard satisfied");
            Click(ResumeProgramButton);
        }
        if (mode == "portrait")
        {
            preferences = preferences with { Framing = new(FramingMode.Fit, ProductionFormat.NineSixteen) };
            ApplyFraming();
        }
        if (native06)
            await until(() => nativePresented06 > 0, "GPU frame accepted by independent DXGI surface");
        if (useSpout)
        {
            StartSpout05();
            await until(() => spout?.Snapshot is { Mode: OutputMode.Live, Frames: > 1 }, "Spout live in private namespace");
        }
        if (useRecorder)
        {
            await until(() => recordButton!.IsEnabled, "authorized Program can be recorded");
            OpenInspector(OperatorTab.Recorder);
            recorderEncoder!.SelectedIndex = mode switch { "hw" => 1, "nvenc" => 2, "qsv" => 3, _ => 0 };
            recorderTestFile = Path.Combine(strategicPlan!.Output, "Program capture.mp4");
            Click(recordButton!);
            Require(strategicRecorder is not null, "recording started");
        }
        // Decode-only uses the normal mailbox and counters without the WPF pixel write.
        var view = current!;
        var active = receiver!;
        var proc = Process.GetCurrentProcess();
        long presents = nativePresented06, attempts = effectFrames06, readbacks = readbacks06,
            nativeBusy = nativeBusy06, spoutAt = spout?.Snapshot.Frames ?? 0, replacedByHub = hub06.Replaced;
        using (proc)
        {
            var watch = Stopwatch.StartNew();
            var cpu = proc.TotalProcessorTime;
            long ws = 0;
            long decoded = view.DecodeCount, source = sourcePresented, fx = strategicGpuFrames, skipped = strategicAvSkipped,
                avCopies = strategicAvFrames, plainCopies = programPresented,
                discarded = strategicAvDiscarded, replaced = active.Dispatcher.Dropped, srcBusy = sourceBusy, prgBusy = programBusy;
            int render = 0;
            EventHandler compositor = (_, _) => render++;
            System.Windows.Media.CompositionTarget.Rendering += compositor;
            renderingSample = true;
            try
            {
                while (watch.Elapsed.TotalSeconds < 18)
                {
                    await Task.Delay(200);
                    Require(ReferenceEquals(receiver, active), "one sustained receiver");
                    if (useRecorder) Require(strategicRecorder?.Accepting == true, "continuous recorder");
                    proc.Refresh();
                    ws = Math.Max(ws, proc.WorkingSet64);
                }
            }
            finally
            {
                renderingSample = false;
                System.Windows.Media.CompositionTarget.Rendering -= compositor;
            }
            double seconds = watch.Elapsed.TotalSeconds;
            studio05Performance = new
            {
                ArrivalDispatch = arrival06, NativeActive = PreviewVisible06,
                NativeAccepted = nativePresented06 - presents, NativeBusy = nativeBusy06 - nativeBusy,
                NativeSubmitMaxMs = maxNativeSubmit06, NativeSubmit = nativeSubmit06.Result(),
                ProgramCopyFps = (StrategicAvActive ? strategicAvFrames - avCopies : programPresented - plainCopies) / seconds,
                Effects = effectFrames06 - attempts, Readbacks = readbacks06 - readbacks,
                CpuReadbackBytes = (readbacks06 - readbacks) * width * 1080L * 4,
                FrameHubReplacements = hub06.Replaced - replacedByHub, FrameHubRevoked = hub06.Revoked,
                SpoutFrames = (spout?.Snapshot.Frames ?? 0) - spoutAt,
                SpoutFps = ((spout?.Snapshot.Frames ?? 0) - spoutAt) / seconds,
                Scenario = scenario, Raster = $"{width}x1080", Seconds = seconds,
                DecodeFps = (view.DecodeCount - decoded) / seconds, SourceFps = (sourcePresented - source) / seconds,
                ProgramGpuFps = (strategicGpuFrames - fx) / seconds, CompositorCallbacks = render, ApproxInputFps = view.DecodeCount / active.Elapsed.TotalSeconds,
                DecoderFramesReplaced = active.Dispatcher.Dropped - replaced, FxBusySkips = strategicAvSkipped - skipped,
                SourceBitmapBusy = sourceBusy - srcBusy, ProgramBitmapBusy = programBusy - prgBusy,
                FxObsolete = strategicAvDiscarded - discarded, CpuSeconds = (proc.TotalProcessorTime - cpu).TotalSeconds,
                PeakStudioWorkingSet = ws, SourceWrite = sourceWrite.Result(), ProgramWrite = programWrite.Result(),
                RecorderOffer = recordingOffer.Result(), OutputOffer = outputOffer.Result(), GpuMapWait = readbackWait.Result(),
                GpuPixelCopy = gpuPixelCopy.Result(), GpuDispatch = gpuDispatch.Result(), InputStage = inputStage.Result(),
                DispatcherWait = dispatchWait.Result(), DecodedToProgram = endToEnd.Result(),
                Simulated = outputHost?.Statistics(), LegacyFanOut = LegacyPerformance
            };
        }
        if (native06)
            Require(nativePresented06 - presents > 80, "sustained DXGI presentation");
        if (native06 && mode == "dxgi") Require(readbacks06 == 0, "GPU-only preview bypassed CPU readback");
        if (useProgram)
        {
            SetManualProgramProtection();
            long fence = nativePresented06;
            if (native06)
            {
                Require(!PreviewVisible06 && preview06 is null, "native window revoked before safety plate");
                await Task.Delay(220);
                Require(fence == nativePresented06 && signal.ProgramHeld, "no native callback admitted after revocation");
            }
        }
        if (useSpout)
        {
            await until(() => spout?.Snapshot.Mode == OutputMode.Black, "Spout safety black after live");
            await StopSpout05();
            Require(spoutReceipt is { Closed: true, Failure: null }, "Spout stopped cleanly");
        }
        if (useRecorder)
        {
            await until(() => strategicRecorder is null, "MP4 finalized");
            Require(recorderReceipt is { Finalized: true, Written: > 50 }, "sustained MP4 written");
        }
    }
}

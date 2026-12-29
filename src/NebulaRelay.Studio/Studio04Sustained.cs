using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using NebulaRelay.Output;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private object? studio04Sustained;
    private readonly List<double> gpuProcessSamples = [];
    private readonly List<double> gpuCopySamples = [];

    private async Task CheckStudio04Sustained(string name, Func<Func<bool>, string, Task> until)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        int width = name == "sustained-1440" ? 1440 : 1920;
        Require(decodedGeometry is { Height: 1080 } geometry && geometry.Width == width, "native source raster");
        EnableStrategicAvForTest(true);
        await until(() => ConfirmCameraButton.IsEnabled, "explicit camera confirmation");
        Click(ConfirmCameraButton);
        await until(() => ResumeProgramButton.IsEnabled, "authorized Program");
        Click(ResumeProgramButton);
        await until(() => recordButton!.IsEnabled && outputHost?.PresentedMode == OutputMode.Live, "processed Program and simulated output");
        OpenInspector(OperatorTab.Recorder);
        recorderTestFile = Path.Combine(strategicPlan!.Output, $"Authorized Program {width}.mp4");
        Click(recordButton!);
        Require(strategicRecorder is not null, "Recorder started through WPF");
        var watch = Stopwatch.StartNew();
        using var hostProcess = Process.GetCurrentProcess();
        long peakRam = 0;
        var initialCpu = hostProcess.TotalProcessorTime;
        long source0 = sourcePresented, gpu0 = strategicGpuFrames,
            skipped0 = strategicAvSkipped, discarded0 = strategicAvDiscarded;
        int gpuStart = gpuProcessSamples.Count, copyStart = gpuCopySamples.Count;
        while (watch.Elapsed < TimeSpan.FromSeconds(12))
        {
            await Task.Delay(200);
            Require(strategicRecorder is { Accepting: true } && signal.ProgramHeld == false, "sustained recording under authorized Program");
            hostProcess.Refresh();
            peakRam = Math.Max(peakRam, hostProcess.WorkingSet64);
        }
        double seconds = watch.Elapsed.TotalSeconds;
        long strictCopies = sourcePresented - source0, fx = strategicGpuFrames - gpu0;
        studio04Sustained = new
        {
            Raster = $"{width}x1080", Seconds = seconds, StrictCopies = strictCopies, ProgramGpuCopies = fx,
            SourceFps = strictCopies / seconds, ProgramFps = fx / seconds,
            MissedEffectJobs = strategicAvSkipped - skipped0, DiscardedResults = strategicAvDiscarded - discarded0,
            CpuSeconds = (hostProcess.TotalProcessorTime - initialCpu).TotalSeconds, PeakStudioWorkingSet = peakRam,
            GpuProcessing = Summarize(gpuProcessSamples.Skip(gpuStart)), TransferAndWpfCopy = Summarize(gpuCopySamples.Skip(copyStart)),
            GpuReadback = true, RasterMatchesProgram = strategicProgramBitmap?.PixelWidth == width,
            ReadbackBytesPerSample = width * 1080 * 4, GpuUtilization = (double?)null, DriverVramBytes = (long?)null
        };
        Require(strictCopies > 50 && fx > 35, "sustained real copies and effects");
        SetManualProgramProtection();
        await until(() => strategicRecorder is null && outputHost?.PresentedMode == OutputMode.Black, "protection finalizes local MP4");
        Require(recorderReceipt is { Finalized: true, Written: >= 35, Reason: "program_protected" }, "sustained recorded segment");
    }

    private static object Summarize(IEnumerable<double> samples)
    {
        double[] sorted = samples.Order().ToArray();
        return new
        {
            Count = sorted.Length, P50Ms = Percentile(.50), P95Ms = Percentile(.95), P99Ms = Percentile(.99),
            MaxMs = sorted.Length == 0 ? null : (double?)sorted[^1]
        };
        double? Percentile(double level) => sorted.Length == 0 ? null : sorted[(int)Math.Ceiling(sorted.Length * level) - 1];
    }
}

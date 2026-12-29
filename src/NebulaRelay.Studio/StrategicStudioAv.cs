using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NebulaRelay.Receiver;
using NebulaRelay.StrategicAv;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private AvPipeline? strategicPipeline;
    private Look? strategicLook;
    private CubeLut? strategicLut;
    private WriteableBitmap? strategicProgramBitmap;
    private Task? strategicAvWork;
    private CheckBox? strategicAvBypass;
    private CheckBox? strategicInstant;
    private CheckBox? strategicGpuOption;
    private StrategicProgramGpu? strategicGpu;
    private readonly Dictionary<string, Slider> strategicSliders = [];
    private TextBlock? strategicAvNotice;
    private long strategicAvRevision;
    private long strategicAvFrames, strategicAvSkipped, strategicAvDiscarded, strategicGpuFrames;
    private double strategicAvProcessMs, strategicAvCopyMs;

    private bool StrategicAvActive => strategicPipeline is not null;
    private long StrategicAvFrames => strategicAvFrames;

    private void InstallStrategicAv()
    {
        if (!CleanEdition.ImageLabs) return;
        var color = new StackPanel();
        var lens = new StackPanel();
        var motion = new StackPanel();
        var controls = color;
        strategicAvBypass = new CheckBox { Content = text["I06Before"], IsChecked = true };
        strategicAvBypass.Click += (_, _) => UpdateStrategicLook();
        controls.Children.Add(strategicAvBypass);
        Add("StrategicBrightness", -.25, .25, 0);
        Add("StrategicContrast", .5, 2, 1);
        Add("StrategicSaturation", 0, 2, 1);
        Add("StrategicLutStrength", 0, 1, .5);
        Add("I06Temperature", -1, 1, 0);
        Add("I06Tint", -1, 1, 0);
        AddColorPresets06(color);
        controls = lens;
        Add("StrategicLens", 0, 1, 0);
        Add("StrategicFov", 20, 155, 90);
        Add("StrategicOpticalZoom", 1, 2, 1);
        strategicInstant = new CheckBox { Content = text["StrategicInstant"], IsChecked = false };
        strategicInstant.Click += (_, _) => UpdateStrategicLook();
        motion.Children.Add(strategicInstant);
        controls = motion;
        Add("I06MotionIntensity", 0, 1, 1);
        controls = lens;
        strategicGpuOption = new CheckBox { Content = text["StrategicGpu"], IsChecked = false };
        strategicGpuOption.Click += (_, _) => UpdateStrategicLook();
        controls.Children.Add(strategicGpuOption);
        var lut = new Button { Content = text["StrategicLoadCube"], Margin = new Thickness(0, 4, 0, 0) };
        color.Children.Add(lut);
        AddStudio04LutActions(color);
        lut.Click += LoadStrategicCube;
        strategicAvNotice = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AddSprintSection(StrategicTools, "SprintColor", color, expanded: true);
        AddSprintSection(StrategicTools, "SprintLens", lens);
        AddSprintSection(StrategicTools, "SprintMotion", motion);
        StrategicTools.Children.Add(strategicAvNotice);

        void Add(string key, double minimum, double maximum, double value)
        {
            var slider = new Slider { Minimum = minimum, Maximum = maximum, Value = value };
            slider.SetResourceReference(AutomationProperties.NameProperty, key);
            slider.ValueChanged += (_, _) => UpdateStrategicLook();
            strategicSliders.Add(key, slider);
            var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
            label.SetResourceReference(TextBlock.TextProperty, key);
            AddStudio04Number(controls, label, slider, value, HelpKey(key));
        }
    }

    private static string HelpKey(string key) => key switch
    {
        "StrategicBrightness" => "PolishBrightnessHelp",
        "StrategicContrast" => "PolishContrastHelp",
        "StrategicSaturation" => "PolishSaturationHelp",
        "StrategicLutStrength" => "PolishLutHelp",
        "I06Temperature" => "PolishTemperatureHelp",
        "I06Tint" => "PolishTintHelp",
        "StrategicLens" => "PolishLensHelp",
        "StrategicFov" => "PolishFovHelp",
        "StrategicOpticalZoom" => "PolishZoomHelp",
        "I06MotionIntensity" => "PolishMotionHelp",
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    private void LoadStrategicCube(object sender, RoutedEventArgs args)
    {
        var picker = new OpenFileDialog { Filter = "LUT (*.cube)|*.cube", CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            strategicLut = CubeLut.Read(picker.FileName);
            RefreshStudio04Lut(picker.FileName);
            sprintLutFile = picker.FileName;
            strategicAvNotice!.Text = "";
            UpdateStrategicLook();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            strategicAvNotice!.Text = text["StrategicCubeError"];
        }
    }

    private void EnableStrategicAvForTest(bool gpu)
    {
        strategicAvBypass!.IsChecked = false;
        strategicGpuOption!.IsChecked = gpu;
        strategicSliders["StrategicBrightness"].Value = 0.08;
        strategicSliders["StrategicOpticalZoom"].Value = 1.1;
        UpdateStrategicLook();
    }

    private void UpdateStrategicLook()
    {
        if (!CleanEdition.ImageLabs) return;
        if (resettingStudio04 || strategicSliders.Count != 10 || strategicInstant is null) return;
        strategicLook = strategicAvBypass?.IsChecked == false
            ? new Look(Value("StrategicBrightness"), Value("StrategicContrast"), Value("StrategicSaturation"),
                strategicLut is null ? 0 : Value("StrategicLutStrength"), Value("StrategicOpticalZoom"),
                Value("StrategicFov"), Value("StrategicLens"), strategicInstant.IsChecked == true,
                Value("I06Temperature"), Value("I06Tint"), Value("I06MotionIntensity"))
            : null;
        strategicPipeline = strategicLook is { } profile ? new AvPipeline(profile, strategicLut) : null;
        ClearStrategicAv();
        outputHost?.Invalidate();
        ApplyFraming();
        SaveSprintProfile();
        float Value(string key) => (float)strategicSliders[key].Value;
    }

    private void ClearStrategicAv()
    {
        strategicAvRevision++;
        HidePreview06();
        hub06.Invalidate();
        strategicProgramBitmap = null;
        if (strategicAvWork?.IsCompleted != false) DisposeStrategicGpu();
    }

    private void DisposeStrategicGpu()
    {
        strategicGpu?.Dispose();
        strategicGpu = null;
    }

    private void QueueStrategicAv(DecodedFrame frame, IReceiverSession active)
    {
        if (strategicPipeline is not { } pipeline || strategicLook is not { } look || signal.ProgramHeld || closing ||
            !frame.SynchronizationVerified || frame.IntegratedStamp is not { } stamp || lastPlan is null ||
            !SignalFreshness.Recent(frame.DecodedAtHost, active.Elapsed, SignalFreshness.ExpireAfter)) return;
        if (frame.Width is > 1920 or < 32 || frame.Height is > 1080 or < 32)
        {
            strategicAvNotice!.Text = text["StrategicRasterLimit"];
            return;
        }
        if (strategicAvWork?.IsCompleted == false)
        {
            if (!arrival06 || !hub06.Offer(frame, active, strategicAvRevision)) strategicAvSkipped++;
            return;
        }
        int size = frame.Pixels.Length, width = frame.Width, height = frame.Height, stride = frame.Stride;
        var frameAt = frame.DecodedAtHost;
        long generation = frame.Generation, sequence = frame.Sequence, decoder = frame.DecoderGeneration;
        var sourceColor = frame.SourceColor;
        var inputFormat = frame.InputFormat;
        var integrity = frame.Integrity;
        long revision = strategicAvRevision;
        bool gpu = strategicGpuOption?.IsChecked == true;
        bool simulateFault = strategicPlan?.Case == "gpu-fault";
        CubeLut? lut = strategicLut;
        long copyAt = Stopwatch.GetTimestamp();
        bool borrowInput = !LegacyPerformance && frame.Lease is not null;
        var input = borrowInput ? frame.Lease!.Retain() : BgraBufferLease.RentShared(size);
        bool direct = gpu && lastPlan is { } previewPlan && CanUsePreview06(width, height, previewPlan);
        bool readback = !direct || strategicRecorder is { Accepting: true } || spout is not null || outputHost?.WantFrame == true;
        var outputLease = readback ? BgraBufferLease.RentShared(size) : null;
        byte[] output = outputLease?.Buffer ?? [];
        if (!borrowInput) frame.Pixels.Span.CopyTo(input.Buffer);
        double inputCopy = Stopwatch.GetElapsedTime(copyAt).TotalMilliseconds;
        if (renderingSample) inputStage.Add(inputCopy);
        strategicAvWork = Task.Run(async () =>
        {
            try
            {
                long start = Stopwatch.GetTimestamp();
                if (gpu)
                {
                    if (simulateFault) throw new IOException("Offline GPU processing failure control.");
                    if (strategicGpu?.Matches(width, height, lut) != true)
                    {
                        DisposeStrategicGpu();
                        strategicGpu = new StrategicProgramGpu(width, height, lut, scalarReadback: width >= 1920);
                    }
                    strategicGpu.Process(input.Buffer.AsSpan(0, size), output.AsSpan(0, readback ? size : 0), look, revision, readback);
                }
                else
                {
                    DisposeStrategicGpu();
                    pipeline.Process(input.Buffer.AsSpan(0, size), output.AsSpan(0, size), width, height, revision, false);
                }
                double processMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                long posted = Stopwatch.GetTimestamp();
                var timings = strategicGpu?.Timings;
                await Dispatcher.InvokeAsync(() =>
                {
                    long dispatched = Stopwatch.GetTimestamp();
                    using var permission = Integrated?.EnterPublication(stamp);
                    if (permission is null || signal.ProgramHeld || closing || revision != strategicAvRevision ||
                        active != receiver || !SignalFreshness.Recent(frameAt, active.Elapsed, SignalFreshness.ExpireAfter) ||
                        lastPlan is not { } plan)
                    {
                        strategicAvDiscarded++;
                        return;
                    }
                    ++effectFrames06;
                    if (gpu) lastGpu06 = Stopwatch.GetTimestamp();
                    if (readback && gpu) ++readbacks06;
                    bool native = direct && strategicGpu is not null && CanUsePreview06(width, height, plan);
                    bool nativeRendered = native && PresentGpu06(strategicGpu!, plan);
                    if (!native) HidePreview06();
                    var target = strategicProgramBitmap;

                    long at = Stopwatch.GetTimestamp();
                    bool rendered = nativeRendered;
                    if (!native && readback)
                    {
                        if (target is null || target.PixelWidth != width || target.PixelHeight != height)
                            target = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
                        rendered = true;
                        if (LegacyPerformance) target.WritePixels(new Int32Rect(0, 0, width, height), output, stride, 0);
                        else rendered = TryCopyBackBuffer(ref target, ref spareProgram, output, width, height, stride);
                        if (rendered)
                        {
                            strategicProgramBitmap = target;
                            ProgramScreen.Show(target, plan);
                        }
                        else programBusy++;
                    }
                    double write = Stopwatch.GetElapsedTime(at).TotalMilliseconds;
                    long recorderAt = Stopwatch.GetTimestamp();
                    if (readback) OfferStrategicRecording(output.AsSpan(0, size), width, height, stride, frameAt, active,
                        LegacyPerformance ? null : outputLease);
                    double recorderCost = Stopwatch.GetElapsedTime(recorderAt).TotalMilliseconds;
                    long consumerAt = Stopwatch.GetTimestamp();
                    if (readback && (rendered || native) && outputHost is { WantFrame: true, Simulated: true } host)
                    {
                        if (sprintOutputSize != size)
                        {
                            sprintOutputPool = new BgraBufferPool(size);
                            sprintOutputSize = size;
                        }
                        var lease = LegacyPerformance ? sprintOutputPool!.Rent() : outputLease!.Retain();
                        if (LegacyPerformance) output.AsSpan(0, size).CopyTo(lease.Buffer);
                        host.Publish(new(generation, sequence, frameAt, width, height, stride, FramePixelFormat.Bgra32,
                            sourceColor, integrity, lease.Buffer.AsMemory(0, size))
                        {
                            SynchronizationVerified = true, DecoderGeneration = decoder, IntegratedStamp = stamp,
                            InputFormat = inputFormat, Lease = lease
                        }, active.Elapsed);
                    }
                    if (readback) PublishSpoutProgram(outputLease!, width, height, stride, active, frameAt, plan);
                    if (renderingSample)
                    {
                        programWrite.Add(write);
                        recordingOffer.Add(recorderCost);
                        outputOffer.Add(Stopwatch.GetElapsedTime(consumerAt).TotalMilliseconds);
                        dispatchWait.Add(Stopwatch.GetElapsedTime(posted, dispatched).TotalMilliseconds);
                        endToEnd.Add((active.Elapsed - frameAt).TotalMilliseconds);
                        if (timings is { } measured)
                        {
                            gpuDispatch.Add(measured.Submit);
                            readbackWait.Add(measured.Map);
                            gpuPixelCopy.Add(measured.PixelCopy);
                        }
                    }
                    strategicAvProcessMs += processMs;
                    strategicAvCopyMs += inputCopy + Stopwatch.GetElapsedTime(at).TotalMilliseconds;
                    if (rendered) strategicAvFrames++;
                    if (gpu)
                    {
                        if (rendered) strategicGpuFrames++;
                        if (gpuProcessSamples.Count < 4096 && strategicPlan?.Case.StartsWith("sustained-", StringComparison.Ordinal) == true)
                        {
                            gpuProcessSamples.Add(processMs);
                            gpuCopySamples.Add(inputCopy + Stopwatch.GetElapsedTime(at).TotalMilliseconds);
                        }
                    }
                }, System.Windows.Threading.DispatcherPriority.Normal);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or DllNotFoundException)
            {
                DisposeStrategicGpu();
                if (!Dispatcher.HasShutdownStarted)
                    await Dispatcher.InvokeAsync(() =>
                    {
                        strategicAvDiscarded++;
                        if (closing || active != receiver || revision != strategicAvRevision) return;
                        strategicAvNotice!.Text = text["StrategicAvError"];
                        InvalidateSignal(active.Elapsed, "strategic_program_effect_failed");
                    });
            }
            finally
            {
                outputLease?.Dispose();
                input.Dispose();
            }
        });
        if (arrival06) _ = DrainHub06(strategicAvWork);
    }

    private object StrategicAvReceipt() => new
    {
        Frames = strategicAvFrames, GpuFrames = strategicGpuFrames, Skipped = strategicAvSkipped, Discarded = strategicAvDiscarded,
        ProcessMs = strategicAvProcessMs, CopyMs = strategicAvCopyMs, ExternalPath = false
    };
}

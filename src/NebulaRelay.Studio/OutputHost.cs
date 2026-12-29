using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NebulaRelay.Output;
using NebulaRelay.Receiver;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal sealed class SimulatedDisplays : IDisplayTopology
{
    public static readonly OutputDisplay Primary = new("sim-main", "SIM A", true, true, new(0, 0, 1920, 1080), 1920, 1080, 60, 96, 96);
    public static readonly OutputDisplay Secondary = new("sim-stage", "SIM B", false, true, new(-1920, -120, 1920, 1080), 1920, 1080, 59.94, 144, 144);
    public IReadOnlyList<OutputDisplay> Displays { get; set; } = [Primary, Secondary];
    public IReadOnlyList<OutputDisplay> Read() => Displays;
}

/// <summary>Owns the output window and its dispatcher-side copy. No ownership of the receiver session.</summary>
internal sealed class OutputHost(Window studio, ContentControl monitor, IDisplayTopology topology, Func<FramingSettings> framing,
    bool measure, Action<DecodedFrame, TimeSpan, bool>? presentationSample = null) : IDisposable
{
    private readonly DispatcherTimer topologyTimer = new() { Interval = TimeSpan.FromMilliseconds(750) };
    private Window? window;
    private SimulatedSurface? simulation;
    private VideoMonitor? video;
    private SafetyVisual? safety;
    private WriteableBitmap? bitmap;
    private VideoGeometry geometry;
    private FramingSettings? lastFraming;
    private OutputFeed lastFeed;
    private OutputFrameId? copied;
    private uint copyCount;
    private long copyBytes, drawCount;
    private double copyMs, maxCopyMs, composeMs, maxComposeMs;
    private OutputMode? lastEffective;
    private bool watching;
    private long lastCallbackAt, maxCallbackGap;
    private ProgramPlate? plate;
    internal bool RenderDetachedSimulation { get; init; }
    internal Action? PublicationLost { get; init; }
    internal object? ConsumerIdentity => simulation;
    internal void UsePlate(ProgramPlate? value)
    {
        if (ReferenceEquals(plate, value)) return;
        plate = value;
        safety?.UsePlate(value);
    }

    public OutputController<DecodedFrame> Control { get; } = new();
    public event Action? Changed;
    public bool Simulated => topology is SimulatedDisplays;
    public bool IsHdmi => Control.Active is { } target && topology is WindowsDisplayTopology windows && windows.IsHdmi(target.Id);
    public FrameworkElement? Surface => (Simulated ? simulation?.Child : window?.Content) as FrameworkElement;
    internal OutputMode? PresentedMode => lastEffective;
    internal Func<PublicationStamp?, IDisposable?>? PublicationGuard { get; set; }
    private PublicationStamp? outputStamp;
    internal OutputFrameId? PresentedFrame => copied;
    public FramingPlan? AppliedPlan { get; private set; }
    public bool WantFrame => Control.Active is not null && Control.Mode == OutputMode.Live && !Control.BlocksFeed;
    public static TimeSpan Now => Stopwatch.GetElapsedTime(0);

    public void RefreshTopology()
    {
        var previous = Control.Displays;
        bool wasActive = Control.Active is not null;
        try { Control.UpdateDisplays(topology.Read()); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or ExternalException)
        {
            Control.UpdateDisplays([]);
        }
        if (wasActive && Control.Active is null) CloseWindow();
        if (wasActive != (Control.Active is not null) || !previous.SequenceEqual(Control.Displays)) Changed?.Invoke();
    }

    public void Watch()
    {
        if (watching) return;
        watching = true;
        topologyTimer.Tick += (_, _) => RefreshTopology();
        topologyTimer.Start();
        RefreshTopology();
    }

    public bool Start()
    {
        RefreshTopology();
        if (!Control.Start()) return false;
        try
        {
            var active = Control.Active!;
            video = new VideoMonitor();
            safety = new SafetyVisual();
            safety.UsePlate(plate);
            lastCallbackAt = maxCallbackGap = 0;
            if (Simulated)
            {
                double aspect = active.SignalWidth > 0 && active.SignalHeight > 0
                    ? (double)active.SignalWidth / active.SignalHeight
                    : (double)active.Bounds.Width / active.Bounds.Height;
                simulation = new(aspect);
                monitor.Content = simulation;
            }
            else
            {
                window = new Window
                {
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false, ShowActivated = false, Title = "",
                    Background = Brushes.Black, Content = safety, Width = 640, Height = 360,
                    WindowStartupLocation = WindowStartupLocation.Manual, Topmost = true, Focusable = false
                };
                window.Closed += WindowClosed;
                nint handle = new WindowInteropHelper(window).EnsureHandle();
                HwndSource.FromHwnd(handle)?.AddHook(OnOutputMessage);
                if (!WindowsDisplayTopology.Place(handle, active.Bounds))
                    throw new InvalidOperationException("Output placement unavailable.");
                window.Show();
                if (!WindowsDisplayTopology.Place(handle, active.Bounds))
                    throw new InvalidOperationException("Output placement changed.");
            }
            SetPresentation(Control.EffectiveMode(Now));
            CompositionTarget.Rendering += Render;
            Changed?.Invoke();
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or ExternalException or ArgumentException)
        {
            Stop(OutputStop.Fault);
            return false;
        }
    }

    private nint OnOutputMessage(nint windowHandle, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message is 0x007E or 0x0219 or 0x02E0)
            _ = studio.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (Control.Active is { } selected)
                {
                    RefreshTopology();
                    if (Control.Active == selected && window is not null &&
                        !WindowsDisplayTopology.Place(new WindowInteropHelper(window).Handle, selected.Bounds))
                        Stop(OutputStop.DestinationLost);
                }
            }));
        return 0;
    }

    public void Invalidate()
    {
        outputStamp = null;
        Control.ResetSignal();
        video?.Show(null, default);
        bitmap = null;
        copied = null;
        lastFraming = null;
        AppliedPlan = null;
        if (!RenderDetachedSimulation || Control.ProgramProtected || Control.Mode != OutputMode.Live)
            SetPresentation(Control.EffectiveMode(Now));
    }

    public void ProtectProgram(bool protect, OutputMode? manualPattern)
    {
        if (Control.SetProgramProtection(protect, manualPattern) && Control.Feed == OutputFeed.Program) Invalidate();
    }

    public void RequestMode(OutputMode mode)
    {
        if (Control.SetMode(mode)) Changed?.Invoke();
    }

    public void Stop(OutputStop cause = OutputStop.Operator)
    {
        Control.Stop(cause);
        if (cause == OutputStop.DestinationLost) Control.UpdateDisplays([]);
        CloseWindow();
        Changed?.Invoke();
    }

    private void WindowClosed(object? sender, EventArgs args)
    {
        if (window is null) return;
        Control.Stop();
        window = null;
        CloseWindow();
        Changed?.Invoke();
    }

    private void CloseWindow()
    {
        CompositionTarget.Rendering -= Render;
        if (Simulated) monitor.Content = null;
        simulation = null;
        var closing = window;
        window = null;
        if (closing is not null)
        {
            closing.Closed -= WindowClosed;
            closing.Close();
        }
        video = null;
        safety = null;
        bitmap = null;
        copied = null;
        lastEffective = null;
        lastFraming = null;
        AppliedPlan = null;
    }

    public void Publish(DecodedFrame owned, TimeSpan receiverElapsed)
    {
        var now = Now;
        TimeSpan age = receiverElapsed - owned.DecodedAtHost;
        Control.Publish(owned, Identify(owned), now - (age > TimeSpan.Zero ? age : TimeSpan.Zero), now);
    }

    private static OutputFrameId Identify(DecodedFrame frame) => new(frame.Generation, frame.DecoderGeneration, frame.Sequence);

    private void Render(object? sender, EventArgs args)
    {
        if (Control.Active is null) return;
        long begin = measure ? Stopwatch.GetTimestamp() : 0;
        try
        {
            var now = Now;
            if (measure)
            {
                if (lastCallbackAt > 0) maxCallbackGap = Math.Max(maxCallbackGap, begin - lastCallbackAt);
                lastCallbackAt = begin;
            }
            var effective = Control.EffectiveMode(now);
            using DecodedFrame? frame = Control.Take(now);
            if (effective != OutputMode.Live)
            {
                // The Studio protection latch owns the safe selection, including the age fallback.
                // Leave the current plate visible while waiting for the first authorized copy.
                if (RenderDetachedSimulation && Control.Mode == OutputMode.Live && !Control.ProgramProtected)
                {
                    if (lastEffective == OutputMode.Live) PublicationLost?.Invoke();
                    return;
                }
                if (bitmap is not null)
                {
                    video!.Show(null, default);
                    bitmap = null;
                    copied = null;
                }
                SetPresentation(effective);
                return;
            }
            if (Simulated && !monitor.IsVisible && !RenderDetachedSimulation)
            {
                if (bitmap is not null)
                {
                    video!.Show(null, default);
                    bitmap = null;
                    copied = null;
                }
                SetPresentation(effective);
                return;
            }
            using var publication = PublicationGuard?.Invoke(frame?.IntegratedStamp ?? outputStamp);
            if (PublicationGuard is not null && publication is null)
            {
                if (PublicationLost is { } missed) missed();
                else ProtectProgram(true, OutputMode.Black);
                return;
            }
            if (frame is not null)
            {
                Copy(frame);
                outputStamp = frame.IntegratedStamp;
            }
            if (bitmap is null) return;
            FramingSettings settings = Control.Feed == OutputFeed.Source ? SourceFraming : framing();
            if (settings != lastFraming || Control.Feed != lastFeed)
            {
                var plan = FramingLayout.Calculate(geometry, settings);
                video!.Show(bitmap, plan);
                AppliedPlan = plan;
                lastFraming = settings;
                lastFeed = Control.Feed;
            }
            SetPresentation(OutputMode.Live);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or ExternalException or ArgumentException or OutOfMemoryException)
        {
            Stop(OutputStop.Fault);
        }
        finally
        {
            if (measure)
            {
                double ms = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
                drawCount++;
                composeMs += ms;
                maxComposeMs = Math.Max(maxComposeMs, ms);
            }
        }
    }

    private static readonly FramingSettings SourceFraming = new();

    private void Copy(DecodedFrame frame)
    {
        var id = Identify(frame);
        var sar = frame.InputFormat?.SampleAspect;
        var next = new VideoGeometry(frame.Width, frame.Height, sar?.Numerator ?? 1, sar?.Denominator ?? 1);
        if (bitmap is null || frame.Width != geometry.Width || frame.Height != geometry.Height)
            bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
        if (next != geometry || copied is null || id.Session != copied.Value.Session || id.Decoder != copied.Value.Decoder)
            lastFraming = null;
        geometry = next;
        copied = id;
        long begin = measure ? Stopwatch.GetTimestamp() : 0;
        bool arrayBacked = MemoryMarshal.TryGetArray(frame.Pixels, out ArraySegment<byte> array) && array.Offset == 0;
        byte[] pixels = arrayBacked
            ? array.Array! : frame.Pixels.ToArray();
        bitmap.WritePixels(new(0, 0, frame.Width, frame.Height), pixels, frame.Stride, 0);
        copyCount++;
        copyBytes += frame.Pixels.Length;
        if (measure)
        {
            var elapsed = Stopwatch.GetElapsedTime(begin);
            double ms = elapsed.TotalMilliseconds;
            copyMs += ms;
            maxCopyMs = Math.Max(maxCopyMs, ms);
            presentationSample?.Invoke(frame, elapsed, !arrayBacked);
        }
    }

    private void SetPresentation(OutputMode mode)
    {
        if (Control.Active is null || lastEffective == mode) return;
        if (mode != OutputMode.Live) safety!.Change(mode);
        FrameworkElement? surface = mode == OutputMode.Live ? video : safety;
        if (simulation is not null) simulation.Child = surface;
        else if (window is not null) window.Content = surface;
        lastEffective = mode;
        Changed?.Invoke();
    }

    public bool SaveView(string path) => Surface is { } element && SaveElement(element, path);

    internal static bool SaveElement(FrameworkElement element, string path)
    {
        if (Capture(element) is not { } bitmap) return false;
        SaveBitmap(bitmap, path);
        return true;
    }

    internal static void SaveBitmap(BitmapSource bitmap, string path)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = new FileStream(path, FileMode.CreateNew);
        png.Save(file);
    }

    internal static BitmapSource? Capture(FrameworkElement element)
    {
        element.UpdateLayout();
        if (element.ActualWidth < 1 || element.ActualHeight < 1) return null;
        int width = (int)element.ActualWidth, height = (int)element.ActualHeight;
        // WPF includes the element's layout offset when rendering a child directly.
        Vector offset = VisualTreeHelper.GetParent(element) is SimulatedSurface ? VisualTreeHelper.GetOffset(element) : default;
        int x = (int)Math.Ceiling(offset.X), y = (int)Math.Ceiling(offset.Y);
        var bitmap = new RenderTargetBitmap(width + x, height + y, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        return x == 0 && y == 0 ? bitmap : new CroppedBitmap(bitmap, new Int32Rect(x, y, width, height));
    }

    public object Statistics() => new
    {
        simulated = Simulated, copies = copyCount, bytes = copyBytes,
        queued = Control.Depth, replaced = Control.Replaced, rejected = Control.Rejected, cleared = Control.ReleasedPending,
        copyMeanMs = copyCount == 0 ? 0 : copyMs / copyCount, maxCopyMs,
        renderCallbacks = drawCount, maxCallbackGapMs = maxCallbackGap * 1000d / Stopwatch.Frequency, renderMeanMs = drawCount == 0 ? 0 : composeMs / drawCount, maxComposeMs,
        outputWindowOpen = window is not null, destinationOpen = Control.Active is not null
    };

    public void Dispose()
    {
        topologyTimer.Stop();
        Stop();
        Control.Dispose();
    }
}

internal sealed class SimulatedSurface(double aspect) : Decorator
{
    protected override Size MeasureOverride(Size available)
    {
        Child?.Measure(available);
        return new Size();
    }

    protected override Size ArrangeOverride(Size size)
    {
        Child?.Arrange(VideoMonitor.GetViewport(size, aspect));
        return size;
    }
}

internal sealed class SafetyVisual : FrameworkElement
{
    private static readonly Brush[] Bars = [Brushes.White, Brushes.Yellow, Brushes.Cyan, Brushes.Lime, Brushes.Magenta, Brushes.Red, Brushes.Blue];
    private static readonly Brush Standby = Brushes.DarkSlateGray;
    private OutputMode mode;
    private ProgramPlate? plate;

    internal void UsePlate(ProgramPlate? value)
    {
        if (ReferenceEquals(plate, value)) return;
        plate = value;
        InvalidateVisual();
    }

    public void Change(OutputMode next)
    {
        if (mode == next) return;
        mode = next;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        double width = ActualWidth, height = ActualHeight;
        context.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));
        if (plate is { } safe && safe.Mode == mode && width > 0 && height > 0)
        {
            Rect viewport = VideoMonitor.GetViewport(RenderSize, safe.Raster.DisplayAspect);
            context.PushTransform(new MatrixTransform(viewport.Width / safe.Raster.Width, 0, 0,
                viewport.Height / safe.Raster.Height, viewport.X, viewport.Y));
            context.DrawDrawing(safe.Drawing);
            context.Pop();
            return;
        }
        if (mode == OutputMode.Bars)
        {
            for (int i = 0; i < Bars.Length; i++)
                context.DrawRectangle(Bars[i], null, new Rect(width * i / Bars.Length, 0, width / Bars.Length, height * .8));
        }
        else if (mode == OutputMode.Standby)
        {
            double size = Math.Min(width, height) / 10;
            context.DrawRectangle(Standby, null, new Rect(width / 2 - size * .75, (height - size) / 2, size / 2, size));
            context.DrawRectangle(Standby, null, new Rect(width / 2 + size * .25, (height - size) / 2, size / 2, size));
        }
        else if (mode == OutputMode.Grid)
        {
            for (int i = 1; i < 10; i++)
            {
                var brush = i == 5 ? Brushes.White : Brushes.Gray;
                context.DrawRectangle(brush, null, new Rect(width * i / 10, 0, 1, height));
                context.DrawRectangle(brush, null, new Rect(0, height * i / 10, width, 1));
            }
        }
    }
}

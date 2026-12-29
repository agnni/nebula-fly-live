using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private FramingPlan? lastPlan;
    private MonitorLayout? fullscreenMonitor;
    private WindowState previousWindowState;
    private Rect normalBounds;
    private bool panelCollapsed, loadingFraming;
    private static readonly DropShadowEffect HeaderShadow = CreateHeaderShadow();
    private string? exerciseResult;
    private bool Automated => options.Snapshot is not null || options.Benchmark is not null;
    private bool Animate => !preferences.ReduceMotion && preferences.Profile != GlassProfile.Performance &&
        SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    private static int EngineIndex(StudioEngine engine) => engine switch
    {
        StudioEngine.Native => 0, StudioEngine.Compatibility => 1, StudioEngine.Native40 => 3, StudioEngine.Native80 => 4, _ => 2
    };

    private static string ProfileKey(GlassProfile profile) => profile switch
    {
        GlassProfile.Ultra => "GlassUltra", GlassProfile.Performance => "Performance", _ => "GlassBalanced"
    };

    private void DeferSave()
    {
        if (Automated) return;
        saveTimer.Stop();
        saveTimer.Start();
    }

    private void SavePreferences()
    {
        saveTimer.Stop();
        try
        {
            (preferences.Engine.Experimental() ? preferences with { Engine = StudioEngine.Native } : preferences)
                .Save(options.PreferencesPath);
            preferencesWarning = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { preferencesWarning = true; }
    }

    private void LoadFraming()
    {
        loadingFraming = true;
        if((cleanShell || Internal18) && preferences.Framing.Mode==FramingMode.Stretch)
            preferences=preferences with { Framing=new() };
        var value = preferences.Framing;
        FramingPicker.SelectedIndex = (int)value.Mode;
        FormatPicker.SelectedIndex = (int)value.Format;
        PanX.Value = value.X;
        PanY.Value = value.Y;
        Zoom.Value = value.Zoom;
        ScaleX.Value = value.ScaleX;
        ScaleY.Value = value.ScaleY;
        LockAspect.IsChecked = value.LockAspect;
        loadingFraming = false;
        ApplyFraming();
    }

    private void FramingChanged(object sender, RoutedEventArgs e)
    {
        if (!initialized || loadingFraming || FramingPicker.SelectedIndex < 0 || FormatPicker.SelectedIndex < 0) return;
        if (Internal18 || cleanShell)
        {
            var mode=(FramingMode)FramingPicker.SelectedIndex;
            var format=(ProductionFormat)FormatPicker.SelectedIndex;
            if(mode==FramingMode.Stretch)return;
            if(sender==FormatPicker && mode==FramingMode.Native && format!=ProductionFormat.Native)
                mode=FramingMode.Fit;
            if(sender==FramingPicker && mode!=FramingMode.Native && preferences.Framing.Mode==FramingMode.Native)
                format=ProductionFormat.SixteenNine;
            if(mode==FramingMode.Native)format=ProductionFormat.Native;
            preferences=preferences with {Framing=new FramingSettings(mode,format,Zoom.Value,PanX.Value,PanY.Value,
                ScaleX.Value,ScaleY.Value,LockAspect.IsChecked==true).Normalize()};
            loadingFraming=true;
            try { FramingPicker.SelectedIndex=(int)mode; FormatPicker.SelectedIndex=(int)format; }
            finally { loadingFraming=false; }
            ApplyFraming();
            DeferSave();
            return;
        }
        preferences = preferences with
        {
            Framing = new((FramingMode)FramingPicker.SelectedIndex, (ProductionFormat)FormatPicker.SelectedIndex,
                Zoom.Value, PanX.Value, PanY.Value, ScaleX.Value, ScaleY.Value, LockAspect.IsChecked == true)
        };
        ApplyFraming();
        DeferSave();
    }

    private void ResetPolishFraming(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Slider slider }) return;
        var defaults = new FramingSettings();
        slider.Value = slider.Name switch
        {
            nameof(PanX) => defaults.X,
            nameof(PanY) => defaults.Y,
            nameof(Zoom) => defaults.Zoom,
            nameof(ScaleX) => defaults.ScaleX,
            nameof(ScaleY) => defaults.ScaleY,
            _ => slider.Value
        };
    }

    private void ResetFraming(object sender, RoutedEventArgs e)
    {
        preferences = preferences with { Framing = new() };
        LoadFraming();
        DeferSave();
    }

    private void ApplyFraming()
    {
        var framing = preferences.Framing;
        FormatPicker.IsEnabled = Internal18 || cleanShell || framing.Mode != FramingMode.Native;
        PositionOptions.Visibility = framing.Mode is FramingMode.Crop or FramingMode.Custom ? Visibility.Visible : Visibility.Collapsed;
        CustomOptions.Visibility = PositionOptions.Visibility;
        CustomScale4.Visibility = framing.Mode == FramingMode.Custom ? Visibility.Visible : Visibility.Collapsed;
        ScaleY.IsEnabled = !framing.LockAspect;
        if(Internal18)
        {
            queue18?.Revoke();
            UpdateGuide();
            UpdateContinuousProtection();
            RefreshRoutes();
            return;
        }
        if (decodedGeometry is not { } geometry || bitmap is null) return;

        long started = Stopwatch.GetTimestamp();
        FramingPlan source = FramingLayout.Calculate(geometry, new());
        FramingPlan plan = FramingLayout.Calculate(geometry, framing);
        SourceScreen.Show(bitmap, source);
        var integrated = Integrated;
        using var publication = integrated?.EnterPublication(integratedPresented);
        if (Strategic && (signal.ProgramHeld || publication is null))
        {
            StopStrategicRecording("program_protected");
            ProtectSpout05();
        }
        else if (Strategic && strategicRecorder is { } running && running.Framing != plan) StopStrategicRecording("framing_changed");
        if (StrategicAvActive && signal.ProgramHeld) ClearStrategicAv();
        ProgramScreen.Show(signal.ProgramHeld || integrated is not null && publication is null ? null :
            StrategicAvActive ? strategicProgramBitmap : bitmap, plan);
        if (lastPlan != plan || signal.ProgramHeld) HidePreview06();
        lastPlan = plan;
        if (continuousProgramLab && !signal.ProgramHeld && publication is not null)
            lastAuthorizedProgramRaster = plan.Output;
        UpdateGuide();
        measurement?.Framing(Stopwatch.GetElapsedTime(started));

        var input = inputFormat;
        VideoGeometry? native = input is { } h
            ? new(h.Width, h.Height, h.SampleAspect?.Numerator ?? 1, h.SampleAspect?.Denominator ?? 1) : null;
        Raster.Show(native is not null ? MetricAvailability.Current : MetricAvailability.Unknown,
            native is { } n ? RasterLabel(n) : null);
        Raster.Detail = $"{text["DecodedRaster"]} · {geometry.Width} × {geometry.Height}";
        Raster.ToolTip = $"{text["ActiveAreaUnknown"]}\nSAR · " +
            (input?.SampleAspect is { } sar ? $"{sar.Numerator}:{sar.Denominator}" : text["SarFallback"]);
        ProgramRaster.Show(MetricAvailability.Current, RasterLabel(plan.Output));
        CropStatus.Show(MetricAvailability.Current, string.Format(text.Culture, text["CropEstimate"], plan.CropWidthFraction, plan.CropHeightFraction));
        CropStatus.Detail = plan.Distorted ? string.Format(text.Culture, text["Distortion"], plan.GeometryRatio) : null;

    }

    private string RasterLabel(VideoGeometry geometry)
    {
        double dar = geometry.DisplayAspect;
        string ratio = Math.Abs(dar - 4d / 3) < .001 ? "4:3" : Math.Abs(dar - 16d / 9) < .001 ? "16:9" :
            Math.Abs(dar - 9d / 16) < .001 ? "9:16" : $"{dar.ToString("0.##", text.Culture)}:1";
        return $"{geometry.Width} × {geometry.Height} · {ratio}";
    }

    private void ApplyLayout()
    {
        var layout = fullscreenMonitor ?? preferences.Layout;
        bool dual = layout == MonitorLayout.Dual;
        bool clean = fullscreenMonitor is not null;
        SourcePanel.Visibility = layout == MonitorLayout.Program ? Visibility.Collapsed : Visibility.Visible;
        ProgramPanel.Visibility = layout == MonitorLayout.Source ? Visibility.Collapsed : Visibility.Visible;
        SourceColumn.Width = layout == MonitorLayout.Program ? new(0) : new(1, GridUnitType.Star);
        ProgramColumn.Width = layout == MonitorLayout.Source ? new(0) : new(1, GridUnitType.Star);
        MonitorGap.Width = new(dual ? 10 : 0);
        MonitorSplitter.Visibility = dual ? Visibility.Visible : Visibility.Collapsed;
        var frame = clean ? new Thickness(0) : new Thickness(1);
        SourcePanel.BorderThickness = ProgramPanel.BorderThickness = frame;
        SourceScreen.ShowRasterFrame(!clean);
        ProgramScreen.ShowRasterFrame(!clean);
        Footer.Visibility = clean ? Visibility.Collapsed : Visibility.Visible;
        HeaderRow.Height = clean ? new(0) : GridLength.Auto;
        Sidebar.Visibility = ConnectionSplitter.Visibility = clean || panelCollapsed ? Visibility.Collapsed : Visibility.Visible;
        SideWidth.MinWidth = Sidebar.Visibility == Visibility.Visible ? 224 : 0;
        SideWidth.MaxWidth = 440;
        SideWidth.Width = new(Sidebar.Visibility == Visibility.Visible ? preferences.ConnectionWidth : 0);
        WorkGap.Width = new(Sidebar.Visibility == Visibility.Visible ? 10 : 0);
        WorkArea.Margin = clean ? new(0) : new(17, 13, 17, 12);
        SourceHeaderRow.Height = ProgramHeaderRow.Height = new(clean ? 0 : 43);
        SourceFooterRow.Height = ProgramFooterRow.Height = new(clean ? 0 : 68);
        UpdateSignalOverlays();
        UpdateGuide();
        UpdateOutputView();
    }

    private void TogglePanel(object sender, RoutedEventArgs e)
    {
        if (!panelCollapsed && Animate)
        {
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120));
            fade.Completed += (_, _) =>
            {
                panelCollapsed = true;
                preferences = preferences with { InspectorCollapsed = true };
                DeferSave();
                Sidebar.BeginAnimation(OpacityProperty, null);
                ApplyLayout();
            };
            Sidebar.BeginAnimation(OpacityProperty, fade);
        }
        else
        {
            panelCollapsed = !panelCollapsed;
            preferences = preferences with { InspectorCollapsed = panelCollapsed };
            DeferSave();
            ApplyLayout();
            if (!panelCollapsed) Fade(Sidebar);
        }
    }

    private void ResizePanel(object sender, DragCompletedEventArgs e)
    {
        preferences = preferences with { ConnectionWidth = Math.Clamp(SideWidth.ActualWidth, 224, 440) };
        DeferSave();
    }

    private void ToggleFullscreen(object sender, RoutedEventArgs e) =>
        SetFullscreen((sender as Button)?.Tag as string == "Source" ? MonitorLayout.Source : MonitorLayout.Program);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.F12 && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if(Internal18)SetManualProgramProtection();
            else outputHost?.Stop();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && fullscreenMonitor is not null)
        {
            SetFullscreen(null);
            e.Handled = true;
        }
        else if (e.Key == Key.F11 && !WelcomeVisible)
        {
            SetFullscreen(fullscreenMonitor is not null ? null :
                Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? MonitorLayout.Source : MonitorLayout.Program);
            e.Handled = true;
        }
        if (!e.Handled && IsAssisted && e.Key == Key.Escape && receiver is not null && !stopping)
        {
            e.Handled = true;
            _ = StopAsync(StudioStopOrigin.Button);
        }
        base.OnPreviewKeyDown(e);
    }

    private void SetFullscreen(MonitorLayout? monitor)
    {
        if (options.PhysicalProgramProtection is not null) return;
        bool alreadyFull = fullscreenMonitor is not null;
        fullscreenMonitor = monitor;
        fitViewport.SetClean(monitor is not null);
        if (alreadyFull && monitor is null) QueueFit();
        if (monitor is not null && !alreadyFull)
        {
            previousWindowState = WindowState;
            normalBounds = RestoreBounds;
            WindowState = WindowState.Normal;
            StudioChrome.SetVisible(this, caption, resizable: true, visible: false);
            if (TryFillMonitor()) Topmost = true;
            else WindowState = WindowState.Maximized;
        }
        else if (monitor is null && alreadyFull)
        {
            Topmost = false;
            WindowState = WindowState.Normal;
            StudioChrome.SetVisible(this, caption, resizable: true, visible: true);
            if (!normalBounds.IsEmpty)
            {
                Left = normalBounds.Left; Top = normalBounds.Top;
                Width = normalBounds.Width; Height = normalBounds.Height;
            }
            WindowState = previousWindowState;
            Fade(Footer);
        }
        ApplyLayout();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        AttachFit(hwnd);
        int dark = 1, caption = 0x1B1106, border = 0x483926, foreground = 0xF6F7F5;
        _ = DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
        _ = DwmSetWindowAttribute(hwnd, 36, ref foreground, sizeof(int));
    }

    private bool TryFillMonitor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var monitor = MonitorFromWindow(hwnd, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return monitor != 0 && GetMonitorInfo(monitor, ref info) &&
            SetWindowPos(hwnd, 0, info.Monitor.Left, info.Monitor.Top,
                info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top, 0x14);
    }

    private void ApplyGlass()
    {
        ApplyGlass(Resources);
        HeaderSurface.Effect = preferences.Profile == GlassProfile.Ultra && !SystemParameters.HighContrast ? HeaderShadow : null;
        ProfileLabel.Text = text[ProfileKey(preferences.Profile)];
    }

    private void ApplyGlass(ResourceDictionary resources)
    {
        resources["GlassSurface"] = SystemParameters.HighContrast ? FindResource("Deep") : preferences.Profile switch
        {
            GlassProfile.Ultra => Gradient(Color.FromArgb(235, 24, 48, 64), Color.FromRgb(5, 15, 25)),
            GlassProfile.Balanced => Gradient(((SolidColorBrush)FindResource("Elevated")).Color, ((SolidColorBrush)FindResource("Panel")).Color),
            _ => FindResource("Panel")
        };
        resources["GlassBorder"] = SystemParameters.HighContrast ? FindResource("Ink") : preferences.Profile == GlassProfile.Ultra
            ? Gradient(Color.FromRgb(80, 143, 144), Color.FromRgb(27, 52, 65)) : FindResource("Line");
        resources["MenuAnimation"] = Animate ? PopupAnimation.Fade : PopupAnimation.None;
    }

    private static LinearGradientBrush Gradient(Color start, Color end)
    {
        var brush = new LinearGradientBrush(start, end, 65);
        brush.Freeze();
        return brush;
    }

    private static DropShadowEffect CreateHeaderShadow()
    {
        var shadow = new DropShadowEffect { Color = Colors.Black, Direction = 270, ShadowDepth = 2, BlurRadius = 12, Opacity = .35 };
        shadow.Freeze();
        return shadow;
    }

    private void Fade(UIElement element, double from = .78)
    {
        element.BeginAnimation(OpacityProperty, null);
        if (!Animate) return;
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(from, 1,
            TimeSpan.FromMilliseconds(preferences.Profile == GlassProfile.Ultra ? 185 : 125)) { FillBehavior = FillBehavior.Stop });
    }

    private void AttachButtonAnimations(DependencyObject branch)
    {
        if (branch is Button button)
        {
            button.MouseEnter += (_, _) => Fade(button, .90);
            button.PreviewMouseLeftButtonDown += (_, _) => Fade(button, .80);
        }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(branch); i++)
            AttachButtonAnimations(VisualTreeHelper.GetChild(branch, i));
    }

    private void SetProfile(GlassProfile profile, bool reduceMotion)
    {
        preferences = preferences with { Profile = profile, ReduceMotion = reduceMotion };
        ApplyGlass();
        LoadInspectorPreferences();
        Fade(Footer);
        DeferSave();
    }

    private async Task RunBenchmarkAsync(SessionView observation)
    {
        try
        {
            long started = Stopwatch.GetTimestamp();
            if (options.SimulateOutput) StartSimulatedOutput();
            if (options.ExerciseOutput) await ExerciseOutputAsync(observation);
            if (options.Exercise)
            {
                while (presented < 50 && ReferenceEquals(current, observation) && receiver is not null &&
                    Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(8)) await Task.Delay(100);
                if (sourcePresented < 35 || programPresented < 35) throw new InvalidOperationException("Dual presentation did not start.");
                long before = presented;
                WorkspacePicker.SelectedIndex = (int)Workspace.Engineering;
                LanguagePicker.SelectedIndex = 1 - LanguagePicker.SelectedIndex;
                SetProfile(GlassProfile.Ultra, true);
                FramingPicker.SelectedIndex = (int)FramingMode.Crop;
                FormatPicker.SelectedIndex = (int)ProductionFormat.NineSixteen;
                await Task.Delay(220);
                if (lastPlan?.Output is not { Width: 1080, Height: 1920 }) throw new InvalidOperationException("Framing did not update.");
                SetFullscreen(MonitorLayout.Program);
                await Task.Delay(400);
                if (SourcePanel.IsVisible || Sidebar.IsVisible || ProgramHeaderRow.ActualHeight != 0)
                    throw new InvalidOperationException("Clean Program fullscreen retained chrome.");
                SetFullscreen(null);
                SetFullscreen(MonitorLayout.Source);
                await Task.Delay(400);
                if (ProgramPanel.IsVisible || SourceFooterRow.ActualHeight != 0)
                    throw new InvalidOperationException("Clean Source fullscreen retained chrome.");
                SetFullscreen(null);
                if (!SourcePanel.IsVisible || !ProgramPanel.IsVisible || presented <= before ||
                    observation.Opens != 1 || observation.DecoderStarts != 1 || receiver is null)
                    throw new InvalidOperationException("Studio did not preserve one active session.");
                exerciseResult = "PASS workspace, language, framing, graphic profile, reduced motion, both clean monitors and restore";
            }
            TimeSpan delay = TimeSpan.FromSeconds(12) - Stopwatch.GetElapsedTime(started);
            if (options.OutputSnapshot is { } path)
            {
                if (delay > TimeSpan.FromSeconds(3)) await Task.Delay(TimeSpan.FromSeconds(3));
                if (outputHost?.SaveView(path) != true) throw new InvalidOperationException("Output snapshot unavailable.");
                if (options.ExerciseOutput)
                {
                    await CaptureOutputControlsAsync(path + ".controls.png");
                    return; // The evidence run must finish at replay EOF, not the benchmark cutoff.
                }
                delay = TimeSpan.FromSeconds(12) - Stopwatch.GetElapsedTime(started);
            }
            if (options.BenchmarkToEof) return;
            if (delay > TimeSpan.Zero) await Task.Delay(delay);
        }
        catch (Exception error)
        {
            exerciseResult = error.Message;
            ExitCode = 1;
        }
        if (ReferenceEquals(current, observation) && receiver is not null)
        {
            if (options.Exercise) Close();
            else await StopAsync(StudioStopOrigin.Benchmark);
        }
    }

    private void WriteResult(string path, object data)
    {
        try
        {
            using var result = new FileStream(path, FileMode.CreateNew);
            JsonSerializer.Serialize(result, data, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(error);
            ExitCode = 1;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}

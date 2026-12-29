using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using NebulaRelay.Output;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private OutputHost? outputHost;
    private SimulatedDisplays? simulatedDisplays;
    private OutputPanel? outputPanel;
    private bool showOutputMonitor;
    private double outputSourceFps;
    private long outputLastDecoded;
    private string? outputExerciseResult;

    private OutputHost Output()
    {
        if (SourceOnly || ColdLaboratory || options.PhysicalBatteryBench || options.PhysicalProgramProtection is not null || options.RecoveryLab && standbyMonitor is null)
            throw new InvalidOperationException("Output is disabled during the physical Program protection bench.");
        if (outputHost is not null) return outputHost;
        IDisplayTopology topology = options.Capture is null
            ? new WindowsDisplayTopology(() => new WindowInteropHelper(this).Handle) : simulatedDisplays = new();
        if (standbyMonitor is not null && topology is not SimulatedDisplays)
            throw new InvalidOperationException("Production Standby lab cannot allocate a physical display.");
        outputHost = new(this, standbyMonitor ?? OutputViewport, topology, () => preferences.Framing,
            options.Benchmark is not null || standbyMonitor is not null,
            presentationLab is { } lab ? (frame, duration, extraCopy) =>
                lab.OutputCopy(receiver?.Elapsed ?? TimeSpan.Zero, frame, duration, extraCopy) : null)
        {
            RenderDetachedSimulation = continuousProgramLab,
            PublicationLost = continuousProgramLab ? () =>
            {
                if (receiver is { } owner) InvalidateSignal(owner.Elapsed, "simulated_output_generation_fence");
            } : null
        };
        outputHost.Control.Configure(options.IntegratedNative ? OutputFeed.Program : preferences.Output.Feed,
            options.IntegratedNative ? OutputFallback.Black : preferences.Output.Fallback);
        outputHost.ProtectProgram(signal.ProgramHeld, signal.ManualProgramMode);
        if (options.IntegratedNative)
            outputHost.PublicationGuard = stamp => signal.ProgramHeld ? null : Integrated?.EnterPublication(stamp);
        outputHost.Changed += RefreshOutputControls;
        outputHost.Watch();
        return outputHost;
    }

    private void OpenOutput(object sender, RoutedEventArgs args) => ShowOutputPanel();

    private void ShowOutputPanel()
    {
        if (Internal18)
        {
            OpenInspector(OperatorTab.Output);
            RefreshDisplays();
            RefreshRoutes();
            return;
        }
        if (SourceOnly) return;
        if (Strategic) { OpenInspector(OperatorTab.Output); RefreshStrategicOutput(); return; }
        if (options.IntegratedNative || options.PrivatePresentationBench || options.PhysicalProgramProtection is not null) return;
        if (outputPanel is null)
        {
            var host = Output();
            outputPanel = new(host, text, () => preferences.Output.LastDisplayId, saved =>
            {
                preferences = preferences with { Output = saved with { LastDisplayId = saved.LastDisplayId ?? preferences.Output.LastDisplayId } };
                DeferSave();
            });
            OutputControls.Content = outputPanel;
        }
        OpenInspector(OperatorTab.Output);
        RefreshOutputControls();
    }

    private void ToggleOutputView(object sender, RoutedEventArgs args)
    {
        if (options.Capture is null) return;
        showOutputMonitor = !showOutputMonitor;
        UpdateOutputView();
        RefreshOutputControls();
    }

    private void UpdateOutputView()
    {
        bool simulated = !cleanShell && !Internal18 && options.Capture is not null && standbyMonitor is null;
        bool monitor = simulated && showOutputMonitor && fullscreenMonitor is null;
        OutputViewToggle.Visibility = simulated ? Visibility.Visible : Visibility.Collapsed;
        OutputViewToggle.Content = text[monitor ? "Program" : "PolishMonitor"];
        OutputViewToggle.SetResourceReference(ToolTipProperty, monitor ? "Program" : "OutputMonitor");
        OutputViewToggle.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty,
            monitor ? "Program" : "OutputMonitor");
        ProgramTitle.Text = text[monitor ? "OutputMonitor" : "Program"];
        ProgramViewport.Visibility = ProgramMetrics.Visibility = ProgramClean.Visibility = monitor ? Visibility.Collapsed : Visibility.Visible;
        OutputViewport.Visibility = OutputViewportStatus.Visibility = monitor ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StopOutput(object sender, RoutedEventArgs args) => outputHost?.Stop();

    private void RefreshOutputControls()
    {
        RefreshStrategicOutput();
        if (outputHost is not { } host)
        {
            OutputViewportStatus.Text = text["OutputOff"]; if(!Internal18)OutputFooter.Text=text["OutputOff"];
            return;
        }
        var active = host.Control.Active;
        OutputStopButton.Visibility = active is not null ? Visibility.Visible : Visibility.Collapsed;
        OutputStopButton.IsEnabled = active is not null;
        WelcomeButton.IsEnabled = CanReturnToWelcome;
        var status = continuousProgramLab ? ContinuousConsumerLabel(host.PresentedMode) :
            standbyMonitor is not null && active is not null && host.PresentedMode == OutputMode.Black
            ? text["ReceptionConsumerBlack"] : OutputStatus.Describe(host, text);
        if (standbyMonitor is not null) OutputStopButton.Content = text["ReceptionStopSimulation"];
        OutputViewportStatus.Text = OutputFooter.Text = status;
        OutputFooter.ToolTip = status;
        outputPanel?.Refresh(outputSourceFps, lastPlan?.Output, decodedGeometry, status);
    }

    private void StartSimulatedOutput()
    {
        var host = Output();
        showOutputMonitor = true;
        UpdateOutputView();
        if (!host.Simulated || !host.Control.Select(SimulatedDisplays.Secondary.Id) || !host.Start())
            throw new InvalidOperationException("Simulated output could not be opened.");
    }

    private async Task ExerciseOutputAsync(SessionView observation)
    {
        var host = Output();
        var state = host.Control;
        ShowOutputPanel();
        await WaitOutputAsync(() => presented > 0 && host.AppliedPlan is not null, "Video did not arrive in Program.");
        CheckOutput(OutputControls.IsVisible && !ConnectionControls.IsVisible && !FramingControls.IsVisible &&
            Application.Current.Windows.Count == 1, "Output control or simulation opened an extra window.");
        SelectOperatorTab(OperatorTab.Connection);
        CheckOutput(ConnectionControls.IsVisible && !OutputControls.IsVisible, "Connection navigation failed.");
        SelectOperatorTab(OperatorTab.Framing);
        CheckOutput(FramingControls.IsVisible && !ConnectionControls.IsVisible, "Framing navigation failed.");
        ShowOutputPanel();
        ToggleOutputView(this, new RoutedEventArgs());
        CheckOutput(ProgramViewport.IsVisible && !OutputViewport.IsVisible, "Program and Output Monitor share a presentation.");
        ToggleOutputView(this, new RoutedEventArgs());
        CheckOutput(OutputViewport.IsVisible && !ProgramViewport.IsVisible, "Output Monitor toggle failed.");
        CheckOutput(state.Active is not null && presented > 0 && state.HasSignal(OutputHost.Now), "Program output did not receive video.");
        FormatPicker.SelectedIndex = (int)ProductionFormat.SixteenNine;
        foreach (FramingMode mode in Enum.GetValues<FramingMode>())
        {
            FramingPicker.SelectedIndex = (int)mode;
            await Task.Delay(120);
            var geometry = decodedGeometry ?? throw new InvalidOperationException("Source geometry unavailable.");
            CheckOutput(host.AppliedPlan == FramingLayout.Calculate(geometry, preferences.Framing), $"Program {mode} differs.");
        }
        if (options.OutputSnapshot is { } guideEvidence) await CaptureGuideEvidenceAsync(guideEvidence);
        CheckOutput(state.Configure(OutputFeed.Source, OutputFallback.Standby), "Source selection failed.");
        await WaitOutputAsync(() => host.AppliedPlan?.Output == decodedGeometry && host.PresentedFrame is not null,
            "Source output followed Program geometry.");
        if (options.OutputSnapshot is { } prefix) await VerifyGuideIsolationAsync(prefix + ".source");
        state.SetLock(true);
        RefreshOutputControls();
        CheckOutput(!outputPanel!.ModeButton(OutputMode.Bars).IsEnabled, "Bars button bypassed Output Lock.");
        CheckOutput(!state.SetMode(OutputMode.Black) && !state.Configure(OutputFeed.Program, OutputFallback.Black), "Output Lock allowed changes.");
        CheckOutput(OutputStopButton.IsEnabled && OutputStopButton.IsVisible && outputPanel.StopButton.IsEnabled,
            "Stop remains available while output is locked.");
        CheckOutput(!WelcomeButton.IsEnabled, "Welcome is unavailable during output.");
        OutputStopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CheckOutput(state.Active is null && !state.Locked && state.Depth == 0, "Safe stop did not release output.");
        CheckOutput(!OutputStopButton.IsVisible && !outputPanel.StopButton.IsEnabled, "Stopped output cannot be stopped again.");
        CheckOutput(state.Select(SimulatedDisplays.Secondary.Id) && host.Start(), "Output did not reopen.");
        await ExercisePatternsAsync(options.OutputSnapshot is { } path ? path + ".replay" : null);
        host.Invalidate();
        CheckOutput(state.EffectiveMode(OutputHost.Now) == OutputMode.Standby, "Loss did not enter Standby.");
        await Task.Delay(350);
        CheckOutput(state.EffectiveMode(OutputHost.Now) == OutputMode.Live, "Fresh frames did not restore Live.");
        simulatedDisplays!.Displays = [SimulatedDisplays.Primary];
        host.RefreshTopology();
        CheckOutput(state.Active is null && state.Selected is null && state.Depth == 0, "Display loss did not disarm.");
        simulatedDisplays.Displays = [SimulatedDisplays.Primary, SimulatedDisplays.Secondary with { Id = "sim-reconnected" }];
        host.RefreshTopology();
        CheckOutput(!host.Start(), "Display reconnection implicitly rearmed output.");
        CheckOutput(state.Select("sim-reconnected") && host.Start(), "Explicit reselection failed.");
        CheckOutput(state.Configure(OutputFeed.Program, OutputFallback.Black), "Program selection failed.");
        FramingPicker.SelectedIndex = (int)FramingMode.Fit;
        FormatPicker.SelectedIndex = (int)ProductionFormat.SixteenNine;
        CheckOutput(observation.Opens == 1 && observation.DecoderStarts == 1 && receiver is not null, "Receiver session changed.");
        outputExerciseResult = "PASS integrated tabs, separate Program/Output, all framing modes, Source, patterns, Output Lock, safe stop, signal loss/return, simulated hotplug, one transport and decoder";
    }

    private async Task CaptureOutputControlsAsync(string path)
    {
        var host = Output();
        host.Control.SetLock(true);
        ShowOutputPanel();
        await Task.Delay(200);
        CheckOutput(outputPanel is { } element && OutputHost.SaveElement(element, path),
            "Operator panel snapshot unavailable.");
        host.Control.SetLock(false);
    }

    private static void CheckOutput(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private async Task ExercisePatternsAsync(string? evidence)
    {
        var host = Output();
        foreach (var (mode, name) in new[] { (OutputMode.Bars, "bars"), (OutputMode.Grid, "grid"), (OutputMode.Bars, "bars-return"),
            (OutputMode.Black, "black"), (OutputMode.Standby, "standby") })
        {
            var before = host.PresentedMode;
            PressOutputMode(mode);
            CheckOutput(host.PresentedMode == before, "Request changed the presented mode before the render callback.");
            if (before is OutputMode.Bars or OutputMode.Grid) VerifyOutputStatus(before.Value, mode);
            await WaitOutputAsync(() => host.PresentedMode == mode && host.Surface is { ActualWidth: > 0 }, $"Surface did not present {mode}.");
            var element = host.Surface!;
            BitmapSource? raster = null;
            try
            {
                await WaitOutputAsync(() => (raster = OutputHost.Capture(element)) is { } captured && PatternIsVisible(captured, mode),
                    $"Incorrect rendered pixels for {mode}.");
            }
            catch (InvalidOperationException) when (evidence is not null && raster is not null)
            {
                OutputHost.SaveBitmap(raster, $"{evidence}.{mode}.failed.png");
                OutputHost.SaveElement(Root, $"{evidence}.{mode}.studio.failed.png");
                throw;
            }
            VerifyOutputStatus(mode, mode);
            if (evidence is not null)
            {
                string path = $"{evidence}.{name}.png";
                OutputHost.SaveBitmap(raster!, path);
                if (mode == OutputMode.Grid || before == OutputMode.Grid)
                    CheckOutput(OutputHost.SaveElement(Root, $"{path}.operator.png"), "Output status snapshot unavailable.");
            }
        }
        PressOutputMode(OutputMode.Live);
    }

    private async Task ExerciseAfterEofAsync(SessionView observation, string prefix)
    {
        var host = Output();
        CheckOutput(observation.ReplayEnded && receiver is null && host.Control.Active is not null && host.Control.Depth == 0,
            "Expected a live simulated destination with no video after natural EOF.");
        CheckOutput(host.PresentedMode == OutputMode.Black && OutputFooter.Text.Contains(text["OutputSignalLost"], StringComparison.Ordinal),
            "Video request did not switch to Black with Signal Lost at EOF.");
        CheckOutput(host.SaveView(prefix + ".eof.signal-lost.png"), "EOF fallback snapshot failed.");
        await ExercisePatternsAsync(prefix + ".eof");
        CheckOutput(host.Control.EffectiveMode(OutputHost.Now) == OutputMode.Black, "Video request after EOF bypassed fallback.");
        await WaitOutputAsync(() => host.PresentedMode == OutputMode.Black, "Video request after EOF did not present fallback.");
        VerifyOutputStatus(OutputMode.Black, OutputMode.Live);
        outputExerciseResult += "; PASS natural EOF, output kept active with Signal Lost, all four patterns without video, Video request restored fallback";
    }

    private void VerifyOutputStatus(OutputMode presentedMode, OutputMode requestedMode)
    {
        string effective = text[$"Output{presentedMode}"];
        if (requestedMode == OutputMode.Live && presentedMode is OutputMode.Black or OutputMode.Standby)
            effective += $" · {text["OutputSignalLost"]}";
        string requested = text[requestedMode == OutputMode.Live ? "OutputVideo" : $"Output{requestedMode}"];
        string footer = OutputFooter.Text;
        string panel = outputPanel!.StatusText;
        CheckOutput(footer.EndsWith($" · {effective}", StringComparison.Ordinal) && OutputViewportStatus.Text == footer &&
            panel == $"{footer}\n{text["OutputRequested"]} · {requested}",
            $"Output status mismatch ({presentedMode}/{requestedMode}). Footer [{footer}]. Panel [{panel}].");
    }

    private async Task CaptureGuideEvidenceAsync(string prefix)
    {
        SelectOperatorTab(OperatorTab.Framing);
        SetGuideForEvidence(true);
        foreach (var (format, label) in new[] { (ProductionFormat.FourThree, "4x3"),
            (ProductionFormat.SixteenNine, "16x9"), (ProductionFormat.NineSixteen, "9x16") })
        {
            FramingPicker.SelectedIndex = (int)(format == ProductionFormat.FourThree ? FramingMode.Custom : FramingMode.Crop);
            FormatPicker.SelectedIndex = (int)format;
            Zoom.Value = format == ProductionFormat.FourThree ? 1.25 : 1;
            await WaitOutputAsync(() => lastPlan is { } current && Output().AppliedPlan == current, $"Missing guide plan for {label}.");
            CheckOutput(OutputHost.SaveElement(Root, $"{prefix}.guide-{label}.png"), $"Missing guide snapshot for {label}.");
        }
        await VerifyGuideIsolationAsync(prefix + ".program");
        ShowOutputPanel();
    }

    private void SetGuideForEvidence(bool visible)
    {
        GuideEnabled.IsChecked = visible;
        GuideShade.IsChecked = true;
        GuideChanged(this, new RoutedEventArgs());
    }

    private async Task VerifyGuideIsolationAsync(string path)
    {
        object? evidence = null;
        await WaitOutputAsync(() => (evidence = GuideIsolation()) is not null, "Guide isolation comparison failed.");
        WriteResult(path + ".isolation.json", evidence!);
    }

    private object? GuideIsolation()
    {
        var host = Output();
        var surface = host.Surface ?? throw new InvalidOperationException("Output surface unavailable.");
        var plan = host.AppliedPlan;
        var frame = host.PresentedFrame;
        SetGuideForEvidence(false);
        var off = CapturePixels(surface);
        var localOff = CapturePixels(SourceViewport);
        SetGuideForEvidence(true);
        var on = CapturePixels(surface);
        var localOn = CapturePixels(SourceViewport);
        if (frame is null || frame != host.PresentedFrame || !ReferenceEquals(surface, host.Surface) ||
            host.AppliedPlan != plan || localOff.Bytes.AsSpan().SequenceEqual(localOn.Bytes)) return null;
        CheckOutput(off.Width == on.Width && off.Height == on.Height && off.Bytes.AsSpan().SequenceEqual(on.Bytes),
            "Guide changed the effective output pixels.");
        if (!PatternIsVisible(OutputHost.Capture(surface)!, OutputMode.Live)) return null;
        return new
        {
            feed = host.Control.Feed.ToString(), frame, framing = plan, on.Width, on.Height,
            outputWithoutGuide = Convert.ToHexString(SHA256.HashData(off.Bytes)),
            outputWithGuide = Convert.ToHexString(SHA256.HashData(on.Bytes)),
            sourcePreviewWithoutGuide = Convert.ToHexString(SHA256.HashData(localOff.Bytes)),
            sourcePreviewWithGuide = Convert.ToHexString(SHA256.HashData(localOn.Bytes))
        };
    }

    private static (int Width, int Height, byte[] Bytes) CapturePixels(FrameworkElement surface)
    {
        var raster = OutputHost.Capture(surface) ?? throw new InvalidOperationException("Surface unavailable for comparison.");
        var bytes = new byte[raster.PixelWidth * raster.PixelHeight * 4];
        raster.CopyPixels(bytes, raster.PixelWidth * 4, 0);
        return (raster.PixelWidth, raster.PixelHeight, bytes);
    }

    private static bool PatternIsVisible(BitmapSource raster, OutputMode mode)
    {
        int width = raster.PixelWidth, height = raster.PixelHeight;
        var bytes = new byte[width * height * 4];
        raster.CopyPixels(bytes, width * 4, 0);
        int ColorAt(int x, int y)
        {
            int i = (y * width + x) * 4;
            return bytes[i] | bytes[i + 1] << 8 | bytes[i + 2] << 16;
        }
        if (mode is OutputMode.Black or OutputMode.Live)
        {
            bool anyColor = false;
            for (int i = 0; !anyColor && i < bytes.Length; i += 4)
                anyColor = (bytes[i] | bytes[i + 1] | bytes[i + 2]) != 0;
            return anyColor == (mode == OutputMode.Live);
        }
        if (width < 40 || height < 40) return false;
        if (mode == OutputMode.Standby)
        {
            int offset = Math.Min(width, height) / 20;
            return ColorAt(width / 2, height / 2) == 0 && ColorAt(width / 2 - offset, height / 2) != 0 &&
                ColorAt(width / 2 + offset, height / 2) != 0;
        }
        if (mode == OutputMode.Grid)
            return ColorAt(width / 4, height / 4) == 0 && ColorAt(width / 2, height / 4) != 0;
        int[] expected = [0xFFFFFF, 0xFFFF00, 0x00FFFF, 0x00FF00, 0xFF00FF, 0xFF0000, 0x0000FF];
        return ColorAt(width / 2, height - 2) == 0 &&
            expected.Select((color, i) => color == ColorAt(width * (2 * i + 1) / 14, height / 4)).All(match => match);
    }

    private void PressOutputMode(OutputMode mode)
    {
        RefreshOutputControls();
        var button = outputPanel!.ModeButton(mode);
        CheckOutput(button.IsEnabled, $"Mode {mode} disabled.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        CheckOutput(outputHost?.Control.Mode == mode, $"Mode {mode} not requested.");
    }

    private static async Task WaitOutputAsync(Func<bool> condition, string error)
    {
        for (int retry = 0; retry < 50 && !condition(); retry++) await Task.Delay(80);
        CheckOutput(condition(), error);
    }

    internal static void SetActiveStyle(Button button, bool active, Style primary)
    {
        if (active) button.Style = primary;
        else button.ClearValue(StyleProperty);
    }
}

internal sealed class OutputPanel : StackPanel
{
    private readonly OutputHost host;
    private readonly StudioText text;
    private readonly Func<string?> savedDisplay;
    private readonly Action<OutputPreferences> save;
    private readonly ComboBox targets = new(), feeds = new(), fallbacks = new();
    private readonly Dictionary<OutputMode, Button> modes = [];
    private readonly TextBlock targetLabel = new(), liveInfo = new(), outputState = new(), hint = new(),
        feedLabel = new(), fallbackLabel = new(), modeLabel = new();
    private readonly Button start = new(), stop = new(), refresh = new();
    private readonly CheckBox lockOutput = new();
    private IReadOnlyList<OutputDisplay>? displayed;
    private string? language;
    private bool syncing;

    public OutputPanel(OutputHost host, StudioText text, Func<string?> savedDisplay, Action<OutputPreferences> save)
    {
        this.host = host;
        this.text = text;
        this.savedDisplay = savedDisplay;
        this.save = save;
        var quickModes = new WrapPanel();
        foreach (OutputMode mode in Enum.GetValues<OutputMode>())
        {
            var button = new Button { Margin = new(0, 0, 4, 5), Padding = new(7, 4, 7, 4) };
            button.Click += (_, _) => host.RequestMode(mode);
            modes.Add(mode, button);
            quickModes.Children.Add(button);
        }
        hint.TextWrapping = liveInfo.TextWrapping = outputState.TextWrapping = TextWrapping.Wrap;
        var actions = new WrapPanel();
        foreach (var button in new[] { start, stop, refresh })
        {
            button.Margin = new(0, 0, 4, 5);
            button.Padding = new(7, 4, 7, 4);
            actions.Children.Add(button);
        }
        stop.SetResourceReference(StyleProperty, "SafeStopButton");
        foreach (var child in new FrameworkElement[] { targetLabel, targets, actions, outputState, feedLabel, feeds, modeLabel,
                                                      quickModes, lockOutput, fallbackLabel, fallbacks, liveInfo, hint })
        {
            child.Margin = new(0, 0, 0, 5);
            Children.Add(child);
        }
        targets.SelectionChanged += (_, _) =>
        {
            if (!syncing && targets.SelectedItem is ComboBoxItem { Tag: OutputDisplay selected } && host.Control.Select(selected.Id))
                Save();
        };
        feeds.SelectionChanged += (_, _) => Configure();
        fallbacks.SelectionChanged += (_, _) => Configure();
        lockOutput.Click += (_, _) => { host.Control.SetLock(lockOutput.IsChecked == true); RefreshControls(); };
        start.Click += (_, _) => { host.Start(); RefreshControls(); };
        stop.Click += (_, _) => host.Stop();
        refresh.Click += (_, _) => { host.RefreshTopology(); RefreshControls(); };
    }

    internal Button ModeButton(OutputMode mode) => modes[mode];
    internal Button StopButton => stop;
    internal string StatusText => outputState.Text;

    private void Configure()
    {
        if (!syncing && feeds.SelectedIndex >= 0 && fallbacks.SelectedIndex >= 0 &&
            host.Control.Configure((OutputFeed)feeds.SelectedIndex, (OutputFallback)fallbacks.SelectedIndex)) Save();
    }

    private void Save()
    {
        save(new(host.Control.Selected?.Id, host.Control.Feed, host.Control.Fallback));
        RefreshControls();
    }

    public void Refresh(double fps, VideoGeometry? program, VideoGeometry? source, string effectiveStatus)
    {
        liveInfo.Text = string.Format(text.Culture, text["OutputIndicators"], fps, Label(source), Label(program));
        RefreshControls();
        outputState.Text = effectiveStatus;
        if (host.Control.Active is not null)
        {
            var requested = host.Control.Mode;
            outputState.Text += $"\n{text["OutputRequested"]} · {text[requested == OutputMode.Live ? "OutputVideo" : $"Output{requested}"]}";
        }
    }

    private static string Label(VideoGeometry? geometry) => geometry is { } g ? $"{g.Width} × {g.Height}" : "—";

    private void RefreshControls()
    {
        var control = host.Control;
        syncing = true;
        try
        {
            if (language != text.Culture.Name)
            {
                language = text.Culture.Name;
                targetLabel.Text = text[host.Simulated ? "OutputSimulated" : "OutputDestination"];
                start.Content = text["OutputStart"];
                stop.Content = text["OutputSafeStop"];
                stop.ToolTip = text["OutputSafeStopTip"];
                refresh.Content = text["OutputRefresh"];
                lockOutput.Content = text["OutputLock"];
                hint.Text = text["OutputHelp"];
                Fill(feeds, "Source", "Program");
                Fill(fallbacks, "OutputBlack", "OutputStandby");
                foreach (var (mode, button) in modes)
                    button.Content = text[mode == OutputMode.Live ? "OutputVideo" : $"Output{mode}"];
                feedLabel.Text = text["OutputFeed"];
                fallbackLabel.Text = text["OutputFallback"];
                modeLabel.Text = text["OutputMode"];
                NameControl(targets, "OutputDestination");
                NameControl(feeds, "OutputFeed");
                NameControl(fallbacks, "OutputFallback");
                displayed = null;
            }
            if (!ReferenceEquals(displayed, control.Displays))
            {
                displayed = control.Displays;
                targets.Items.Clear();
                foreach (var d in displayed)
                {
                    string saved = d.Id == savedDisplay() ? $" · {text["OutputPrevious"]}" : "";
                    string hz = d.RefreshHz?.ToString("0.##", text.Culture) ?? "—";
                    string dpi = d.DpiX is { } x && d.DpiY is { } y ? $"{x}×{y}" : "—";
                    string size = d.SignalWidth > 0 ? $"{d.SignalWidth}×{d.SignalHeight}" : "—";
                    string monitor = text[d.Primary ? "OutputPrimary" : d.Eligible ? "OutputSecondary" : "OutputUnavailable"];
                    targets.Items.Add(new ComboBoxItem { Tag = d, IsEnabled = d.Eligible,
                        Content = $"{d.Name} · {monitor} · {size} · {hz} Hz · {dpi} DPI{saved}",
                        ToolTip = $"{d.Id} · ({d.Bounds.X}, {d.Bounds.Y}) · {d.Bounds.Width}×{d.Bounds.Height}" });
                }
            }
            targets.SelectedItem = targets.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, control.Selected));
            feeds.SelectedIndex = (int)control.Feed;
            fallbacks.SelectedIndex = (int)control.Fallback;
            bool active = control.Active is not null;
            targets.IsEnabled = !active;
            feeds.IsEnabled = fallbacks.IsEnabled = !control.Locked;
            var primary = (Style)FindResource("PrimaryButton");
            foreach (var (mode, button) in modes)
            {
                button.IsEnabled = active && !control.Locked;
                StudioWindow.SetActiveStyle(button, active && mode == control.Mode, primary);
            }
            start.IsEnabled = !active && control.Selected is not null;
            stop.IsEnabled = lockOutput.IsEnabled = active;
            lockOutput.IsChecked = control.Locked;
        }
        finally { syncing = false; }
    }

    private void Fill(ComboBox list, params string[] keys)
    {
        list.Items.Clear();
        foreach (string key in keys) list.Items.Add(text[key]);
    }

    private void NameControl(FrameworkElement element, string key)
    {
        element.ToolTip = text[key];
        System.Windows.Automation.AutomationProperties.SetName(element, text[key]);
    }
}

internal static class OutputStatus
{
    public static string Describe(OutputHost host, StudioText text)
    {
        var state = host.Control;
        if (state.Active is not { } target)
            return text[state.LastStop switch
            {
                OutputStop.DestinationLost => "OutputLostDisplay",
                OutputStop.Fault => "OutputFault",
                _ => "OutputOff"
            }];

        var mode = host.PresentedMode;
        string connection = text[host.Simulated ? "OutputSimulationActive" : host.IsHdmi ? "OutputHdmiActive" : "OutputDisplayActive"];
        string feed = text[state.Feed == OutputFeed.Source ? "OutputSourceActive" : "OutputProgramActive"];
        string status = text[mode is null ? "OutputOff" : $"Output{mode}"];
        string lost = state.Mode == OutputMode.Live && mode is OutputMode.Black or OutputMode.Standby ? $" · {text["OutputSignalLost"]}" : "";
        return $"{connection} · {target.Name} · {feed} · {status}{lost}";
    }
}

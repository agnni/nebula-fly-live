using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NebulaRelay.Studio;

internal static partial class StudioSelfTest
{
    private static void VerifyRefinement(StudioOptions options, StudioText text)
    {
        string? snapshots = Environment.GetEnvironmentVariable("NEBULA_REFINEMENT_VISUAL_DIR");
        if (snapshots is not null) Directory.CreateDirectory(snapshots);
        var culture = CultureInfo.GetCultureInfo("en-US");
        var settings = StudioPreferences.Defaults(culture) with { Workspace = Workspace.Engineering };
        Require(settings.StartupMode == StartupExperience.Welcome && settings.Profile == GlassProfile.Balanced, "Welcome and Balanced defaults");
        Require((settings with { ShowLaunch = false }).StartupMode == StartupExperience.Studio, "Legacy skip preference migrates");
        Require(StudioWindow.RateAvailability(true, true, false, false) == MetricAvailability.Unknown &&
                StudioWindow.RateAvailability(true, true, true, false) == MetricAvailability.Stale &&
                StudioWindow.RateAvailability(true, false, true, true) == MetricAvailability.NotApplicable &&
                StudioWindow.RateAvailability(true, true, true, true) == MetricAvailability.Current, "Metric availability distinguishes all four states");

        string path = options.PreferencesPath + ".refined";
        var window = new StudioWindow(options with
        {
            PreferencesPath = path, Snapshot = null, Benchmark = null, SimulateOutput = true, SmartConnectionExperimental = false
        }, settings, text, showWelcome: true) { ShowActivated = false };
        try
        {
            window.Show();
            Layout();
            var mark = (DrawingImage)window.FindResource("NebulaMark");
            Require(mark.Drawing is DrawingGroup group && group.Children.Count == 2 && mark.Width >= 1911 && mark.Height >= 1872,
                "Mark is a vector drawing with the approved aspect canvas");
            var host = Control<ContentControl>("WelcomeHost");
            var welcome = (StudioWelcome)host.Content;
            Require(host.IsVisible && !Control<FrameworkElement>("Root").IsVisible, "Welcome is integrated in the Studio window");
            SaveWelcomePage("WelcomeHome", "welcome");
            ClickWelcome("FlyButton");
            SaveWelcomePage("WelcomeSelector", "selector");
            Require(welcome.FindName("DirectModule") is Button { IsEnabled: false }, "Direct Link remains unavailable");
            ClickWelcome("StandardModule");
            Require(!host.IsVisible && Control<ComboBox>("WorkspacePicker").SelectedIndex == (int)Workspace.Engineering, "Standard Link preserves the workspace");
            Click("WelcomeButton");
            Require(host.IsVisible, "Idle Studio can return to Welcome");
            ClickWelcome("FlyButton");
            ClickWelcome("StandardModule");
            Require(!host.IsVisible && Control<ComboBox>("WorkspacePicker").SelectedIndex == (int)Workspace.Engineering, "Returning preserves the workspace");
            Control<ComboBox>("WorkspacePicker").SelectedIndex = (int)Workspace.Engineering;
            Require(StudioWindow.ConnectionTone("Waiting") == "Soft" && StudioWindow.ConnectionTone("Receiving") == "Green" &&
                StudioWindow.ConnectionTone("Recovering") == "Warning", "Signal colour reflects receiver availability");
            Require(Control<Button>("ConnectButton").Tag is "Soft", "Idle replay has a neutral status");
            Require(ReferenceEquals(Control<TextBlock>("ConnectionState").Foreground, window.FindResource("Soft")), "Idle footer is neutral");
            Require(Control<MetricTile>("Fps").Availability == MetricAvailability.Unknown &&
                    Control<MetricTile>("PacketCount").Value is null && Control<StatusIndicator>("ReceiveStatus").Tone == TelemetryTone.Neutral,
                "Idle metrics are unknown and the signal pipeline stays neutral");
            Require(!Control<Button>("OutputStopButton").IsVisible, "Stop is hidden without an armed output");
            foreach (var (tab, page) in new[] { ("FramingTab", "FramingControls"), ("OutputTab", "OutputControls"),
                         ("SettingsTab", "SettingsControls"), ("HelpTab", "HelpControls"), ("FeedbackTab", "FeedbackControls") })
            {
                Click(tab);
                Layout();
                Require(Control<FrameworkElement>(page).IsVisible && Control<FrameworkElement>("SourcePanel").IsVisible &&
                    Control<FrameworkElement>("ProgramPanel").IsVisible, "Inspector preserves visible monitors: " + page);
                Require(string.IsNullOrEmpty(AutomationProperties.GetItemStatus(Control<Button>("ConnectionTab"))), "Inspector selection is independent");
                if (page is "SettingsControls" or "HelpControls" or "FeedbackControls") Save(window.Content as FrameworkElement, page);
            }
            Require(Control<TextBox>("FeedbackDraft").Text.Contains(StudioBuild.Version, StringComparison.Ordinal), "Feedback build identity");
            Click("SettingsTab");
            var diagnostic = Control<Expander>("DiagnosticExpander");
            var expanderHeader = (Control)diagnostic.Template.FindName("HeaderToggle", diagnostic);
            Require(ReferenceEquals(expanderHeader.Foreground, window.FindResource("Ink")), "Inspector expander keeps light text on dark glass");
            Require(!diagnostic.IsExpanded && Control<TextBlock>("DiagnosticPathsText").Text.Length == 0, "Paths hidden before request");
            diagnostic.IsExpanded = true;
            Require(Control<TextBlock>("DiagnosticPathsText").Text.Contains(options.Ffmpeg, StringComparison.Ordinal), "Diagnostics opened explicitly");
            diagnostic.IsExpanded = false;
            Require(Control<TextBlock>("DiagnosticPathsText").Text.Length == 0, "Collapsed diagnostics clear path text");
            Control<ComboBox>("GraphicsPicker").SelectedIndex = (int)GlassProfile.Performance;
            Control<ComboBox>("StartupPicker").SelectedIndex = (int)StartupExperience.LastWorkspace;
            Control<ComboBox>("LanguagePicker").SelectedIndex = 0;
            Require(AutomationProperties.GetItemStatus(Control<Button>("SettingsTab")) == "Sección seleccionada", "Inspector switches language in place");

            window.WindowState = WindowState.Maximized;
            Layout();
            Require(window.WindowState == WindowState.Maximized, "Window maximizes");
            window.WindowState = WindowState.Normal;
            window.Width = 1000;
            Layout();
            Require(Math.Abs(window.ActualWidth - 1000) <= 2 && Control<ComboBox>("LayoutPicker").ActualWidth >= 172, "Resize and layout label space");
            Click("ProgramClean");
            Layout();
            Require(!Control<FrameworkElement>("Sidebar").IsVisible && !Control<FrameworkElement>("WaitOverlay").IsVisible, "Clean Program has no Inspector or branding");
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), Environment.TickCount, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            window.RaiseEvent(escape);
            Layout();
            Require(Control<FrameworkElement>("Sidebar").IsVisible && Control<FrameworkElement>("SourcePanel").IsVisible, "Exit clean Program restores Studio context");

            if (snapshots is not null) CaptureBrand(mark);

            void ClickWelcome(string name) => ((Button)welcome.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void SaveWelcomePage(string name, string file)
            {
                ((UIElement)welcome.FindName(name)).BeginAnimation(UIElement.OpacityProperty, null);
                Layout();
                Save(window.Content as FrameworkElement, file);
            }
        }
        finally { window.Close(); }

        var persisted = StudioPreferences.Load(path, culture);
        Require(persisted.StartupMode == StartupExperience.LastWorkspace && persisted.Profile == GlassProfile.Performance &&
                persisted.Language == "es" && persisted.Workspace == Workspace.Engineering, "Welcome mode and last workspace persist across window close");
        Console.WriteLine("PASS integrated Welcome, module navigation, telemetry states, preference persistence, clean return and resize");

        T Control<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
        void Click(string name) => Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Layout()
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
        }
        void Save(FrameworkElement? view, string name, double scale = 1)
        {
            if (snapshots is null || view is null) return;
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth * scale), (int)Math.Ceiling(view.ActualHeight * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(view);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = new FileStream(Path.Combine(snapshots, name + ".png"), FileMode.CreateNew);
            png.Save(output);
        }
        void CaptureBrand(DrawingImage mark)
        {
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Background = (Brush)window.FindResource("Deep") };
            foreach (int size in new[] { 16, 32, 112 })
                strip.Children.Add(new Image { Width = size, Height = size, Source = mark, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18) });
            strip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            strip.Arrange(new Rect(strip.DesiredSize));
            foreach (int dpi in new[] { 100, 125, 150, 200 }) Save(strip, $"vector-{dpi}", dpi / 100.0);
        }
    }
}

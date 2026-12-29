using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private BgraBufferPool? sprintOutputPool;
    private int sprintOutputSize;
    private Button? sprintOutputToggle;
    private object? sprintUi;
    private string? sprintProfileFile;
    private string? sprintLutFile;
    private bool loadingSprintProfile;

    private sealed record SprintProfile(bool Bypass, bool Instant, bool Gpu, Dictionary<string, double> Sliders, string? Lut);

    private void InstallStrategicSprint(string output)
    {
        if (!CleanEdition.ImageLabs) return;
        StrategicToolsTab.Visibility = Visibility.Visible;
        InstallStrategicAv();
        sprintProfileFile = Path.Combine(Path.GetDirectoryName(strategicIntentFile!)!, "program-look.json");
        if (PersistStrategicIntent) LoadSprintProfile();
        InstallStrategicRecorder(output);
        var streaming = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 8, 0, 0) };
        streaming.SetResourceReference(TextBlock.TextProperty, "SprintStreaming");
        streaming.SetResourceReference(StyleProperty, "Muted");
        StrategicTools.Children.Add(streaming);
        var panel = new StackPanel();
        var header = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        header.SetResourceReference(TextBlock.TextProperty, "SprintOutputOffline");
        panel.Children.Add(header);
        sprintOutputToggle = new Button();
        sprintOutputToggle.Click += (_, _) =>
        {
            if (outputHost is not { Simulated: true } host) return;
            if (host.Control.Active is not null) host.Stop();
            else if (host.Control.Select(SimulatedDisplays.Secondary.Id)) host.Start();
            RefreshStrategicOutput();
        };
        panel.Children.Add(sprintOutputToggle);
        OutputControls.Content = panel;
        RefreshStrategicOutput();
        OrganizeStudio04();
        InstallSpout05();
    }

    private void LoadSprintProfile()
    {
        if (!CleanEdition.ImageLabs || !File.Exists(sprintProfileFile)) return;
        try
        {
            loadingSprintProfile = true;
            var saved = JsonSerializer.Deserialize<SprintProfile>(File.ReadAllText(sprintProfileFile!));
            if (saved?.Sliders is null) return;
            foreach (var (key, slider) in strategicSliders)
                if (saved.Sliders.TryGetValue(key, out double value) && double.IsFinite(value))
                    slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
            strategicAvBypass!.IsChecked = saved.Bypass;
            strategicInstant!.IsChecked = saved.Instant;
            strategicGpuOption!.IsChecked = saved.Gpu;
            if (saved.Lut is { } lut && File.Exists(lut))
            {
                strategicLut = NebulaRelay.StrategicAv.CubeLut.Read(lut);
                sprintLutFile = lut;
                RefreshStudio04Lut(lut);
            }
            UpdateStrategicLook();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            strategicAvNotice!.Text = text["StrategicCubeError"];
            UpdateStrategicLook();
        }
        finally { loadingSprintProfile = false; }
    }

    private void SaveSprintProfile()
    {
        if (!PersistStrategicIntent || loadingSprintProfile || sprintProfileFile is null) return;
        try
        {
            string temp = sprintProfileFile + ".pending";
            var profile = new SprintProfile(strategicAvBypass?.IsChecked != false, strategicInstant?.IsChecked == true,
                strategicGpuOption?.IsChecked == true, strategicSliders.ToDictionary(o => o.Key, o => o.Value.Value), sprintLutFile);
            File.WriteAllText(temp, JsonSerializer.Serialize(profile));
            File.Move(temp, sprintProfileFile, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            strategicAvNotice!.Text = text["SprintProfileError"];
        }
    }

    private void RefreshStrategicOutput()
    {
        if (sprintOutputToggle is null) return;
        bool active = outputHost?.Control.Active is not null;
        sprintOutputToggle.Content = text[active ? "SprintOutputStop" : "SprintOutputStart"];
        sprintOutputToggle.IsEnabled = outputHost is { Simulated: true };
    }

    private static void AddSprintSection(StackPanel target, string key, StackPanel content, bool expanded = false)
    {
        content.Margin = new Thickness(6);
        var section = new Expander { Content = content, IsExpanded = expanded };
        section.SetResourceReference(StyleProperty, "InspectorSection");
        section.SetResourceReference(HeaderedContentControl.HeaderProperty, key);
        target.Children.Add(section);
    }

    private void OpenStrategicTools(object sender, RoutedEventArgs args) => OpenInspector(OperatorTab.Tools);

    private async Task CheckStrategicProduction(string scenario, Func<Func<bool>, string, Task> until)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(signal.ProgramHeld && outputHost is { Simulated: true }, "independent Program protection and simulated output");
        Click(StrategicToolsTab);
        Width = 1024;
        Height = 704;
        UpdateLayout();
        var deviceDpi = VisualTreeHelper.GetDpi(this);
        string[] sections = InspectorGrid.Children.OfType<Button>().Select(b => AutomationName(b)).ToArray();
        static string AutomationName(Button b) => System.Windows.Automation.AutomationProperties.GetName(b);
        Require(ColorLab.IsVisible && sections.Length == 9 && ColorLab.ActualWidth > 160,
            "Color, Lens, Motion and Recorder discoverable with Program protected");
        Require(!recordButton!.IsEnabled && !stopRecordButton!.IsEnabled, "recording disabled under protection");
        Click(recordButton); // Also test the action guard when UI input is injected.
        Require(strategicRecorder is null, "guarded recorder cannot open");
        double compactWidth = ColorLab.ActualWidth;
        Sidebar.LayoutTransform = new ScaleTransform(1.25, 1.25);
        UpdateLayout();
        Require(ColorLab.ActualWidth > 120 && SidebarScroll.ScrollableWidth == 0,
            "Inspector remains usable at 125 percent layout scale");
        sprintUi = new { Culture = text.Culture.Name, Width, Height, deviceDpi.DpiScaleX, compactWidth,
            ScaledWidth = ColorLab.ActualWidth, Sections = sections, RecorderLocked = true };
        Sidebar.LayoutTransform = Transform.Identity;
        if (scenario == "output") sprintUi = new { Selected = sprintUi, AllModules = ExerciseStudio04Inspector() };
        if (scenario is "recorder-protect" or "output") EnableStrategicAvForTest(true);
        await until(() => ConfirmCameraButton.IsEnabled, "camera confirmation available");
        Click(ConfirmCameraButton);
        await until(() => ResumeProgramButton.IsEnabled, "Resume gated by camera and three fresh frames");
        Click(ResumeProgramButton);
        await until(() => recordButton.IsEnabled && outputHost?.PresentedMode == OutputMode.Live,
            "current authorized Program and independent simulated consumer");
        if (scenario == "output")
        {
            var host = outputHost!;
            Require(StrategicAvFrames > 0, "processed Program reached the simulation");
            Click(OutputTab);
            Require(OutputControls.IsVisible && sprintOutputToggle?.IsEnabled == true, "simulated output controls");
            Click(sprintOutputToggle!);
            Require(host.Control.Active is null && !signal.ProgramHeld, "output stopped without disturbing Program");
            Click(sprintOutputToggle!);
            await until(() => host.PresentedMode == OutputMode.Live, "simulated output restarted");
            ProgramProtectionPicker.SelectedIndex = 1;
            SetManualProgramProtection();
            await until(() => signal.ProgramHeld && host.PresentedMode == OutputMode.Bars, "Bars protect the simulated consumer");
            simulatedDisplays!.Displays = [SimulatedDisplays.Primary];
            host.RefreshTopology();
            Require(host.Control.Active is null && signal.ProgramHeld, "destination loss isolates output");
            ProgramProtectionPicker.SelectedIndex = 0;
            SetManualProgramProtection();
            return;
        }
        recorderTestFile = Path.Combine(strategicPlan!.Output, "Authorized Program.mp4");
        Click(RecorderTab);
        Click(recordButton);
        Require(strategicRecorder is not null && stopRecordButton!.IsEnabled, "REC started through WPF");
        await until(() => strategicRecorder?.Enqueued >= 14 || recorderReceipt?.Error is not null, "authorized samples queued");
        Require(recorderReceipt?.Error is null, recorderReceipt?.Error ?? "working encoder");
        if (scenario == "recorder-close") return;
        if (scenario == "recorder-protect") SetManualProgramProtection();
        else Click(stopRecordButton!);
        await until(() => strategicRecorder is null, "MP4 finalization");
        Require(recorderReceipt is { Finalized: true, Written: > 0 } &&
            recorderReceipt.Reason == (scenario == "recorder-protect" ? "program_protected" : "operator_stop"),
            recorderReceipt?.Error ?? "local H.264 segment and expected stop reason");
        if (scenario == "recorder-protect") Require(signal.ProgramHeld && !recordButton.IsEnabled, "protection revokes Recorder");
        else SetManualProgramProtection();
    }
}

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private readonly Dictionary<Slider, double> studio04Defaults = [];
    private TextBlock? studio04Lut;
    private bool resettingStudio04;

    private void OpenLensLab(object sender, RoutedEventArgs args) => OpenInspector(OperatorTab.Lens);
    private void OpenMotionLab(object sender, RoutedEventArgs args) => OpenInspector(OperatorTab.Motion);
    private void OpenRecorderLab(object sender, RoutedEventArgs args) => OpenInspector(OperatorTab.Recorder);
    private void OpenStreamingLab(object sender, RoutedEventArgs args) => OpenInspector(OperatorTab.Streaming);

    private void OrganizeStudio04()
    {
        var destinations = new[] { ColorLab, LensLab, MotionLab, RecorderLab };
        var sections = StrategicTools.Children.OfType<Expander>().ToArray();
        if (sections.Length != destinations.Length) throw new InvalidOperationException("Inspector module contract changed.");
        for (int i = 0; i < sections.Length; i++)
        {
            var section = sections[i];
            StrategicTools.Children.Remove(section);
            section.IsExpanded = true;
            destinations[i].Children.Add(section);
        }
        if (strategicGpuOption?.Parent is Panel old)
        {
            old.Children.Remove(strategicGpuOption);
            var settings = new StackPanel();
            settings.Children.Add(strategicGpuOption);
            AddSprintSection(VideoEngineSettings, "I04Performance", settings, expanded: true);
        }
        StrategicTools.Children.Remove(strategicAvNotice);
        ColorLab.Children.Add(strategicAvNotice);
        LensLab.Children.Add(Status("I04LensScope"));
        MotionLab.Children.Add(Status("I04MotionScope"));
        MotionLab.Children.Add(Status("I04MotionSmooth"));
        StreamingLab.Children.Add(Status("SprintStreaming"));
    }

    private TextBlock Status(string resource)
    {
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 6, 4, 2) };
        status.SetResourceReference(TextBlock.TextProperty, resource);
        status.SetResourceReference(StyleProperty, "Muted");
        return status;
    }

    private void AddStudio04Number(Panel target, TextBlock label, Slider slider, double initial, string help)
    {
        studio04Defaults[slider] = initial;
        var line = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
        var caption = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
        label.VerticalAlignment = VerticalAlignment.Center;
        var info = new Button { Content = "i", Width = 22, MinWidth = 22, MinHeight = 22, FontSize = 11, Padding = new(0), Margin = new(0, 0, 4, 0) };
        info.SetResourceReference(AutomationProperties.NameProperty, help);
        info.SetResourceReference(ToolTipProperty, help);
        info.Click += (_, _) =>
        {
            var tip = new ToolTip { PlacementTarget = info, Content = FindResource(help), StaysOpen = false };
            tip.IsOpen = true;
        };
        DockPanel.SetDock(info, Dock.Left);
        caption.Children.Add(info);
        caption.Children.Add(label);
        line.Children.Add(caption);
        var row = new DockPanel { LastChildFill = true };
        slider.MinHeight = 22;
        slider.SetResourceReference(AutomationProperties.HelpTextProperty, help);
        var reset = new Button { MinWidth = 30, Content = "↺", Margin = new Thickness(4, 0, 0, 0) };
        reset.SetResourceReference(ToolTipProperty, "I04Reset");
        reset.SetResourceReference(AutomationProperties.NameProperty, "I04Reset");
        reset.Click += (_, _) => slider.Value = initial;
        DockPanel.SetDock(reset, Dock.Right);
        row.Children.Add(reset);
        var number = new TextBox { VerticalContentAlignment = VerticalAlignment.Center };
        number.SetResourceReference(StyleProperty, "NumericField");
        number.SetBinding(AutomationProperties.NameProperty, new Binding
        { Source = slider, Path = new PropertyPath(AutomationProperties.NameProperty) });
        number.SetBinding(TextBox.TextProperty, new Binding(nameof(Slider.Value))
        { Source = slider, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus, StringFormat = "0.00" });
        number.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is not (Key.Enter or Key.Escape)) return;
            var binding = number.GetBindingExpression(TextBox.TextProperty);
            if (args.Key == Key.Enter) binding?.UpdateSource();
            else binding?.UpdateTarget();
            args.Handled = true;
        };
        DockPanel.SetDock(number, Dock.Right);
        row.Children.Add(number);
        row.Children.Add(slider);
        line.Children.Add(row);
        target.Children.Add(line);
    }

    private void AddStudio04LutActions(Panel target)
    {
        studio04Lut = Status("I04NoCube");
        target.Children.Add(studio04Lut);
        var buttons = new WrapPanel();
        var remove = new Button();
        remove.SetResourceReference(ContentControl.ContentProperty, "I04RemoveCube");
        remove.Click += (_, _) =>
        {
            strategicLut = null;
            sprintLutFile = null;
            RefreshStudio04Lut(null);
            UpdateStrategicLook();
        };
        var reset = new Button { Margin = new Thickness(4, 0, 0, 0) };
        reset.SetResourceReference(ContentControl.ContentProperty, "I04ResetAll");
        reset.Click += (_, _) =>
        {
            resettingStudio04 = true;
            try { foreach (var (slider, value) in studio04Defaults) slider.Value = value; }
            finally { resettingStudio04 = false; }
            strategicAvBypass!.IsChecked = true;
            strategicInstant!.IsChecked = false;
            strategicGpuOption!.IsChecked = false;
            strategicLut = null;
            sprintLutFile = null;
            RefreshStudio04Lut(null);
            UpdateStrategicLook();
        };
        buttons.Children.Add(remove);
        buttons.Children.Add(reset);
        target.Children.Add(buttons);
    }

    private void RefreshStudio04Lut(string? path)
    {
        if (studio04Lut is null) return;
        if (path is null) studio04Lut.SetResourceReference(TextBlock.TextProperty, "I04NoCube");
        else studio04Lut.Text = Path.GetFileName(path);
    }

    private object ExerciseStudio04Inspector()
    {
        var modules = new (Button Tab, FrameworkElement Page)[]
        {
            (ConnectionTab, ConnectionControls), (FramingTab, FramingControls), (OutputTab, OutputControls),
            (StrategicToolsTab, ColorLab), (LensLabTab, LensLab), (MotionLabTab, MotionLab),
            (RecorderTab, RecorderLab), (StreamingTab, StreamingLab), (SettingsTab, SettingsControls)
        };
        var layout = new List<object>();
        foreach (var (tab, page) in modules)
        {
            tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            Require(page.IsVisible && Equals(tab.Tag, "selected") && SidebarScroll.ScrollableWidth == 0,
                "Inspector navigation and horizontal width");
            layout.Add(new { Name = AutomationProperties.GetName(tab), page.ActualWidth,
                tab.IsTabStop, tab.Focusable, Active = true });
        }
        Require(!InspectorGrid.Children.Contains(HelpTab) && !InspectorGrid.Children.Contains(FeedbackTab),
            "Help and Feedback remain outside the module grid");
        return layout;
    }
}

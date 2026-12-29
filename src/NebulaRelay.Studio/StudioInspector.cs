using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private enum OperatorTab { Connection, Framing, Output, Settings, Help, Feedback, Tools, Lens, Motion, Recorder, Streaming }
    private OperatorTab? inspectorPage;
    private bool readingInspector;

    private void SelectConnectionTab(object sender, RoutedEventArgs args) => OpenInspector(OperatorTab.Connection);
    private void SelectFramingTab(object sender, RoutedEventArgs args) => OpenInspector(OperatorTab.Framing);
    private void ShowSettings(object sender, RoutedEventArgs args) => OpenInspector(OperatorTab.Settings);
    private void ShowHelp(object sender, RoutedEventArgs args) => OpenInspector(OperatorTab.Help);
    private void OpenFeedback(object sender, RoutedEventArgs args) => OpenInspector(OperatorTab.Feedback);

    private void OpenInspector(OperatorTab tab)
    {
        if (tab is OperatorTab.Tools or OperatorTab.Lens or OperatorTab.Motion) return;
        if (options.PrivatePresentationBench && tab is OperatorTab.Settings or OperatorTab.Help or OperatorTab.Feedback) return;
        bool wasCollapsed = panelCollapsed;
        panelCollapsed = false;
        if (wasCollapsed) ApplyLayout();
        Sidebar.BeginAnimation(OpacityProperty, null);
        SelectOperatorTab(tab);
    }

    private void SelectOperatorTab(OperatorTab tab)
    {
        if (tab is OperatorTab.Tools or OperatorTab.Lens or OperatorTab.Motion) return;
        if (options.CrossoverOrder.HasValue && tab != OperatorTab.Connection) return;
        if (inspectorPage == tab) return;
        var pages = new (OperatorTab Key, Button Button, FrameworkElement Page)[]
        {
            (OperatorTab.Connection, ConnectionTab, ConnectionControls), (OperatorTab.Framing, FramingTab, FramingControls),
            (OperatorTab.Output, OutputTab, OutputControls), (OperatorTab.Settings, SettingsTab, SettingsControls),
            (OperatorTab.Help, HelpTab, HelpControls), (OperatorTab.Feedback, FeedbackTab, FeedbackControls),
            (OperatorTab.Tools, StrategicToolsTab, ColorLab), (OperatorTab.Lens, LensLabTab, LensLab),
            (OperatorTab.Motion, MotionLabTab, MotionLab), (OperatorTab.Recorder, RecorderTab, RecorderLab),
            (OperatorTab.Streaming, StreamingTab, StreamingLab)
        };
        foreach (var page in pages)
        {
            bool selected = page.Key == tab;
            page.Page.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            page.Button.Tag = selected ? "selected" : null;
            AutomationProperties.SetItemStatus(page.Button, selected ? text["InspectorSelected"] : "");
            if (selected && inspectorPage is not null) Fade(page.Page, .91);
        }
        inspectorPage = tab;
        if (tab == OperatorTab.Settings) LoadInspectorPreferences();
        if (tab == OperatorTab.Feedback && string.IsNullOrWhiteSpace(FeedbackDraft.Text))
            FeedbackDraft.Text = $"Nebula Fly LIVE {StudioBuild.Version}\n{text["FeedbackComment"]}\n";
        SidebarScroll.ScrollToTop();
    }

    private void LoadInspectorPreferences()
    {
        readingInspector = true;
        try
        {
            GraphicsPicker.SelectedIndex = (int)preferences.Profile;
            ReduceMotionToggle.IsChecked = preferences.ReduceMotion;
            StartupPicker.SelectedIndex = (int)preferences.StartupMode;
            if (DiagnosticExpander.IsExpanded) FillDiagnosticPaths();
        }
        finally { readingInspector = false; }
    }

    private void FillDiagnosticPaths() => DiagnosticPathsText.Text = DiagnosticExpander.IsExpanded
        ? $"FFmpeg\n{options.Ffmpeg}\n\n{text["PreferenceFile"]}\n{options.PreferencesPath}" : "";

    private void InspectorPreferencesChanged(object sender, RoutedEventArgs args)
    {
        if (!initialized || readingInspector || GraphicsPicker.SelectedIndex < 0 || StartupPicker.SelectedIndex < 0) return;
        preferences = preferences with { Startup = (StartupExperience)StartupPicker.SelectedIndex, ShowLaunch = null };
        SetProfile((GlassProfile)GraphicsPicker.SelectedIndex, ReduceMotionToggle.IsChecked == true);
    }

    private void CopyFeedbackDraft(object sender, RoutedEventArgs args)
    {
        try { Clipboard.SetText(FeedbackDraft.Text); }
        catch (System.Runtime.InteropServices.ExternalException) { FeedbackDraft.Focus(); FeedbackDraft.SelectAll(); }
    }
}

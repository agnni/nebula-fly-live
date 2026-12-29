using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shell;

namespace NebulaRelay.Studio;

internal static class StudioChrome
{
    public static Border Apply(Window window, FrameworkElement content, bool resizable)
    {
        var frame = new DockPanel();
        var caption = new DockPanel { LastChildFill = true, Margin = new(12, 0, 5, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        caption.Children.Add(buttons);
        var mark = new Image { Width = 16, Height = 16, Margin = new(0, 0, 5, 0), IsHitTestVisible = false };
        mark.SetResourceReference(Image.SourceProperty, "NebulaMark");
        DockPanel.SetDock(mark, Dock.Left);
        caption.Children.Add(mark);
        var title = new TextBlock { Text = window.Title, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        var identity = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        caption.Children.Add(identity);
        if (window is StudioWindow)
        {
            title.Text = "Nebula Fly";
            var live = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(8, 0, 0, 0) };
            live.SetResourceReference(AutomationProperties.NameProperty, "PolishBrandLive");
            var brandDot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Margin = new(0, 0, 5, 0) };
            brandDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "LiveRed");
            live.Children.Add(brandDot);
            var brandLive = new TextBlock { Text = "LIVE", FontSize = 10, FontWeight = FontWeights.SemiBold };
            brandLive.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            live.Children.Add(brandLive);
            identity.Children.Add(title);
            identity.Children.Add(live);
        }
        else identity.Children.Add(title);
        if (resizable)
        {
            MakeButton("−", "MinimizeWindow", () => SystemCommands.MinimizeWindow(window));
            var toggle = MakeButton("□", "MaximizeWindow", () =>
            {
                if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
                else SystemCommands.MaximizeWindow(window);
            });
            window.StateChanged += (_, _) =>
            {
                bool maximized = window.WindowState == WindowState.Maximized;
                toggle.Content = maximized ? "❐" : "□";
                Label(toggle, maximized ? "RestoreWindow" : "MaximizeWindow");
            };
        }
        MakeButton("×", "Close", () => SystemCommands.CloseWindow(window));

        var strip = new Border { Height = 36, BorderThickness = new(0, 0, 0, 1), Child = caption };
        strip.SetResourceReference(Border.BackgroundProperty, "Panel");
        strip.SetResourceReference(Border.BorderBrushProperty, "Line");
        DockPanel.SetDock(strip, Dock.Top);
        frame.Children.Add(strip);
        window.Content = null;
        frame.Children.Add(content);
        window.Content = frame;
        SetVisible(window, strip, resizable, true);
        return strip;

        Button MakeButton(string glyph, string label, Action action)
        {
            var button = new Button { Content = glyph, Width = 38, Height = 30, Padding = new(0), Margin = new(2, 2, 0, 2) };
            Label(button, label);
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            button.Click += (_, _) => action();
            buttons.Children.Add(button);
            return button;
        }
    }

    private static void Label(Button button, string key)
    {
        button.SetResourceReference(FrameworkElement.ToolTipProperty, key);
        button.SetResourceReference(AutomationProperties.NameProperty, key);
    }

    public static void SetVisible(Window window, Border strip, bool resizable, bool visible)
    {
        strip.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        WindowChrome.SetWindowChrome(window, visible ? new WindowChrome
        {
            CaptionHeight = 35, ResizeBorderThickness = new Thickness(resizable ? 6 : 0),
            GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        } : null);
    }
}

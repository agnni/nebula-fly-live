using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    internal static string ConnectionTone(string state) => state switch
    {
        "Failed" => "LiveRed",
        "Connecting" or "WaitingCommunication" => "ConnectingBlue",
        "WaitingParameters" or "WaitingIdr" or "WaitingFrame" or "Synchronizing" or "RearmingDecoder" or
            "Recovering" or "ImageExpired" or "DiagnosticAdaptiveSource" or "DecoderRetained" or
            "DecoderRetiring" or "DecoderRearmingNew" or "DecoderAdaptiveWaiting" or "DiagnosticWaitingIndependent" => "Warning",
        "Receiving" => "Green",
        _ => "Soft"
    };

    private (Window Window, StackPanel Stack) CreateDialog(string title)
    {
        var dialog = new Window
        {
            Owner = this, Title = text[title], Width = 490, SizeToContent = SizeToContent.Height,
            MaxHeight = Math.Max(300, SystemParameters.WorkArea.Height - 36),
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background, Foreground = Foreground, FontFamily = FontFamily, Language = Language,
            UseLayoutRounding = true, ShowInTaskbar = false, Icon = Icon,
            Resources = new ResourceDictionary { Source = new("NebulaGlass.xaml", UriKind.Relative) }
        };
        ApplyGlass(dialog.Resources);
        var stack = new StackPanel { Margin = new Thickness(20) };
        var scroll = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.SetResourceReference(BackgroundProperty, "GlassSurface");
        StudioChrome.Apply(dialog, scroll, resizable: false);
        return (dialog, stack);
    }

    private void AddDialogClose(StackPanel stack) => stack.Children.Add(new Button
    {
        Content = text["Close"], IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0)
    });

    private void OpenAbout(object sender, RoutedEventArgs e)
    {
        var (dialog, stack) = CreateDialog("About");
        var mark = new Image { Width = 92, Height = 92, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 10) };
        mark.SetResourceReference(Image.SourceProperty, "NebulaMark");
        stack.Children.Add(mark);
        stack.Children.Add(new TextBlock { Text = "Nebula Fly LIVE", FontSize = 24, FontWeight = FontWeights.Bold });
        stack.Children.Add(Paragraph("From Flight to Broadcast."));
        stack.Children.Add(Paragraph($"Alpha  /  {StudioBuild.Version}"));
        stack.Children.Add(Paragraph("Created by Geovanni Lima · @agnni.fpv"));
        stack.Children.Add(Paragraph("Made in Mexico. Built for the world."));
        stack.Children.Add(Paragraph("© 2026 Geovanni Lima"));
        stack.Children.Add(new TechnicalDetail { Header = text["ThirdPartyCredits"], Content = Paragraph(text["ThirdPartyCreditsBody"]) });
        AddDialogClose(stack);
        dialog.ShowDialog();
    }

    private static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 12) };

    private void CommitNumber(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox field) return;
        field.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }
}

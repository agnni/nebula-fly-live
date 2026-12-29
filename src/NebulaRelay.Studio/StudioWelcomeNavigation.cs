using System.Windows;
using System.Windows.Threading;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private bool WelcomeVisible => WelcomeHost.Visibility == Visibility.Visible;

    private bool CanReturnToWelcome => !WelcomeVisible && !Automated && !options.PrivatePresentationBench &&
        options.PhysicalProgramProtection is null &&
        !stopping && !closing && !detecting && receiver is null && sessionSettled is null &&
        fullscreenMonitor is null && outputHost?.Control.Active is null && !(Strategic && strategicIntent.Connect);

    private void OpenWelcome(object sender, RoutedEventArgs e)
    {
        if (CanReturnToWelcome) ShowWelcome();
    }

    private void ShowWelcome()
    {
        if (WelcomeHost.Content is not StudioWelcome welcome)
        {
            welcome = new StudioWelcome();
            welcome.StandardSelected += EnterWorkspace;
            WelcomeHost.Content = welcome;
        }
        Root.Visibility = Visibility.Collapsed;
        WelcomeHost.Visibility = Visibility.Visible;
        welcome.ShowHome(preferences.Profile, Animate, SystemParameters.HighContrast);
    }

    private void EnterWorkspace()
    {
        WelcomeHost.Visibility = Visibility.Collapsed;
        Root.Visibility = Visibility.Visible;
        Refresh();
        Dispatcher.InvokeAsync(() => { if (WorkspacePicker.IsVisible) WorkspacePicker.Focus(); }, DispatcherPriority.Input);
    }
}

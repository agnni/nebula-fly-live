using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace NebulaRelay.Studio;

internal partial class StudioWelcome : UserControl
{
    private static readonly DropShadowEffect FlyGlow = CreateGlow();
    private bool motion;

    internal event Action? StandardSelected;

    public StudioWelcome()
    {
        InitializeComponent();
        BuildLabel.Text = $"RC  /  {StudioBuild.Version}";
        FlyButton.MouseEnter += (_, _) => AnimateFly(.88);
        FlyButton.PreviewMouseLeftButtonDown += (_, _) => AnimateFly(.76);
    }

    public void ShowHome(GlassProfile profile, bool animate, bool highContrast)
    {
        motion = animate && profile != GlassProfile.Performance && !highContrast;
        bool ambient = profile != GlassProfile.Performance && !highContrast;
        Ambient.Visibility = ambient ? Visibility.Visible : Visibility.Collapsed;
        FlyButton.Effect = ambient ? FlyGlow : null;
        SelectPage(false);
    }

    private void Fly(object sender, RoutedEventArgs e) => SelectPage(true);
    private void Back(object sender, RoutedEventArgs e) => SelectPage(false);
    private void EnterModule(object sender, RoutedEventArgs e) =>
        StandardSelected?.Invoke();

    private void SelectPage(bool showSelector)
    {
        var page = showSelector ? WelcomeSelector : WelcomeHome;
        var hidden = showSelector ? WelcomeHome : WelcomeSelector;
        hidden.Visibility = Visibility.Collapsed;
        hidden.BeginAnimation(OpacityProperty, null);
        page.Visibility = Visibility.Visible;
        if (motion) page.BeginAnimation(OpacityProperty, new DoubleAnimation(.48, 1, TimeSpan.FromMilliseconds(180))
            { FillBehavior = FillBehavior.Stop });
        DoubleAnimation? arrive = !showSelector && motion
            ? new DoubleAnimation(.91, 1, TimeSpan.FromMilliseconds(430))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop }
            : null;
        WelcomeMarkScale.BeginAnimation(ScaleTransform.ScaleXProperty, arrive);
        WelcomeMarkScale.BeginAnimation(ScaleTransform.ScaleYProperty, arrive);
        var primary = showSelector ? StandardModule : FlyButton;
        Dispatcher.InvokeAsync(() => { if (primary.IsVisible) primary.Focus(); }, DispatcherPriority.Input);
    }

    private static DropShadowEffect CreateGlow()
    {
        var effect = new DropShadowEffect { Color = Color.FromRgb(23, 217, 75), BlurRadius = 25, ShadowDepth = 0, Opacity = .35 };
        effect.Freeze();
        return effect;
    }

    private void AnimateFly(double from)
    {
        if (motion) FlyButton.BeginAnimation(OpacityProperty, new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(115))
            { FillBehavior = FillBehavior.Stop });
    }
}

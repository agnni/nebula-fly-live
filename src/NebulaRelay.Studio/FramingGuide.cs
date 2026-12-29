using System.Windows;
using System.Windows.Media;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private void GuideChanged(object sender, RoutedEventArgs args)
    {
        preferences = preferences with
        {
            ShowFramingGuide = GuideEnabled.IsChecked == true,
            DimOutsideGuide = GuideShade.IsChecked == true
        };
        GuideShade.IsEnabled = preferences.ShowFramingGuide;
        UpdateGuide();
        DeferSave();
    }

    private void UpdateGuide()
    {
        var source=decodedGeometry;
        var plan = preferences.ShowFramingGuide && fullscreenMonitor is null ? lastPlan : null;
        if(Internal18)
        {
            source=AdaptiveSourceImage.Source is System.Windows.Media.Imaging.BitmapSource image
                ? new VideoGeometry(image.PixelWidth,image.PixelHeight) : null;
            plan=preferences.ShowFramingGuide && fullscreenMonitor is null && source is {} input
                ? FramingLayout.Calculate(input,preferences.Framing) : null;
        }
        SourceGuide.Visibility = plan is null ? Visibility.Collapsed : Visibility.Visible;
        SourceGuide.Show(source, plan, preferences.DimOutsideGuide);
        string description = plan is not { } active ? "" : text[active.Distorted ? "GuideTransformed" :
            active.CropWidthFraction > .001 || active.CropHeightFraction > .001 ? "GuideCrop" : "GuideFull"];
        GuideLabel.Text = description;
        GuideLabel.ToolTip = description;
    }
}

/// <summary>Operator overlay mounted only over the local Source preview.</summary>
public sealed class FramingGuide : FrameworkElement
{
    private static readonly Brush Shade = Frozen(Color.FromArgb(108, 2, 8, 15));
    private static readonly Pen Outline = MakeOutline();
    private (VideoGeometry Source, FramingRect Area, bool Dim)? model;

    internal void Show(VideoGeometry? geometry, FramingPlan? program, bool dim)
    {
        (VideoGeometry Source, FramingRect Area, bool Dim)? next = geometry is { } source && program is { } plan
            ? (source, VisibleSource(plan), dim) : null;
        if (next == model) return;
        model = next;
        InvalidateVisual();
    }

    internal static FramingRect VisibleSource(FramingPlan plan)
    {
        FramingRect image = plan.Image;
        double left = Math.Clamp(-image.X / image.Width, 0, 1);
        double right = Math.Clamp((1 - image.X) / image.Width, 0, 1);
        double top = Math.Clamp(-image.Y / image.Height, 0, 1);
        double bottom = Math.Clamp((1 - image.Y) / image.Height, 0, 1);
        return new(left, top, right - left, bottom - top);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (model is not { } guide || RenderSize.Width < 2 || RenderSize.Height < 2) return;
        Rect view = VideoMonitor.GetViewport(RenderSize, guide.Source.DisplayAspect);
        FramingRect area = guide.Area;
        var used = new Rect(view.X + area.X * view.Width, view.Y + area.Y * view.Height,
            area.Width * view.Width, area.Height * view.Height);
        drawing.PushClip(new RectangleGeometry(view));
        if (guide.Dim && used != view)
            drawing.DrawGeometry(Shade, null, new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(view), new RectangleGeometry(used)));
        drawing.DrawRectangle(null, Outline, used);
        drawing.Pop();
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen MakeOutline()
    {
        var pen = new Pen(Frozen(Color.FromArgb(215, 40, 240, 90)), 1.3);
        pen.Freeze();
        return pen;
    }
}

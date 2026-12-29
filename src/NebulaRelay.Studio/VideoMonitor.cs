using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

/// <summary>Draws one composition from the shared immutable-for-this-render WPF bitmap.</summary>
public sealed class VideoMonitor : FrameworkElement
{
    private WriteableBitmap? bitmap;
    private FramingPlan plan;
    private bool rasterFrame;
    private static readonly Brush Matte = Solid(5, 13, 23);
    private static readonly Brush Edge = Solid(34, 53, 66);

    internal void ShowRasterFrame(bool show)
    {
        if (rasterFrame == show) return;
        rasterFrame = show;
        InvalidateVisual();
    }

    internal void Show(WriteableBitmap? source, FramingPlan layout)
    {
        if (ReferenceEquals(bitmap, source) && plan == layout) return;
        bitmap = source;
        plan = layout;
        InvalidateVisual();
    }

    internal bool BlackWhenEmpty { get; set; }

    protected override void OnRender(DrawingContext drawing)
    {
        drawing.DrawRectangle(rasterFrame && !(BlackWhenEmpty && bitmap is null) ? Matte : Brushes.Black, null, new Rect(RenderSize));
        if (bitmap is null || ActualWidth <= 0 || ActualHeight <= 0) return;
        Rect viewport = GetViewport(RenderSize, plan.Output.DisplayAspect);
        if (rasterFrame)
        {
            var rim = viewport;
            rim.Inflate(1, 1);
            drawing.DrawRectangle(Edge, null, Rect.Intersect(rim, new Rect(RenderSize)));
            drawing.DrawRectangle(Brushes.Black, null, viewport);
        }
        FramingRect image = plan.Image;
        drawing.PushClip(new RectangleGeometry(viewport));
        drawing.DrawImage(bitmap, new Rect(viewport.X + image.X * viewport.Width, viewport.Y + image.Y * viewport.Height,
            image.Width * viewport.Width, image.Height * viewport.Height));
        drawing.Pop();
    }

    private static Brush Solid(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    internal static Rect GetViewport(Size size, double aspect)
    {
        double width = Math.Min(size.Width, size.Height * aspect);
        double height = width / aspect;
        return new((size.Width - width) / 2, (size.Height - height) / 2, width, height);
    }
}

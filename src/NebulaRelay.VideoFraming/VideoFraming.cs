namespace NebulaRelay.VideoFraming;

public enum FramingMode { Native, Fit, Crop, Stretch, Custom }
public enum ProductionFormat { Native, FourThree, SixteenNine, NineSixteen }

public readonly record struct VideoGeometry(int Width, int Height, int SarNumerator = 1, int SarDenominator = 1)
{
    public double DisplayAspect => (double)Width * SarNumerator / ((double)Height * SarDenominator);
}

public sealed record FramingSettings(FramingMode Mode = FramingMode.Native, ProductionFormat Format = ProductionFormat.Native,
    double Zoom = 1, double X = 0, double Y = 0, double ScaleX = 1, double ScaleY = 1, bool LockAspect = true)
{
    public FramingSettings Normalize() => this with
    {
        Mode = Enum.IsDefined(Mode) ? Mode : FramingMode.Native,
        Format = Enum.IsDefined(Format) ? Format : ProductionFormat.Native,
        Zoom = Limit(Zoom, 1, 4, 1), X = Limit(X, -1, 1, 0), Y = Limit(Y, -1, 1, 0),
        ScaleX = Limit(ScaleX, .5, 2, 1), ScaleY = Limit(ScaleY, .5, 2, 1)
    };

    private static double Limit(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

public readonly record struct FramingRect(double X, double Y, double Width, double Height);
public readonly record struct FramingPlan(VideoGeometry Output, FramingRect Image,
    double CropWidthFraction, double CropHeightFraction, double GeometryRatio)
{
    public bool Distorted => Math.Abs(GeometryRatio - 1) > .001;
}

/// <summary>Program geometry in output-relative coordinates. Source ownership is outside this module.</summary>
public static class FramingLayout
{
    public static FramingPlan Calculate(VideoGeometry source, FramingSettings settings)
    {
        if (source is not { Width: > 0 and <= 4096, Height: > 0 and <= 2160,
            SarNumerator: > 0 and <= 65535, SarDenominator: > 0 and <= 65535 })
            throw new ArgumentOutOfRangeException(nameof(source));

        var config = settings.Normalize();
        var output = config.Mode == FramingMode.Native ? source : config.Format switch
        {
            ProductionFormat.FourThree => new VideoGeometry(1440, 1080),
            ProductionFormat.SixteenNine => new VideoGeometry(1920, 1080),
            ProductionFormat.NineSixteen => new VideoGeometry(1080, 1920),
            _ => source
        };
        double aspect = source.DisplayAspect / output.DisplayAspect;
        double width = 1, height = 1;
        if (config.Mode is FramingMode.Fit or FramingMode.Custom)
        {
            width = Math.Min(1, aspect);
            height = Math.Min(1, 1 / aspect);
        }
        if (config.Mode == FramingMode.Crop)
        {
            width = Math.Max(1, aspect) * config.Zoom;
            height = Math.Max(1, 1 / aspect) * config.Zoom;
        }
        if (config.Mode == FramingMode.Custom)
        {
            width *= config.Zoom * config.ScaleX;
            height *= config.Zoom * (config.LockAspect ? config.ScaleX : config.ScaleY);
        }
        bool position = config.Mode is FramingMode.Crop or FramingMode.Custom;
        double x = Origin(width, position ? config.X : 0);
        double y = Origin(height, position ? config.Y : 0);
        return new(output, new(x, y, width, height), Crop(x, width), Crop(y, height), width / height / aspect);
    }

    private static double Origin(double size, double alignment) => (1 - size + Math.Abs(1 - size) * alignment) * .5;
    private static double Crop(double origin, double size) =>
        Math.Clamp(1 - (Math.Min(1, origin + size) - Math.Max(0, origin)) / size, 0, 1);
}

using System.Numerics;

namespace NebulaRelay.StrategicAv;

internal sealed record Look(float Brightness = 0, float Contrast = 1, float Saturation = 1, float LutStrength = 0,
    float Zoom = 1, float FovDegrees = 0, float LensStrength = 0, bool Instant = false,
    float Temperature = 0, float Tint = 0, float MotionIntensity = 1)
{
    public Vector3 ChromaticGain => new(1 + .22f * Temperature + .10f * Tint,
        1 - .18f * Tint, 1 - .22f * Temperature + .10f * Tint);
}

internal sealed class AvPipeline(Look look, CubeLut? lut = null)
{
    private readonly InstantMotion motion = new();
    private static readonly Vector3 Rec709 = new(0.2126f, 0.7152f, 0.0722f);

    public Vector2 Process(ReadOnlySpan<byte> source, Span<byte> destination, int width, int height, long epoch, bool bypass)
    {
        CleanEdition.RequireImageLabs();
        if (width is < 32 or > 1920 || height is < 32 or > 1080 || source.Length != width * height * 4 ||
            destination.Length != source.Length || source.Overlaps(destination) ||
            !In(look.Brightness, -1, 1) || !In(look.Contrast, 0, 4) || !In(look.Saturation, 0, 4) ||
            !In(look.LutStrength, 0, 1) || !In(look.Zoom, 1, 4) || !In(look.FovDegrees, 0, 160) ||
            !In(look.LensStrength, 0, 1) || (look.LensStrength > 0 && look.FovDegrees < 15) ||
            !In(look.Temperature, -1, 1) || !In(look.Tint, -1, 1) || !In(look.MotionIntensity, 0, 1) ||
            (look.LutStrength > 0 && lut is null))
            throw new ArgumentException("Unsupported frame or presentation profile.");
        if (bypass)
        {
            motion.Reset();
            source.CopyTo(destination);
            return Vector2.Zero;
        }

        Vector2 shift = look.Instant && look.MotionIntensity > 0 ? motion.Track(source, width, height, epoch) * look.MotionIntensity : Vector2.Zero;
        Vector3 gain = look.ChromaticGain;
        float aspect = (float)width / height;
        float lensTan = MathF.Tan(look.FovDegrees * MathF.PI / 360);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var position = new Vector2((2f * (x + 0.5f) / width - 1) * aspect, 2f * (y + 0.5f) / height - 1)
                / look.Zoom;
            float radius = position.Length();
            if (look.LensStrength != 0 && radius > 0.00001f)
            {
                float angular = MathF.Atan(radius * lensTan) / MathF.Atan(lensTan);
                position *= 1 + look.LensStrength * (angular / radius - 1);
            }
            float sx = (position.X / aspect + 1) * width / 2 - 0.5f + shift.X * width;
            float sy = (position.Y + 1) * height / 2 - 0.5f + shift.Y * height;
            int index = (y * width + x) * 4;
            Vector3 color = Vector3.Zero;
            if (sx >= -0.001f && sx <= width - 1 + 0.001f && sy >= -0.001f && sy <= height - 1 + 0.001f)
            {
                color = Pixel(source, width, height, sx, sy);
                color = (color - new Vector3(0.5f)) * look.Contrast + new Vector3(0.5f + look.Brightness);
                color = Vector3.Lerp(new Vector3(Vector3.Dot(color, Rec709)), color, look.Saturation) * gain;
                if (lut is not null && look.LutStrength > 0)
                    color = Vector3.Lerp(color, lut.Sample(color), look.LutStrength);
            }
            color = Vector3.Clamp(color, Vector3.Zero, Vector3.One) * 255;
            destination[index] = (byte)MathF.Round(color.Z);
            destination[index + 1] = (byte)MathF.Round(color.Y);
            destination[index + 2] = (byte)MathF.Round(color.X);
            destination[index + 3] = 255;
        }
        return shift;
    }

    private static bool In(float value, float min, float max) => float.IsFinite(value) && value >= min && value <= max;

    private static Vector3 Pixel(ReadOnlySpan<byte> image, int width, int height, float x, float y)
    {
        x = Math.Clamp(x, 0, width - 1);
        y = Math.Clamp(y, 0, height - 1);
        int left = (int)x, top = (int)y;
        int right = Math.Min(left + 1, width - 1), bottom = Math.Min(top + 1, height - 1);
        Vector3 first = Vector3.Lerp(Rgb(image, (top * width + left) * 4), Rgb(image, (top * width + right) * 4), x - left);
        Vector3 last = Vector3.Lerp(Rgb(image, (bottom * width + left) * 4), Rgb(image, (bottom * width + right) * 4), x - left);
        return Vector3.Lerp(first, last, y - top);
    }

    private static Vector3 Rgb(ReadOnlySpan<byte> image, int index) =>
        new Vector3(image[index + 2], image[index + 1], image[index]) / 255;
}

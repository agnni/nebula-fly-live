using System.Globalization;
using System.Numerics;

namespace NebulaRelay.StrategicAv;

internal sealed class CubeLut
{
    private readonly Vector3[] data;
    private readonly Vector3 minimum, range;
    private readonly int size;

    private CubeLut(int size, Vector3[] data, Vector3 minimum, Vector3 range)
    {
        this.size = size;
        this.data = data;
        this.minimum = minimum;
        this.range = range;
    }

    public static CubeLut Read(string path)
    {
        CleanEdition.RequireImageLabs();
        const int MaxSide = 65;
        if (new FileInfo(path).Length > 20L << 20) throw new InvalidDataException("LUT file exceeds 20 MiB.");
        Vector3[]? data = null;
        Vector3 minimum = Vector3.Zero, maximum = Vector3.One;
        int index = 0, size = 0;
        var directives = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Split('#', 2)[0].Trim();
            if (line.Length == 0 || line.StartsWith("TITLE ", StringComparison.Ordinal)) continue;
            string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            string key = fields[0];
            if (key is "LUT_3D_SIZE" or "DOMAIN_MIN" or "DOMAIN_MAX")
            {
                if (index != 0 || !directives.Add(key)) throw new InvalidDataException($"Repeated or misplaced {key}.");
                if (key == "LUT_3D_SIZE")
                {
                    if (fields.Length != 2 || !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture,
                            out size) || size is < 2 or > MaxSide)
                        throw new InvalidDataException("Invalid LUT_3D_SIZE.");
                    data = new Vector3[checked(size * size * size)];
                }
                else if (key == "DOMAIN_MIN") minimum = ReadTriplet(fields.AsSpan(1));
                else maximum = ReadTriplet(fields.AsSpan(1));
                continue;
            }
            if (data is null || index >= data.Length) throw new InvalidDataException("Unexpected LUT row.");
            data[index++] = ReadTriplet(fields);
        }
        if (data is null || index != data.Length || maximum.X <= minimum.X || maximum.Y <= minimum.Y || maximum.Z <= minimum.Z)
            throw new InvalidDataException("Incomplete LUT or invalid input domain.");
        return new CubeLut(size, data, minimum, maximum - minimum);
    }

    private static Vector3 ReadTriplet(ReadOnlySpan<string> fields)
    {
        if (fields.Length != 3) throw new InvalidDataException("Expected three finite numbers in LUT row.");
        return new Vector3(Parse(fields[0]), Parse(fields[1]), Parse(fields[2]));

        static float Parse(string value) =>
            float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float result) &&
            float.IsFinite(result) && Math.Abs(result) <= 64 ? result
                : throw new InvalidDataException("LUT value outside supported finite range.");
    }

    internal int Side => size;
    internal ReadOnlySpan<Vector3> Entries => data;
    internal Vector3 DomainMinimum => minimum;
    internal Vector3 DomainRange => range;

    public Vector3 Sample(Vector3 color)
    {
        Vector3 pos = Vector3.Clamp((color - minimum) / range, Vector3.Zero, Vector3.One) * (size - 1);
        int r = Math.Min(size - 2, (int)pos.X), g = Math.Min(size - 2, (int)pos.Y), b = Math.Min(size - 2, (int)pos.Z);
        int slot = r + size * (g + size * b), plane = size * size;
        float x = pos.X - r, y = pos.Y - g, z = pos.Z - b;
        Vector3 near = Vector3.Lerp(Vector3.Lerp(data[slot], data[slot + 1], x),
            Vector3.Lerp(data[slot + size], data[slot + size + 1], x), y);
        int far = slot + plane;
        return Vector3.Lerp(near, Vector3.Lerp(Vector3.Lerp(data[far], data[far + 1], x),
            Vector3.Lerp(data[far + size], data[far + size + 1], x), y), z);
    }
}

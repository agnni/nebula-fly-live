using System.Numerics;

namespace NebulaRelay.StrategicAv;

// Small causal translation-only control. No lookahead, no camera/IMU metadata.
internal sealed class InstantMotion
{
    private const int Columns = 48, Rows = 36, Search = 3;
    private byte[] prior = new byte[Columns * Rows], current = new byte[Columns * Rows];
    private Vector2 position, smoothed;
    private long generation = -1;
    private int previousWidth, previousHeight;
    private bool initialized;

    public void Reset()
    {
        initialized = false;
        position = smoothed = Vector2.Zero;
    }

    public Vector2 Track(ReadOnlySpan<byte> bgra, int width, int height, long epoch)
    {
        CleanEdition.RequireImageLabs();
        if (generation != epoch || previousWidth != width || previousHeight != height)
        {
            generation = epoch;
            previousWidth = width;
            previousHeight = height;
            Reset();
        }
        for (int y = 0; y < Rows; y++)
        for (int x = 0; x < Columns; x++)
        {
            int index = (y * height / Rows * width + x * width / Columns) * 4;
            current[y * Columns + x] = (byte)((19 * bgra[index] + 183 * bgra[index + 1] + 54 * bgra[index + 2]) >> 8);
        }
        Vector2 shift = Vector2.Zero;
        if (initialized)
        {
            int best = int.MaxValue, second = int.MaxValue;
            for (int y = -Search; y <= Search; y++)
            for (int x = -Search; x <= Search; x++)
            {
                int error = Error(x, y);
                if (error < best)
                {
                    second = best;
                    best = error;
                    shift = new Vector2(x, y);
                }
                else second = Math.Min(second, error);
            }
            int sampled = (Columns - 2 * Search) * (Rows - 2 * Search);
            if (best > 24 * sampled || second - best < 2 * sampled ||
                Math.Abs(shift.X) == Search || Math.Abs(shift.Y) == Search)
            {
                position = smoothed = Vector2.Zero;
                shift = Vector2.Zero;
            }
            else
            {
                position += new Vector2(shift.X / Columns, shift.Y / Rows);
                smoothed = Vector2.Lerp(smoothed, position, 0.22f);
                shift = Vector2.Clamp(position - smoothed, new Vector2(-0.04f), new Vector2(0.04f));
            }
        }
        (prior, current) = (current, prior);
        initialized = true;
        return shift;
    }

    private int Error(int dx, int dy)
    {
        int sum = 0;
        for (int y = Search; y < Rows - Search; y++)
        for (int x = Search; x < Columns - Search; x++)
            sum += Math.Abs(prior[y * Columns + x] - current[(y + dy) * Columns + x + dx]);
        return sum;
    }
}

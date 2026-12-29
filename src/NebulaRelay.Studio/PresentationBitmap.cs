using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace NebulaRelay.Studio;

internal enum PresentationCopy { Original, Lock, Try0, Try1, Try2 }
internal enum PresentationSchedule { Rendering, Coalesced }
internal enum CopyOutcome { Committed, Busy, Expired }

internal readonly record struct SurfaceCopy(CopyOutcome Outcome, double TotalMs, double AcquireMs,
    double TransferMs, double DirtyMs, double UnlockMs);

internal static class PresentationBitmap
{
    public static SurfaceCopy Copy(WriteableBitmap target, byte[] pixels, int stride, PresentationCopy route,
        TimeSpan remaining, Func<Duration, bool>? acquireForTest = null)
    {
        long start = Stopwatch.GetTimestamp();
        if (remaining <= TimeSpan.Zero) return new(CopyOutcome.Expired, 0, 0, 0, 0, 0);
        var area = new Int32Rect(0, 0, target.PixelWidth, target.PixelHeight);
        if (route == PresentationCopy.Original)
        {
            target.WritePixels(area, pixels, stride, 0);
            return new(CopyOutcome.Committed, Since(start), 0, 0, 0, 0);
        }

        if (route == PresentationCopy.Lock) target.Lock();
        else
        {
            var wait = new Duration(TimeSpan.FromMilliseconds((int)route - (int)PresentationCopy.Try0));
            bool entered = acquireForTest is null ? target.TryLock(wait) : acquireForTest(wait);
            if (!entered)
            {
                double elapsed = Since(start);
                return new(CopyOutcome.Busy, elapsed, elapsed, 0, 0, 0);
            }
        }
        double acquire = Since(start);
        double transfer = 0, dirty = 0, unlock;
        CopyOutcome outcome = CopyOutcome.Expired;
        try
        {
            if (Stopwatch.GetElapsedTime(start) < remaining)
            {
                long phase = Stopwatch.GetTimestamp();
                int targetStride = target.BackBufferStride;
                if (targetStride == stride)
                    Marshal.Copy(pixels, 0, target.BackBuffer, checked(stride * area.Height));
                else
                    for (int row = 0; row < area.Height; row++)
                        Marshal.Copy(pixels, row * stride, target.BackBuffer + row * targetStride, area.Width * 4);
                transfer = Since(phase);
                if (Stopwatch.GetElapsedTime(start) < remaining)
                {
                    phase = Stopwatch.GetTimestamp();
                    target.AddDirtyRect(area);
                    dirty = Since(phase);
                    outcome = CopyOutcome.Committed;
                }
            }
        }
        finally
        {
            long phase = Stopwatch.GetTimestamp();
            target.Unlock();
            unlock = Since(phase);
        }
        return new(outcome, Since(start), acquire, transfer, dirty, unlock);
    }

    private static double Since(long started) => Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}

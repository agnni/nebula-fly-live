using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Media;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private readonly bool freezeProbe = Environment.GetEnvironmentVariable("NEBULA_FREEZE_WPF_PROBE") == "1";
    private long freezeRenders, freezeDistinct, freezeEmpty, freezeCopies, freezeVisible, freezeActive;
    private long freezeFirst, freezeLast;
    private TimeSpan? freezeCompositorTime;
    private double freezeCopySum, freezeCopyMax, freezeCopyAgeSum, freezeRenderGapMax;

    private void FreezeRender(EventArgs args)
    {
        long now = Stopwatch.GetTimestamp();
        if (freezeRenders++ == 0) freezeFirst = now;
        else freezeRenderGapMax = Math.Max(freezeRenderGapMax, Stopwatch.GetElapsedTime(freezeLast, now).TotalMilliseconds);
        freezeLast = now;
        if (args is RenderingEventArgs e && freezeCompositorTime != e.RenderingTime)
        {
            freezeDistinct++;
            freezeCompositorTime = e.RenderingTime;
        }
        if (IsVisible && WindowState != System.Windows.WindowState.Minimized) freezeVisible++;
        if (IsActive) freezeActive++;
    }

    private void FreezeCopy(long started, TimeSpan age)
    {
        var milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        freezeCopies++;
        freezeCopySum += milliseconds;
        freezeCopyMax = Math.Max(freezeCopyMax, milliseconds);
        freezeCopyAgeSum += age.TotalMilliseconds;
    }

    private void SaveFreezeProbe(string output)
    {
        if (!freezeProbe) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        File.WriteAllText(Path.Combine(output, "WPF-PROBE.json"), JsonSerializer.Serialize(new
        {
            RenderCallbacks = freezeRenders, DistinctRenderTimes = freezeDistinct, EmptyMailbox = freezeEmpty,
            BitmapCopies = freezeCopies, NonMinimizedVisible = freezeVisible, Active = freezeActive,
            RenderSpanSeconds = freezeRenders > 1 ? Stopwatch.GetElapsedTime(freezeFirst, freezeLast).TotalSeconds : 0,
            MaxRenderGapMs = freezeRenderGapMax, MaxWritePixelsMs = freezeCopyMax,
            MeanWritePixelsMs = freezeCopies == 0 ? 0 : freezeCopySum / freezeCopies,
            MeanDecodedFrameAgeMs = freezeCopies == 0 ? 0 : freezeCopyAgeSum / freezeCopies,
            WpfRenderTier = RenderCapability.Tier >> 16, DpiScale = dpi.DpiScaleX,
            ShowActivated, ShowInTaskbar
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}

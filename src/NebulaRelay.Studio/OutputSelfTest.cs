using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NebulaRelay.Output;

namespace NebulaRelay.Studio;

internal static class OutputSelfTest
{
    public static void Run()
    {
        VerifyTopology();
        VerifyOwnership();
        VerifySafety();
        VerifyProgramProtection();
        VerifyPatterns();
        Console.WriteLine("PASS Output Manager simulated topology, bounds and DPI, identity changes, lock, freshness, ownership and WPF patterns");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void VerifyTopology()
    {
        using var output = new OutputController<Lease>();
        var primary = SimulatedDisplays.Primary;
        var secondary = SimulatedDisplays.Secondary;
        output.UpdateDisplays([]);
        Require(!output.Select(secondary.Id) && !output.Start(), "Empty topology armed output");
        output.UpdateDisplays([primary]);
        Require(!output.Select(primary.Id) && !output.Start(), "Operator primary armed output");
        output.UpdateDisplays([primary, secondary with { OperatorDisplay = true }]);
        Require(!output.Select(secondary.Id), "Secondary used by Studio armed output");
        output.UpdateDisplays([primary, secondary, secondary with { Name = "Duplicate" }]);
        Require(!output.Select(secondary.Id), "Ambiguous identity armed output");
        output.UpdateDisplays([primary, secondary]);
        Require(!output.Start() && output.Select(secondary.Id) && output.Start(), "Explicit selection required");
        Require(output.Active?.Bounds is { X: -1920, Y: -120 } && output.Active.DpiX == 144 &&
            output.Displays[0].DpiX == 96 && output.Active.RefreshHz == 59.94, "Mixed DPI, coordinates or refresh lost");
        output.UpdateDisplays([primary, secondary]);
        Require(output.Active is not null, "Equivalent snapshot disarmed output");
        output.UpdateDisplays([primary, secondary with { DpiX = 120 }]);
        Require(output.Active is null && output.Selected is null, "Changed mode did not disarm");
        output.UpdateDisplays([primary, secondary with { Id = "new" }]);
        Require(!output.Start() && !output.Select(secondary.Id) && output.Select("new") && output.Start(), "Incorrect rearm after identity change");
        output.UpdateDisplays([primary]);
        Require(output.Active is null && output.Selected is null && output.LastStop == OutputStop.DestinationLost, "Monitor disappearance");
    }

    private static void VerifyOwnership()
    {
        using var output = Start();
        var now = TimeSpan.FromSeconds(10);
        var a = new Lease();
        var b = new Lease();
        var late = new Lease();
        output.Publish(a, new(1, 1, 1), now, now);
        output.Publish(b, new(1, 1, 2), now, now);
        output.Publish(late, new(1, 1, 1), now, now);
        Require(a.Releases == 1 && b.Releases == 0 && late.Releases == 1 && output.Replaced == 1 && output.Depth == 1,
            "Slow consumer did not keep only latest or late payload leaked");
        using (var frame = output.Take(now)) Require(ReferenceEquals(frame, b), "Latest frame not delivered");
        Require(b.Releases == 1 && output.Depth == 0, "Consumer ownership not transferred");
        var oldDecoder = new Lease();
        var newDecoder = new Lease();
        var newSession = new Lease();
        var lateSession = new Lease();
        output.Publish(oldDecoder, new(1, 1, 3), now, now);
        output.Publish(newDecoder, new(1, 2, 1), now, now);
        output.Publish(newSession, new(2, 1, 1), now, now);
        output.Publish(lateSession, new(1, 3, 50), now, now);
        Require(oldDecoder.Releases == 1 && newDecoder.Releases == 1 && newSession.Releases == 0 && lateSession.Releases == 1,
            "Decoder/session change retained older frames");
        output.Stop(OutputStop.Fault);
        Require(newSession.Releases == 1 && output.Depth == 0 && output.LastStop == OutputStop.Fault, "Fault did not release pending frame");
    }

    private static void VerifySafety()
    {
        using var output = Start();
        var now = TimeSpan.FromSeconds(10);
        Require(output.EffectiveMode(now) == OutputMode.Black, "Initial safety black");
        Require(output.Configure(OutputFeed.Program, OutputFallback.Standby), "Fallback preference");
        var picture = new Lease();
        output.Publish(picture, new(1, 1, 1), now, now);
        Require(output.EffectiveMode(now) == OutputMode.Live, "Fresh frame failed");
        Require(output.EffectiveMode(now + TimeSpan.FromMilliseconds(999)) == OutputMode.Live, "Safety too early");
        var expired = now + TimeSpan.FromSeconds(1);
        Require(output.EffectiveMode(expired) == OutputMode.Standby && output.Take(expired) is null && picture.Releases == 1,
            "Old picture not invalidated at deadline");
        var repeatedScene = new Lease();
        output.Publish(repeatedScene, new(1, 1, 2), expired, expired);
        Require(output.EffectiveMode(expired) == OutputMode.Live, "New frame of static scene treated as loss");
        foreach (var mode in new[] { OutputMode.Black, OutputMode.Standby, OutputMode.Bars, OutputMode.Grid })
            Require(output.SetMode(mode) && output.EffectiveMode(expired) == mode, "Manual mode not respected");
        output.SetLock(true);
        Require(!output.SetMode(OutputMode.Live) && !output.Configure(OutputFeed.Source, OutputFallback.Black) &&
            !output.Select("sim-main") && repeatedScene.Releases == 1, "Lock or release safety failed");
        output.Stop();
        Require(!output.Locked && output.Active is null, "Locked output did not stop");
    }

    private static void VerifyProgramProtection()
    {
        using var output = Start();
        var now = TimeSpan.FromSeconds(1);
        var before = new Lease();
        var rejected = new Lease();
        Require(output.Configure(OutputFeed.Program, OutputFallback.Standby), "Program standby setup");
        output.Publish(before, new(1, 1, 1), now, now);
        output.SetLock(true);
        Require(output.SetProgramProtection(true), "Program protection applies under Output Lock");
        output.Publish(rejected, new(2, 1, 1), now, now);
        Require(output.Active is not null && output.Locked && output.Mode == OutputMode.Live &&
            output.EffectiveMode(now) == OutputMode.Standby && output.Take(now) is null &&
            before.Releases == 1 && rejected.Releases == 1, "Protection keeps the window, flushes video and blocks fresh input");
        output.SetLock(false);
        Require(output.SetMode(OutputMode.Black) && output.SetProgramProtection(false) && output.EffectiveMode(now) == OutputMode.Black,
            "Clearing protection preserves manually selected Black");
        Require(output.Configure(OutputFeed.Source, OutputFallback.Black) && output.SetMode(OutputMode.Live) &&
            output.SetProgramProtection(true), "Source routing is independent");
        using var source = new Lease();
        output.Publish(source, new(2, 1, 2), now, now);
        Require(output.EffectiveMode(now) == OutputMode.Live && ReferenceEquals(output.Take(now), source), "Protected Program does not block Source");
    }

    private static void VerifyPatterns()
    {
        var surface = new SafetyVisual();
        var bounds = new Rect(0, 0, 140, 100);
        surface.Measure(bounds.Size);
        surface.Arrange(bounds);
        foreach (var mode in new[] { OutputMode.Black, OutputMode.Standby, OutputMode.Bars, OutputMode.Grid })
        {
            surface.Change(mode);
            surface.UpdateLayout();
            var raster = new RenderTargetBitmap(140, 100, 96, 96, PixelFormats.Pbgra32);
            raster.Render(surface);
            var pixels = new byte[140 * 100 * 4];
            raster.CopyPixels(pixels, 140 * 4, 0);
            var light = pixels.Where((_, i) => i % 4 != 3).Count(value => value != 0);
            Require(mode == OutputMode.Black ? light == 0 : light > 0, $"WPF pattern {mode}");
        }
    }

    private static OutputController<Lease> Start()
    {
        var output = new OutputController<Lease>();
        output.UpdateDisplays([SimulatedDisplays.Primary, SimulatedDisplays.Secondary]);
        Require(output.Select(SimulatedDisplays.Secondary.Id) && output.Start(), "Fixture arming");
        return output;
    }

    private sealed class Lease : IDisposable
    {
        public int Releases { get; private set; }
        public void Dispose() => Releases++;
    }
}

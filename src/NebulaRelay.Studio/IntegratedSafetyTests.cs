using NebulaRelay.Output;

namespace NebulaRelay.Studio;

internal static class IntegratedSafetyTests
{
    internal static void Run()
    {
        var signal = new SignalFreshness();
        signal.Begin();
        signal.ProtectProgram(OutputMode.Black);
        var now = TimeSpan.FromMilliseconds(50);
        Require(!signal.Resume(now, true), "RX without VCL does not release Program");
        signal.Presented(new(1, 1, 1), now);
        Require(!signal.Accepts(new(1, 1, 1), now, now, true), "Repeated sequence rejected");
        Require(signal.ConfirmCamera(now) && !signal.Resume(now, true), "Camera alone cannot resume");
        var expired = now + SignalFreshness.ExpireAfter;
        Require(signal.HasExpired(expired) && !signal.Resume(expired, true), "Dispatcher delay protects Program");
        signal.Invalidate(expired, true);
        Require(!signal.CameraReady(expired), "Presentation expiry invalidates camera");
        signal.Invalidate(expired, retirement: new(1, 1, 1));
        Require(!signal.Accepts(new(1, 1, 2), expired, expired, true) && !signal.Resume(expired, true),
            "Retired frame and old confirmation cannot resume");
        for (int sequence = 2; sequence <= 4; sequence++)
        {
            var time = expired + TimeSpan.FromMilliseconds(40 * sequence);
            Require(signal.Accepts(new(1, 2, sequence), time, time, true), "Current generation fresh frame");
            signal.Presented(new(1, 2, sequence), time);
            now = time;
        }
        Require(signal.ProgramHeld && !signal.Resume(now, true), "No automatic resume after new access");
        Require(signal.ConfirmCamera(now) && signal.ProgramHeld && signal.Resume(now, true), "Explicit resume");
        signal.ProtectProgram(OutputMode.Black);
        Require(signal.ProgramHeld && !signal.CameraReady(now), "Manual protection relatches");
        signal.Invalidate(now, retirement: new(1, 2, 4));
        Require(!signal.Accepts(new(1, 2, 5), now, now, true) && signal.ProgramHeld, "Cancellation fences publication");
        Console.WriteLine("PASS D: controlled clock, RX-only, repeated and stale frames, Dispatcher expiry, raster change, camera latch, explicit Resume, cancellation");
    }

    private static void Require(bool value, string detail)
    {
        if (!value) throw new InvalidOperationException(detail);
    }
}

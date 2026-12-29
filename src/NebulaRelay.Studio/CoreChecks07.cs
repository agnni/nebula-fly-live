using System.Text.Json;
using NebulaRelay.Receiver;
using static NebulaRelay.Receiver.RecoveryWindow07;

namespace NebulaRelay.Studio;

internal static class CoreChecks07
{
    internal static int Run()
    {
        var results = new List<object>();
        void Check(string test, bool pass)
        {
            if (!pass) throw new InvalidOperationException(test);
            results.Add(new { Test = test, Pass = true });
        }
        static TimeSpan T(double seconds) => TimeSpan.FromSeconds(seconds);
        foreach (int pause in new[] { 15, 35, 60, 120, 300, 600 })
        {
            TimeSpan now = T(100 + pause);
            bool keep = CanRetain(now, T(100), T(100), linked: true);
            Check($"healthy reception has no age limit, {pause} s", Decide(now, T(0), now - T(.01),
                now - T(.01), now - T(.01), true, true, 0, false, false) == RecoveryWindow07.Action.Wait);
            Check($"DPB bounded, {pause} s", keep == (pause == 15));
            var supervisor = new ConnectionSupervisor07();
            supervisor.Finished(supervisor.Revision, T(100), false, true);
            Check($"intent across {pause} s and link loss", !supervisor.Ready(now, true, false, true) && supervisor.Ready(now, true, true, true));
        }
        Check("operator cancellation survives elapsed backoff", !new ConnectionSupervisor07().Ready(T(600), false, true, true));
        Check("unsettled owner excludes a returned device", !new ConnectionSupervisor07().Ready(T(600), true, true, false));
        Check("confirmed identity held at the old deadline", Decide(T(110), T(100), null, null, null, false, true, 1, false, false) == RecoveryWindow07.Action.Wait);
        Check("confirmed deadline exact", Decide(T(115), T(100), null, null, null, false, true, 1, false, false) == RecoveryWindow07.Action.Renew);
        Check("RX wins at the confirmed deadline", Decide(T(115), T(100), null, null, null, false, true, 1, true, false) == RecoveryWindow07.Action.Wait);
        Check("unusable sustained video is bounded", Decide(T(135), T(100), T(134.9), T(134.9), null, false, true, 0, false, false) == RecoveryWindow07.Action.Restart);
        Check("no renewal after budget while retaining", Decide(T(126), T(110), null, T(100), T(100), true, false, 2, false, false) == RecoveryWindow07.Action.Wait);
        Check("expire references at the exact boundary", Decide(T(135), T(110), null, T(100), T(100), true, false, 2, false, false) == RecoveryWindow07.Action.RetireReferences);
        Check("exhaustion can reopen transport after retirement", Decide(T(135), T(110), null, null, null, false, false, 2, false, false) == RecoveryWindow07.Action.Restart);
        var lab = TimeSpan.FromSeconds(120);
        foreach (int seconds in new[] { 15, 35, 60, 120, 300, 600 })
        {
            Check("extended offline boundary " + seconds, CanRetain(T(100 + seconds), T(100), T(100), true, lab) == (seconds < 120));
        }
        var labEnd = RetainedDeadline(T(112), T(100), T(100), true, TimeSpan.Zero, lab);
        Check("logical renewal cannot extend the laboratory lease", labEnd == T(220) && RetainedDeadline(T(160), T(160), T(160), true, labEnd, lab) == labEnd);
        Check("evaluate compatible input within the retained lease", Decide(T(160), T(120), T(159.9), T(100), T(100), true, true, 2, false, false, lab) == RecoveryWindow07.Action.Wait);
        foreach (int pause in new[] { 5, 15, 30, 45, 60, 120, 300 })
        {
            var now = T(100 + pause);
            Check($"strict retention at {pause}", CanRetain(now, T(100), T(100), true) == (pause < 35));
            Check($"eligible extended retention at {pause}", CanRetain(now, T(100), T(100), true, lab) == (pause < 120));
            Check($"incompatible context excluded at {pause}", !CanRetain(now, T(100), T(100), false, lab));
        }
        var burst = new ConnectionSupervisor07();
        foreach (double seconds in new[] { 0, .5, 1.5, 3.5 })
        {
            Check("bounded burst admits ready attempt", burst.Ready(T(seconds), true, true, true));
            burst.Finished(burst.Revision, T(seconds), false, true);
        }
        Check("four failures pause a still-active intent", burst.PausedAfterBurst &&
            !burst.Ready(T(33.499), true, true, true) && burst.Ready(T(33.5), true, true, true));
        burst.CompleteReplay();
        Check("finite replay never auto-loops", !burst.Ready(T(600), true, true, true));
        burst.Reset();
        Check("explicit new intent restores replay", burst.Ready(T(600), true, true, true));
        Check("bench evidence cap exceeds the cold scenario observation window", BatteryBenchLimits.FieldEvidenceSeconds == 360 &&
            BatteryBenchLimits.FieldWireBytes == (768L << 20) && BatteryBenchLimits.FieldAnnexBytes == (1536L << 20));
        Check("physical retention remains unchanged", RecoveryWindow07.Retention == TimeSpan.FromSeconds(35));
        var deadline = RetainedDeadline(T(102), T(100), T(100.05), true, TimeSpan.Zero);
        Check("first retained lease anchors to last VCL", deadline == T(135));
        Check("second renewal does not extend its retained lease",
            RetainedDeadline(T(112), T(110), T(100.05), true, deadline) == deadline);
        Check("pending candidate cannot publish past old reference deadline",
            !RetentionExpired(T(134.999), deadline) && RetentionExpired(T(135), deadline));
        Check("expired lease cannot be granted on late VCL",
            RetainedDeadline(T(135), T(134.999), T(134.999), true, deadline) == TimeSpan.Zero);
        Check("reference lease requires linked clean context",
            RetainedDeadline(T(112), T(110), T(100.05), false, deadline) == TimeSpan.Zero);
        foreach (int pause in new[] { 60, 180, 600 })
        {
            var link = new ConnectionSupervisor07();
            long prior = link.Revision;
            link.Reset();
            link.Finished(prior, T(pause), false, true);
            Check($"intent survives {pause} s without retaining retired decoder",
                !link.Ready(T(pause), true, false, true) && !link.Ready(T(pause), true, true, false) &&
                link.Ready(T(pause), true, true, true) && !CanRetain(T(pause), T(1), T(1), true));
        }
        var retry = new ConnectionSupervisor07();
        retry.Finished(retry.Revision, T(100), false, true);
        Check("backoff enforces half second before first retry", !retry.Ready(T(100.499), true, true, true) && retry.Ready(T(100.5), true, true, true));
        long stale = retry.Revision;
        retry.Reset();
        retry.Finished(stale, T(200), false, true);
        Check("old completion cannot defer a new intent", retry.Ready(T(100), true, true, true));
        Check("cancel and Standby block transport", !retry.Ready(T(400), false, true, true));
        Check("no start before the previous owner settles", !retry.Ready(T(400), true, true, false));
        Console.WriteLine(JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }
}

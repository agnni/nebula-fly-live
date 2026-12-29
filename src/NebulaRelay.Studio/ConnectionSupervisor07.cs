namespace NebulaRelay.Studio;

/// <summary>Coordinates eligibility only. StudioSession remains the single owner of starts and closes.</summary>
internal sealed class ConnectionSupervisor07
{
    private long revision;
    private int failures;
    private TimeSpan next;
    private const int BurstLimit = 4;
    private int burst;
    internal bool PausedAfterBurst { get; private set; }
    internal bool ReplayComplete { get; private set; }

    internal void CompleteReplay() => ReplayComplete = true;
    internal bool Ready(TimeSpan now, bool intent, bool link, bool settled) => intent && link && settled && !ReplayComplete && now >= next;
    internal long Revision => revision;
    internal bool Cooling => failures >= 3;

    internal void Reset()
    {
        revision++;
        failures = burst = 0;
        ReplayComplete = PausedAfterBurst = false;
        next = TimeSpan.Zero;
    }

    internal void Finished(long ticket, TimeSpan now, bool presented, bool intent)
    {
        if (ticket != revision || !intent) return;
        burst = presented ? 0 : burst + 1;
        failures = presented ? 0 : Math.Min(failures + 1, 7);
        int delay = Math.Min(8000, 250 << failures);
        PausedAfterBurst = burst == BurstLimit;
        if (PausedAfterBurst)
        {
            burst = 0;
            delay = 30_000;
        }
        next = now + TimeSpan.FromMilliseconds(delay);
    }
}

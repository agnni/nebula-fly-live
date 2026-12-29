namespace NebulaRelay.Studio;

internal readonly record struct DiagnosticWindow(TimeSpan Start, TimeSpan End, long FirstBytes, long SecondBytes)
{
    internal double FirstMbPerSecond => FirstBytes * 8e-6 / (End - Start).TotalSeconds;
    internal double SecondMbPerSecond => SecondBytes * 8e-6 / (End - Start).TotalSeconds;
}

// The two counters share a snapshot, a baseline and a time span.
internal sealed class DiagnosticWindowSampler
{
    private TimeSpan? start;
    private long first, second;
    internal DiagnosticWindow? Current { get; private set; }

    internal DiagnosticWindow? Sample(TimeSpan now, long firstBytes, long secondBytes, bool recent)
    {
        if (!recent) { Reset(); return null; }
        DiagnosticWindow? update = null;
        if (start is { } previous)
        {
            if (now - previous < TimeSpan.FromSeconds(1)) return null;
            Current = update = new DiagnosticWindow(previous, now, firstBytes - first, secondBytes - second);
        }
        (start, first, second) = (now, firstBytes, secondBytes);
        return update;
    }

    internal void Reset() => (start, Current) = (null, null);
}

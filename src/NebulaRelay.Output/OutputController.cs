namespace NebulaRelay.Output;

public enum OutputFeed { Source, Program }
public enum OutputMode { Live, Black, Standby, Bars, Grid }
public enum OutputFallback { Black, Standby }
public enum OutputStop { Idle, Operator, DestinationLost, Fault }

public readonly record struct PixelBounds(int X, int Y, int Width, int Height);
public sealed record OutputDisplay(string Id, string Name, bool Primary, bool Available,
    PixelBounds Bounds, int SignalWidth, int SignalHeight, double? RefreshHz, uint? DpiX, uint? DpiY)
{
    public bool OperatorDisplay { get; init; }
    public bool Eligible => Available && !Primary && !OperatorDisplay && Bounds.Width > 0 && Bounds.Height > 0;
}

public interface IDisplayTopology
{
    IReadOnlyList<OutputDisplay> Read();
}

public sealed record OutputPreferences(string? LastDisplayId = null, OutputFeed Feed = OutputFeed.Program,
    OutputFallback Fallback = OutputFallback.Black)
{
    public OutputPreferences Normalize() => new(LastDisplayId is { Length: > 0 and <= 1024 } ? LastDisplayId : null,
        Enum.IsDefined(Feed) ? Feed : OutputFeed.Program, Enum.IsDefined(Fallback) ? Fallback : OutputFallback.Black);
}

public readonly record struct OutputFrameId(long Session, long Decoder, long Sequence)
{
    public int CompareTo(OutputFrameId other) =>
        (Session, Decoder, Sequence).CompareTo((other.Session, other.Decoder, other.Sequence));
}

/// <summary>Control and latest-frame slot, serialized by the consuming scheduler. Publish always takes ownership.</summary>
public sealed class OutputController<T> : IDisposable where T : class, IDisposable
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(1);
    private IReadOnlyList<OutputDisplay> displays = [];
    private T? pending;
    private OutputFrameId? last;
    private TimeSpan? latestAt;
    private OutputMode? manualProgramPattern;
    public IReadOnlyList<OutputDisplay> Displays => displays;
    public OutputDisplay? Selected { get; private set; }
    public OutputDisplay? Active { get; private set; }
    public bool Locked { get; private set; }
    public OutputFeed Feed { get; private set; } = OutputFeed.Program;
    public OutputFallback Fallback { get; private set; }
    public bool ProgramProtected { get; private set; }
    public bool BlocksFeed => Feed == OutputFeed.Program && ProgramProtected;
    public OutputMode Mode { get; private set; }
    public OutputStop LastStop { get; private set; }
    public long Replaced { get; private set; }
    public long Rejected { get; private set; }
    public long ReleasedPending { get; private set; }
    public int Depth => pending is null ? 0 : 1;

    public void UpdateDisplays(IReadOnlyList<OutputDisplay> snapshot)
    {
        if (displays.SequenceEqual(snapshot)) return;
        displays = snapshot.ToArray();
        if (Active is { } current && Find(current.Id) != current)
        {
            Stop(OutputStop.DestinationLost);
            Selected = null;
        }
        else if (Selected is { } selected && Find(selected.Id) != selected)
            Selected = null;
    }

    private OutputDisplay? Find(string id)
    {
        var matches = displays.Where(d => d.Id == id).Take(2).ToArray();
        return matches is [{ Eligible: true } match] ? match : null;
    }

    public bool Select(string id)
    {
        if (Active is not null || Locked) return false;
        Selected = Find(id);
        return Selected is not null;
    }

    public bool Configure(OutputFeed feed, OutputFallback fallback)
    {
        if (Locked || !Enum.IsDefined(feed) || !Enum.IsDefined(fallback)) return false;
        Feed = feed;
        Fallback = fallback;
        return true;
    }

    public bool Start()
    {
        if (Active is not null || Selected is null || Find(Selected.Id) != Selected) return false;
        Active = Selected;
        LastStop = OutputStop.Idle;
        Mode = OutputMode.Live;
        return true;
    }

    public void SetLock(bool value) => Locked = value && Active is not null;

    public bool SetProgramProtection(bool protect, OutputMode? manualPattern = null)
    {
        if (manualPattern is not (null or OutputMode.Black or OutputMode.Standby or OutputMode.Bars))
            throw new ArgumentOutOfRangeException(nameof(manualPattern));
        if (!protect) manualPattern = null;
        if (ProgramProtected == protect && manualProgramPattern == manualPattern) return false;
        ProgramProtected = protect;
        manualProgramPattern = manualPattern;
        if (Feed == OutputFeed.Program) ResetSignal();
        return true;
    }

    public bool SetMode(OutputMode mode)
    {
        if (Active is null || Locked || !Enum.IsDefined(mode)) return false;
        Mode = mode;
        if (mode != OutputMode.Live) ResetSignal();
        return true;
    }

    public void Stop(OutputStop cause = OutputStop.Operator)
    {
        Active = null;
        Locked = false;
        LastStop = cause;
        ResetSignal();
    }

    public void Publish(T owned, OutputFrameId id, TimeSpan decodedAt, TimeSpan now)
    {
        if (Active is null || Mode != OutputMode.Live || BlocksFeed || (last is { } seen && id.CompareTo(seen) <= 0)
            || decodedAt > now || now - decodedAt >= StaleAfter)
        {
            Rejected++;
            owned.Dispose();
            return;
        }
        if (pending is not null)
        {
            Replaced++;
            pending.Dispose();
        }
        pending = owned;
        latestAt = decodedAt;
        last = id;
    }

    public bool HasSignal(TimeSpan now) => !BlocksFeed && latestAt is { } at && now >= at && now - at < StaleAfter;
    public OutputMode EffectiveMode(TimeSpan now) =>
        BlocksFeed && manualProgramPattern is { } pattern ? pattern :
        Mode != OutputMode.Live || HasSignal(now) ? Mode : Fallback == OutputFallback.Black ? OutputMode.Black : OutputMode.Standby;

    /// <summary>The caller owns the returned frame and releases it after its final pixel read.</summary>
    public T? Take(TimeSpan now)
    {
        if (!HasSignal(now))
        {
            ClearPending();
            return null;
        }
        T? frame = pending;
        pending = null;
        return frame;
    }

    public void ResetSignal()
    {
        ClearPending();
        latestAt = null;
        last = null;
    }

    private void ClearPending()
    {
        if (pending is null) return;
        pending.Dispose();
        pending = null;
        ReleasedPending++;
    }

    public void Dispose() => Stop();
}

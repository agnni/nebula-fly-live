using System.Diagnostics;

namespace NebulaRelay.Receiver;

internal sealed class AdaptiveRetention
{
    internal static readonly TimeSpan MaximumHold = TimeSpan.FromSeconds(35);
    internal static readonly TimeSpan MinimumProbeBudget = TimeSpan.FromSeconds(1);
    internal const int MaxUnits = 16, MaxBytes = 2 << 20, MaxUnitBytes = 256 << 10, MaxNals = 16;
    internal readonly record struct Parameters(int SpsId, byte[] Sps, int PpsId, byte[] Pps);
    internal readonly record struct PendingUnit(byte[] Bytes, long EvidenceId, bool HasPicture, long ObservedAt);
    internal readonly record struct Result(string? Error, PendingUnit[]? Released = null);
    private readonly List<PendingUnit> pending = new(MaxUnits);
    private Parameters parameters;
    private int bytes;
    private bool spsSeen, ppsSeen, pictureSeen;
    private long deadline;
    public bool Used { get; private set; }
    public bool Held { get; private set; }
    public bool Experimental { get; private set; }
    public int PeakUnits { get; private set; }
    public int PeakBytes { get; private set; }
    public long Deadline => deadline;

    public bool Begin(long lastPicture, long now, Parameters linked)
    {
        if (Used || lastPicture <= 0 || Stopwatch.GetElapsedTime(lastPicture, now) >= MaximumHold) return false;
        Used = Held = true;
        parameters = linked;
        deadline = lastPicture + 35L * Stopwatch.Frequency;
        return true;
    }

    public bool Expired(long now) => Held && now >= deadline;

    public Result Add(byte[] unit, long evidenceId, bool hasPicture, long now)
    {
        if (!Held || Expired(now)) return new("retention_expired");
        if (unit.Length is 0 or > MaxUnitBytes || pending.Count >= MaxUnits || unit.Length > MaxBytes - bytes)
            return new("quarantine_limit");
        int nals = 0;
        foreach (var item in H264AnnexB.Enumerate(unit))
        {
            if (++nals > MaxNals) return new("quarantine_nal_limit");
            var nal = unit.AsSpan(item.Offset, item.Length);
            if (item.Type == 7 && H264AnnexB.ReadSps(nal).Id == parameters.SpsId)
            {
                if (!nal.SequenceEqual(parameters.Sps)) return new("linked_parameter_bytes_changed");
                spsSeen = true;
            }
            if (item.Type == 8 && H264AnnexB.ReadPps(nal).Pps == parameters.PpsId)
            {
                if (!nal.SequenceEqual(parameters.Pps)) return new("linked_parameter_bytes_changed");
                ppsSeen = true;
            }
        }
        if (nals == 0) return new("empty_access_unit");
        pending.Add(new(unit, evidenceId, hasPicture, now));
        bytes += unit.Length;
        PeakUnits = Math.Max(PeakUnits, pending.Count);
        PeakBytes = Math.Max(PeakBytes, bytes);
        pictureSeen |= hasPicture;
        if (!spsSeen || !ppsSeen || !pictureSeen) return new(null);
        Held = false;
        Experimental = true;
        var batch = pending.ToArray();
        pending.Clear();
        bytes = 0;
        return new(null, batch);
    }

    public void Retire()
    {
        Held = Experimental = false;
        pending.Clear();
        bytes = 0;
        parameters = default;
    }
}

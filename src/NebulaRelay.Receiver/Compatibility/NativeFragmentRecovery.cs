namespace NebulaRelay.Receiver;

// The Compatibility parser remains the authority for ordinary bytes and all TX.
// A candidate has to survive the bounded sequence look-ahead before it can enter
// the existing Native synchronizer. This also lets an ordinary claim win.
internal sealed class NativeFragmentRecovery(NativeAttemptJournal? journal = null, bool bit80 = false,
    Action<int>? discontinuity = null, Action? fenceOfficial = null)
{
    internal const int ReorderSlots = 16;
    internal const int MaxFragmentCount = 127;
    internal const int MaxPending = 32;
    internal const int MaxClaims = 512;
    internal const int MaxFragmentBytes = 4 * 1024 * 1024;
    internal const int MaxPendingBytes = 8 * 1024 * 1024;
    internal static readonly TimeSpan Retention = TimeSpan.FromMilliseconds(750);
    private const int SequenceSlots = 8192;

    private sealed class Candidate(int count, TimeSpan started)
    {
        public int Count { get; } = count;
        public TimeSpan Started { get; } = started;
        public bool Rejected;
        public bool Complete;
        public ushort Tail;
    }

    private readonly FragmentReassembler assembler = new(new()
    {
        EnableControlledBit40 = !bit80, EnableControlledBit80 = bit80, MaximumGroups = MaxClaims,
        MaximumBufferedBytes = MaxFragmentBytes, GroupLifetime = Retention
    });
    private readonly Dictionary<long, Candidate> candidates = [];
    private readonly HashSet<(long Start, int Count)> ordinary = [];
    private readonly List<(byte[] Bytes, Candidate? Group, long Start, int Count, TimeSpan Completed)> pending = [];
    private long? high;
    private long lastCompletionEnd = long.MinValue;
    private long lastReleasedEnd = long.MinValue;
    private readonly SortedSet<long>? broken = bit80 ? [] : null;
    private int pendingBytes;
    private TimeSpan nextMaintenance;
    private bool disabled;
    private bool delayStream;
    internal TimeSpan? LastVideoAt { get; private set; }
    public int PendingBytes => pendingBytes + assembler.BufferedBytes;
    public int PendingCount => pending.Count;

    public void Accept(LiveViewPacket packet, byte[]? official, TimeSpan time, List<byte[]> ready)
    {
        if (disabled || packet.Kind != PacketKind.Video || packet.FragmentCount == 0)
        {
            if (bit80) Tick(time, ready);
            if (official is not null) Emit(official, long.MaxValue, 0, ready);
            return;
        }

        int raw = packet.FragmentIndex, count = packet.FragmentCount;
        int offset = bit80 ? 0x80 : 0x40;
        bool candidateIndex = raw >= count && raw >= offset && raw < offset + 64 &&
                              count <= 64 && raw - offset < count && (packet.Sequence & 7) == 0;
        if (raw >= count && !candidateIndex)
        {
            if (bit80) journal?.Write("candidate_index_rejected", "unsupported_index_or_count",
                a: packet.Sequence, b: raw, c: count);
            return;
        }
        if (bit80) LastVideoAt = time;
        int index = candidateIndex ? raw - offset : raw;
        int slot = packet.Sequence >> 3;
        long previous = high ?? slot;
        int delta = (int)((slot - previous + SequenceSlots / 2) & (SequenceSlots - 1)) - SequenceSlots / 2;
        long absolute = previous + delta;
        long start = absolute - index;
        if (delta < -ReorderSlots || delta > MaxClaims)
        {
            Disable("sequence_outside_window", ready);
            if (official is not null && (!bit80 || start >= lastReleasedEnd)) Emit(official, start, count, ready);
            return;
        }

        high = Math.Max(previous, absolute);
        Tick(time, ready);

        if (!candidateIndex)
        {
            if (ordinary.Add((start, count)))
            {
                foreach (var entry in candidates)
                    if (Overlaps(start, count, entry.Key, entry.Value.Count))
                        Reject(entry.Value, entry.Key, "ordinary_overlap");
            }
            if (official is not null)
            {
                if (bit80 && start < lastReleasedEnd)
                {
                    broken?.Add(lastReleasedEnd);
                    journal?.Write("native80_official_late", "already_released", a: start);
                    return;
                }
                if (!bit80 && start < lastCompletionEnd)
                    foreach (var entry in pending)
                        if (entry.Group is not null && entry.Start >= start)
                            Reject(entry.Group, entry.Start, "completion_order");
                lastCompletionEnd = Math.Max(lastCompletionEnd, start + count);
                Enqueue(official, null, start, count, time, ready);
            }
        }
        else
        {
            if (!candidates.TryGetValue(start, out Candidate? group))
            {
                group = new(count, time);
                candidates.Add(start, group);
                foreach (var entry in candidates)
                    if (entry.Key != start && Overlaps(start, count, entry.Key, entry.Value.Count))
                    {
                        Reject(entry.Value, entry.Key, "candidate_overlap");
                        Reject(group, start, "candidate_overlap");
                    }
                if (ordinary.Any(entry => Overlaps(start, count, entry.Start, entry.Count)))
                    Reject(group, start, "ordinary_overlap");
            }
            if (count != group.Count)
            {
                Reject(group, start, "count_conflict");
                // No subsequent experimental claim can rely on a contradictory range.
                Disable("count_conflict", ready);
                return;
            }
            if (!group.Rejected)
            {
                if (packet.Payload.Length > MaxFragmentBytes - assembler.BufferedBytes)
                {
                    Disable("fragment_memory_limit", ready);
                    return;
                }
                ReassemblyResult result = assembler.Accept(packet, time);
                journal?.Write("candidate_fragment", result.Conflict?.ToString() ?? result.Disposition.ToString(),
                    a: packet.Sequence, b: raw, c: index, d: count);
                if (result.AckSequence is { } tail) group.Tail = tail;
                if (result.Disposition == FragmentDisposition.Rejected)
                    Reject(group, start, result.Conflict?.ToString() ?? "fragment_limit_or_shape");
                if (result.Unit is { } unit)
                {
                    group.Complete = true;
                    long fence = bit80 ? lastReleasedEnd : lastCompletionEnd;
                    if (start < fence || !SupportedAnnexB(unit, bit80))
                        Reject(group, start, start < fence ? "completion_order" : "annex_b_shape");
                    else
                    {
                        lastCompletionEnd = start + count;
                        delayStream = true;
                        Enqueue(unit, group, start, count, time, ready);
                    }
                }
            }
        }

        if (ordinary.Count + candidates.Count > MaxClaims)
            Disable("pending_limit", ready);
        else
            Release(ready);
    }

    public void Tick(TimeSpan time, List<byte[]> ready)
    {
        Prepare(time);
        if (disabled || high is not { } latest || time < nextMaintenance) return;
        nextMaintenance = time + TimeSpan.FromMilliseconds(25);
        assembler.Expire(time);
        long pruneBefore = latest - (2 * MaxFragmentCount + ReorderSlots);
        foreach (long start in candidates.Keys.ToArray())
        {
            Candidate group = candidates[start];
            if (!group.Complete && start + group.Count < latest - ReorderSlots)
                Reject(group, start, "incomplete_sequence_window");
            if (time - group.Started >= Retention && pending.Any(item => ReferenceEquals(item.Group, group)))
                Reject(group, start, "retention_limit");
            if (!group.Complete && time - group.Started >= Retention)
                Reject(group, start, "incomplete_retention_limit");
            if (start + group.Count < pruneBefore) candidates.Remove(start);
        }
        ordinary.RemoveWhere(entry => entry.Start + entry.Count < pruneBefore);
        // A sequence advance is validated and its claims applied in Accept before Release.
        Release(ready, canSeal: false, clock: time);
    }

    internal void Prepare(TimeSpan time)
    {
        if (!bit80 || LastVideoAt is not { } last || time - last < NativeCompatibilityDecoder.PictureSilenceLimit)
            return;
        LastVideoAt = null;
        foreach (var entry in candidates)
            if (!entry.Value.Complete || pending.Any(unit => ReferenceEquals(unit.Group, entry.Value)))
                Reject(entry.Value, entry.Key, "video_epoch_expired");
        journal?.Write("native80_epoch_fenced", "video_silence", a: pending.Count, b: pendingBytes);
        pending.Clear();
        pendingBytes = 0;
        delayStream = false;
        assembler.Expire(TimeSpan.MaxValue);
        fenceOfficial?.Invoke();
        lastReleasedEnd = Math.Max(lastReleasedEnd, high.GetValueOrDefault() + 1);
        broken!.Add(lastReleasedEnd);
    }

    public void Close(List<byte[]> ready) => Disable("attempt_closed", ready, forget: true);

    public void FinishCapture(List<byte[]> ready)
    {
        if (disabled) return;
        // A capture has an authoritative final offset; cancellation and socket idle do not.
        if (bit80)
            foreach (var entry in candidates)
                if (!entry.Value.Complete) Reject(entry.Value, entry.Key, "incomplete_at_capture_end");
        Release(ready, endOfCapture: true);
        Disable("incomplete_at_capture_end", ready, forget: true);
    }

    private void Enqueue(byte[] bytes, Candidate? group, long start, int count, TimeSpan time, List<byte[]> ready)
    {
        if (pending.Count >= MaxPending || bytes.Length > MaxPendingBytes - pendingBytes)
        {
            if (group is not null) Reject(group, start, "pending_limit");
            Disable("pending_limit", ready);
            if (group is null) Emit(bytes, start, count, ready);
            return;
        }
        var entry = (bytes, group, start, count, time);
        int next = bit80 ? pending.FindIndex(item => item.Start > start) : -1;
        if (next < 0) pending.Add(entry);
        else pending.Insert(next, entry);
        pendingBytes += bytes.Length;
    }

    private void Release(List<byte[]> ready, bool canSeal = true, bool endOfCapture = false, TimeSpan? clock = null)
    {
        while (pending.Count > 0)
        {
            var unit = pending[0];
            if (bit80 && !disabled && !endOfCapture &&
                candidates.Any(entry => entry.Key < unit.Start && entry.Value is { Complete: false, Rejected: false }))
                break;
            bool stable = canSeal && high >= unit.Start + unit.Count - 1 + MaxFragmentCount + ReorderSlots;
            if (unit.Group is { Rejected: false } candidate)
            {
                if (!endOfCapture && !stable) break;
                journal?.Write("candidate_reconstructed", a: unit.Start, b: candidate.Count, c: unit.Bytes.Length);
                journal?.Write("candidate_ack_withheld", a: candidate.Tail, b: unit.Start);
                if (bit80 && journal is not null)
                    journal.Write("native80_recovered_sha256", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(unit.Bytes)),
                        a: unit.Start, b: unit.Bytes.Length, c: H264AnnexB.Enumerate(unit.Bytes).Any(n => n.Type == 5) ? 1 : 0);
            }
            if (unit.Group is null && delayStream && !disabled && !endOfCapture && !stable &&
                !(clock - unit.Completed >= Retention)) break;
            pending.RemoveAt(0);
            pendingBytes -= unit.Bytes.Length;
            if (unit.Group is not { Rejected: true }) Emit(unit.Bytes, unit.Start, unit.Count, ready);
        }
        if (pending.Count == 0 && clock is not null) delayStream = false;
    }

    private void Emit(byte[] bytes, long start, int count, List<byte[]> ready)
    {
        if (broken is { Count: > 0 } && broken.Min <= start)
        {
            discontinuity?.Invoke(ready.Count);
            broken.RemoveWhere(missing => missing <= start);
        }
        lastReleasedEnd = Math.Max(lastReleasedEnd, start + count);
        ready.Add(bytes);
    }

    private void Disable(string reason, List<byte[]> ready, bool forget = false)
    {
        if (disabled) return;
        disabled = true;
        foreach (var entry in candidates)
            if (!entry.Value.Complete || pending.Any(item => ReferenceEquals(item.Group, entry.Value)))
                Reject(entry.Value, entry.Key, reason);
        if (!forget) journal?.Write("candidate_disabled", reason);
        Release(ready);
        assembler.Expire(TimeSpan.MaxValue);
        candidates.Clear();
        ordinary.Clear();
    }

    private void Reject(Candidate group, long start, string reason)
    {
        if (group.Rejected) return;
        group.Rejected = true;
        if (broken is not null)
        {
            if (broken.Count >= MaxClaims)
            {
                long earliest = broken.Min;
                broken.Clear();
                broken.Add(earliest);
            }
            broken.Add(start);
        }
        journal?.Write("candidate_discarded", reason, a: start, b: group.Count);
    }

    private static bool Overlaps(long start, int count, long other, int otherCount) =>
        start < other + otherCount && other < start + count;

    private static bool SupportedAnnexB(byte[] unit, bool bit80)
    {
        // Only the two shapes observed in the offline corpus can enter Native.
        var nals = H264AnnexB.Enumerate(unit).Take(4).ToArray();
        if (nals.Length < 2 || nals[0].Offset is not (3 or 4) ||
            nals.Any(nal => (unit[nal.Offset] & 0x80) != 0)) return false;
        try
        {
            if (nals is [{ Type: 7 } sps, { Type: 8 } pps])
                return sps.Length <= 4096 && pps.Length <= 4096 &&
                       H264AnnexB.ReadSps(unit.AsSpan(sps.Offset, sps.Length)).Id ==
                       H264AnnexB.ReadPps(unit.AsSpan(pps.Offset, pps.Length)).Sps;
            if (nals is not [var slice, { Type: 6 }, { Type: 9 }] ||
                (slice.Type != 1 && (!bit80 || slice.Type != 5)) || (unit[slice.Offset] & 0x60) == 0) return false;
            var header = H264AnnexB.ReadSlice(unit.AsSpan(slice.Offset, slice.Length));
            return header.FirstBlock == 0 && (slice.Type != 5 || header.SliceType % 5 == 2);
        }
        catch (InvalidDataException) { return false; }
    }
}

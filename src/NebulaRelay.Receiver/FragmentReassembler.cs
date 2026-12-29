using System.Security.Cryptography;

namespace NebulaRelay.Receiver;

public enum FragmentDisposition { Buffered, Completed, Duplicate, Rejected }
public enum FragmentIndexRule { Ordinary, Bit40, Bit80 }
public enum FragmentConflict { GroupShape, OverlappingGroup, Payload }
public readonly record struct RejectedFragmentIndex(ushort Sequence, int Index, int Count);
public readonly record struct FragmentIndexNormalization(ushort Sequence, int OriginalIndex, int NormalizedIndex,
    int Count, FragmentIndexRule Rule);

public sealed record ReassemblyOptions
{
    internal bool EnableControlledBit40 { get; init; }
    internal bool EnableControlledBit80 { get; init; }
    public bool EnableExperimentalIndexBit40 { get; init; }
    public bool EnableExperimentalFragmentFlags { get; init; }
    public int MaximumGroups { get; init; } = 32;
    public int MaximumBufferedBytes { get; init; } = 4 * 1024 * 1024;
    public int MaximumUnitBytes { get; init; } = 2 * 1024 * 1024;
    public TimeSpan GroupLifetime { get; init; } = TimeSpan.FromMilliseconds(750);
}

public readonly record struct ReassemblyResult(
    FragmentDisposition Disposition, byte[]? Unit = null, ushort? AckSequence = null,
    bool ExperimentalIndex = false, ushort? StartSequence = null, ushort? NextSequence = null)
{
    public RejectedFragmentIndex? RejectedIndex { get; init; }
    public FragmentIndexNormalization? Normalization { get; init; }
    public FragmentConflict? Conflict { get; init; }
}

public sealed class FragmentReassembler
{
    private sealed class Group(int count, FragmentIndexRule rule, TimeSpan start)
    {
        public readonly byte[]?[] Parts = new byte[count][];
        public readonly FragmentIndexRule Rule = rule;
        public readonly TimeSpan Start = start;
        public int Received;
        public int Bytes;
        public bool Complete;
        public byte[]? Digests;
    }

    private readonly Dictionary<ushort, Group> groups = [];
    private readonly ReassemblyOptions options;

    public FragmentReassembler(ReassemblyOptions? options = null)
    {
        this.options = options ?? new();
        if ((this.options.EnableExperimentalFragmentFlags && this.options.EnableExperimentalIndexBit40) ||
            (this.options.EnableControlledBit40 && this.options.EnableControlledBit80) ||
            ((this.options.EnableControlledBit40 || this.options.EnableControlledBit80) &&
             (this.options.EnableExperimentalFragmentFlags || this.options.EnableExperimentalIndexBit40)))
            throw new ArgumentException("Choose one experimental fragmentation profile.", nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(this.options.MaximumGroups);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(this.options.MaximumBufferedBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(this.options.MaximumUnitBytes);
        if (this.options.GroupLifetime <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options));
    }

    public int BufferedBytes { get; private set; }
    public int TrackedGroups => groups.Count;
    public int PendingIncompleteGroups => groups.Values.Count(group => !group.Complete);
    public long ExpiredIncomplete { get; private set; }
    public long EvictedIncomplete { get; private set; }

    public ReassemblyResult Accept(LiveViewPacket packet, TimeSpan time)
    {
        Expire(time);
        int count = packet.FragmentCount;
        int index = packet.FragmentIndex;
        if (packet.Kind != PacketKind.Video || count is < 1 or > 127 || index < 0 || packet.Payload.IsEmpty)
            return new(FragmentDisposition.Rejected);

        FragmentIndexRule rule = FragmentIndexRule.Ordinary;
        if (index >= count)
        {
            rule = SelectRule(packet);
            if (rule == FragmentIndexRule.Ordinary)
                return new(FragmentDisposition.Rejected)
                { RejectedIndex = new(packet.Sequence, index, count) };
            index ^= rule == FragmentIndexRule.Bit40 ? 0x40 : 0x80;
        }
        bool experimental = rule != FragmentIndexRule.Ordinary;
        FragmentIndexNormalization? normalization = experimental
            ? new(packet.Sequence, packet.FragmentIndex, index, count, rule) : null;

        ushort key = unchecked((ushort)((packet.Sequence & 0xfff8) - index * 8));
        ushort? ack = index == count - 1 ? packet.Sequence : null;
        groups.TryGetValue(key, out Group? group);
        if (group is not null)
        {
            if (group.Parts.Length != count || group.Rule != rule)
                return RejectConflict(FragmentConflict.GroupShape);
            if (group.Complete || group.Parts[index] is not null)
            {
                if (!MatchesFragment(group, index, packet.Payload.Span))
                    return RejectConflict(FragmentConflict.Payload);
                return new(FragmentDisposition.Duplicate, AckSequence: ack, ExperimentalIndex: experimental)
                { Normalization = normalization };
            }
        }
        else if (options.EnableExperimentalFragmentFlags && groups.Any(entry =>
            (experimental || entry.Value.Rule != FragmentIndexRule.Ordinary) &&
            Overlaps(key, count, entry.Key, entry.Value.Parts.Length)))
        {
            return RejectConflict(FragmentConflict.OverlappingGroup);
        }

        int length = packet.Payload.Length;
        if (length > options.MaximumBufferedBytes || length > options.MaximumUnitBytes)
            return new(FragmentDisposition.Rejected);
        if (group is not null && length > options.MaximumUnitBytes - group.Bytes)
        {
            Remove(key, expired: false);
            return new(FragmentDisposition.Rejected);
        }

        while (BufferedBytes > options.MaximumBufferedBytes - length ||
               (group is null && groups.Count >= options.MaximumGroups))
        {
            ushort? victim = OldestExcept(group is null ? null : key);
            if (victim is null)
            {
                if (group is not null) Remove(key, expired: false);
                return new(FragmentDisposition.Rejected);
            }
            Remove(victim.Value, expired: false);
        }

        if (group is null)
        {
            group = new Group(count, rule, time);
            groups.Add(key, group);
        }
        group.Parts[index] = packet.Payload.ToArray();
        group.Received++;
        group.Bytes += length;
        BufferedBytes += length;

        if (group.Received < count)
            return new(FragmentDisposition.Buffered, AckSequence: ack, ExperimentalIndex: experimental)
            { Normalization = normalization };

        byte[] unit = new byte[group.Bytes];
        int offset = 0;
        if (options.EnableExperimentalFragmentFlags || options.EnableControlledBit40 || options.EnableControlledBit80)
            group.Digests = new byte[count * SHA256.HashSizeInBytes];
        for (int partIndex = 0; partIndex < count; partIndex++)
        {
            byte[] part = group.Parts[partIndex]!;
            part.CopyTo(unit, offset);
            offset += part.Length;
            if (group.Digests is not null)
                SHA256.HashData(part, group.Digests.AsSpan(partIndex * SHA256.HashSizeInBytes, SHA256.HashSizeInBytes));
        }
        BufferedBytes -= group.Bytes;
        group.Bytes = 0;
        group.Complete = true;
        Array.Clear(group.Parts);
        return new(FragmentDisposition.Completed, unit, ack, experimental, key,
            unchecked((ushort)(key + count * 8))) { Normalization = normalization };
    }

    private FragmentIndexRule SelectRule(LiveViewPacket packet)
    {
        int index = packet.FragmentIndex;
        int count = packet.FragmentCount;
        if (count > 64) return FragmentIndexRule.Ordinary;
        if (options.EnableControlledBit40)
            return index is >= 0x40 and < 0x80 && index - 0x40 < count && (packet.Sequence & 7) == 0
                ? FragmentIndexRule.Bit40 : FragmentIndexRule.Ordinary;
        if (options.EnableControlledBit80)
            return index is >= 0x80 and < 0xc0 && index - 0x80 < count && (packet.Sequence & 7) == 0
                ? FragmentIndexRule.Bit80 : FragmentIndexRule.Ordinary;
        if (options.EnableExperimentalIndexBit40 && (index & 0x40) != 0 && (index ^ 0x40) < count)
            return FragmentIndexRule.Bit40;
        if (!options.EnableExperimentalFragmentFlags || (packet.Sequence & 7) != 0)
            return FragmentIndexRule.Ordinary;

        return index switch
        {
            >= 0x40 and < 0x80 when (index ^ 0x40) < count => FragmentIndexRule.Bit40,
            >= 0x80 and < 0xc0 when (index ^ 0x80) < count => FragmentIndexRule.Bit80,
            _ => FragmentIndexRule.Ordinary
        };
    }

    private ReassemblyResult RejectConflict(FragmentConflict conflict) => new(FragmentDisposition.Rejected)
    { Conflict = options.EnableExperimentalFragmentFlags || options.EnableControlledBit40 || options.EnableControlledBit80 ? conflict : null };

    private static bool MatchesFragment(Group group, int index, ReadOnlySpan<byte> payload)
    {
        if (!group.Complete) return payload.SequenceEqual(group.Parts[index]);
        if (group.Digests is null) return true;
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(payload, digest);
        return digest.SequenceEqual(group.Digests.AsSpan(index * digest.Length, digest.Length));
    }

    private static bool Overlaps(ushort start, int count, ushort otherStart, int otherCount) =>
        unchecked((ushort)(otherStart - start)) < count * 8 || unchecked((ushort)(start - otherStart)) < otherCount * 8;

    public void Expire(TimeSpan time)
    {
        foreach (ushort key in groups.Where(entry => time - entry.Value.Start >= options.GroupLifetime)
                     .Select(entry => entry.Key).ToArray())
            Remove(key, expired: true);
    }

    private ushort? OldestExcept(ushort? except)
    {
        // Prefer completed tombstones when a partial group still needs its buffer.
        return groups.Where(entry => entry.Key != except)
            .OrderBy(entry => !entry.Value.Complete).ThenBy(entry => entry.Value.Start)
            .Select(entry => (ushort?)entry.Key).FirstOrDefault();
    }

    private void Remove(ushort key, bool expired)
    {
        Group group = groups[key];
        groups.Remove(key);
        BufferedBytes -= group.Bytes;
        if (group.Complete) return;
        if (expired) ExpiredIncomplete++;
        else EvictedIncomplete++;
    }
}

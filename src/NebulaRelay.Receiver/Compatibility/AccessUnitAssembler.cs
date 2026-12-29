using System.Diagnostics;

namespace NebulaRelay.Receiver;

internal readonly record struct AccessGroup(ushort Sequence, int Fragments);
internal readonly record struct AssembledUnit(byte[] Bytes, int GroupCount, long WaitTicks);
internal readonly record struct AssemblyBatch(AssembledUnit? First = null, AssembledUnit? Second = null, string? Error = null);

/// <summary>One instance per replay attempt. The receiver transfers ownership of each group array.</summary>
internal sealed class AccessUnitAssembler
{
    internal const int ByteLimit = 256 * 1024, GroupLimit = 4, FullGroupBytes = 63 * 1452;
    internal static readonly long WaitLimitTicks = Stopwatch.Frequency / 10;
    private readonly byte[][] pending = new byte[GroupLimit][];
    private int count, bytes;
    private long first;
    private bool lastWasFull;
    private ushort? expectedSequence;

    internal int PendingGroups => count;
    internal int PendingBytes => bytes;
    internal int PeakGroups { get; private set; }
    internal int PeakBytes { get; private set; }

    internal bool Expire(long now)
    {
        if (count == 0 || now - first < WaitLimitTicks) return false;
        Reset();
        return true;
    }

    internal bool Finish()
    {
        bool incomplete = count != 0;
        Reset();
        return incomplete;
    }

    internal void Reset()
    {
        ClearPending();
        expectedSequence = null;
    }

    internal AssemblyBatch Feed(AccessGroup group, byte[] payload, long now)
    {
        string? barrier = Expire(now) ? "assembly_timeout" : null;
        if (group.Fragments is < 1 or > 127 || payload.Length == 0)
            return Fail("invalid_group");
        if (expectedSequence is ushort expected && group.Sequence != expected)
        {
            Reset();
            barrier = "group_sequence_discontinuity";
        }

        expectedSequence = unchecked((ushort)(group.Sequence + 8 * group.Fragments));
        try
        {
            var part = Inspect(payload, strict: false);
            AssembledUnit? prior = null;
            if (count > 0 && part.Anchored && (part.Pictures != 0 || part.Parameters))
            {
                if (lastWasFull) return Fail("ambiguous_boundary_at_full_group");
                prior = Close(now);
            }

            if (count == 0 && !part.Anchored &&
                !(payload.Length <= 3 && payload.AsSpan().IndexOfAnyExcept((byte)0) == -1))
                return Fail(barrier ?? "unanchored_continuation");

            if (count == GroupLimit || payload.Length > ByteLimit - bytes)
                return Fail("assembly_resource_limit");
            if (count == 0) first = now;
            pending[count++] = payload;
            bytes += payload.Length;
            PeakGroups = Math.Max(PeakGroups, count);
            PeakBytes = Math.Max(PeakBytes, bytes);
            lastWasFull = group.Fragments == 63 && payload.Length == FullGroupBytes;
            bool delimiter = part.LastType == 9;
            bool metadata = count == 1 && part.Pictures == 0 && part.Anchored && part.OnlyMetadata;
            // A complete DJI group normally carries a trailing AUD. For the
            // supported no-AUD case the next anchored picture is the delimiter.
            if (delimiter || metadata)
                return new(prior, Close(now), barrier);
            return new(prior, Error: barrier);
        }
        catch (InvalidDataException error) { return Fail(error.Message); }
    }

    private AssemblyBatch Fail(string reason)
    {
        Reset();
        return new(Error: reason);
    }

    private AssembledUnit Close(long now)
    {
        byte[] unit;
        if (count == 1) unit = pending[0];
        else
        {
            unit = new byte[bytes];
            int at = 0;
            for (int i = 0; i < count; i++)
            {
                pending[i].CopyTo(unit, at);
                at += pending[i].Length;
            }
        }
        var syntax = Inspect(unit, strict: true);
        if (!syntax.Anchored || syntax.Pictures > 1 || !syntax.Supported)
            throw new InvalidDataException("unsupported_access_unit_profile");
        var result = new AssembledUnit(unit, count, now - first);
        ClearPending();
        return result;
    }

    private void ClearPending()
    {
        Array.Clear(pending, 0, count);
        count = bytes = 0;
        lastWasFull = false;
    }

    private readonly record struct Syntax(bool Anchored, int Pictures, bool Parameters, int LastType, bool Supported, bool OnlyMetadata);

    private static Syntax Inspect(ReadOnlySpan<byte> data, bool strict)
    {
        ReadOnlySpan<byte> marker = [0, 0, 1];
        int at = data.IndexOf(marker);
        bool anchored = at == 0 || at == 1 && data[0] == 0;
        int pictures = 0, last = 0, nals = 0;
        bool parameters = false, supported = true, metadata = true;
        while (at >= 0)
        {
            int start = at + 3;
            int relative = data[start..].IndexOf(marker);
            int end = relative < 0 ? data.Length : start + relative;
            int length = end - start;
            if (length == 0)
            {
                if (strict) throw new InvalidDataException("truncated_annex_b_nal");
            }
            else
            {
                if (++nals > 256) throw new InvalidDataException("too_many_nals");
                int type = data[start] & 31;
                if (type is 1 or 5) pictures++;
                parameters |= type is 7 or 8;
                supported &= (data[start] & 128) == 0 && type is 1 or 5 or 6 or 7 or 8 or 9;
                metadata &= type is 6 or 7 or 8 or 9;
                last = type;
            }
            at = relative < 0 ? -1 : end;
        }
        return new(anchored, pictures, parameters, last, supported, metadata);
    }
}

/// <summary>Restricted single-slice IP profile validated on the A capture.</summary>
internal sealed class AssembledReferenceGuard
{
    private readonly Dictionary<int, (int FrameBits, byte[] Raw)> sps = [];
    private readonly Dictionary<int, (int Sps, byte[] Raw)> pps = [];
    private int? previous, activePps;
    private bool changed;
    internal AdaptiveRetention.Parameters? Linked => activePps is int id &&
        pps.TryGetValue(id, out var pic) && sps.TryGetValue(pic.Sps, out var seq)
        ? new(pic.Sps, seq.Raw, id, pic.Raw) : null;

    internal void Reset()
    {
        sps.Clear();
        pps.Clear();
        previous = activePps = null;
        changed = false;
    }

    internal string? Inspect(byte[] unit)
    {
        try
        {
            foreach (var info in H264AnnexB.Enumerate(unit))
            {
                ReadOnlySpan<byte> nal = unit.AsSpan(info.Offset, info.Length);
                if (info.Type is 7 or 8)
                {
                    if (nal.Length > 4096) return "parameter_limit";
                    if (info.Type == 7)
                    {
                        var (key, bits) = ReadFrameProfile(nal);
                        if (activePps is int p && pps.TryGetValue(p, out var oldPps) && oldPps.Sps == key &&
                            sps.TryGetValue(key, out var old) && !nal.SequenceEqual(old.Raw)) changed = true;
                        if (!sps.ContainsKey(key) && sps.Count == 8) return "parameter_limit";
                        if (!sps.TryGetValue(key, out var cached) || !nal.SequenceEqual(cached.Raw)) sps[key] = (bits, nal.ToArray());
                    }
                    else
                    {
                        var (key, linked) = H264AnnexB.ReadPps(nal);
                        var br = new RbspReader(nal[1..]);
                        br.Ue(); br.Ue(); br.Flag();
                        if (br.Flag() || br.Ue() != 0 || br.Ue() != 0 || br.Ue() != 0 || br.Flag() || br.Bits(2) != 0)
                            return "unsupported_pps_profile";
                        br.Se(); br.Se(); br.Se(); br.Flag(); br.Flag();
                        if (br.Flag()) return "unsupported_redundant_slices";
                        if (activePps == key && pps.TryGetValue(key, out var old) && !nal.SequenceEqual(old.Raw)) changed = true;
                        if (!pps.ContainsKey(key) && pps.Count == 8) return "parameter_limit";
                        if (!pps.TryGetValue(key, out var cached) || !nal.SequenceEqual(cached.Raw)) pps[key] = (linked, nal.ToArray());
                    }
                }
                else if (info.Type is 1 or 5)
                {
                    var br = new RbspReader(nal[1..Math.Min(nal.Length, 128)]);
                    int first = br.Ue(), type = br.Ue(), key = br.Ue();
                    bool idr = info.Type == 5;
                    if (first != 0 || (nal[0] & 0x60) == 0 || type > 9 || type % 5 != (idr ? 2 : 0)) return "unsupported_slice_profile";
                    if (!pps.TryGetValue(key, out var linked) || !sps.TryGetValue(linked.Sps, out var seq))
                        return previous.HasValue ? "lost_active_parameters" : null;
                    int frame = br.Bits(seq.FrameBits);
                    if (idr)
                    {
                        br.Ue();
                        previous = frame;
                        activePps = key;
                        changed = false;
                    }
                    else
                    {
                        if ((br.Flag() && br.Ue() != 0) || br.Flag() || br.Flag()) return "unsupported_reference_marking";
                        if (changed || activePps is int active && active != key ||
                            previous is int last && ((last + 1) & ((1 << seq.FrameBits) - 1)) != frame)
                            return "reference_discontinuity";
                        if (previous.HasValue) previous = frame;
                    }
                }
            }
            return null;
        }
        catch (InvalidDataException) { return "invalid_h264_header"; }
    }

    private static (int Id, int Bits) ReadFrameProfile(ReadOnlySpan<byte> nal)
    {
        var br = new RbspReader(nal[1..]);
        int profile = br.Bits(8);
        br.Bits(16);
        int id = br.Ue();
        if (profile != 100 || id > 31 || br.Ue() != 1 || br.Ue() != 0 || br.Ue() != 0 || br.Flag() || br.Flag())
            throw new InvalidDataException("Unsupported SPS profile.");
        int bits = br.Ue() + 4;
        if (bits > 16 || br.Ue() != 2 || br.Ue() != 1 || br.Flag())
            throw new InvalidDataException("Unsupported picture order or reference count.");
        br.Ue(); br.Ue();
        if (!br.Flag()) throw new InvalidDataException("Fields are outside this profile.");
        return (id, bits);
    }
}


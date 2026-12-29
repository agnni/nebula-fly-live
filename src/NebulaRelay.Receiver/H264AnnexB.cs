namespace NebulaRelay.Receiver;

public readonly record struct AnnexBNal(int Offset, int Length, int Type);
public readonly record struct SampleAspect(int Numerator, int Denominator)
{
    public double Ratio => (double)Numerator / Denominator;
}
public readonly record struct H264Format(int Width, int Height, VideoColor? Color = null)
{
    public SampleAspect? SampleAspect { get; init; }
}
public readonly record struct VideoColor(bool FullRange, int? Primaries, int? Transfer, int? Matrix);
public readonly record struct H264RecoveryPoint(int RecoveryFrameCount, bool ExactMatch,
    bool BrokenLink, int ChangingSliceGroupIdc);
public readonly record struct H264Sei(int Type, H264RecoveryPoint? Recovery);

public static class H264AnnexB
{
    internal const int MaximumAccessUnitBytes = 2 * 1024 * 1024;
    private const int MaximumNals = 256;

    public static byte[] PrepareAccessUnit(byte[] unit, byte[]? initialization = null)
    {
        AnnexBNal[] nals = Enumerate(unit).Take(MaximumNals + 1).ToArray();
        if (nals.Length > MaximumNals) throw new InvalidDataException("Too many NALs in a LiveView access unit.");
        int firstPicture = Array.FindIndex(nals, nal => nal.Type is 1 or 5);
        if (firstPicture < 0) throw new InvalidDataException("A decoder access unit must contain an image slice.");
        int pictureLength = nals.Sum(nal => nal.Length + 4);
        int outputLength = pictureLength + (initialization?.Length ?? 0);
        if (outputLength > MaximumAccessUnitBytes) throw new InvalidDataException("Decoder unit exceeds its size limit.");
        byte[] output = new byte[outputLength];
        int offset = 0;

        // LiveView can place SEI and AUD after its picture. FFmpeg interprets
        // those suffixes as another AU when the input closes. Preserve the NAL
        // payloads and express the unit boundary before the associated picture.
        foreach (AnnexBNal nal in nals)
            if (nal.Type == 9) Write(nal);
        if (initialization is not null)
        {
            initialization.CopyTo(output, offset);
            offset += initialization.Length;
        }
        for (int index = 0; index < nals.Length; index++)
            if (nals[index].Type != 9 && (index < firstPicture || nals[index].Type == 6))
                Write(nals[index]);
        for (int index = firstPicture; index < nals.Length; index++)
            if (nals[index].Type is not (6 or 9)) Write(nals[index]);
        return output;

        void Write(AnnexBNal nal)
        {
            output[offset + 3] = 1;
            unit.AsSpan(nal.Offset, nal.Length).CopyTo(output.AsSpan(offset + 4));
            offset += nal.Length + 4;
        }
    }

    public static IEnumerable<AnnexBNal> Enumerate(ReadOnlyMemory<byte> data)
    {
        int current = FindStart(data.Span, 0);
        while (current >= 0)
        {
            int start = current + 3;
            int next = FindStart(data.Span, start);
            int end = next < 0 ? data.Length : next;
            if (next > start && data.Span[next - 1] == 0) end--;
            if (start < end)
                yield return new(start, end - start, data.Span[start] & 31);
            current = next;
        }
    }

    private static int FindStart(ReadOnlySpan<byte> data, int offset)
    {
        int index = data[offset..].IndexOf("\0\0\u0001"u8);
        return index < 0 ? -1 : offset + index;
    }

    internal static (int Id, H264Format Format) ReadSps(ReadOnlySpan<byte> nal)
    {
        var bits = new RbspReader(nal[1..]);
        int profile = bits.Bits(8);
        bits.Bits(16);
        int id = bits.Ue();
        if (id > 31) throw new InvalidDataException("Invalid SPS ID.");
        int chroma = 1;
        bool separatePlane = false;
        if (profile is 44 or 83 or 86 or 100 or 110 or 118 or 122 or 128 or 134 or 135 or 138 or 139 or 144 or 244)
        {
            chroma = bits.Ue();
            if (chroma > 3) throw new InvalidDataException("Invalid chroma format.");
            if (chroma == 3) separatePlane = bits.Flag();
            bits.Ue();
            bits.Ue();
            bits.Flag();
            if (bits.Flag())
            {
                for (int i = 0; i < (chroma == 3 ? 12 : 8); ++i)
                    if (bits.Flag()) SkipScalingList(bits, i < 6 ? 16 : 64);
            }
        }
        bits.Ue();
        int poc = bits.Ue();
        if (poc == 0) bits.Ue();
        else if (poc == 1)
        {
            bits.Flag();
            bits.Se();
            bits.Se();
            int offsets = bits.Ue();
            if (offsets > 255) throw new InvalidDataException("Invalid POC offsets.");
            for (int i = 0; i < offsets; i++) bits.Se();
        }
        else if (poc != 2) throw new InvalidDataException("Invalid POC type.");
        bits.Ue();
        bits.Flag();
        int blocksWide = bits.Ue() + 1;
        int blocksHigh = bits.Ue() + 1;
        bool frameOnly = bits.Flag();
        if (!frameOnly) bits.Flag();
        bits.Flag();
        int width = blocksWide * 16;
        int height = blocksHigh * 16 * (frameOnly ? 1 : 2);
        if (bits.Flag())
        {
            int chromaArray = separatePlane ? 0 : chroma;
            int cropX = chromaArray is 1 or 2 ? 2 : 1;
            int cropY = (chromaArray == 1 ? 2 : 1) * (frameOnly ? 1 : 2);
            width -= (bits.Ue() + bits.Ue()) * cropX;
            height -= (bits.Ue() + bits.Ue()) * cropY;
        }

        if (width is < 1 or > 4096 || height is < 1 or > 2160)
            throw new InvalidDataException("SPS dimensions exceed receiver limits.");
        SampleAspect? aspect = null;
        VideoColor? color = bits.Flag() ? ReadVui(bits, out aspect) : null;
        return (id, new H264Format(width, height, color) { SampleAspect = aspect });
    }

    private static VideoColor? ReadVui(RbspReader bits, out SampleAspect? aspect)
    {
        aspect = null;
        if (bits.Flag())
        {
            int code = bits.Bits(8);
            aspect = code switch
            {
                1 => new(1, 1), 2 => new(12, 11), 3 => new(10, 11), 4 => new(16, 11),
                5 => new(40, 33), 6 => new(24, 11), 7 => new(20, 11), 8 => new(32, 11),
                9 => new(80, 33), 10 => new(18, 11), 11 => new(15, 11), 12 => new(64, 33),
                13 => new(160, 99), 14 => new(4, 3), 15 => new(3, 2), 16 => new(2, 1),
                255 => ReadExtendedAspect(bits), _ => null
            };
        }
        if (bits.Flag()) bits.Flag();
        if (!bits.Flag()) return null;
        bits.Bits(3);
        bool fullRange = bits.Flag();
        return bits.Flag() ? new(fullRange, bits.Bits(8), bits.Bits(8), bits.Bits(8)) : new(fullRange, null, null, null);
    }

    private static SampleAspect? ReadExtendedAspect(RbspReader bits)
    {
        int numerator = bits.Bits(16), denominator = bits.Bits(16);
        return numerator > 0 && denominator > 0 ? new(numerator, denominator) : null;
    }

    private static void SkipScalingList(RbspReader bits, int size)
    {
        int last = 8;
        int next = 8;
        for (int i = 0; i < size; ++i)
        {
            if (next != 0) next = (last + bits.Se() + 256) % 256;
            if (next != 0) last = next;
        }
    }

    internal static (int Pps, int Sps) ReadPps(ReadOnlySpan<byte> nal)
    {
        var bits = new RbspReader(nal[1..]);
        int pps = bits.Ue();
        int sps = bits.Ue();
        if (pps > 255 || sps > 31) throw new InvalidDataException("Invalid PPS reference.");
        return (pps, sps);
    }

    public static (int FirstBlock, int Pps, int SliceType) ReadSlice(ReadOnlySpan<byte> nal)
    {
        var bits = new RbspReader(nal[1..Math.Min(nal.Length, 128)]);
        int first = bits.Ue();
        int type = bits.Ue();
        if (type > 9) throw new InvalidDataException("Invalid slice type.");
        return (first, bits.Ue(), type % 5);
    }

    public static IReadOnlyList<H264Sei> ReadSei(ReadOnlySpan<byte> nal)
    {
        var messages = new List<H264Sei>();
        if (nal.IsEmpty || nal.Length > 16384) return messages;
        ReadOnlySpan<byte> bytes = RbspReader.Unescape(nal[1..]);
        int offset = 0;
        while (offset + 1 < bytes.Length)
        {
            int type = 0;
            while (offset < bytes.Length && bytes[offset] == 255) { type += 255; offset++; }
            if (offset >= bytes.Length) break;
            type += bytes[offset++];
            int size = 0;
            while (offset < bytes.Length && bytes[offset] == 255) { size += 255; offset++; }
            if (offset >= bytes.Length) break;
            size += bytes[offset++];
            if (size > bytes.Length - offset) break;
            H264RecoveryPoint? recovery = null;
            if (type == 6 && size > 0)
            {
                try
                {
                    var bits = new RbspReader(bytes.Slice(offset, size), unescape: false);
                    recovery = new(bits.Ue(), bits.Flag(), bits.Flag(), bits.Bits(2));
                }
                catch (InvalidDataException) { /* Keep the type visible without asserting a valid point. */ }
            }
            messages.Add(new(type, recovery));
            offset += size;
        }
        return messages;
    }
}

internal sealed class RbspReader
{
    private readonly byte[] data;
    private int offset;

    public RbspReader(ReadOnlySpan<byte> bytes, bool unescape = true) =>
        data = unescape ? Unescape(bytes) : bytes.ToArray();

    public static byte[] Unescape(ReadOnlySpan<byte> bytes)
    {
        byte[] output = new byte[bytes.Length];
        int count = 0;
        int zeroes = 0;
        foreach (byte value in bytes)
        {
            if (zeroes >= 2 && value == 3)
            {
                zeroes = 0;
                continue;
            }
            output[count++] = value;
            zeroes = value == 0 ? zeroes + 1 : 0;
        }
        return output[..count];
    }

    public bool Flag() => Bits(1) != 0;

    public int Bits(int count)
    {
        if (count > data.Length * 8 - offset) throw new InvalidDataException("Truncated H.264 RBSP.");
        int value = 0;
        for (int n = 0; n < count; n++, offset++)
            value = (value << 1) | ((data[offset / 8] >> (7 - (offset % 8))) & 1);
        return value;
    }

    public int Ue()
    {
        int leading = 0;
        while (!Flag())
            if (++leading > 20) throw new InvalidDataException("Oversized Exp-Golomb value.");
        return (1 << leading) - 1 + Bits(leading);
    }

    public int Se()
    {
        int value = Ue();
        return (value & 1) == 1 ? (value + 1) / 2 : -(value / 2);
    }
}

public enum DecodeSyncState { WaitingForParameterSets, WaitingForRandomAccess, Synchronized, Recovering, DiagnosticUnverified }
public enum H264UnitKind { ParametersOrMetadata, MissingParameters, AwaitingRandomAccess, Ready, Invalid }

public readonly record struct H264Assessment(
    H264UnitKind Kind, bool IsIdr = false, bool RecoveryPointSei = false, H264Format? Format = null,
    byte[]? Initialization = null, string? Error = null, H264RecoveryPoint? Recovery = null);

public sealed class H264Synchronizer(bool allowDiagnosticStart = false)
{
    private readonly record struct Sps(H264Format Format, byte[] Bytes);
    private readonly record struct Pps(int SpsId, byte[] Bytes);
    private readonly Dictionary<int, Sps> sps = [];
    private readonly Dictionary<int, Pps> pps = [];
    private (int Pps, int Sps)? activeConfiguration;
    public DecodeSyncState State { get; private set; } = DecodeSyncState.WaitingForParameterSets;
    internal bool HasLinkedParameterSets
    {
        get
        {
            foreach (Pps picture in pps.Values)
                if (sps.ContainsKey(picture.SpsId)) return true;
            return false;
        }
    }

    public void Reset()
    {
        sps.Clear();
        pps.Clear();
        activeConfiguration = null;
        State = DecodeSyncState.Recovering;
    }

    public H264Assessment Inspect(ReadOnlyMemory<byte> unit) => Inspect(unit, null);

    internal H264Assessment Inspect(ReadOnlyMemory<byte> unit, NativeAttemptJournal? journal, long? evidenceId = null)
    {
        bool changed = false;
        H264RecoveryPoint? recovery = null;
        bool hasNal = false;
        int? ppsId = null;
        bool idr = false;
        bool missingReferences = false;
        try
        {
            foreach (AnnexBNal item in H264AnnexB.Enumerate(unit))
            {
                hasNal = true;
                var nal = unit.Span.Slice(item.Offset, item.Length);
                if ((nal[0] & 0x80) != 0) throw new InvalidDataException("Invalid NAL header.");
                if (item.Type is 7 or 8 && nal.Length > 4096)
                    throw new InvalidDataException("Parameter set exceeds limit.");
                switch (item.Type)
                {
                    case 7:
                        var (spsKey, format) = H264AnnexB.ReadSps(nal);
                        journal?.Write("h264_sps", a: spsKey, b: format.Width, c: format.Height, evidenceId: evidenceId);
                        changed |= activeConfiguration?.Sps == spsKey &&
                                   sps.TryGetValue(spsKey, out var priorSps) && !nal.SequenceEqual(priorSps.Bytes);
                        sps[spsKey] = new(format, nal.ToArray());
                        break;
                    case 8:
                        var (ppsKey, spsId) = H264AnnexB.ReadPps(nal);
                        journal?.Write("h264_pps", a: ppsKey, b: spsId, evidenceId: evidenceId);
                        changed |= activeConfiguration?.Pps == ppsKey &&
                                   pps.TryGetValue(ppsKey, out var priorPps) && !nal.SequenceEqual(priorPps.Bytes);
                        pps[ppsKey] = new(spsId, nal.ToArray());
                        break;
                    case 1 or 5:
                        var (first, reference, _) = H264AnnexB.ReadSlice(nal);
                        bool currentIdr = item.Type == 5;
                        if (currentIdr) journal?.Write("h264_idr", a: reference, b: first,
                            c: pps.TryGetValue(reference, out Pps idrPps) ? idrPps.SpsId : null, evidenceId: evidenceId);
                        if (ppsId is null)
                        {
                            if (first != 0) throw new InvalidDataException("Incomplete first slice.");
                            ppsId = reference;
                            idr = currentIdr;
                        }
                        else if (first == 0 || ppsId != reference || idr != currentIdr)
                        {
                            throw new InvalidDataException("Ambiguous picture boundary in LiveView unit.");
                        }
                        missingReferences |= !pps.TryGetValue(reference, out Pps picture) ||
                                             !sps.ContainsKey(picture.SpsId);
                        break;
                    case 2 or 3 or 4 or 19 or 20 or 21:
                        throw new InvalidDataException("Unsupported H.264 slice extension.");
                    case 6 when nal.Length <= 16384:
                        recovery ??= H264AnnexB.ReadSei(nal).FirstOrDefault(message => message.Recovery.HasValue).Recovery;
                        break;
                }
            }
            if (!hasNal) throw new InvalidDataException("Missing Annex B start code.");
        }
        catch (InvalidDataException error)
        {
            Reset();
            return new(H264UnitKind.Invalid, Error: error.Message);
        }

        if (changed)
        {
            activeConfiguration = null;
            State = DecodeSyncState.WaitingForRandomAccess;
        }
        if (ppsId is null)
            return new(H264UnitKind.ParametersOrMetadata, RecoveryPointSei: recovery.HasValue, Recovery: recovery);
        if (missingReferences || !pps.TryGetValue(ppsId.Value, out var linkedPps) ||
            !sps.TryGetValue(linkedPps.SpsId, out var linkedSps))
        {
            activeConfiguration = null;
            State = DecodeSyncState.WaitingForParameterSets;
            return new(H264UnitKind.MissingParameters, idr, recovery.HasValue, Recovery: recovery);
        }

        var configuration = (ppsId.Value, linkedPps.SpsId);
        if (activeConfiguration != configuration && !idr && !allowDiagnosticStart)
        {
            activeConfiguration = null;
            State = DecodeSyncState.WaitingForRandomAccess;
            return new(H264UnitKind.AwaitingRandomAccess, idr, recovery.HasValue, linkedSps.Format, Recovery: recovery);
        }

        byte[]? initial = activeConfiguration != configuration ? Prefix(linkedSps.Bytes, linkedPps.Bytes) : null;
        activeConfiguration = configuration;
        State = allowDiagnosticStart ? DecodeSyncState.DiagnosticUnverified : DecodeSyncState.Synchronized;
        return new(H264UnitKind.Ready, idr, recovery.HasValue, linkedSps.Format, initial, Recovery: recovery);
    }

    private static byte[] Prefix(byte[] first, byte[] second)
    {
        byte[] output = new byte[first.Length + second.Length + 8];
        output[3] = output[7 + first.Length] = 1;
        first.CopyTo(output, 4);
        second.CopyTo(output, 8 + first.Length);
        return output;
    }
}

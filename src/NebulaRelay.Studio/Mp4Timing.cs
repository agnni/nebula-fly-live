using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;

namespace NebulaRelay.Studio;

// FFmpeg writes a silent, single-track file with no edit list, B frames or fragments.
// Replace only the final moov, before publishing. All media and chunk offsets stay put.
internal static class Mp4Timing
{
    internal const int Scale = 30000;
    internal const int MaxFrames = 2_000_000;
    private readonly record struct Box(int Start, int End)
    {
        internal int Payload => Start + 8;
    }

    private static uint Read(ReadOnlySpan<byte> bytes, int at) =>
        BinaryPrimitives.ReadUInt32BigEndian(bytes[at..]);

    private static void Put(Span<byte> bytes, int at, long value) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes[at..], checked((uint)value));

    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException("MP4: unsupported timing layout");
    }

    private static Box Child(byte[] data, Box parent, ReadOnlySpan<byte> name)
    {
        Box match = default;
        for (int i = parent.Payload; i < parent.End;)
        {
            Require(parent.End - i >= 8);
            int size = checked((int)Read(data, i));
            Require(size >= 8 && size <= parent.End - i);
            var type = data.AsSpan(i + 4, 4);
            Require(!type.SequenceEqual("edts"u8) && !type.SequenceEqual("ctts"u8) &&
                    !type.SequenceEqual("mvex"u8));
            if (type.SequenceEqual(name))
            {
                Require(match == default);
                match = new(i, i + size);
            }
            i += size;
        }
        Require(match != default);
        return match;
    }

    // Floor absolute offsets independently, so rounding never accumulates or crosses revocation.
    private static uint Units(long origin, long tick) =>
        checked((uint)((Int128)(tick - origin) * Scale / Stopwatch.Frequency));

    internal static uint FinalizeFile(string file, IReadOnlyList<long> stamps, long cut)
    {
        Require(stamps.Count is > 0 and <= MaxFrames && cut > stamps[^1]);
        using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Span<byte> header = stackalloc byte[8];
        bool media = false;
        long offset;
        int length;
        while (true)
        {
            offset = stream.Position;
            stream.ReadExactly(header);
            long size = Read(header, 0);
            if (size == 1)
            {
                Span<byte> ext = new byte[8];
                stream.ReadExactly(ext);
                size = BinaryPrimitives.ReadInt64BigEndian(ext);
                Require(size >= 16);
            }
            Require(size >= 8 && size <= stream.Length - offset);
            if (header[4..].SequenceEqual("moov"u8))
            {
                Require(media && size <= 64 * 1024 * 1024 && size == stream.Length - offset);
                length = (int)size;
                break;
            }
            if (header[4..].SequenceEqual("mdat"u8)) media = true;
            else Require(header[4..].SequenceEqual("ftyp"u8) || header[4..].SequenceEqual("free"u8));
            stream.Position = offset + size;
        }
        var data = new byte[length];
        stream.Position = offset;
        stream.ReadExactly(data);
        var movie = new Box(0, length);
        var mvhd = Child(data, movie, "mvhd"u8);
        var track = Child(data, movie, "trak"u8);
        var tkhd = Child(data, track, "tkhd"u8);
        var mdia = Child(data, track, "mdia"u8);
        var mdhd = Child(data, mdia, "mdhd"u8);
        var minf = Child(data, mdia, "minf"u8);
        var table = Child(data, minf, "stbl"u8);
        var sizes = Child(data, table, "stsz"u8);
        var timing = Child(data, table, "stts"u8);
        Require(Read(data, sizes.Payload + 8) == stamps.Count &&
                Read(data, timing.Payload) == 0 && data[tkhd.Payload] == 0);
        uint duration = Units(stamps[0], cut);
        foreach (var box in new[] { mvhd, mdhd })
        {
            Require(data[box.Payload] == 0 && Read(data, box.Payload + 12) == Scale);
            Put(data, box.Payload + 16, duration);
        }
        Put(data, tkhd.Payload + 20, duration);
        byte[] runs = new byte[16 + 8 * stamps.Count];
        "stts"u8.CopyTo(runs.AsSpan(4));
        int count = 0;
        uint prior = 0, lastDelta = 0;
        for (int i = 0; i < stamps.Count; i++)
        {
            uint end = i + 1 == stamps.Count ? duration : Units(stamps[0], stamps[i+1]);
            Require(end > prior);
            uint delta = end - prior;
            if (delta != lastDelta)
            {
                Put(runs, 20 + count * 8, delta);
                count++;
                lastDelta = delta;
            }
            int index = 8 + count * 8;
            Put(runs, index, Read(runs, index) + 1);
            prior = end;
        }
        int used = 16 + count * 8;
        Put(runs, 0, used);
        Put(runs, 12, count);
        foreach (var box in new[] { movie, track, mdia, minf, table })
            Put(data, box.Start, box.End - box.Start + used - (timing.End - timing.Start));
        stream.Position = offset;
        stream.Write(data.AsSpan(0, timing.Start));
        stream.Write(runs.AsSpan(0, used));
        stream.Write(data.AsSpan(timing.End));
        stream.SetLength(stream.Position);
        stream.Flush(true);
        return duration;
    }
}

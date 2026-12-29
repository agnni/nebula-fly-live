using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using Goggles3.Core;

namespace NebulaRelay.Studio;

internal static class LabWire
{
    internal static int Verify(string folder)
    {
        var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "fixture.json"))).RootElement;
        var protocol = new LiveProtocol(fixture.GetProperty("expectedSession").GetUInt16());
        using var input = new BinaryReader(File.OpenRead(fixture.GetProperty("original").GetString()!));
        using var replay = new BinaryReader(File.OpenRead(Path.Combine(folder, "udp-datagrams.bin")));
        var units = new Queue<byte[]>();
        var acknowledgements = new Queue<byte[]>();
        int rx = 0, ack = 0, annex = 0, stale = 0, subscriptions = 0;
        while (input.BaseStream.Position < input.BaseStream.Length)
        {
            var ticks = input.ReadInt64();
            input.ReadInt64();
            input.ReadInt64();
            input.ReadInt64();
            int kind = input.ReadInt32();
            byte[] bytes = input.ReadBytes(input.ReadInt32());
            switch (kind)
            {
                case 1:
                    _ = replay.ReadDouble();
                    Require(replay.ReadBytes(replay.ReadInt32()).AsSpan().SequenceEqual(bytes));
                    var parsed = protocol.Accept(bytes);
                    if (parsed.Acknowledgement is { } sent) acknowledgements.Enqueue(sent);
                    if (parsed.Video is { } video) units.Enqueue(video);
                    if (BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2)) != fixture.GetProperty("expectedSession").GetUInt16())
                    {
                        Require(parsed.Video is null && parsed.Acknowledgement is null && !parsed.HandshakeConfirmed);
                        stale++;
                    }
                    rx++;
                    break;
                case 2:
                    Require(protocol.CreateHandshake().AsSpan().SequenceEqual(bytes));
                    subscriptions++;
                    break;
                case 3:
                    Require(acknowledgements.Dequeue().AsSpan().SequenceEqual(bytes));
                    ack++;
                    break;
                case 4:
                    Require(units.Dequeue().AsSpan().SequenceEqual(bytes));
                    annex++;
                    break;
            }
        }
        Require(units.Count == 0 && acknowledgements.Count == 0 && replay.BaseStream.Position == replay.BaseStream.Length);
        Console.WriteLine(JsonSerializer.Serialize(new { rx, ack, annex, stale, subscriptions }));
        return 0;
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException("Archived bytes and replay parser differ.");
    }
}


// LiveView handshake, ACK and wire format adapted from Goggle 3 LiveView (MIT).
// Copyright (c) 2026 Goggle 3 LiveView contributors. See LICENSE.LiveView.txt.
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NebulaRelay.Receiver;

public enum PacketKind { Invalid, Confirmation, Other, Video }

public readonly record struct LiveViewPacket(
    PacketKind Kind, ushort Sequence = 0, int FragmentCount = 0, int FragmentIndex = 0,
    ReadOnlyMemory<byte> Payload = default);

public static class PacketParser
{
    public static LiveViewPacket Parse(ReadOnlyMemory<byte> datagram, ushort session)
    {
        ReadOnlySpan<byte> bytes = datagram.Span;
        if (bytes.Length < 8 || (BinaryPrimitives.ReadUInt16LittleEndian(bytes) & 0x7fff) != bytes.Length ||
            BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]) != session || bytes[7] != HeaderXor(bytes))
            return new(PacketKind.Invalid);

        return bytes[6] switch
        {
            0 => new(PacketKind.Confirmation),
            2 when bytes.Length >= 20 => new(PacketKind.Video,
                BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]), bytes[17] & 0x7f,
                (bytes[17] >> 7) | (bytes[18] << 1) | (bytes[19] << 9), datagram[20..]),
            2 => new(PacketKind.Invalid),
            _ => new(PacketKind.Other)
        };
    }

    public static byte HeaderXor(ReadOnlySpan<byte> header)
    {
        byte result = 0;
        foreach (byte value in header[..7]) result ^= value;
        return result;
    }
}

public sealed class LiveViewSession(ushort? sessionId = null)
{
    public ushort Id { get; } = sessionId ?? (ushort)RandomNumberGenerator.GetInt32(65536);

    public byte[] CreateSubscription()
    {
        byte[] bytes = [
            0x30,0x80,0,0,0,0,0,0, 0xd0,0xe9,0x64,0,0x64,0,0xc0,0x05,
            0x14,0,0,0x0a,0,0x64,0,0x64, 0,0xc0,0x05,0x14,0,0,0x64,0,
            0x14,0,0x64,0,0xc0,0x05,0x14,0, 0,0x64,0,1,1,4,0x0a,2];
        return Finish(bytes);
    }

    public byte[] CreateAcknowledgement(ushort tailSequence)
    {
        byte[] bytes = [0x1e,0x80,0,0,0,0,4,0, 0,0,0,0,0,0,0xd0,0xe9,
                       0xd0,0xe9,0,0,0xd0,0xe9,0xd8,0xe9,0,0,0,0,0,0];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), tailSequence);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), tailSequence);
        return Finish(bytes);
    }

    private byte[] Finish(byte[] bytes)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), Id);
        bytes[7] = PacketParser.HeaderXor(bytes);
        return bytes;
    }
}

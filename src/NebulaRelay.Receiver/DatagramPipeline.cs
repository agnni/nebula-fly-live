namespace NebulaRelay.Receiver;

public readonly record struct DatagramResult(PacketKind Kind, ReassemblyResult Fragment, byte[]? Acknowledgement);

public sealed class DatagramPipeline
{
    public DatagramPipeline(LiveViewSession session, ReassemblyOptions? options = null)
    {
        Session = session;
        Reassembler = new(options);
    }

    public LiveViewSession Session { get; }
    public FragmentReassembler Reassembler { get; }

    public DatagramResult Accept(ReadOnlyMemory<byte> bytes, TimeSpan elapsed)
    {
        LiveViewPacket packet = PacketParser.Parse(bytes, Session.Id);
        if (packet.Kind != PacketKind.Video) return new(packet.Kind, default, null);
        ReassemblyResult result = Reassembler.Accept(packet, elapsed);
        byte[]? ack = result.AckSequence is ushort sequence ? Session.CreateAcknowledgement(sequence) : null;
        return new(packet.Kind, result, ack);
    }
}

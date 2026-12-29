using System.Buffers.Binary;
using Goggles3.Core;

namespace NebulaRelay.Receiver;

internal sealed class CompatibilityPacketStream
{
    private readonly ushort session;
    private readonly NativeAttemptJournal? journal;
    private readonly LiveProtocol protocol;
    private readonly NativeFragmentRecovery? recovery;
    private readonly HashSet<int>? discontinuities;

    public CompatibilityPacketStream(ushort session, bool recoverBit40, NativeAttemptJournal? journal = null, bool recoverBit80 = false)
    {
        if (recoverBit40 && recoverBit80) throw new ArgumentException("Choose one Compatibility recovery profile.");
        this.session = session;
        this.journal = journal;
        protocol = new(session);
        if (recoverBit80)
        {
            discontinuities = [];
            recovery = new(journal, bit80: true, discontinuity: index => discontinuities.Add(index),
                fenceOfficial: () => protocol.FencePendingForProbe());
        }
        else if (recoverBit40) recovery = new(journal);
    }

    internal bool NeedsReferenceReset(int index) => discontinuities?.Remove(index) == true;
    internal TimeSpan? Native80LastVideoAt => discontinuities is null ? null : recovery?.LastVideoAt;
    public long VideoBytes => protocol.VideoBytes;
    public byte[] CreateHandshake() => protocol.CreateHandshake();
    internal bool HasIncompleteGroups => protocol.HasIncompleteGroups;
    internal int FencePendingForProbe() => protocol.FencePendingForProbe();

    public PacketResult Accept(byte[] datagram, TimeSpan time, List<byte[]> ready, long? evidenceId = null)
    {
        recovery?.Prepare(time);
        PacketResult result = protocol.Accept(datagram);
        LiveViewPacket packet = recovery is not null || journal is not null ? PacketParser.Parse(datagram, session) : default;
        if (journal is not null)
        {
            journal.Write("rx", a: datagram.Length, b: datagram.Length >= 4 ?
                BinaryPrimitives.ReadUInt16LittleEndian(datagram.AsSpan(2)) : null,
                c: datagram.Length >= 7 ? datagram[6] : null, evidenceId: evidenceId);
            if (packet.Kind == PacketKind.Video)
                journal.Write(result.Rejected ? "fragment_rejected" : result.Duplicate ? "fragment_duplicate" : "fragment_accepted",
                    result.RejectionReason, a: packet.Sequence, b: packet.FragmentIndex, c: packet.FragmentCount,
                    d: packet.Payload.Length, evidenceId: evidenceId);
            else if (result.Rejected) journal.Write("packet_rejected", result.RejectionReason, evidenceId: evidenceId);
        }
        if (recovery is not null) recovery.Accept(packet, result.Video, time, ready);
        else if (result.Video is { } unit) ready.Add(unit);
        return result;
    }

    public void Tick(TimeSpan time, List<byte[]> ready) => recovery?.Tick(time, ready);
    public void Close(List<byte[]> ready) => recovery?.Close(ready);
    public void FinishCapture(List<byte[]> ready) => recovery?.FinishCapture(ready);
}

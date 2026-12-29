using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

/// <summary>Conditional input replay for the alternative wire profile. No socket.</summary>
internal sealed class PersistentReplay : ILiveViewTransport, IRecordedLiveViewReplay, ILiveViewReplayBoundary
{
    private sealed record Rx(double Due, byte[] Bytes, bool AfterRenewal);
    private List<Rx> input = [];
    private readonly int recordCount;
    internal int BufferedRecords { get { lock (gate) return input.Count; } }
    private readonly Stopwatch clock = new();
    private readonly Lock gate = new();
    private readonly bool usbFault;
    private readonly bool reportEof;
    private readonly double finalPreRenewalDue;
    private ushort active;
    private int received, subscriptions, ack, remapped;
    private double renewedAt = double.NaN;
    private bool closed;
    private bool usbLost;

    internal PersistentReplay(string path, string variant)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (reader.BaseStream.Length > 81L << 20) throw new InvalidDataException("Replay size limit.");
        Program.CheckTape(reader.BaseStream, path);
        long initial = -1, renewal = -1;
        while (reader.BaseStream.Position < reader.BaseStream.Length)
        {
            long ticks = reader.ReadInt64();
            reader.ReadInt64(); reader.ReadInt64(); reader.ReadInt64();
            int kind = reader.ReadInt32(), size = reader.ReadInt32();
            if (size < 0 || size > 256 << 10 || size > reader.BaseStream.Length - reader.BaseStream.Position)
                throw new InvalidDataException("Replay record length.");
            byte[] bytes = reader.ReadBytes(size);
            if (kind == 2 && size == 48)
            {
                if (initial < 0)
                {
                    initial = ticks;
                    SessionId = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2));
                }
                else if (variant is not ("persistent-foreign" or "persistent-i08-return" or "persistent-long-lab" or "persistent-long-review" or "persistent-transition-lab" or "persistent-field-short")) renewal = ticks;
            }
            else if (kind == 1 && initial >= 0)
                input.Add(new((ticks - (renewal >= 0 ? renewal : initial)) / 1e7, bytes, renewal >= 0));
        }
        if (initial < 0 || (input.Count == 0 && !variant.StartsWith("persistent-cold-", StringComparison.Ordinal)))
            throw new InvalidDataException("Replay does not contain a session.");
        recordCount = input.Count;
        finalPreRenewalDue = input.TakeWhile(row => !row.AfterRenewal).LastOrDefault()?.Due ?? 0;
        if (variant is "persistent-order" or "persistent-gap")
        {
            int index = input.FindIndex(100, row => row.Bytes.Length > 20 && row.Bytes[6] == 2);
            if (index < 0) throw new InvalidDataException("Missing reorder fixture frame.");
            if (variant == "persistent-gap") input.RemoveAt(index);
            else
            {
                Rx left = input[index], right = input[index + 1];
                if (right.Bytes.Length <= 20 || right.Bytes[6] != 2) throw new InvalidDataException("Not adjacent video packets.");
                input[index] = right with { Due = left.Due };
                input[index + 1] = left with { Due = right.Due };
            }
        }
        usbFault = variant == "persistent-reconnect";
        reportEof = variant != "persistent-silence" && !variant.StartsWith("persistent-cold-", StringComparison.Ordinal);
    }

    public ushort SessionId { get; }
    public Func<bool> HasBuffered => HasDueDatagram;

    private bool HasDueDatagram()
    {
        lock (gate)
        {
            if (closed || usbLost || received >= input.Count) return false;
            var next = input[received];
            return next.Due + (next.AfterRenewal ? renewedAt : 0) <= clock.Elapsed.TotalSeconds;
        }
    }
    public bool EndOfCapture { get { lock (gate) return reportEof && received == recordCount; } }
    internal bool Closed { get { lock (gate) return closed; } }
    internal int Copies { get { lock (gate) return received; } }
    internal int Acks { get { lock (gate) return ack; } }
    internal int Subscriptions { get { lock (gate) return subscriptions; } }
    internal int Remapped { get { lock (gate) return remapped; } }
    internal bool UsbFault => usbFault;
    internal void SimulateUnplug() { lock (gate) usbLost = true; }

    public ValueTask SendAsync(ReadOnlyMemory<byte> packet, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (closed || usbLost) throw new IOException("Simulated USB removal.");
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(packet.Span[2..]);
            if (packet.Length == 48 && packet.Span.SequenceEqual(PersistentReceiver.Subscription(id)))
            {
                if (subscriptions == 0)
                {
                    if (id != SessionId) throw new IOException("Unexpected initial LiveView ID.");
                    clock.Start();
                }
                else
                {
                    if (id != PersistentReceiver.NextLiveView(active)) throw new IOException("Invalid logical renewal identity.");
                    if (subscriptions == 1)
                    {
                        // Replay keeps archived control traffic preceding the recorded
                        // renewal. A renewal earlier than that tail must not compress
                        // all the dependent video that follows it into a single burst.
                        renewedAt = Math.Max(clock.Elapsed.TotalSeconds, finalPreRenewalDue);
                    }
                }
                active = id;
                subscriptions++;
            }
            else if (packet.Length == 34 && id == active && packet.Span.SequenceEqual(PersistentReceiver.Ack(id,
                BinaryPrimitives.ReadUInt16LittleEndian(packet.Span[8..]), BinaryPrimitives.ReadUInt16LittleEndian(packet.Span[10..]))))
                ack++;
            else throw new IOException("Unexpected experimental TX.");
        }
        return ValueTask.CompletedTask;
    }

    public async ValueTask<byte[]> ReceiveAsync(CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            double delay;
            lock (gate)
            {
                if (closed || usbLost) throw new IOException("Simulated USB removal.");
                if (received >= input.Count || input[received].AfterRenewal && double.IsNaN(renewedAt)) delay = 0.025;
                else
                {
                    var current = input[received];
                    delay = current.Due + (current.AfterRenewal ? renewedAt : 0) - clock.Elapsed.TotalSeconds;
                    if (delay <= 0)
                    {
                        received++;
                        byte[] data = current.Bytes;
                        if (active != SessionId && current.AfterRenewal &&
                            BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2)) == SessionId)
                        {
                            data = data.ToArray();
                            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), active);
                            data[7] = PacketParser.HeaderXor(data);
                            remapped++;
                        }
                        return data;
                    }
                }
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(delay, 0.001, 0.025)), token).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            // Historical attempts retain the counters. Drop RX objects and list capacity.
            input = [];
        }
    }
}

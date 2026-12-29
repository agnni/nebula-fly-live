using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using Goggles3.Core;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

/// <summary>Capture-driven transport. Original RX, subscription and ACK bytes are compared without header remapping.</summary>
internal sealed class EvidenceReplay : ILiveViewTransport, ILiveViewReplayBoundary, IRecordedLiveViewReplay
{
    private sealed record Record(long Tick, int Kind, byte[] Data);
    private readonly List<Record> rx = [], tx = [];
    private readonly Stopwatch clock = new();
    private readonly long origin, renewal;
    private int sent, received, subscriptions;
    private double slip;

    private readonly bool relativeRenewal;
    private readonly string fault;
    private byte[]? releasedControl;
    private bool usbLost;
    private readonly bool explicitStop;
    internal int InjectedRx { get; private set; }

    public EvidenceReplay(string records, bool relativeRenewal = false, string fault = "", bool explicitStop = false)
    {
        using var input = new BinaryReader(File.OpenRead(records));
        if (input.BaseStream.Length > 80L << 20) throw new InvalidDataException("07B capture exceeds the laboratory bound.");
        while (input.BaseStream.Position < input.BaseStream.Length)
        {
            long at = input.ReadInt64();
            input.ReadInt64(); input.ReadInt64(); input.ReadInt64();
            int kind = input.ReadInt32(), length = input.ReadInt32();
            if (length < 0 || length > 256 << 10 || length > input.BaseStream.Length - input.BaseStream.Position)
                throw new InvalidDataException("Invalid archive record.");
            if (kind is 1 or 2 or 3)
                (kind == 1 ? rx : tx).Add(new(at, kind, input.ReadBytes(length)));
            else input.BaseStream.Seek(length, SeekOrigin.Current);
        }
        var handshake = tx.Where(r => r.Kind == 2).ToArray();
        if (!(handshake.Length == 2 || explicitStop && handshake.Length == 1) ||
            handshake[0].Data.Length != 48 || (handshake.Length == 2 && !handshake[0].Data.SequenceEqual(handshake[1].Data)))
            throw new InvalidDataException("07B requires the recorded initial subscription and identical renewal.");
        this.relativeRenewal = relativeRenewal;
        this.fault = fault;
        origin = handshake[0].Tick;
        renewal = handshake.Length == 2 ? handshake[1].Tick : long.MaxValue;
        this.explicitStop = explicitStop;
        SessionId = BinaryPrimitives.ReadUInt16LittleEndian(handshake[0].Data.AsSpan(2));
    }

    internal long ArchivePayloadBytes => rx.Sum(row => (long)row.Data.Length) + tx.Sum(row => (long)row.Data.Length);
    public ushort SessionId { get; }
    internal double RenewalAt => (renewal - origin) / 1e7;
    internal double Elapsed => clock.Elapsed.TotalSeconds;
    internal double RenewalSlip => slip;
    internal int Rx => received;
    internal int Ack => sent - subscriptions;
    internal int Subscriptions => subscriptions;
    internal bool Closed { get; private set; }
    internal bool Exhausted => received == rx.Count && sent == tx.Count;
    public Func<bool> HasBuffered => () => releasedControl is not null || usbLost ||
        (received < rx.Count && IsAvailable(rx[received]));

    internal void ReleaseSpontaneousRx(bool video) => Interlocked.Exchange(ref releasedControl,
        rx.First(r => (!video || r.Tick > renewal) && r.Data.Length >= 7 && r.Data[6] == (video ? 2 : 1)).Data);

    internal void SimulateUsbLoss() => usbLost = true;
    public bool EndOfCapture => !explicitStop && received == rx.Count && Elapsed >= Due(rx[^1]) + 0.4;

    private double Due(Record item) => (item.Tick - origin) / 1e7 + (item.Tick > renewal ? slip : 0);
    private bool IsAvailable(Record item) => (item.Tick < renewal || subscriptions == 2) && Elapsed >= Due(item);

    public async ValueTask SendAsync(ReadOnlyMemory<byte> packet, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (sent >= tx.Count || !packet.Span.SequenceEqual(tx[sent].Data))
            throw new IOException($"07B TX differs from capture at {sent + 1}.");
        if (tx[sent].Kind == 2)
        {
            if (subscriptions == 0) clock.Start();
            else
            {
                if (fault == "uncertain") throw new IOException("08C.4 simulated ambiguous send after commit.");
                if (!relativeRenewal) await UntilAsync(RenewalAt, token).ConfigureAwait(false);
                slip = relativeRenewal ? Elapsed - RenewalAt : Math.Max(0, Elapsed - RenewalAt);
            }
            subscriptions++;
        }
        sent++;
    }

    public async ValueTask<byte[]> ReceiveAsync(CancellationToken token)
    {
        if (usbLost) throw new IOException("08C.4 simulated USB loss.");
        if (Interlocked.Exchange(ref releasedControl, null) is { } spontaneous)
        {
            InjectedRx++;
            return spontaneous;
        }
        if (received < rx.Count && (rx[received].Tick < renewal || subscriptions == 2))
        {
            var record = rx[received];
            await UntilAsync(Due(record), token).ConfigureAwait(false);
            received++;
            return record.Data;
        }
        await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
        throw new OperationCanceledException(token);
    }

    private async Task UntilAsync(double due, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            double left = due - Elapsed;
            if (left <= 0) return;
            if (left >= 0.003)
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0.001, left - 0.002)), token).ConfigureAwait(false);
            else Thread.SpinWait(32);
        }
    }

    public void Dispose() => Closed = true;
}

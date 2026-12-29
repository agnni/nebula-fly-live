using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace NebulaRelay.Receiver;

internal enum EvidenceKind { Rx = 1, Subscription, Ack, AnnexB, Admitted, Rejected }

/// <summary>One transport producer. It copies only admitted evidence and never waits for disk.</summary>
internal sealed class ProtocolEvidence : IAsyncDisposable
{
    internal const int HeaderSize = 40;
    private readonly record struct Record(long Ticks, long Id, long Related, long Decoder, EvidenceKind Kind, byte[] Bytes);
    private readonly Channel<Record> queue;
    private readonly Task writer;
    private readonly long origin, durationTicks, wireLimit, annexLimit, queueLimit;
    private readonly int recordLimit;
    private readonly Guid attempt;
    private long wire, annex, pendingBytes, peakBytes, offered, enqueued, written, queueDrops, afterLimit;
    private int pendingRecords, peakRecords;
    private string? stopReason, failure;
    private long stopTicks;

    internal ProtocolEvidence(string root, Guid attempt, long origin, TimeSpan duration, int recordLimit = 4096,
        long queueLimit = 8L << 20, long wireLimit = 128L << 20, long annexLimit = 96L << 20, Task? writerGate = null,
        bool extendedOfflineCapture = false, bool physicalBatteryCapture = false, bool fieldReadinessCapture = false)
    {
        int maximumSeconds = fieldReadinessCapture ? BatteryBenchLimits.FieldEvidenceSeconds : physicalBatteryCapture ? BatteryBenchLimits.EvidenceSeconds : extendedOfflineCapture ? 65 : 60;
        if (duration <= TimeSpan.Zero || duration > TimeSpan.FromSeconds(maximumSeconds)) throw new ArgumentOutOfRangeException(nameof(duration));
        this.attempt = attempt;
        this.origin = origin;
        this.recordLimit = recordLimit;
        this.queueLimit = queueLimit;
        this.wireLimit = wireLimit;
        this.annexLimit = annexLimit;
        durationTicks = (long)(duration.TotalSeconds * Stopwatch.Frequency);
        DirectoryPath = Path.Combine(root, $"protocol-{attempt:N}");
        queue = Channel.CreateBounded<Record>(new BoundedChannelOptions(recordLimit)
        {
            SingleWriter = true, SingleReader = true, FullMode = BoundedChannelFullMode.Wait
        });
        writer = Task.Run(() => WriteAsync(writerGate));
    }

    internal string DirectoryPath { get; }
    internal string? Cutoff => stopReason;
    internal string? Failure => Volatile.Read(ref failure);
    internal bool Covers(TimeSpan duration) => stopReason is null && Failure is null &&
        Stopwatch.GetTimestamp() - origin + duration.TotalSeconds * Stopwatch.Frequency < durationTicks;
    // Set on the receive pump before delivering a completed unit. A timeout/EOF drain has no triggering RX.
    internal long TriggeringRx { get; set; }

    internal void RecordRejected(long id, string? reason) =>
        RecordBytes(EvidenceKind.Rejected, id, 0, 0, Encoding.UTF8.GetBytes(reason ?? ""));

    internal void RecordBytes(EvidenceKind kind, long id, long related, long decoder, ReadOnlySpan<byte> payload)
    {
        offered++;
        long ticks = Stopwatch.GetTimestamp() - origin;
        bool isAnnex = kind is EvidenceKind.AnnexB or EvidenceKind.Admitted;
        int size = HeaderSize + payload.Length;
        if (stopReason is null)
        {
            if (ticks >= durationTicks) Stop("duration", ticks);
            else if ((isAnnex ? annex + size > annexLimit : wire + size > wireLimit))
                Stop(isAnnex ? "annex_limit" : "wire_limit", ticks);
        }
        if (stopReason is not null || Failure is not null)
        {
            afterLimit++;
            return;
        }

        // Includes the record currently being written. The exact-length copy is owned by the writer.
        int count = Interlocked.Increment(ref pendingRecords);
        long bytes = Interlocked.Add(ref pendingBytes, size);
        if (count > recordLimit || bytes > queueLimit ||
            !queue.Writer.TryWrite(new(ticks, id, related, decoder, kind, payload.ToArray())))
        {
            Release(size);
            queueDrops++;
            return;
        }
        peakBytes = Math.Max(peakBytes, bytes);
        peakRecords = Math.Max(peakRecords, count);
        enqueued++;
        if (isAnnex) annex += size;
        else wire += size;
    }

    private void Release(int size)
    {
        Interlocked.Add(ref pendingBytes, -size);
        Interlocked.Decrement(ref pendingRecords);
    }

    private void Stop(string reason, long ticks)
    {
        stopReason = reason;
        stopTicks = ticks;
    }

    public async ValueTask DisposeAsync()
    {
        long now = Stopwatch.GetTimestamp() - origin;
        if (stopReason is null) Stop(now >= durationTicks ? "duration" : "attempt_closed", Math.Min(now, durationTicks));
        queue.Writer.TryComplete();
        await writer.ConfigureAwait(false);
        try
        {
            await using var stream = new FileStream(Path.Combine(DirectoryPath, "summary.json"), FileMode.CreateNew,
                FileAccess.Write, FileShare.Read, 4096, FileOptions.Asynchronous);
            await JsonSerializer.SerializeAsync(stream, new
            {
                version = 1, attemptId = attempt, tickFrequency = Stopwatch.Frequency, transportGeneration = 1,
                reason = stopReason ?? "attempt_closed", stopTicks, durationTicks, recordLimit, queueLimit,
                wireLimit, annexLimit, peakRecords, peakBytes, offered, enqueued, written, queueDrops,
                omittedAfterCutoff = afterLimit, writerLoss = enqueued - written, wireBytes = wire, annexBytes = annex, failure = Failure
            }).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Volatile.Write(ref failure, error.Message);
        }
    }

    private async Task WriteAsync(Task? writerGate)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            await using var stream = new FileStream(Path.Combine(DirectoryPath, "records.bin"), FileMode.CreateNew,
                FileAccess.Write, FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
            if (writerGate is not null) await writerGate.ConfigureAwait(false);
            byte[] header = new byte[HeaderSize];
            await foreach (var record in queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    BinaryPrimitives.WriteInt64LittleEndian(header, record.Ticks);
                    BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(8), record.Id);
                    BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(16), record.Related);
                    BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(24), record.Decoder);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(32), (int)record.Kind);
                    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(36), record.Bytes.Length);
                    await stream.WriteAsync(header).ConfigureAwait(false);
                    await stream.WriteAsync(record.Bytes).ConfigureAwait(false);
                    written++;
                }
                finally { Release(HeaderSize + record.Bytes.Length); }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Volatile.Write(ref failure, error.Message);
            queue.Writer.TryComplete();
            while (queue.Reader.TryRead(out var record)) Release(HeaderSize + record.Bytes.Length);
        }
    }
}

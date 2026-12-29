using System.Diagnostics;
using System.Threading.Channels;

namespace NebulaRelay.Receiver;

public sealed record TimingSummary(long Count, double? MeanMs, double? P95UpperMs, double? MaxMs);
public sealed record PerformanceSummary(
    int InputDepth, int MaxInputDepth, long InputSaturations, long EncodedOverflows, long TransportFailures,
    long LastDecodedSequence, long LastPresentedSequence, long ReplacedFrames, long PendingFramesCleared,
    long PoolBuffersCreated, long BuffersReused, long PoolFallbacks,
    TimingSummary InputResidence, TimingSummary H264Interval, TimingSummary PipeWrite, TimingSummary PipeRead,
    TimingSummary BufferAllocation, TimingSummary BgraDelivery, TimingSummary DecodedInterval,
    TimingSummary WritePixels, TimingSummary RenderingInterval, TimingSummary ReplayLateness,
    long AllocatedBytes, int Gen0, int Gen1, int Gen2, double GcPauseMs)
{
    public TimingSummary? Assembly { get; init; }
    public TimingSummary? InputAdmissionWait { get; init; }
}

/// <summary>Opt-in bounded aggregate metrics. No events, file writes or frame retention on the data path.</summary>
public sealed class ReceiverPerformance
{
    internal readonly Timings QueueTime = new(), UnitInterval = new(), Write = new(), Read = new(),
        Allocate = new(), Deliver = new(), FrameInterval = new(), Draw = new(), Rendering = new(), Replay = new(),
        Assembly = new(), Admission = new();
    private readonly long initialAllocation = GC.GetTotalAllocatedBytes(false);
    private readonly int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
    private readonly TimeSpan initialPause = GC.GetTotalPauseDuration();
    private long lastUnit, lastFrame, lastRender, saturation, encodedOverflow, transportFailures;
    private long lastDecodedSequence, lastPresentedSequence, replaced, cleared;
    private long poolCreated, poolReused, poolFallbacks;
    private int depth, maxDepth;

    internal void InputDepth(int value)
    {
        Volatile.Write(ref depth, value);
        // Called under the input queue lock, or during generation teardown after both workers stop.
        if (value > maxDepth) Volatile.Write(ref maxDepth, value);
    }

    internal void Saturated() => Interlocked.Increment(ref saturation);
    internal int CurrentInputDepth => Volatile.Read(ref depth);
    internal void EncodedOverflow() => Interlocked.Increment(ref encodedOverflow);
    internal void TransportFailed() => Interlocked.Increment(ref transportFailures);
    internal void Unit() => Interval(UnitInterval, ref lastUnit);
    internal void Decoded(long sequence)
    {
        Interlocked.Exchange(ref lastDecodedSequence, sequence);
        Interval(FrameInterval, ref lastFrame);
    }
    internal void Replaced() => Interlocked.Increment(ref replaced);
    internal void Cleared() => Interlocked.Increment(ref cleared);
    internal void PoolBufferCreated() => Interlocked.Increment(ref poolCreated);
    internal void BufferReused() => Interlocked.Increment(ref poolReused);
    internal void PoolFallback() => Interlocked.Increment(ref poolFallbacks);
    internal void NewGeneration()
    {
        Interlocked.Exchange(ref lastUnit, 0);
        Interlocked.Exchange(ref lastFrame, 0);
    }

    public void RenderingTick() => Interval(Rendering, ref lastRender);
    public void ReplayPacket(TimeSpan lateness) => Replay.AddMilliseconds(Math.Max(0, lateness.TotalMilliseconds));
    public void Presented(long sequence, TimeSpan writePixelsTime)
    {
        Draw.AddMilliseconds(writePixelsTime.TotalMilliseconds);
        Interlocked.Exchange(ref lastPresentedSequence, sequence);
    }

    public PerformanceSummary Snapshot() => new(Volatile.Read(ref depth), Volatile.Read(ref maxDepth),
        Interlocked.Read(ref saturation), Interlocked.Read(ref encodedOverflow), Interlocked.Read(ref transportFailures),
        Interlocked.Read(ref lastDecodedSequence), Interlocked.Read(ref lastPresentedSequence),
        Interlocked.Read(ref replaced), Interlocked.Read(ref cleared),
        Interlocked.Read(ref poolCreated), Interlocked.Read(ref poolReused), Interlocked.Read(ref poolFallbacks),
        QueueTime.Summary(), UnitInterval.Summary(), Write.Summary(), Read.Summary(), Allocate.Summary(),
        Deliver.Summary(), FrameInterval.Summary(), Draw.Summary(), Rendering.Summary(), Replay.Summary(),
        GC.GetTotalAllocatedBytes(false) - initialAllocation, GC.CollectionCount(0) - g0,
        GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2, (GC.GetTotalPauseDuration() - initialPause).TotalMilliseconds)
        { Assembly = Assembly.Summary(), InputAdmissionWait = Admission.Summary() };

    private static void Interval(Timings timings, ref long timestamp)
    {
        long now = Stopwatch.GetTimestamp();
        long previous = Interlocked.Exchange(ref timestamp, now);
        if (previous != 0) timings.AddTicks(now - previous);
    }

    internal sealed class Timings
    {
        private const int BucketCount = 2001;
        private readonly long[] buckets = new long[BucketCount];
        private long total, max;

        public void AddSince(long start) => AddTicks(Stopwatch.GetTimestamp() - start);
        public void AddTicks(long ticks) => AddMilliseconds(ticks * 1000.0 / Stopwatch.Frequency);

        public void AddMilliseconds(double value)
        {
            long us = (long)(value * 1000);
            Interlocked.Increment(ref buckets[Math.Min(BucketCount - 1, (int)Math.Min(int.MaxValue, us / 100))]);
            Interlocked.Add(ref total, us);
            long prior;
            do { prior = Interlocked.Read(ref max); }
            while (us > prior && Interlocked.CompareExchange(ref max, us, prior) != prior);
        }

        public TimingSummary Summary()
        {
            long[] values = new long[buckets.Length];
            for (int i = 0; i < values.Length; i++) values[i] = Interlocked.Read(ref buckets[i]);
            long count = values.Sum();
            if (count == 0) return new(0, null, null, null);
            long rank = (long)Math.Ceiling(count * .95);
            int at = 0;
            for (; at < values.Length - 1; at++)
                if ((rank -= values[at]) <= 0) break;
            double maximum = Interlocked.Read(ref max) / 1000.0;
            double p95 = at == values.Length - 1 ? maximum : Math.Min(maximum, (at + 1) / 10.0);
            return new(count, Interlocked.Read(ref total) / (1000.0 * count), p95, maximum);
        }
    }
}

// Identical bounded policy, with enqueue timestamps stored alongside the existing arrays.
internal sealed class MeasuredDecoderInput : ChannelReader<byte[]>
{
    private readonly Channel<(byte[] Bytes, long Sent)> channel;
    private readonly ReceiverPerformance performance;
    private readonly object gate = new();
    private int depth;

    public MeasuredDecoderInput(int capacity, ReceiverPerformance performance)
    {
        this.performance = performance;
        channel = Channel.CreateBounded<(byte[], long)>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait
        });
    }

    public bool TryWrite(byte[] unit)
    {
        lock (gate)
        {
            if (!channel.Writer.TryWrite((unit, Stopwatch.GetTimestamp()))) return false;
            performance.InputDepth(++depth);
            return true;
        }
    }

    public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
        channel.Reader.WaitToReadAsync(cancellationToken);

    public override Task Completion => channel.Reader.Completion;

    public override bool TryRead(out byte[] item)
    {
        lock (gate)
        {
            if (!channel.Reader.TryRead(out var packet)) { item = null!; return false; }
            performance.InputDepth(--depth);
            performance.QueueTime.AddSince(packet.Sent);
            item = packet.Bytes;
            return true;
        }
    }

    public void Complete() => channel.Writer.TryComplete();

    public async ValueTask<bool> TryWriteWithinAsync(byte[] unit, TimeSpan limit, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(limit);
        try
        {
            // This queue has one producer. Between the availability check and
            // TryWrite, only the consumer can change its capacity.
            return await channel.Writer.WaitToWriteAsync(timeout.Token).ConfigureAwait(false) && TryWrite(unit);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
    }
}

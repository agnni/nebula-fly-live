namespace NebulaRelay.Receiver;

// Observational only. Session and generation authority remains in IntegratedSession.
internal sealed class SignalEpochDiagnostics(Func<TimeSpan> elapsed)
{
    private readonly object gate = new();
    private readonly List<Epoch> epochs = new(8);
    private const int Limit = 16;
    private int omitted;
    private FrameCounts strict, experimental;

    internal enum Event { Decoded, Published, Copied, Replaced, Discarded, Cleared }
    internal readonly record struct FrameCounts(long Decoded, long Published, long Copied)
    {
        internal FrameCounts Add(Event kind) => kind switch
        {
            Event.Decoded => this with { Decoded = Decoded + 1 },
            Event.Published => this with { Published = Published + 1 },
            Event.Copied => this with { Copied = Copied + 1 },
            _ => this
        };
    }
    internal readonly record struct SessionCounts(FrameCounts Strict, FrameCounts Adaptive, int OmittedEvents)
    {
        public long Decoded => Strict.Decoded + Adaptive.Decoded;
    }
    internal readonly record struct Key(long Transport, long Reception, long Decoder, bool Adaptive);
    internal readonly record struct Snapshot(Key Epoch, long Decoded, long Published, long Copied, long Replaced,
        long Discarded, long Cleared, double? FirstPublishMs, double? LastPublishMs,
        double? FirstCopyMs, double? LastCopyMs, double? LastDecodeMs,
        double? MeanWritePixelsMs, double MaxWritePixelsMs, double? PublishFps, double? CopyFps);

    internal void Observe(DecodedFrame frame, Event kind, TimeSpan copy = default)
    {
        if (frame.IntegratedStamp is { } stamp)
            Observe(stamp.Generation, !frame.SynchronizationVerified, kind, copy);
    }

    internal void Observe(SessionGeneration generation, bool adaptive, Event kind, TimeSpan copy = default)
    {
        Key key = new(generation.Transport, generation.Reception, generation.Decoder, adaptive);
        lock (gate)
        {
            if (adaptive) experimental = experimental.Add(kind);
            else strict = strict.Add(kind);
            Epoch? epoch = null;
            for (int i = epochs.Count - 1; i >= 0; --i)
            {
                if (epochs[i].Id != key) continue;
                epoch = epochs[i];
                break;
            }
            if (epoch is null)
            {
                if (epochs.Count == Limit) { omitted++; return; }
                epoch = new Epoch(key);
                epochs.Add(epoch);
            }
            epoch.Observe(kind, elapsed().TotalMilliseconds, copy.TotalMilliseconds);
        }
    }

    internal (Snapshot? Epoch, SessionCounts Totals) Read(SessionGeneration generation, bool adaptive)
    {
        Key key = new(generation.Transport, generation.Reception, generation.Decoder, adaptive);
        lock (gate)
        {
            SessionCounts totals = new(strict, experimental, omitted);
            foreach (Epoch epoch in epochs)
                if (epoch.Id == key) return (epoch.Read(), totals);
            return (null, totals);
        }
    }

    internal SessionCounts Totals()
    {
        lock (gate) return new(strict, experimental, omitted);
    }

    internal (Snapshot[] Epochs, int Omitted) Report()
    {
        lock (gate) return (epochs.Select(epoch => epoch.Read()).ToArray(), omitted);
    }

    private sealed class Epoch(Key id)
    {
        internal Key Id => id;
        private long decoded, published, copied, replaced, discarded, cleared;
        private double? firstPublish, lastPublish, firstCopy, lastCopy, lastDecode;
        private double copyTotal, copyMax;

        internal void Observe(Event kind, double now, double copyMs)
        {
            switch (kind)
            {
                case Event.Decoded: decoded++; lastDecode = now; break;
                case Event.Published: published++; firstPublish ??= now; lastPublish = now; break;
                case Event.Copied:
                    copied++;
                    firstCopy ??= now;
                    lastCopy = now;
                    copyTotal += copyMs;
                    copyMax = Math.Max(copyMax, copyMs);
                    break;
                case Event.Replaced: replaced++; break;
                case Event.Discarded: discarded++; break;
                case Event.Cleared: cleared++; break;
            }
        }

        internal Snapshot Read() => new(Id, decoded, published, copied, replaced, discarded, cleared,
            firstPublish, lastPublish, firstCopy, lastCopy, lastDecode, copied == 0 ? null : copyTotal/copied,
            copyMax, Rate(published, firstPublish, lastPublish), Rate(copied, firstCopy, lastCopy));

        private static double? Rate(long count, double? first, double? last) =>
            last - first is double span && span > 0 ? 1000 * (count - 1) / span : null;
    }
}

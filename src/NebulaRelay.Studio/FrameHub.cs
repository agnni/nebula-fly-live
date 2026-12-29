using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

// Dispatcher-owned input slot. The receiver mailbox and each output worker
// keep their own bounds and counters. No producer waits for a consumer.
internal sealed class FrameHub
{
    internal sealed record Work(DecodedFrame Frame, IReceiverSession Receiver, long Revision);
    private Work? latest;
    internal long Replaced { get; private set; }
    internal long Revoked { get; private set; }

    internal bool Offer(DecodedFrame source, IReceiverSession receiver, long revision)
    {
        if (source.Lease is not { } lease) return false;
        if (Take() is { } previous)
        {
            ++Replaced;
            previous.Frame.Dispose();
        }
        latest = new(source with { Lease = lease.Retain() }, receiver, revision);
        return true;
    }

    internal Work? Take()
    {
        var value = latest;
        latest = null;
        return value;
    }

    internal void Invalidate()
    {
        if (Take() is not { } value) return;
        ++Revoked;
        value.Frame.Dispose();
    }
}

namespace NebulaRelay.Receiver;

// The CPU decoder, one mailbox slot and one active consumer can each own one buffer.
// Additional retained frames get an independent allocation, without expanding the pool.
internal sealed class BgraBufferPool(int frameSize, ReceiverPerformance? performance = null)
{
    private const int Capacity = 3;
    private readonly Stack<byte[]> available = new(Capacity);
    private int created;

    public BgraBufferLease Rent()
    {
        lock (available)
        {
            if (available.TryPop(out byte[]? buffer))
            {
                performance?.BufferReused();
                return new(buffer, this);
            }
            if (created < Capacity)
            {
                created++;
                performance?.PoolBufferCreated();
                return new(new byte[frameSize], this);
            }
        }
        performance?.PoolFallback();
        return new(new byte[frameSize], null);
    }

    internal void Return(byte[] buffer)
    {
        lock (available) available.Push(buffer);
    }
}


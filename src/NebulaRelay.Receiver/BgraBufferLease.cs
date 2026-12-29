using System.Buffers;

namespace NebulaRelay.Receiver;

internal sealed class BgraBufferLease : IDisposable
{
    private sealed class Shared(byte[] buffer, Action<byte[]>? reclaim)
    {
        internal readonly byte[] Buffer = buffer;
        internal readonly Action<byte[]>? Reclaim = reclaim;
        internal int Owners = 1;
    }

    private Shared? owner;
    internal BgraBufferLease(byte[] buffer, BgraBufferPool? pool) : this(new Shared(buffer, pool is null ? null : pool.Return)) { }
    private BgraBufferLease(Shared shared) => owner = shared;

    internal static BgraBufferLease RentShared(int bytes) =>
        new(new Shared(ArrayPool<byte>.Shared.Rent(bytes), buffer => ArrayPool<byte>.Shared.Return(buffer)));

    public byte[] Buffer => Volatile.Read(ref owner)?.Buffer ?? throw new ObjectDisposedException(nameof(BgraBufferLease));

    internal BgraBufferLease Retain()
    {
        var shared = Volatile.Read(ref owner) ?? throw new ObjectDisposedException(nameof(BgraBufferLease));
        int references;
        do
        {
            references = Volatile.Read(ref shared.Owners);
            if (references == 0) throw new ObjectDisposedException(nameof(BgraBufferLease));
        } while (Interlocked.CompareExchange(ref shared.Owners, references + 1, references) != references);
        return new(shared);
    }

    public void Dispose()
    {
        var shared = Interlocked.Exchange(ref owner, null);
        if (shared is not null && Interlocked.Decrement(ref shared.Owners) == 0)
            shared.Reclaim?.Invoke(shared.Buffer);
    }
}

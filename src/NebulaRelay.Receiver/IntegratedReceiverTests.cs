namespace NebulaRelay.Receiver;

public static class IntegratedReceiverTests
{
    public static void Run()
    {
        var source = new SourceId(Guid.NewGuid());
        var session = new IntegratedSession(source, new(Guid.NewGuid()), 1);
        var format = new H264Format(1440, 1080);
        session.OpenTransport();
        Throws(session.OpenTransport, "Double transport owner");
        session.ConfirmTransport();
        Require(session.Read().TransportReady && !session.Read().VideoReady, "Control is not video");
        session.OpenDecoder(1, 3, [1], [2], format);
        Require(session.Read().Reference == ReferenceConfidence.AwaitingOutput, "IDR without output");
        Throws(() => session.OpenDecoder(2, 4, [1], [2], format), "Decoder overlap");
        var stamp = session.Stamp(1, 1);
        Require(session.Accepts(stamp), "Current frame accepted");
        using (var permit = session.EnterPublication(stamp))
            Require(permit is not null, "Current frame may enter the publication fence");
        var before = session.Read();
        session.Invalidate(InvalidationCause.SignalSilence);
        Require(!session.Accepts(stamp) && session.Stamp(1, 2) is null, "Late callback after retirement");
        Require(session.EnterPublication(stamp) is null, "Late dispatcher action cannot enter");
        Require(session.Read().Generation.Reception > before.Generation.Reception, "Epoch advances");
        Throws(() => session.OpenDecoder(2, 4, [1], [2], format), "Rearm waits for decoder close");
        session.DecoderClosed(1);
        session.OpenDecoder(2, 4, [1], [2], format);
        session.CloseTransport(InvalidationCause.Cancellation);
        Require(!session.Accepts(stamp) && session.Stamp(2, 3) is null, "Cancellation during rearm");
        session.DecoderClosed(2);
        var replacement = new IntegratedSession(source, new(Guid.NewGuid()), 2);
        replacement.OpenTransport();
        replacement.OpenDecoder(1, 3, [1], [2], format);
        Require(!replacement.Accepts(stamp), "Attempt boundary rejects old identities");
        replacement.Invalidate(InvalidationCause.End);
        replacement.DecoderClosed(1);
        replacement.CloseTransport(InvalidationCause.End);

        var performance = new ReceiverPerformance();
        var pool = new BgraBufferPool(16, performance);
        var dispatcher = new FrameDispatcher(performance);
        var lease1 = pool.Rent();
        var lease2 = pool.Rent();
        var firstBuffer = lease1.Buffer;
        var secondBuffer = lease2.Buffer;
        dispatcher.Publish(Frame(1, lease1));
        dispatcher.Publish(Frame(2, lease2));
        dispatcher.DiscardLast();
        dispatcher.Complete();
        var lease3 = pool.Rent();
        dispatcher.Publish(Frame(3, lease3));
        // Renting after the drops must expose the same returned pool buffers.
        using var returned1 = pool.Rent();
        using var returned2 = pool.Rent();
        Require(!ReferenceEquals(returned1.Buffer, returned2.Buffer) &&
            new[] { firstBuffer, secondBuffer }.Contains(returned1.Buffer) &&
            new[] { firstBuffer, secondBuffer }.Contains(returned2.Buffer), "All mailbox leases returned");
        Require(!dispatcher.Frames.TryRead(out _), "Closed mailbox drained");
        Console.WriteLine("PASS A: generation fences, exclusive decoder, retirement, stale callbacks and mailbox disposal");
    }

    private static DecodedFrame Frame(long sequence, BgraBufferLease lease) =>
        new(1, sequence, TimeSpan.Zero, 2, 2, 8, FramePixelFormat.Bgra32, null, FrameIntegrity.Unverified, lease.Buffer)
        { Lease = lease };

    private static void Require(bool value, string detail)
    {
        if (!value) throw new InvalidOperationException(detail);
    }

    private static void Throws(Action action, string detail)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException(detail);
    }
}

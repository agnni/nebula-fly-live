namespace NebulaRelay.Receiver;

// Used by the sole decoder worker. A configuration match is an eligibility
// check for experimental Source. It does not verify a stream's references.
internal sealed class DecoderBoundary07(bool requireAccess = false)
{
    private H264Synchronizer inspect = new(allowDiagnosticStart: !requireAccess);
    private byte[]? active;
    private byte[]? expected;
    private bool independentSeen;
    internal bool Linked => active is not null && independentSeen;

    internal void BeginRetainedEpoch()
    {
        expected = active ?? expected ?? throw new InvalidDataException("Missing retained configuration.");
        active = null;
        inspect = new(allowDiagnosticStart: true);
    }

    internal byte[] EstablishIndependent(ReadOnlyMemory<byte> unit, byte[]? initialization)
    {
        byte[] prefix = initialization ?? active ?? throw new InvalidDataException("Independent access configuration is absent.");
        var fresh = new H264Synchronizer();
        fresh.Inspect(prefix);
        H264Assessment next = fresh.Inspect(unit);
        if (next is not { Kind: H264UnitKind.Ready, IsIdr: true })
            throw new InvalidDataException("Independent access failed strict admission.");
        inspect = fresh;
        active = next.Initialization ?? prefix;
        expected = null;
        independentSeen = true;
        return active;
    }

    internal H264Assessment Assess(ReadOnlyMemory<byte> unit, Action flushReferences)
    {
        var assessment = inspect.Inspect(unit);
        if (expected is not null && assessment.Kind is H264UnitKind.Invalid or H264UnitKind.MissingParameters)
            throw new InvalidDataException("Retained access does not have a valid linked configuration.");
        if (assessment.Kind == H264UnitKind.Ready && assessment.Initialization is { } linked)
        {
            if ((expected ?? active) is { } prior && !linked.AsSpan().SequenceEqual(prior))
            {
                if (!assessment.IsIdr)
                {
                    if (!requireAccess) throw new InvalidDataException("Retained H.264 configuration changed without an IDR.");
                    // Do not feed the new stream's P picture into a retained decoder.
                    // Keep only its validated configuration and wait for independent access.
                    flushReferences();
                    inspect = new();
                    inspect.Inspect(linked);
                    active = expected = null;
                    independentSeen = false;
                    return new(H264UnitKind.AwaitingRandomAccess);
                }
                flushReferences();
            }
            active = linked;
            expected = null;
        }
        if (assessment.Kind == H264UnitKind.Ready && assessment.IsIdr) independentSeen = true;
        else if (assessment.Kind is H264UnitKind.Invalid or H264UnitKind.MissingParameters) independentSeen = false;
        return assessment;
    }
}

using System.Diagnostics;

namespace NebulaRelay.Receiver;

public sealed partial class SubscriptionRecovery
{
    internal sealed class AutomaticRecoveryLease
    {
        private int decision = 1;
        internal bool Active => Volatile.Read(ref decision) == 1;
        internal void Revoke() => Interlocked.CompareExchange(ref decision, 0, 1);
        internal bool TryCommit() => Interlocked.CompareExchange(ref decision, 2, 1) == 1;
    }

    private sealed record AutomaticGrant(SessionGeneration Generation, long Revision, AutomaticRecoveryLease Lease);
    private AutomaticGrant? automaticGrant;
    internal bool AutomaticEnabled { get; init; }

    internal bool RequestAutomatic(AutomaticRecoveryLease lease) =>
        AutomaticEnabled && authority?.WithRecoverySnapshot(snapshot =>
        {
            if (automaticGrant is not null || !lease.Active || Volatile.Read(ref state) != Idle ||
                AutomaticRecoveryGate() != Block.Ready) return false;
            automaticGrant = new(snapshot.Generation, snapshot.Revision, lease);
            if (Interlocked.CompareExchange(ref state, Requested, Idle) != Idle)
            {
                automaticGrant = null;
                return false;
            }
            journal?.Write("r1_automatic_requested", "standalone_policy_grant",
                a: snapshot.Generation.Reception, b: snapshot.Revision, c: snapshot.Generation.Decoder);
            journal?.Write("r1_requested", "Automatic", a: 1);
            return true;
        }) == true;

    private Block AutomaticRecoveryGate()
    {
        var gate = IntegratedGate();
        if (gate != Block.Ready) return gate;
        long at = Interlocked.Read(ref retiredAt), rx = Interlocked.Read(ref lastRx);
        if (at < 0 || Stopwatch.GetElapsedTime(at) < onDelay) return Block.ConfirmationDelay;
        return rx < 0 || Stopwatch.GetElapsedTime(rx) < silence ? Block.RxNotQuiet : Block.Ready;
    }

    private bool AutomaticQuiet() =>
        automaticGrant is { Lease.Active: true } && AutomaticRecoveryGate() == Block.Ready;

    private bool CommitAutomatic(ushort session, Func<bool> stillEligible) =>
        authority?.WithRecoverySnapshot(snapshot =>
        {
            if (automaticGrant is not { } ticket || snapshot.Generation != ticket.Generation ||
                snapshot.Revision != ticket.Revision || !AutomaticQuiet() || !stillEligible() || !ticket.Lease.TryCommit())
            {
                End("automatic_commit_rejected");
                return false;
            }
            if (!BeginProbe(session, () => 0)) return false;
            journal?.Write("r1_automatic_committed", "standalone_policy_grant",
                a: snapshot.Generation.Reception, b: snapshot.Revision, c: snapshot.Generation.Decoder);
            return true;
        }) == true;
}

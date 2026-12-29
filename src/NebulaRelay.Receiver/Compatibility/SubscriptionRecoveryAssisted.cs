using System.Diagnostics;

namespace NebulaRelay.Receiver;

public sealed partial class SubscriptionRecovery
{
    // Both the owner and the pump compare this exact generation/revision under IntegratedSession.
    internal readonly record struct AssistedTicket(SessionGeneration Generation, long Revision, long Episode);
    private AssistedTicket? assistedConsent;
    internal bool AssistedEnabled { get; init; }
    internal Action<SubscriptionRecovery>? OfflineBeforeCommit { get; set; }
    internal Func<Task>? OfflineBeforeRetirement { get; set; }

    internal bool ConfirmAssisted(AssistedTicket ticket) =>
        AssistedEnabled && authority?.WithRecoverySnapshot(snapshot =>
        {
            if (!MatchesCurrent(snapshot, ticket) || assistedConsent.HasValue || !ConfirmGogglesCamera()) return false;
            assistedConsent = ticket;
            TraceAssistance("confirmed", ticket);
            return true;
        }) == true;

    internal bool RequestAssisted(AssistedTicket ticket) =>
        AssistedEnabled && authority?.WithRecoverySnapshot(snapshot =>
        {
            if (!MatchesCurrent(snapshot, ticket) || assistedConsent != ticket) return false;
            if (Pending) return true;
            if (!Request()) return false;
            TraceAssistance("accepted", ticket);
            return true;
        }) == true;

    internal void RevokeAssisted(string reason)
    {
        if (!AssistedEnabled || authority is null) return;
        authority.WithRecoverySnapshot(_ =>
        {
            if (assistedConsent is not { } ticket) return false;
            assistedConsent = null;
            if (Pending) End(reason);
            else if (Volatile.Read(ref state) == Idle) Interlocked.Exchange(ref markedOn, -1);
            TraceAssistance(reason, ticket);
            return true;
        });
    }

    private bool CommitAssisted(ushort session, Func<bool> stillEligible)
    {
        return authority?.WithRecoverySnapshot(snapshot =>
        {
            if (assistedConsent is not { } ticket || !MatchesCurrent(snapshot, ticket) ||
                !ReadyToSend || !stillEligible())
            {
                RevokeAssisted("assisted_commit_rejected");
                if (Pending) End("assisted_commit_rejected");
                return false;
            }
            if (!BeginProbe(session, () => 0)) return false;
            assistedConsent = null;
            TraceAssistance("committed", ticket);
            return true;
        }) == true;
    }

    private bool MatchesCurrent(SessionSnapshot snapshot, AssistedTicket ticket) =>
        ticket.Episode == ticket.Generation.Reception && snapshot.Generation == ticket.Generation &&
        snapshot.Revision == ticket.Revision && authority?.CanRenewSubscription == true;

    internal void TraceAssistedTxUncertain() => journal?.Write("assisted_tx_outcome",
        "uncertain_after_commit_no_retry");

    private void TraceAssistance(string outcome, AssistedTicket ticket) =>
        journal?.Write("assisted_authority", outcome, a: ticket.Generation.Reception,
            b: ticket.Generation.Decoder, c: ticket.Revision, d: ticket.Episode);
}

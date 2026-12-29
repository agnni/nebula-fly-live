namespace NebulaRelay.Receiver;

internal static class RecoveryWindow07
{
    internal static readonly TimeSpan Retention = TimeSpan.FromSeconds(35);
    internal static readonly TimeSpan Freshness = TimeSpan.FromMilliseconds(750);
    internal enum Action { Wait, Renew, RetireReferences, Restart }

    internal static bool CanRetain(TimeSpan now, TimeSpan? lastVcl, TimeSpan? lastCompatible, bool linked, TimeSpan? laboratoryRetention = null) =>
        linked && lastVcl is { } vcl && lastCompatible is { } image && now >= vcl && now >= image &&
        now - vcl < (laboratoryRetention ?? Retention) && now - image < (laboratoryRetention ?? Retention);

    // A second logical renewal can consume the remaining time, not recreate it.
    internal static TimeSpan RetainedDeadline(TimeSpan now, TimeSpan? lastVcl, TimeSpan? lastPicture,
        bool linked, TimeSpan current, TimeSpan? laboratoryRetention = null)
    {
        if (!CanRetain(now, lastVcl, lastPicture, linked, laboratoryRetention) || current != TimeSpan.Zero && now >= current)
            return TimeSpan.Zero;
        var deadline = (lastVcl!.Value < lastPicture!.Value ? lastVcl.Value : lastPicture.Value) + (laboratoryRetention ?? Retention);
        return current == TimeSpan.Zero || deadline < current ? deadline : current;
    }

    internal static bool RetentionExpired(TimeSpan now, TimeSpan deadline) =>
        deadline > TimeSpan.Zero && now >= deadline;

    // Per live socket. Count access recovery separately from absence of datagrams.
    // Holding a valid transport lets an eventual IDR arrive without a restart loop.
    internal sealed class AccessBudget
    {
        private int silence, blocked;
        private long lastCopy;
        private TimeSpan? waiting;
        private TimeSpan lastRequest;
        internal volatile bool Exhausted;

        internal Action Poll(Action original,TimeSpan now,TimeSpan subscribed,TimeSpan? video,
            long strictCopies,bool busy,out bool repeat)
        {
            repeat=false;
            if(strictCopies!=lastCopy)
            {
                lastCopy=strictCopies;
                silence=blocked=0;
                waiting=null;
                Exhausted=false;
            }
            if(original==Action.RetireReferences)return original;
            if(video is {} at && now-at<TimeSpan.FromSeconds(2))
            {
                waiting??=now;
                if(now-waiting.Value<TimeSpan.FromSeconds(blocked==0 ? 3 : 10))return Action.Wait;
                if(blocked>=2){Exhausted=true;return Action.Wait;}
                if(busy)return Action.Wait;
                ++blocked;
                waiting=null;
                return Action.Renew;
            }
            waiting=null;
            if(busy)return Action.Wait;
            if((original is Action.Renew or Action.Restart) && silence<2)
            {
                ++silence;
                return Action.Renew;
            }
            // Repeat the known start on the current identity only while waiting for
            // its first video. No epoch reset, no new socket and no change in ACK state.
            if((video is null || silence>=2) && now-subscribed>=TimeSpan.FromSeconds(1) &&
                now-lastRequest>=TimeSpan.FromSeconds(silence<2 ? 1 : 10))
            {
                lastRequest=now;
                repeat=true;
            }
            return Action.Wait;
        }
    }

    internal static Action Decide(TimeSpan now, TimeSpan subscribed, TimeSpan? video, TimeSpan? lastVcl,
        TimeSpan? lastCompatible, bool linked, bool confirmed, int renewals, bool rxReady, bool replayEnded, TimeSpan? laboratoryRetention = null, TimeSpan retainedDeadline = default)
    {
        if (lastVcl is { } last && now - last >= (laboratoryRetention ?? Retention)) return Action.RetireReferences;
        if (rxReady) return Action.Wait;
        if (video is { } recent && now - recent < TimeSpan.FromSeconds(2))
        {
            // Fresh packets can remain undecodable. Reopen only after a full independent-access budget.
            TimeSpan progress = lastCompatible is { } image && image > subscribed ? image : subscribed;
            bool laboratoryContextHeld = laboratoryRetention is not null && (retainedDeadline > now ||
                CanRetain(now, lastVcl, lastCompatible, linked, laboratoryRetention));
            return now - progress >= Retention && !laboratoryContextHeld ? Action.Restart : Action.Wait;
        }
        // A confirmation is a reason to observe that identity longer, not evidence of video.
        TimeSpan due = video is { } prior ? prior + TimeSpan.FromSeconds(2) :
            subscribed + TimeSpan.FromSeconds(confirmed ? 15 : 10);
        if (now < due) return Action.Wait;
        if (replayEnded) return Action.Restart;
        if (renewals < 2) return Action.Renew;
        return CanRetain(now, lastVcl, lastCompatible, linked, laboratoryRetention) ? Action.Wait : Action.Restart;
    }
}

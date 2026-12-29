using NebulaRelay.Receiver;
using NebulaRelay.Output;

namespace NebulaRelay.Studio;

internal enum ConnectionAction { Start, Retry, Stop, Assist }
internal enum StudioStopOrigin { Button, Window, ReplayEnd, Benchmark, ProductionStandby }

internal readonly record struct ConnectionButton(string Label, ConnectionAction Action, bool Enabled);
internal enum ConnectionContinuity { Unknown, Observed }
internal readonly record struct SmartConnectionSnapshot(
    bool Active, bool Stopping, bool Replay, bool DeviceDetected, bool Confirmed, bool VideoRx,
    bool Access, ImageFreshness Freshness, ConnectionContinuity Continuity, bool ProgramProtected,
    OutputMode? EffectiveOutput, ReceiverState? ReceiverState, NativeSyncStage? Stage,
    bool CanAssist, bool Assisting, bool WaitedForIdr, bool HadImage, string? EndHint);
internal readonly record struct SmartConnectionView(string State, string Hint, ConnectionButton Button, bool CanCancel = false);

internal static class StudioConnection
{
    public static string EndHint(ReceiverStopReason? reason, bool replayEnded) => reason switch
    {
        ReceiverStopReason.DurationLimit => "Timeout",
        ReceiverStopReason.SynchronizationTimeout => "SyncTimeout",
        ReceiverStopReason.CancellationRequested => replayEnded ? "ReplayEnded" : "SessionEnded",
        _ => "SessionFailed"
    };

    public static ConnectionButton Button(bool active, bool stopping, bool replay, bool adapterAvailable, string? endHint)
    {
        if (active) return new(replay ? "Stop" : "Disconnect", ConnectionAction.Stop, !stopping);
        if (replay) return new("Play", ConnectionAction.Start, !stopping);
        return NeedsRetry(endHint)
            ? new("Retry", ConnectionAction.Retry, adapterAvailable && !stopping)
            : new("Connect", ConnectionAction.Start, adapterAvailable && !stopping);
    }

    public static string State(bool active, bool stopping, bool picture, string? endHint,
        ReceiverState? receiverState, NativeSyncStage? nativeStage)
    {
        if (!active) return NeedsRetry(endHint) ? "Failed" : "Waiting";
        if (stopping || receiverState is ReceiverState.Stopping or ReceiverState.Stopped) return "Stopping";
        if (picture) return "Receiving";
        if (receiverState == ReceiverState.Recovering) return "Recovering";
        return nativeStage switch
        {
            NativeSyncStage.Communication => "WaitingCommunication",
            NativeSyncStage.ParameterSets => "WaitingParameters",
            NativeSyncStage.RandomAccess => "WaitingIdr",
            NativeSyncStage.Rearming => "RearmingDecoder",
            NativeSyncStage.FirstFrame or NativeSyncStage.Streaming => "WaitingFrame",
            _ when receiverState is ReceiverState.Synchronizing or ReceiverState.Streaming => "Synchronizing",
            _ => "Connecting"
        };
    }

    public static SmartConnectionView Smart(SmartConnectionSnapshot snapshot)
    {
        if (snapshot.Stopping || snapshot.Active && snapshot.ReceiverState is ReceiverState.Stopping or ReceiverState.Stopped)
            return new("Stopping", "StoppingHelp", new("Disconnect", ConnectionAction.Stop, false));
        if (!snapshot.Active)
        {
            bool ready = snapshot.Replay || snapshot.DeviceDetected;
            if (NeedsRetry(snapshot.EndHint))
                return new("Failed", ready ? snapshot.EndHint! : "SmartNoInputHelp", new("Retry", ConnectionAction.Retry, ready));
            return ready
                ? new("Waiting", snapshot.EndHint ?? (snapshot.Replay ? "ReplayHelp" : "WaitingHelp"),
                    new("SmartStart", ConnectionAction.Start, true))
                : new("SmartOffline", "SmartNoInputHelp", new("SmartOffline", ConnectionAction.Start, false));
        }
        if (!snapshot.Confirmed)
            return new("Connecting", "WaitingCommunicationHelp", new("Connecting", ConnectionAction.Stop, false), true);
        if (snapshot.Access && snapshot.Continuity == ConnectionContinuity.Observed &&
            snapshot.Freshness is ImageFreshness.Fresh or ImageFreshness.Delayed)
            return new("Receiving", snapshot.Freshness == ImageFreshness.Delayed ? "ImageDelayedHelp" : "ReceivingHelp",
                new("Disconnect", ConnectionAction.Stop, true));
        if (snapshot.CanAssist || snapshot.Assisting || snapshot.HadImage && snapshot.ProgramProtected ||
            snapshot.Freshness == ImageFreshness.Expired ||
            snapshot.Stage == NativeSyncStage.Rearming)
            return new("Recovering", snapshot.CanAssist && !snapshot.Assisting ? "SmartAssistHelp" : "SmartRecoveryWaitHelp",
                new("SmartRecover", ConnectionAction.Assist, snapshot.CanAssist && !snapshot.Assisting), true);

        string hint = snapshot.Stage switch
        {
            NativeSyncStage.RandomAccess when snapshot.WaitedForIdr => "WaitingIdrLongHelp",
            NativeSyncStage.RandomAccess => "WaitingIdrHelp",
            NativeSyncStage.ParameterSets when snapshot.VideoRx => "WaitingParametersHelp",
            _ when !snapshot.VideoRx && !snapshot.Access => "SmartWaitingVideoHelp",
            _ when snapshot.Access => "WaitingFrameHelp",
            _ => "WaitingParametersHelp",
        };
        return new("Synchronizing", hint, new("Synchronizing", ConnectionAction.Stop, false), true);
    }

    private static bool NeedsRetry(string? endHint) =>
        endHint is "Timeout" or "SyncTimeout" or "SessionFailed" or "DecoderUnavailable";
}

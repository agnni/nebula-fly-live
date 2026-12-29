using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal enum ImageFreshness { Waiting, Fresh, Delayed, Expired }
internal enum LiveViewAssist { None, OffMarked, OnMarked }

// Used on Studio's dispatcher. All times belong to the current receiver's monotonic clock.
internal sealed class SignalFreshness
{
    internal static readonly TimeSpan WarnAfter = TimeSpan.FromMilliseconds(500);
    internal static readonly TimeSpan ExpireAfter = OutputController<DecodedFrame>.StaleAfter;
    private const int RecoveryFrames = 3;
    private OutputFrameId? last, retired;
    private TimeSpan? lastFrameAt, invalidatedAt;
    private bool expired, recoveryHold;
    private bool cameraConfirmed;
    private int recoveryFrames;

    public OutputMode? ManualProgramMode { get; private set; }
    public bool ProgramHeld => recoveryHold || ManualProgramMode.HasValue;
    public LiveViewAssist Assist { get; private set; }
    public OutputFrameId? Last => last;

    public void Begin()
    {
        last = retired = null;
        lastFrameAt = invalidatedAt = null;
        expired = false;
        cameraConfirmed = false;
        recoveryFrames = 0;
        Assist = LiveViewAssist.None;
    }

    internal static bool Recent(TimeSpan? at, TimeSpan now, TimeSpan maxAge) =>
        at is { } value && now >= value && now - value < maxAge;

    internal static bool OfferAssist(bool confirmed, TimeSpan? waitingSince, TimeSpan? videoAt, TimeSpan now, TimeSpan notice) =>
        confirmed && waitingSince is { } at && now - at >= notice && Recent(videoAt, now, ExpireAfter);

    public ImageFreshness At(TimeSpan now) => lastFrameAt is null
        ? expired ? ImageFreshness.Expired : ImageFreshness.Waiting
        : Recent(lastFrameAt, now, WarnAfter) ? ImageFreshness.Fresh
        : Recent(lastFrameAt, now, ExpireAfter) ? ImageFreshness.Delayed : ImageFreshness.Expired;

    public bool HasExpired(TimeSpan now) => lastFrameAt is not null && At(now) == ImageFreshness.Expired;

    public bool Accepts(OutputFrameId id, TimeSpan decodedAt, TimeSpan now, bool verified) =>
        verified && AcceptsTimestamp(id,decodedAt,now);

    internal bool AcceptsTimestamp(OutputFrameId id,TimeSpan decodedAt,TimeSpan now) =>
        Recent(decodedAt, now, ExpireAfter) &&
        (invalidatedAt is null || decodedAt > invalidatedAt.Value) &&
        (retired is null || id.CompareTo(retired.Value) > 0) &&
        (last is null || id.CompareTo(last.Value) > 0);

    public void Presented(OutputFrameId id, TimeSpan decodedAt)
    {
        if (last is { } previousFrame && (previousFrame.Session != id.Session || previousFrame.Decoder != id.Decoder))
            cameraConfirmed = false;
        if (ProgramHeld)
        {
            bool consecutive = last is { } previous && previous.Session == id.Session && previous.Decoder == id.Decoder &&
                Recent(lastFrameAt, decodedAt, WarnAfter);
            recoveryFrames = consecutive ? Math.Min(RecoveryFrames, recoveryFrames + 1) : 1;
        }
        last = id;
        lastFrameAt = decodedAt;
        expired = false;
    }

    public void Invalidate(TimeSpan at, bool signalExpired = false, OutputFrameId? retirement = null)
    {
        if (retirement is { } frame)
        {
            if (retired is null || frame.CompareTo(retired.Value) > 0)
                retired = frame with { Sequence = long.MaxValue };
        }
        else
        {
            invalidatedAt = invalidatedAt is { } previous && previous > at ? previous : at;
        }
        lastFrameAt = null;
        recoveryFrames = 0;
        expired = signalExpired;
        cameraConfirmed = false;
        recoveryHold = true;
    }

    public void ProtectProgram(OutputMode mode)
    {
        if (ManualProgramMode is null)
        {
            cameraConfirmed = false;
            recoveryFrames = 0;
        }
        ManualProgramMode = mode;
    }

    public bool VideoReady(TimeSpan now) => At(now) == ImageFreshness.Fresh;

    internal bool StableForConsent(TimeSpan now) =>
        ProgramHeld && recoveryFrames == RecoveryFrames && VideoReady(now);

    public bool CameraReady(TimeSpan now) => cameraConfirmed && VideoReady(now);

    public bool ConfirmCamera(TimeSpan now)
    {
        if (!VideoReady(now)) return false;
        cameraConfirmed = true;
        return true;
    }

    public bool CanResume(TimeSpan now, bool requireCamera = false) =>
        ProgramHeld && recoveryFrames == RecoveryFrames && VideoReady(now) &&
        ((!requireCamera && ManualProgramMode is null) || CameraReady(now));

    public bool Resume(TimeSpan now, bool requireCamera = false)
    {
        if (!CanResume(now, requireCamera)) return false;
        ManualProgramMode = null;
        recoveryHold = false;
        recoveryFrames = 0;
        return true;
    }

    // Continuation consumes an existing explicit grant. It cannot create an initial grant.
    internal bool Continue(Guid attempt, Guid? grant, TimeSpan now)
    {
        if (attempt==Guid.Empty || attempt!=grant || !ProgramHeld ||
            recoveryFrames!=RecoveryFrames || !VideoReady(now)) return false;
        cameraConfirmed=true;
        return Resume(now,true);
    }

    public void ReleaseProtection() => recoveryHold = false;

    public void MarkOff() => Assist = LiveViewAssist.OffMarked;
    public void MarkOn() => Assist = LiveViewAssist.OnMarked;

    public void EndAssist() => Assist = LiveViewAssist.None;
}

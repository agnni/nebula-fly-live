using System.Security.Cryptography;

namespace NebulaRelay.Receiver;

public enum InvalidationCause { None, SignalSilence, SubscriptionRenewal, AssemblyBoundary, Configuration, DecoderFailure, Cancellation, End, SpontaneousDependent }
public enum ReferenceConfidence { Unknown, AwaitingOutput, IndependentVerified, CompatibleUnverified }
public readonly record struct SourceId(Guid Value);
public readonly record struct AttemptId(Guid Value);
public readonly record struct SessionGeneration(SourceId Source, AttemptId Attempt, long Transport, long Reception, long Decoder);
public sealed record IndependentAccess(SessionGeneration Generation, long Unit, string ParametersSha256,
    string AccessUnitSha256, H264Format Format);
public readonly record struct PublicationStamp(SessionGeneration Generation, long Sequence);
public readonly record struct SessionSnapshot(SessionGeneration Generation, long Revision, bool TransportOpen,
    bool TransportReady, bool VideoReady, ReferenceConfidence Reference, InvalidationCause Cause,
    IndependentAccess? Access);

// This is the publication authority for the opt-in experiment. Existing transport, decoder
// and Studio lifetime owners obtain stamps here. This object owns no I/O or buffer.
public sealed class IntegratedSession
{
    internal bool ObserveContinuity { get; init; }
    internal SignalEpochDiagnostics? SignalDiagnostics { get; init; }
    private readonly object gate = new();
    private SessionGeneration generation;
    private long revision, decoderOwner;
    private bool entered, transport, confirmed, video, verified, retained, experimental;
    private InvalidationCause cause;
    private IndependentAccess? access;

    internal IntegratedSession(SourceId source, AttemptId attempt, long transportGeneration)
    {
        if (source.Value == Guid.Empty || attempt.Value == Guid.Empty || transportGeneration <= 0)
            throw new ArgumentException("An integrated attempt requires a source, attempt and positive generation.");
        generation = new(source, attempt, transportGeneration, 1, 0);
    }

    internal bool CanRenewSubscription
    {
        get
        {
            lock (gate)
            {
                return transport && confirmed && access is null &&
                    ((cause == InvalidationCause.SignalSilence && (decoderOwner == 0 || retained)) ||
                     (cause == InvalidationCause.SpontaneousDependent && decoderOwner == 0 && !retained && !experimental));
            }
        }
    }

    internal void OpenTransport()
    {
        lock (gate)
        {
            if (entered) throw new InvalidOperationException("Attempt transport already entered.");
            entered = transport = true;
            revision++;
        }
    }

    internal void ConfirmTransport()
    {
        lock (gate)
        {
            if (!transport || confirmed) return;
            confirmed = true;
            revision++;
        }
    }

    internal void ObserveVideo()
    {
        lock (gate)
        {
            if (!transport || video) return;
            video = true;
            revision++;
        }
    }

    internal void OpenDecoder(long owner, long unit, byte[] parameters, byte[] preparedIdr, H264Format format)
    {
        lock (gate)
        {
            if (!transport || decoderOwner != 0 || owner <= generation.Decoder || parameters.Length == 0 ||
                preparedIdr.Length == 0 || unit <= 0)
                throw new InvalidOperationException("Cannot authorize another decoder without a new linked access.");
            decoderOwner = owner;
            generation = generation with { Decoder = owner };
            cause = InvalidationCause.None;
            access = new(generation, unit, Convert.ToHexString(SHA256.HashData(parameters)),
                Convert.ToHexString(SHA256.HashData(preparedIdr)), format);
            revision++;
        }
    }

    internal void HoldDecoder(long owner)
    {
        lock (gate)
        {
            if (!transport || decoderOwner != owner || owner <= 0)
                throw new InvalidOperationException("Adaptive hold needs the current decoder owner.");
            ClearPublication(InvalidationCause.SignalSilence);
            retained = true;
        }
    }

    internal void RetireSpontaneousDependent(long owner)
    {
        lock (gate)
        {
            if (!transport) return;
            // Only a decoder already retained after a strictly presented picture can take this route.
            ClearPublication(retained && decoderOwner == owner && cause == InvalidationCause.SignalSilence
                ? InvalidationCause.SpontaneousDependent : InvalidationCause.AssemblyBoundary);
        }
    }

    internal bool AfterSpontaneousDependent
    {
        get { lock (gate) return cause == InvalidationCause.SpontaneousDependent; }
    }

    internal void CommitRenewal()
    {
        lock (gate)
        {
            bool holding = retained;
            ClearPublication(InvalidationCause.SubscriptionRenewal);
            retained = holding;
        }
    }

    internal void OpenExperimental(long owner)
    {
        lock (gate)
        {
            if (!transport || !retained || owner != decoderOwner || cause != InvalidationCause.SubscriptionRenewal)
                throw new InvalidOperationException("Experimental delivery needs a retained decoder and a committed renewal.");
            retained = false;
            experimental = video = true;
            revision++;
        }
    }

    internal PublicationStamp? ExperimentalStamp(SessionGeneration epoch, long sequence)
    {
        lock (gate) return experimental && transport && epoch == generation && sequence > 0 ? new(epoch, sequence) : null;
    }

    public IDisposable? EnterExperimental(PublicationStamp? stamp)
    {
        Monitor.Enter(gate);
        if (stamp is { } id && experimental && transport && id.Generation == generation)
            return new PublicationScope(gate);
        Monitor.Exit(gate);
        return null;
    }

    internal void Invalidate(InvalidationCause reason)
    {
        lock (gate)
        {
            if (!transport) return;
            ClearPublication(reason);
        }
    }

    private void ClearPublication(InvalidationCause reason)
    {
        if (access is not null || video || cause != reason)
        {
            generation = generation with { Reception = checked(generation.Reception + 1) };
            revision++;
        }
        access = null;
        verified = video = retained = experimental = false;
        cause = reason;
    }

    internal void DecoderClosed(long owner)
    {
        lock (gate)
        {
            if (decoderOwner != owner || owner <= 0)
                throw new InvalidOperationException("Decoder close did not match its owner.");
            if (access is not null) ClearPublication(InvalidationCause.End);
            decoderOwner = 0;
            revision++;
        }
    }

    internal void CloseTransport(InvalidationCause reason)
    {
        lock (gate)
        {
            if (!transport) return;
            ClearPublication(reason);
            transport = confirmed = false;
            revision++;
        }
    }

    internal PublicationStamp? Stamp(long decoder, long sequence)
    {
        lock (gate)
        {
            if (!transport || access is null || decoder != decoderOwner || sequence <= 0) return null;
            if (!verified)
            {
                verified = true;
                revision++;
            }
            return new(generation, sequence);
        }
    }

    public bool Accepts(PublicationStamp? stamp)
    {
        lock (gate)
            return stamp is { } id && id.Generation == generation && access is not null && verified && transport;
    }

    // A short WPF publication/Resume action is linearized against generation retirement.
    // Callers hold this only on their own thread and never await or close a decoder inside.
    public IDisposable? EnterPublication(PublicationStamp? stamp)
    {
        Monitor.Enter(gate);
        if (Accepts(stamp)) return new PublicationScope(gate);
        Monitor.Exit(gate);
        return null;
    }

    private sealed class PublicationScope(object gate) : IDisposable
    {
        public void Dispose() => Monitor.Exit(gate);
    }

    private long lastAdmittedVcl;

    internal void ObserveAdmittedVcl(long at) => Interlocked.Exchange(ref lastAdmittedVcl, at);

    internal (SessionSnapshot Snapshot, bool Retained, bool Eligible, long LastAdmittedVcl, long DecoderOwner) ObserveRecovery()
    {
        lock (gate) return (Read(), retained, CanRenewSubscription, Interlocked.Read(ref lastAdmittedVcl), decoderOwner);
    }

    internal (SessionSnapshot Snapshot, long Owner, bool Retained) ObserveDecoder()
    {
        lock (gate) return (Read(), decoderOwner, retained);
    }

    // Serializes a short recovery decision with session/epoch invalidation. No I/O under this lock.
    internal bool WithRecoverySnapshot(Func<SessionSnapshot, bool> action)
    {
        lock (gate) return action(Read());
    }

    public SessionSnapshot Read()
    {
        lock (gate)
            return new(generation, revision, transport, confirmed, video,
                experimental ? ReferenceConfidence.CompatibleUnverified : access is null ? ReferenceConfidence.Unknown :
                verified ? ReferenceConfidence.IndependentVerified : ReferenceConfidence.AwaitingOutput, cause, access);
    }
}

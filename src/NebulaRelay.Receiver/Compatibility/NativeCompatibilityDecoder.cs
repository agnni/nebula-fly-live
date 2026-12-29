using System.Diagnostics;
using Goggles3.Core;

namespace NebulaRelay.Receiver;

/// <summary>A new BGRA pipe per active H.264 configuration, over one unchanged LiveView session.</summary>
internal sealed class NativeCompatibilityDecoder(string ffmpeg, ReceiverPerformance performance, NativeAttemptJournal? journal = null,
    bool allowBoundedAdmissionWait = false, bool extendedBit80 = false)
{
    internal static readonly TimeSpan AdmissionLimit = TimeSpan.FromMilliseconds(250);
    internal static readonly TimeSpan PictureSilenceLimit = TimeSpan.FromSeconds(1);
    internal const int MaximumDecoderGenerations = 8;

    public async Task RunAsync(Func<Func<byte[], CancellationToken, ValueTask>, CancellationToken, Task> receive,
        Action<H264Format, long, byte[], BgraBufferLease?> publish, Action<long, string> waiting, Action<NativeSyncStage> stage, Action<string> diagnostic,
        Action<DecoderProcessSample> process, CancellationToken token, Action<long>? starting = null,
        SubscriptionRecovery? recovery = null, Action<Func<CancellationToken, ValueTask>>? registerReset = null,
        Func<bool>? ingressVideoIsRecent = null, UdpVideoReceiver? experimentalTransport = null,
        bool drainAssemblerAtReplayEof = false, IntegratedSession? integrated = null,
        Action<H264Format, SessionGeneration, byte[], BgraBufferLease?>? publishExperimental = null)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var lifecycle = new SemaphoreSlim(1, 1);
        var publication = new object();
        bool monitorSilence = !allowBoundedAdmissionWait || extendedBit80;
        var sync = new H264Synchronizer();
        H264Synchronizer? freshAccess = null;
        var retention = publishExperimental is null ? null : new AdaptiveRetention();
        if (retention is not null && (integrated is null || experimentalTransport is null || recovery?.IsAdaptive != true))
            throw new InvalidOperationException("Adaptive requires traced integrated Native replay.");
        var tags = new Queue<(SessionGeneration Epoch, bool Experimental)>(32);
        bool renewalCommitted = false;
        long lateFrames = 0;
        var signalDiagnostics = integrated?.SignalDiagnostics;
        var observedSync = integrated?.ObserveContinuity == true ? new H264Synchronizer() : null;
        ProtocolEvidence? evidence = journal?.Evidence;
        var failed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var assembler = experimentalTransport is null ? null : new AccessUnitAssembler();
        var referenceGuard = experimentalTransport is null ? null : new AssembledReferenceGuard();
        int draining = 0;
        MeasuredDecoderInput? input = null;
        CancellationTokenSource? decoderStop = null;
        Task? worker = null;
        H264Format? active = null;
        long generation = 0, publishable = 0, lastPicture = 0, unitId = 0, assembledOrdinal = 0;

        if (experimentalTransport is not null) experimentalTransport.AccessDiscontinuity = TransportDiscontinuityAsync;
        if (recovery is not null)
        {
            recovery.PrepareDecoder = PrepareRecoveryAsync;
            if (recovery.IsIntegrated) recovery.CommitDecoder = CommitRenewalAsync;
        }
        registerReset?.Invoke(ResetReferencesAsync);
        Task transport = receive(AcceptAsync, stop.Token);
        Task watchdog = monitorSilence ? WatchPicturesAsync() : Task.CompletedTask;
        try
        {
            if (await Task.WhenAny(transport, failed.Task).ConfigureAwait(false) == failed.Task)
                throw new IOException("Native decoder stopped.", await failed.Task.ConfigureAwait(false));
            await transport.ConfigureAwait(false);
            if ((assembler is not null || integrated is not null) && drainAssemblerAtReplayEof && !stop.IsCancellationRequested)
            {
                Task? drain;
                await lifecycle.WaitAsync(stop.Token).ConfigureAwait(false);
                try
                {
                    if (assembler?.Finish() == true) await InvalidateAssemblyAsync("uncertain_eof").ConfigureAwait(false);
                    drain = worker;
                    if (drain is not null)
                    {
                        Volatile.Write(ref draining, 1);
                        input!.Complete();
                    }
                }
                finally { lifecycle.Release(); }
                if (drain is not null)
                {
                    await drain.WaitAsync(stop.Token).ConfigureAwait(false);
                    if (failed.Task.IsCompletedSuccessfully)
                        throw new IOException("Experimental drain failed.", await failed.Task.ConfigureAwait(false));
                }
                journal?.Write("au_replay_drained", a: generation);
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            try { await transport.ConfigureAwait(false); }
            catch (Exception) { /* The first receive or decoder failure is retained. */ }
            await watchdog.ConfigureAwait(false);
            if (assembler?.Finish() == true) journal?.Write("au_pending_discarded", "cancelled");
            if (assembler is not null) journal?.Write("au_resource_peak", a: assembler.PeakGroups, b: assembler.PeakBytes);
            if (experimentalTransport is not null) experimentalTransport.AccessDiscontinuity = null;
            lock (publication) publishable = 0;
            await CloseDecoderAsync().ConfigureAwait(false);
            if (retention is not null)
                journal?.Write("adaptive_summary", a: retention.PeakUnits, b: retention.PeakBytes, c: lateFrames);
            if (recovery is not null)
            {
                recovery.PrepareDecoder = null;
                recovery.CommitDecoder = null;
            }
        }

        async ValueTask ResetReferencesAsync(CancellationToken receiveToken)
        {
            await lifecycle.WaitAsync(receiveToken).ConfigureAwait(false);
            try
            {
                sync.Reset();
                journal?.Write("native80_reference_reset", "fragment_discontinuity", a: generation);
                if (worker is not null) await RetireAsync("fragment_discontinuity").ConfigureAwait(false);
                stage(NativeSyncStage.ParameterSets);
            }
            finally { lifecycle.Release(); }
        }

        async ValueTask<bool> PrepareRecoveryAsync(CancellationToken receiveToken)
        {
            await lifecycle.WaitAsync(receiveToken).ConfigureAwait(false);
            try
            {
                if (retention?.Held == true)
                    return worker is not null && integrated?.CanRenewSubscription == true &&
                        recovery!.HoldRemaining >= AdaptiveRetention.MinimumProbeBudget && assembler!.PendingGroups == 0;
                if (worker is not null || generation == 0) return false;
                if (recovery?.IsIntegrated == true) return integrated?.CanRenewSubscription == true;
                sync.Reset();
                waiting(generation, "subscription_probe");
                stage(NativeSyncStage.ParameterSets);
                return true;
            }
            finally { lifecycle.Release(); }
        }

        async ValueTask CommitRenewalAsync(CancellationToken receiveToken)
        {
            await lifecycle.WaitAsync(receiveToken).ConfigureAwait(false);
            try
            {
                // The receive pump commits this fence after TX and before its next RX.
                assembler!.Reset();
                renewalCommitted = retention?.Held == true;
                if (!renewalCommitted) referenceGuard!.Reset();
                observedSync?.Reset();
                if (!renewalCommitted) sync.Reset();
                integrated!.CommitRenewal();
                stage(NativeSyncStage.ParameterSets);
                journal?.Write("integrated_r1_epoch_opened", a: generation, b: integrated.Read().Generation.Reception);
            }
            finally { lifecycle.Release(); }
        }

        async ValueTask AcceptAsync(byte[] unit, CancellationToken receiveToken)
        {
            if (evidence is not null)
                evidence.RecordBytes(EvidenceKind.AnnexB, ++unitId, evidence.TriggeringRx, 0, unit);
            await lifecycle.WaitAsync(receiveToken).ConfigureAwait(false);
            try
            {
                await CheckSilenceAsync().ConfigureAwait(false);
                if (assembler is null)
                {
                    if (integrated is not null) assembledOrdinal++;
                    await InspectAsync(unit, receiveToken).ConfigureAwait(false);
                }
                else
                {
                    var start = Stopwatch.GetTimestamp();
                    var group = experimentalTransport!.CurrentGroup;
                    AssemblyBatch batch = group is { } meta ? assembler.Feed(meta, unit, start) : new(Error: "missing_group_metadata");
                    long elapsed = (Stopwatch.GetTimestamp() - start) * 1_000_000 / Stopwatch.Frequency;
                    journal?.Write("au_scan", a: elapsed, b: assembler.PendingGroups, c: assembler.PendingBytes);
                    if (batch.Error is { } error) await InvalidateAssemblyAsync(error).ConfigureAwait(false);
                    if (batch.First is { } first) await AdmitAssembledAsync(first, receiveToken).ConfigureAwait(false);
                    if (batch.Second is { } second) await AdmitAssembledAsync(second, receiveToken).ConfigureAwait(false);
                }
            }
            finally { lifecycle.Release(); }
        }

        async ValueTask TransportDiscontinuityAsync(string reason, CancellationToken receiveToken)
        {
            await lifecycle.WaitAsync(receiveToken).ConfigureAwait(false);
            try
            {
                assembler!.Reset();
                await InvalidateAssemblyAsync(reason).ConfigureAwait(false);
            }
            finally { lifecycle.Release(); }
        }

        async ValueTask InvalidateAssemblyAsync(string reason)
        {
            referenceGuard?.Reset();
            observedSync?.Reset();
            if (worker is null) integrated?.Invalidate(InvalidationCause.AssemblyBoundary);
            sync.Reset();
            journal?.Write("au_discontinuity", reason, a: generation);
            if (worker is not null) await RetireAsync(reason).ConfigureAwait(false);
            stage(NativeSyncStage.ParameterSets);
        }

        async ValueTask AdmitAssembledAsync(AssembledUnit assembled, CancellationToken receiveToken)
        {
            if (integrated is not null)
            {
                var state = integrated.Read();
                journal?.Write("integrated_au", a: ++assembledOrdinal, b: state.Generation.Reception,
                    c: assembled.GroupCount, d: assembled.Bytes.Length, evidenceId: unitId);
            }
            journal?.Write("au_emit", a: assembled.GroupCount, b: assembled.Bytes.Length,
                c: assembled.WaitTicks * 1_000_000 / Stopwatch.Frequency, evidenceId: unitId);
            string? guard = referenceGuard!.Inspect(assembled.Bytes);
            if (observedSync is not null)
            {
                var comparison = observedSync.Inspect(assembled.Bytes);
                journal?.Write("integrated_guard_observed", $"{guard ?? "allow"}|{comparison.Kind}",
                    a: assembledOrdinal, b: comparison.IsIdr ? 1 : 0, evidenceId: unitId);
            }
            // The proven baseline guard remains authoritative while the shadow observer
            // compares it with the H.264 gate in isolation.
            if (guard is not null) await InvalidateAssemblyAsync(guard).ConfigureAwait(false);
            else await InspectAsync(assembled.Bytes, receiveToken).ConfigureAwait(false);
        }

        async Task WatchPicturesAsync()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(assembler is null ? 100 : 10));
            try
            {
                while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false))
                {
                    await lifecycle.WaitAsync(stop.Token).ConfigureAwait(false);
                    try
                    {
                        if (assembler?.Expire(Stopwatch.GetTimestamp()) == true)
                            await InvalidateAssemblyAsync("assembly_timeout").ConfigureAwait(false);
                        if (Volatile.Read(ref draining) == 0)
                            await CheckSilenceAsync().ConfigureAwait(false);
                    }
                    finally { lifecycle.Release(); }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error) { failed.TrySetResult(error); }
        }

        async ValueTask CheckSilenceAsync()
        {
            if (retention?.Held == true)
            {
                if (retention.Expired(Stopwatch.GetTimestamp()))
                    await InvalidateAssemblyAsync("retention_expired").ConfigureAwait(false);
                return;
            }
            if (!monitorSilence || worker is null || stop.IsCancellationRequested ||
                (ingressVideoIsRecent?.Invoke() ?? System.Diagnostics.Stopwatch.GetElapsedTime(lastPicture) < PictureSilenceLimit)) return;
            if (retention is not null && recovery!.InitialPresented && assembler!.PendingGroups == 0 &&
                referenceGuard!.Linked is { } linked && retention.Begin(lastPicture, Stopwatch.GetTimestamp(), linked))
            {
                freshAccess = new();
                integrated!.HoldDecoder(generation);
                recovery.BeginHold(retention.Deadline, generation);
                waiting(generation, "adaptive_hold");
                stage(NativeSyncStage.Rearming);
                journal?.Write("adaptive_hold_started", a: generation, b: lastPicture, c: retention.Deadline);
                return;
            }
            // Without continuity, parameter IDs can have acquired new definitions at the source.
            assembler?.Reset();
            referenceGuard?.Reset();
            observedSync?.Reset();
            sync.Reset();
            await RetireAsync("picture_silence").ConfigureAwait(false);
            stage(NativeSyncStage.ParameterSets);
        }

        async ValueTask InspectAsync(byte[] unit, CancellationToken receiveToken)
        {
            receiveToken.ThrowIfCancellationRequested();
            if (unit.Length > H264AnnexB.MaximumAccessUnitBytes)
                throw new InvalidDataException("Native decoder unit exceeds the input limit.");
            long? evidenceId = evidence is null ? null : unitId;
            long observedAt = Stopwatch.GetTimestamp();
            H264Assessment? independent = null;
            if (retention is { } bridge && (bridge.Held || bridge.Experimental))
            {
                var fresh = freshAccess!;
                var assessment = fresh.Inspect(unit, bridge.Held ? journal : null, evidenceId);
                if (assessment is { Kind: H264UnitKind.Ready, IsIdr: true })
                {
                    await RetireAsync("new_independent_access").ConfigureAwait(false);
                    receiveToken.ThrowIfCancellationRequested();
                    sync = fresh;
                    independent = assessment;
                }
                else if (bridge.Held)
                {
                    if (!renewalCommitted || assessment.Kind == H264UnitKind.Invalid)
                    {
                        await InvalidateAssemblyAsync(renewalCommitted ? "invalid_quarantined_h264" : "video_before_renewal")
                            .ConfigureAwait(false);
                        // Recent parameter sets are safe for a subsequent independent IDR.
                        sync = fresh;
                        return;
                    }
                    bool vcl = H264AnnexB.Enumerate(unit).Any(n => n.Type == 1);
                    var batch = bridge.Add(unit, unitId, vcl, observedAt);
                    if (batch.Error is { } error)
                    {
                        await InvalidateAssemblyAsync(error).ConfigureAwait(false);
                        return;
                    }
                    if (batch.Released is { } ready)
                    {
                        integrated!.OpenExperimental(generation);
                        journal?.Write("adaptive_compatible_not_verified", a: generation, b: ready.Length,
                            c: integrated.Read().Generation.Reception, d: bridge.PeakBytes);
                        foreach (var item in ready)
                        {
                            if (Stopwatch.GetTimestamp() >= bridge.Deadline)
                            {
                                await InvalidateAssemblyAsync("retention_expired_during_release").ConfigureAwait(false);
                                return;
                            }
                            await AdmitAsync(item.Bytes, item.EvidenceId, item.HasPicture, item.ObservedAt, receiveToken).ConfigureAwait(false);
                        }
                    }
                    return;
                }
            }
            var picture = independent ?? sync.Inspect(unit, journal, evidenceId);
            recovery?.Note(8, "r1_annex_b", evidenceId);
            if (journal is not null)
                journal.Write("synchronizer", picture.Error ?? picture.Kind.ToString(), a: (int)sync.State,
                    b: picture.IsIdr ? 1 : 0, c: picture.Format?.Width, d: picture.Format?.Height, evidenceId: evidenceId);
            if (worker is not null && (sync.State != DecodeSyncState.Synchronized ||
                picture.Initialization is not null || (picture.Format is { } next && next != active)))
            {
                await RetireAsync(sync.State == DecodeSyncState.Synchronized ? "configuration_changed" :
                    "h264_synchronization_lost").ConfigureAwait(false);
            }
            if (integrated is not null && (picture.Kind is H264UnitKind.Ready or H264UnitKind.AwaitingRandomAccess ||
                picture.Kind == H264UnitKind.MissingParameters &&
                H264AnnexB.Enumerate(unit).Any(nal => nal.Type is 1 or 5))) integrated.ObserveVideo();
            if (picture.Kind != H264UnitKind.Ready)
            {
                if (worker is null)
                    stage(picture.Kind == H264UnitKind.AwaitingRandomAccess ||
                          (picture.Kind == H264UnitKind.ParametersOrMetadata && sync.HasLinkedParameterSets)
                        ? NativeSyncStage.RandomAccess : NativeSyncStage.ParameterSets);
                return;
            }
            if (worker is null)
            {
                if (!picture.IsIdr) return;
                if (monitorSilence && generation >= MaximumDecoderGenerations)
                    throw new IOException("Native decoder generation limit reached.");
                stage(NativeSyncStage.FirstFrame);
                H264Format format = picture.Format!.Value;
                long decoderGeneration = ++generation;
                journal?.Write("decoder_access", "accepted_idr", a: decoderGeneration, b: format.Width, c: format.Height, evidenceId: evidenceId);
                recovery?.Note(16, "r1_access", decoderGeneration);
                if (integrated is not null)
                {
                    byte[] parameters = picture.Initialization ?? throw new InvalidOperationException("Clean IDR parameters missing.");
                    integrated.OpenDecoder(decoderGeneration, assembledOrdinal, parameters,
                        H264AnnexB.PrepareAccessUnit(unit, parameters), format);
                    var approved = integrated.Read();
                    journal?.Write("integrated_access", approved.Access!.ParametersSha256,
                        a: approved.Generation.Transport, b: approved.Generation.Reception,
                        c: approved.Generation.Decoder, d: approved.Revision, evidenceId: unitId);
                }
                starting?.Invoke(decoderGeneration);
                active = format;
                decoderStop = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                input = new MeasuredDecoderInput(8, performance);
                lock (publication) publishable = decoderGeneration;
                worker = DecodeAsync(format, decoderGeneration, input, decoderStop.Token);
            }
            await AdmitAsync(H264AnnexB.PrepareAccessUnit(unit, picture.Initialization), unitId, true,
                observedAt, receiveToken).ConfigureAwait(false);
        }

        async ValueTask AdmitAsync(byte[] accessUnit, long id, bool hasPicture, long observedAt, CancellationToken receiveToken)
        {
            performance.Unit();
            bool admitted;
            lock (publication)
            {
                if (retention is not null && hasPicture)
                {
                    if (tags.Count >= 32) throw new IOException("Adaptive picture tags reached capacity.");
                    tags.Enqueue((integrated!.Read().Generation, retention.Experimental));
                }
                admitted = input!.TryWrite(accessUnit);
            }
            if (!admitted && (allowBoundedAdmissionWait || retention is not null))
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                journal?.Write("decoder_input_wait", a: performance.CurrentInputDepth);
                admitted = await input.TryWriteWithinAsync(accessUnit, AdmissionLimit, receiveToken).ConfigureAwait(false);
                performance.Admission.AddSince(started);
            }
            if (!admitted)
            {
                performance.Saturated();
                journal?.Write("decoder_input_saturated", a: performance.CurrentInputDepth);
                throw new IOException("Native decoder input queue is full.");
            }
            if (monitorSilence && hasPicture)
            {
                lastPicture = retention is null ? Stopwatch.GetTimestamp() : observedAt;
                integrated?.ObserveAdmittedVcl(lastPicture);
            }
            long? evidenceId = evidence is null ? null : id;
            evidence?.RecordBytes(EvidenceKind.Admitted, id, 0, generation, accessUnit);
            if (extendedBit80 && journal is not null)
                journal.Write("native80_admitted_sha256", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(accessUnit)),
                    a: generation, b: accessUnit.Length, evidenceId: evidenceId);
            journal?.Write("decoder_input", a: performance.CurrentInputDepth, b: accessUnit.Length, evidenceId: evidenceId);
        }

        async ValueTask RetireAsync(string reason)
        {
            if (reason == "video_before_renewal" && recovery is { AssistedEnabled: true, InitialPresented: true })
                integrated?.RetireSpontaneousDependent(generation);
            else integrated?.Invalidate(reason switch
            {
                "picture_silence" => InvalidationCause.SignalSilence,
                "configuration_changed" => InvalidationCause.Configuration,
                "h264_synchronization_lost" => InvalidationCause.DecoderFailure,
                _ => InvalidationCause.AssemblyBoundary
            });
            if (monitorSilence)
            {
                lock (publication)
                {
                    publishable = 0;
                    if (retention is { } bridge)
                    {
                        bool held = bridge.Held || bridge.Experimental;
                        bridge.Retire();
                        freshAccess = null;
                        renewalCommitted = false;
                        if (held && reason != "new_independent_access") recovery!.EndHold(reason);
                    }
                    journal?.Write("decoder_retired", reason, a: generation);
                    waiting(generation, reason);
                    stage(NativeSyncStage.Rearming);
                }
            }
            if (reason == "video_before_renewal" && recovery?.OfflineBeforeRetirement is { } test)
                await test().ConfigureAwait(false);
            await CloseDecoderAsync().ConfigureAwait(false);
            recovery?.DecoderRetired(reason, generation);
            if (!monitorSilence) waiting(generation, reason);
        }

        async Task DecodeAsync(H264Format format, long decoderGeneration, MeasuredDecoderInput queue, CancellationToken decoderToken)
        {
            var decoder = new FfmpegVideoDecoder(ffmpeg, performance: performance, verifyNativeRaster: true);
            decoder.ProcessObserved += sample =>
            {
                process(sample);
                if (sample.Code is "decoder_process_started" or "decoder_process_exited")
                    journal?.Write(sample.Code, a: sample.Pid, b: sample.ExitCode);
            };
            try
            {
                await decoder.RunLeasedAsync(format, queue, (pixels, lease) =>
                    {
                        lock (publication)
                        {
                            if (publishable != decoderGeneration || decoderToken.IsCancellationRequested || stop.IsCancellationRequested)
                            { lease?.Dispose(); return; }
                            if (retention is not null)
                            {
                                if (!tags.TryDequeue(out var tag))
                                { lease?.Dispose(); throw new IOException("Untagged FFmpeg output."); }
                                signalDiagnostics?.Observe(tag.Epoch, tag.Experimental, SignalEpochDiagnostics.Event.Decoded);
                                if (tag.Epoch != integrated!.Read().Generation)
                                {
                                    lateFrames++;
                                    signalDiagnostics?.Observe(tag.Epoch, tag.Experimental, SignalEpochDiagnostics.Event.Discarded);
                                    lease?.Dispose();
                                    return;
                                }
                                if (tag.Experimental)
                                { publishExperimental!(format, tag.Epoch, pixels, lease); return; }
                            }
                            else if (signalDiagnostics is not null)
                                signalDiagnostics.Observe(integrated!.Read().Generation, false, SignalEpochDiagnostics.Event.Decoded);
                            publish(format, decoderGeneration, pixels, lease);
                        }
                    }, line =>
                    {
                        journal?.Write("decoder_stderr", line);
                        diagnostic(line);
                    }, decoderToken)
                    .ConfigureAwait(false);
                if (Volatile.Read(ref draining) == 0) FailIfActive(new IOException("Unexpected FFmpeg EOF."));
            }
            catch (Exception error)
            {
                FailIfActive(error);
            }

            void FailIfActive(Exception error)
            {
                lock (publication)
                    if (publishable == decoderGeneration && !decoderToken.IsCancellationRequested)
                        failed.TrySetResult(error);
            }
        }

        async ValueTask CloseDecoderAsync()
        {
            if (decoderStop is null) return;
            await decoderStop.CancelAsync().ConfigureAwait(false);
            input!.Complete();
            await worker!.ConfigureAwait(false);
            lock (publication) tags.Clear();
            int drained = 0;
            while (input.TryRead(out _)) drained++;
            journal?.Write("decoder_input_closed", a: drained, b: generation);
            decoderStop.Dispose();
            integrated?.DecoderClosed(generation);
            input = null;
            decoderStop = null;
            worker = null;
            active = null;
        }
    }
}

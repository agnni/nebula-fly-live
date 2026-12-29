using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private sealed record LifecyclePlan(string Name, string Mode, double LastRecordedVcl, double Gap,
        double? TxAt, string? SecondRecords, double SecondLastVcl);

    internal static int RunRetentionBoundary()
    {
        const long last = 100_000_000;
        long frequency = Stopwatch.Frequency;
        Require(frequency == TimeSpan.TicksPerSecond, "Boundary requires the measured Windows tick scale.");
        var offsets = new[] { 34.9, 35.0, 35.1 }.Select(t => (long)Math.Round(t * frequency))
            .Concat(new[] { 35*frequency-1, 35*frequency, 35*frequency+1 });
        var retention = offsets.Select((offset, index) =>
        {
            var probe = new AdaptiveRetention();
            Require(probe.Begin(last, last + frequency, new(0, [], 0, [])), "Unable to enter retention.");
            long instant = last + offset;
            bool expired = probe.Expired(instant);
            var result = probe.Add([0, 0, 0, 1, 9, 0xF0], 1, false, instant);
            bool expected = offset >= 35*frequency;
            Require(probe.Deadline - last == 35*frequency && expired == expected &&
                (result.Error == "retention_expired") == expected, "Retention deadline changed.");
            return new { index, offset, instant, deadline = probe.Deadline, expired, unitError = result.Error };
        }).ToArray();
        long minimum = AdaptiveRetention.MinimumProbeBudget.Ticks;
        var margin = new[] { minimum-1, minimum, minimum+1 }.Select(ticks =>
            new { ticks, minimum, gatePredicate = TimeSpan.FromTicks(ticks) >= AdaptiveRetention.MinimumProbeBudget }).ToArray();
        Require(margin.Select(row => row.gatePredicate).SequenceEqual(new[] { false, true, true }), "R1 margin changed.");
        Console.WriteLine(JsonSerializer.Serialize(new { frequency, retention, margin,
            marginScope = "Exact evaluation of the budget predicate. WPF samples the actual authority separately." }));
        return 0;
    }

    private sealed record ProcessSample(int Pid, double CpuMs, long RssBytes, int Threads, int Handles);
    private sealed record LifecycleSample(string Event, int Attempt, long RawTick, double ReplaySeconds,
        long LastAdmittedVcl, long Deadline, string? Confirm, string? Renew, string? Probe,
        Guid? Uuid, long? Transport, long? Epoch, long? Decoder, long? Owner,
        ProcessSample Host, ProcessSample[] Ffmpeg, int? InputDepth, int? InputPeak, bool Black, long ProgramCopies,
        bool Resume, bool External, int Subscriptions);

    private async Task RunLifecycleAsync(LifecyclePlan plan, string output, Func<EvidenceReplay> replay,
        Button connection, Action<Button> click, Action checkProtected)
    {
        var samples = new List<LifecycleSample>();
        var watch = Stopwatch.StartNew();
        var elapsedSample = TimeSpan.Zero;
        int attempt = 1;
        bool aboveMargin = false, belowMargin = false;
        using var host = Process.GetCurrentProcess();
        try
        {
            Capture("idle");
            click(connection);
            await Until(() => lastVerified && integratedPresented is not null);
            Capture("initial_strict");
            await Until(() => passiveAssisted?.Facts.Held == true);
            Require(bitmap is null && AdaptiveSourceImage.Source is null, "Old image remained after retention began.");
            Capture("retained");

            switch (plan.Mode)
            {
                case "cancel-hold":
                    await StopAsync(StudioStopOrigin.Button);
                    break;
                case "cancel-consent":
                    Confirm();
                    click(connection);
                    break;
                case "cancel-commit":
                    Confirm();
                    await Until(() => receiver is null ||
                        subscriptionProbe?.ObserveRecovery().Phase == SubscriptionRecovery.ObservationPhase.Finished);
                    if (receiver is not null) await StopAsync(StudioStopOrigin.Button);
                    break;
                case "consent-expiry":
                    await Until(() => replay().Elapsed >= plan.LastRecordedVcl + 30.25);
                    Confirm();
                    await Until(() => current?.Retirement?.Reason == "retention_expired" && current.PendingProcesses.IsEmpty);
                    Require(replay().Subscriptions == 1, "Expired consent transmitted.");
                    Capture("after_retirement_with_transport");
                    await StopAsync(StudioStopOrigin.Button);
                    break;
                case "renew":
                case "renew-silence":
                case "consecutive":
                case "cancel-committed":
                    await Until(() => replay().Elapsed >= plan.TxAt!.Value - 5.55);
                    Confirm();
                    if (plan.Mode == "cancel-committed")
                    {
                        await Until(() => subscriptionProbe?.ObserveRecovery().Phase == SubscriptionRecovery.ObservationPhase.Committed);
                        Capture("committed_before_tx");
                        Require(replay().Subscriptions == 1, "The committed probe already transmitted.");
                        click(connection);
                        break;
                    }
                    await Until(() => replay().Subscriptions == 2);
                    Capture("renewal_observed");
                    if (plan.Mode == "renew-silence")
                    {
                        await Until(() => receiver is null);
                        Require(adaptiveCopies == 0, "No-response case published an adaptive frame.");
                        break;
                    }
                    await Until(() => adaptiveCopies > 0 && diagnosticAdaptive);
                    Capture("adaptive_copy");
                    await Until(() => replay().Exhausted);
                    if (plan.Mode == "consecutive")
                    {
                        await Until(() => current?.Retirement?.Reason == "picture_silence" && current.PendingProcesses.IsEmpty);
                        Require(replay().Subscriptions == 2 && passiveAssisted?.Facts.Held == false &&
                            AdaptiveSourceImage.Source is null, "Second outage inherited retained state.");
                        Capture("second_interruption_retired");
                    }
                    await StopAsync(StudioStopOrigin.Button);
                    break;
                case "strict":
                    await Until(() => integratedPresented is { Generation.Decoder: 2 } && lastVerified);
                    Capture("fresh_independent_copy");
                    await Until(() => replay().Exhausted);
                    await StopAsync(StudioStopOrigin.Button);
                    break;
                default:
                    double end = plan.LastRecordedVcl + (plan.Mode == "control" ? 35.8 : plan.Gap + 1.4);
                    await Until(() => replay().Elapsed >= end);
                    Require(replay().Exhausted && replay().Subscriptions == 1 && adaptiveCopies == 0 &&
                        current?.DecoderStarts == 1 && current.PendingProcesses.IsEmpty,
                        "Dependent, control-only or no-return case kept or reopened a decoder.");
                    Capture("after_retirement_with_transport");
                    await StopAsync(StudioStopOrigin.Button);
                    break;
            }
            await Until(() => receiver is null);
            Require(replay().Closed, "Transport has not closed.");
            Capture("attempt_closed");

            if (plan.SecondRecords is not null)
            {
                var prior = samples.First(s => s.Attempt == 1 && s.Uuid.HasValue);
                int priorAdaptiveCopies = adaptiveCopies;
                attempt++;
                Capture("before_new_acquisition");
                click(connection);
                await Until(() => lastVerified && integratedPresented is { Generation.Decoder: 1 });
                var next = Integrated!.Read().Generation;
                Require(next.Attempt.Value != prior.Uuid && next.Transport > prior.Transport &&
                    next.Reception == 1 && replay().Subscriptions == 1 && adaptiveCopies == priorAdaptiveCopies &&
                    AdaptiveSourceImage.Source is null &&
                    passiveAssisted?.Consent is null, "New acquisition inherited old attempt state.");
                Capture("new_independent_copy");
                await StopAsync(StudioStopOrigin.Button);
                await Until(() => receiver is null);
                Require(replay().Closed, "New transport has not closed.");
                Capture("attempt_closed");
            }
        }
        finally
        {
            File.WriteAllText(Path.Combine(output, "lifecycle.json"), JsonSerializer.Serialize(new
            {
                plan.Name, plan.Mode, plan.Gap, plan.LastRecordedVcl, plan.TxAt,
                SimulatedBatteryRemoved = (long?)null, SimulatedBatteryInstalled = (long?)null,
                Startup = (long?)null, CameraReturn = (long?)null,
                ProductionSession = (Guid?)null, Window = connectionWindowId,
                ProgramAfterReceiverClose = "WPF protection state only; no independent output consumer",
                samples
            }));
        }

        void Confirm()
        {
            Require(passiveAssisted is { } now && PassiveAction(now) == "PassiveRecover", "R1 was not eligible.");
            click(connection);
            Require(passiveAssisted?.Consent is not null, "Consent was not recorded.");
            Capture("consent");
        }

        async Task Until(Func<bool> done)
        {
            var timeout = Stopwatch.StartNew();
            while (!done())
            {
                Require(timeout.Elapsed.TotalSeconds < 78, "Lifecycle condition timed out.");
                if (receiver is not null)
                {
                    checkProtected();
                    if (subscriptionProbe is { } probe && passiveAssisted?.Facts.Held == true)
                    {
                        var remaining = probe.HoldRemaining.TotalSeconds;
                        if (remaining is >= 1 and < 1.06 && !aboveMargin)
                        {
                            aboveMargin = true;
                            Capture("above_r1_margin");
                        }
                        if (remaining is >= 0.90 and < 1 && !belowMargin)
                        {
                            belowMargin = true;
                            Capture("below_r1_margin");
                        }
                    }
                }
                if (watch.Elapsed - elapsedSample >= TimeSpan.FromSeconds(1))
                {
                    elapsedSample = watch.Elapsed;
                    Capture("periodic");
                }
                await Task.Delay(12);
            }
        }

        void Capture(string kind)
        {
            if (receiver is not null) checkProtected();
            var owner = Integrated?.ObserveRecovery();
            var probe = subscriptionProbe?.ObserveRecovery();
            var stamp = owner?.Snapshot.Generation;
            var raw = Stopwatch.GetTimestamp();
            var pids = receiver is not null && current is { } sessionView
                ? sessionView.PendingProcesses.Keys.ToArray() : [];
            var decoders = new List<ProcessSample>();
            foreach (int pid in pids)
            {
                try
                {
                    using var decoder = Process.GetProcessById(pid);
                    decoders.Add(ReadResources(decoder));
                }
                catch (ArgumentException) { /* PID exited before sampling. */ }
                catch (InvalidOperationException) { /* PID exited before sampling. */ }
            }
            samples.Add(new(kind, attempt, raw, replay().Elapsed, owner?.LastAdmittedVcl ?? 0,
                probe?.HoldUntil ?? 0, probe?.Confirm.ToString(), probe?.Renew.ToString(), probe?.Phase.ToString(),
                stamp?.Attempt.Value, stamp?.Transport, stamp?.Reception, stamp?.Decoder, owner?.DecoderOwner,
                ReadResources(host), decoders.ToArray(), performance?.CurrentInputDepth, performance?.Snapshot().MaxInputDepth,
                signal.ProgramHeld && signal.ManualProgramMode == NebulaRelay.Output.OutputMode.Black,
                programPresented, ResumeProgramButton.IsEnabled, outputHost is not null, replay().Subscriptions));
            nativeJournal?.Write("lifecycle_sample", kind, a: raw, b: owner?.LastAdmittedVcl, c: probe?.HoldUntil, d: samples.Count);
        }
    }

    private static ProcessSample ReadResources(Process process)
    {
        process.Refresh();
        return new(process.Id, process.TotalProcessorTime.TotalMilliseconds, process.WorkingSet64,
            process.Threads.Count, process.HandleCount);
    }

    private static void Require(bool condition, string problem)
    {
        if (!condition) throw new InvalidOperationException(problem);
    }
}

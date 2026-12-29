using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private sealed record AcquisitionPlan(string Mode, string[] Tapes, int Cycles = 1,
        bool PinArchives = false, int IdleSeconds = 0);
    private sealed record ArchiveReference(WeakReference<EvidenceReplay> Tape, long Bytes);
    private bool? simulatedAcquisitionAvailable;
    private bool ProductionLinkAvailable => options.PhysicalBatteryBench ? PassiveDeviceReady : simulatedAcquisitionAvailable != false;

    private async Task RunNewAcquisitionAsync(AcquisitionPlan plan, LifecyclePlan lifecycle, string output,
        Func<EvidenceReplay> replay, Button connection, Action<Button> click, List<ArchiveReference> archives)
    {
        var host = outputHost ?? throw new InvalidOperationException("Missing simulated output.");
        var surface = host.Surface;
        var target = host.Control.Active;
        var framing = preferences.Framing;
        var samples = new List<object>();
        var knownAttempts = new HashSet<Guid>();
        var oldPids = new HashSet<int>();
        long lastTransport = 0;
        string? fail = null;
        using var studio = Process.GetCurrentProcess();
        try
        {
            Sample("initial", 0, true);
            click(StandbyEnter);
            await ConfirmStandby();
            if (plan.Mode == "device")
            {
                simulatedAcquisitionAvailable = false;
                Refresh();
                Require(!StandbyStart.IsEnabled, "Absent simulated device allowed a start.");
                StandbyStart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(receiver is null && archives.Count == 0, "Absent simulated device opened transport.");
                Sample("device_absent", 0);
                simulatedAcquisitionAvailable = true;
                Refresh();
                await Task.Delay(250);
                Require(StandbyStart.IsEnabled && receiver is null && archives.Count == 0, "Return opened transport automatically.");
                Sample("device_returned", 0);
            }

            CompatibilityEngine? retainedEngine = null;
            PublicationStamp? retiredStamp = null;
            string? initialParameters = null;
            int? initialWidth = null;
            for (int cycle = 1; cycle <= plan.Cycles; cycle++)
            {
                var retiringAttempts = archives.Count;
                click(StandbyStart);
                if (plan.Mode == "duplicate")
                    StandbyStart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => receiver is not null && archives.Count > retiringAttempts &&
                    !replay().Closed && replay().Subscriptions == 1, "transport subscription");
                Require(archives.Count == retiringAttempts + 1, "Start opened multiple transports.");
                if (plan.Mode is "close-opening" or "cancel-opening")
                {
                    Require(current?.DecoderStarts == 0 && bitmap is null, "Acquisition already published a picture.");
                    Sample("opening_without_frame", cycle);
                    if (plan.Mode == "close-opening") { Close(); return; }
                    await StopAsync(StudioStopOrigin.Button);
                    await Until(() => receiver is null && sessionSettled is null, "cancelled acquisition release");
                    Require(replay().Closed, "Cancelled acquisition retained its transport.");
                    Sample("cancelled_opening", cycle, true);
                    click(StandbyEnter);
                    await ConfirmStandby();
                    break;
                }

                bool negative = cycle == 2 && plan.Mode is "parameters-only" or "dependent";
                if (negative)
                {
                    await Until(() => current?.Confirmed == true, "confirmed transport without independent access");
                    await Task.Delay(1250);
                    Require(current?.DecoderStarts == 0 && bitmap is null && AdaptiveSourceImage.Source is null &&
                        Integrated?.Read().Access is null && replay().Rx > (plan.Mode == "dependent" ? 2 : 0),
                        "New dependent access reused previous references or opened a decoder.");
                    CheckNew(cycle);
                    Sample("waiting_independent", cycle, true);
                }
                else
                {
                    await Until(() => lastVerified && integratedPresented.HasValue && bitmap is not null && uxView == ReceptionView.Strict,
                        "strict independent presentation");
                    CheckNew(cycle);
                    var access = Integrated!.Read().Access ?? throw new InvalidOperationException("No strict access");
                    Require(access.Generation.Decoder == 1 && rxEvidence(cycle) && !signal.CameraReady(receiver!.Elapsed),
                        "Acquisition inherited decoder or camera confirmation.");
                    if (cycle == 1 && plan.Mode == "raster")
                    {
                        initialParameters = access.ParametersSha256;
                        initialWidth = access.Format.Width;
                    }
                    if (cycle == 2 && plan.Mode == "raster")
                        Require(initialWidth == 1440 && access.Format.Width == 1920 && access.Format.Height == 1080 &&
                            access.ParametersSha256 != initialParameters && bitmap!.PixelWidth == 1920, "New raster kept old parameters.");
                    if (cycle == 1 && plan.Mode == "late")
                    {
                        retainedEngine = receiver as CompatibilityEngine ?? throw new InvalidOperationException("Missing Native receiver.");
                        retiredStamp = integratedPresented;
                    }
                    if (cycle == 2 && retainedEngine is not null)
                    {
                        int old = retiredCallbacks;
                        PresentFrame(retainedEngine);
                        PresentAdaptive(retainedEngine);
                        using var strict = Integrated.EnterPublication(retiredStamp);
                        using var adaptive = Integrated.EnterExperimental(retiredStamp);
                        Require(retiredCallbacks == old + 2 && strict is null && adaptive is null, "Old callbacks passed a new epoch.");
                        retainedEngine = null;
                    }
                    ResumeProgramButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Safety();
                    Sample("strict", cycle, plan.Cycles == 2 || cycle is 1 or 5 or 10 or 20);
                }
                if (cycle == 1 && plan.Mode is "expiry" or "terminal" or "cancel-recovery")
                {
                    await Until(() => uxView == ReceptionView.Retained, "decoder retention");
                    Sample("retention", cycle, true);
                    if (plan.Mode == "terminal")
                    {
                        await Until(() => replay().Elapsed >= lifecycle.TxAt!.Value - 5.55 && CanRecover(), "Assisted eligibility");
                        click(connection);
                        await Until(() => receiver is null && uxView == ReceptionView.Terminal, "terminal acquisition");
                        Require(replay().Subscriptions == 2 && assistedTicket is null, "Terminal retained consent.");
                        Sample("terminal", cycle);
                    }
                    else if (plan.Mode == "expiry")
                    {
                        await Until(() => current?.Retirement?.Reason == "retention_expired" && current.PendingProcesses.IsEmpty,
                            "retention expiry");
                        Require(receiver is not null && !replay().Closed, "Expiry itself replaced transport.");
                        Sample("expired", cycle);
                    }
                    else
                    {
                        await Until(CanRecover, "Assisted eligibility");
                        click(connection);
                        Require(assistedTicket.HasValue, "Cancellation control never acquired consent.");
                        Sample("consent", cycle);
                    }
                }
                click(StandbyEnter);
                await ConfirmStandby();
                Require(replay().Closed && (replay().Subscriptions == 1 || plan.Mode == "terminal" && cycle == 1),
                    "Standby leaked transport or sent a renewal.");
                Sample("standby", cycle, cycle is 1 or 5 or 10 or 20 || plan.Cycles == 2);
            }

            for (int elapsed = 0; elapsed < plan.IdleSeconds; elapsed += 10)
            {
                await Task.Delay(TimeSpan.FromSeconds(10));
                await ConfirmStandby();
                Sample($"idle_{elapsed + 10}s", plan.Cycles, elapsed + 10 == plan.IdleSeconds);
            }
        }
        catch (Exception error) { fail = error.ToString(); throw; }
        finally
        {
            File.WriteAllText(Path.Combine(output, "acquisition.json"), JsonSerializer.Serialize(new
            {
                Plan = plan, Production = productionSession, Window = connectionWindowId, Failure = fail,
                ArchivesOpened = archives.Count, Samples = samples, Transitions = productionTransitions
            }));
        }

        bool CanRecover() => passiveAssisted is { } state && PassiveAction(state) == "PassiveRecover";
        bool rxEvidence(int cycle) => replay().Rx > 2 && (cycle == 1 || adaptivePresented is null);

        void Safety()
        {
            Require(PassiveProgramBlack && programPresented == 0 && !ResumeProgramButton.IsEnabled &&
                host.Simulated && !host.IsHdmi && host.PresentedMode == OutputMode.Black && host.Control.Depth == 0 &&
                host.Control.Active == target && ReferenceEquals(host.Surface, surface) && preferences.Framing == framing,
                "Program, consumer or production configuration changed.");
        }

        void CheckNew(int cycle)
        {
            var generation = Integrated!.Read().Generation;
            Require(knownAttempts.Add(generation.Attempt.Value) && generation.Transport > lastTransport &&
                generation.Reception == 1 && assistedTicket is null && replay().Subscriptions == 1 &&
                AdaptiveSourceImage.Source is null, $"Cycle {cycle} inherited reception state.");
            lastTransport = generation.Transport;
        }

        async Task ConfirmStandby()
        {
            await Until(() => productionPhase == ProductionPhase.Standby, "settled Standby");
            Require(receiver is null && sessionSettled is null && bitmap is null && AdaptiveSourceImage.Source is null &&
                current?.PendingProcesses.IsEmpty != false && !OwnFfmpegStillPresent() && assistedTicket is null &&
                ProgramRaster.Availability != MetricAvailability.Current && ProgramConfigured.Text.Length > 0,
                "Standby retained reception resources or displayed an effective raster.");
        }

        bool OwnFfmpegStillPresent()
        {
            var processes = Process.GetProcessesByName("ffmpeg");
            try
            {
                return processes.Any(process => oldPids.Contains(process.Id));
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }

        async Task Until(Func<bool> passed, string step)
        {
            var watch = Stopwatch.StartNew();
            while (!passed())
            {
                Safety();
                Require(watch.Elapsed < TimeSpan.FromSeconds(55), $"Acquisition timed out: {step}");
                await Task.Delay(12);
            }
        }

        void Sample(string name, int cycle, bool pixels = false)
        {
            Safety();
            var processes = new List<ProcessSample>();
            foreach (int pid in current?.PendingProcesses.Keys.ToArray() ?? [])
            {
                oldPids.Add(pid);
                try { using var process = Process.GetProcessById(pid); processes.Add(ReadResources(process)); }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            var memory = GC.GetGCMemoryInfo();
            var tracked = archives.Where(reference => reference.Tape.TryGetTarget(out _)).ToArray();
            samples.Add(new
            {
                Event = name, Cycle = cycle, Tick = Stopwatch.GetTimestamp(), Frequency = Stopwatch.Frequency,
                Production = productionSession, Generation = Integrated?.Read().Generation, State = uxView?.ToString(),
                Configured = ProgramConfigured.Text, EffectiveRaster = ProgramRaster.Availability.ToString(),
                Access = Integrated?.Read().Access, Studio = ReadResources(studio), StudioPrivateBytes = studio.PrivateMemorySize64,
                ManagedEstimate = GC.GetTotalMemory(false), ManagedAllocated = GC.GetTotalAllocatedBytes(),
                LastGcHeap = memory.HeapSizeBytes, LastGcFragmentation = memory.FragmentedBytes,
                GcCounts = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) },
                ArchiveObjectsAlive = tracked.Length, ArchivePayloadBytesAlive = tracked.Sum(r => r.Bytes),
                Ffmpeg = processes, InputDepth = receiver is null ? null : performance?.CurrentInputDepth,
                Raster = bitmap is null ? null : new { bitmap.PixelWidth, bitmap.PixelHeight },
                Rx = archives.Count == 0 ? 0 : replay().Rx, Subscriptions = archives.Count == 0 ? 0 : replay().Subscriptions,
                Countdown = ObserveRecoveryCountdown(), SourceCopies = sourcePresented, ProgramCopies = programPresented,
                RetiredCallbacks = retiredCallbacks, Consumer = host.Statistics(),
                Pixels = pixels ? CaptureSafePixels(output, $"{cycle}-{name}", host) : null
            });
        }
    }
}

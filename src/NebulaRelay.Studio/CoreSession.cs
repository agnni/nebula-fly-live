using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using NebulaRelay.Output;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private bool SourceOnly => true;
    private bool CoreAvailable => liveLink != null || coreTapes.Length != 0;
    private string[] coreTapes = [];
    private int coreTapeIndex, coreStarts, coreChecks, coreViolations, coreAttempts, coreFaults;
    private readonly List<object> coreResults = [];
    private long firstCoreTick, lastCoreTick, previousCopies;
    private DecodedFrame? firstStamp;
    private int rejectedAfterClose, rejectedAfterFence, cleared;
    private readonly HashSet<string> coreStates = [];

    internal void InstallCore(string[] tapes, StandardLink? link)
    {
        liveLink = link;
        physicalPersistent = link != null;
        coreTapes = tapes;
        continuousProgramLab = true;
        productionSession = Guid.NewGuid();
        OpenProductionControls("rc_source_only");
        UpdateContinuousProtection();
        InstallStrategicControls();
        if (link == null) SetStrategicAdapter(new(1,-1));
        Refresh();
        Install34();
        InstallRoutes();
        Refresh();
        Title = "Nebula Fly LIVE · V1 Clean 7 · " + (link == null ? "REPLAY" : link.Simulated ? "TEST" : "Standard Link");
    }

    private ILiveViewTransport OpenCoreTape()
    {
        if (coreTapeIndex >= coreTapes.Length) throw new InvalidOperationException("No more input");
        var file = coreTapes[coreTapeIndex++];
        var tape = new PersistentReplay(file, Path.GetFileName(file) == "I08-original-timing.bin" ? "persistent-i08-return" : "rc");
        if (persistentTapes.Count == 16) persistentTapes.RemoveAt(0);
        persistentTapes.Add(tape);
        return tape;
    }

    private bool CoreSafe()
    {
        coreChecks++;
        if (Internal18 && ClosedSinks17)
        {
            if (previewOwner17!=null && !Current17(previewOwner17)) Interrupt17("authority_retired");
            if (!signal.ProgramHeld && previewOwner17!=null && Current17(previewOwner17) &&
                signal.CameraReady(previewOwner17.Elapsed) && resumed17>0) return true;
            if (signal.ProgramHeld && EffectiveProgramProtection is (OutputMode.Black or OutputMode.Bars) &&
                safePlate?.Mode==EffectiveProgramProtection && ProgramProtectionPattern.Visibility==Visibility.Visible &&
                preview17==null && (!ResumeProgramButton.IsEnabled || receiver is PersistentReceiver owner &&
                 Current17(owner) && signal.CanResume(owner.Elapsed,true))) return true;
        }
        if (signal.ProgramHeld && EffectiveProgramProtection == OutputMode.Black && !ResumeProgramButton.IsEnabled &&
            programPresented == 0 && outputHost is null && spout is null && strategicRecorder is null &&
            !StrategicAvActive && bitmap is null && (!continuousProgramLab ||
             safePlate?.Mode == OutputMode.Black && ProgramProtectionPattern.Visibility == Visibility.Visible)) return true;
        coreViolations++;
        return false;
    }

    private void LockCoreControls()
    {
        EnginePicker.IsEnabled = DetectButton.IsEnabled = ConnectButton.IsEnabled = false;
        OutputTab.IsEnabled=StreamingTab.IsEnabled=RecorderTab.IsEnabled=Internal18 && !closing;
        ResumeProgramButton.IsEnabled = ProgramProtectionPicker.IsEnabled = false;
        StandbyLabControls.Visibility = Visibility.Collapsed;
        StandbyEnter.IsEnabled = StandbyStart.IsEnabled = false;
        if (!CoreAvailable) PassiveConnectionButton.IsEnabled = false;
        if (lastSignal07 is { } state) coreStates.Add(state.ToString());
        if (Internal18){Controls17(); Update20();}
        if (!CoreSafe() && !closing)
        {
            End20("safety");
            signal.ProtectProgram(OutputMode.Black);
            Dispatcher.InvokeAsync(Close);
        }
    }

    private void ClearCoreSource()
    {
        if(Internal18)
        {
            if (LinkGranted) Interrupt17("transport_wait");
            else
            {
                Black17("source_clear");
                if(stopping || closing)ContinuityChoice.IsChecked=false;
            }
        }
        if (AdaptiveSourceImage.Source != null) cleared++;
        ClearAdaptive();
        persistentBitmapTick = persistentRateTick = shownPersistentEpoch = shownPersistentGeneration = 0;
        WaitOverlay.Visibility = Visibility.Visible;
    }

    private void ObserveCoreCopy(PersistentReceiver active, DecodedFrame frame)
    {
        // Only metadata, no pixel storage or lease. Negative probes are opt-in and never publish.
        if (liveLink == null && options.ProtocolEvidenceDirectory != null && firstStamp is null)
            firstStamp = frame with { Pixels = ReadOnlyMemory<byte>.Empty, Lease = null };
        if (firstCoreTick == 0) firstCoreTick = active.Elapsed.Ticks;
        lastCoreTick = active.Elapsed.Ticks;
    }

    private void ProbeRetiredEpoch(PersistentReceiver active, PersistentReceiver.State view)
    {
        if (firstStamp is not { } stamp || stamp.Generation == view.Epoch || view.Closed || rejectedAfterFence != 0) return;
        // Independently exercise the epoch fence with a fresh clock and the current presentation generation.
        var prior = stamp with { DecodedAtHost = active.Elapsed, DecoderGeneration = view.PresentationGeneration };
        if (active.CopyIfCurrent(prior, () => coreViolations++)) coreFaults++;
        else rejectedAfterFence++;
    }

    private void FinishCoreAttempt(PersistentReceiver active, NativeAttemptJournal log, string? technical)
    {
        var state = active.Read();
        if (firstStamp is { } stamp && state.Closed)
        {
            if (active.CopyIfCurrent(stamp, () => coreViolations++)) coreFaults++;
            else rejectedAfterClose++;
        }
        firstStamp = null;
        coreAttempts++;
        binding?.Dispose();
        binding = null;
        var tape = liveLink == null ? persistentTapes.LastOrDefault() : null;
        bool transportBalanced = liveLink != null
            ? transportOpened || state.Rx == 0 && state.Ack == 0 && state.LiveView == 0
            : tape is { Closed:true, Remapped:0, BufferedRecords:0 } && tape.Copies == state.Rx && state.Ack == tape.Acks;
        bool balanced = state.Closed && state.Owner == 0 && state.Copies == persistentSourceCopies - previousCopies &&
            transportBalanced && log.AttemptId == state.Attempt && log.Evidence?.Failure == null &&
            log.Lost == 0 && log.Failure is null && CoreSafe() && AdaptiveSourceImage.Source == null;
        if (!balanced || state.Errors != 0 || state.Corrupt != 0) coreFaults++;
        if (coreResults.Count == 16) coreResults.RemoveAt(0);
        coreResults.Add(new
        {
            state, technical, balanced, transportOpened, boundIndex, scope=Scope,
            capture=log.Evidence != null, cutoff=log.Evidence?.Cutoff, evidenceError=log.Evidence?.Failure, reason=active.EndReason?.ToString(), firstCoreTick, lastCoreTick,
            elapsed=active.Elapsed.TotalSeconds, bitmapCopies=persistentSourceCopies-previousCopies,
            tape=tape is null ? null : new { tape.SessionId,tape.Closed,tape.Copies,tape.Subscriptions,tape.Acks,tape.Remapped,tape.BufferedRecords },
            log.Lost,log.Failure
        });
        previousCopies=persistentSourceCopies;
        firstCoreTick=lastCoreTick=0;
    }

    internal int WriteCoreReceipt(string root)
    {
        Drain18();
        bool outputsClosed=FinishDestinations20();
        bool ready = outputsClosed && CoreSafe() && receiver is null && sessionSettled is null && strategicFinished &&
            binding == null && persistentRuns.All(p => p.Read() is { Closed:true, Owner:0 }) && (liveLink != null || persistentTapes.All(t => t.Closed));
        var summary = new
        {
            scope=Scope, pid=Environment.ProcessId, inventoryCount, evidenceAccepted=false, version=StudioBuild.Version, connectionWindowId, productionSession,
            outputs=new{outputsClosed,shares34,closed34,LocalTest20,monitorCopies20,spoutOffers20,movieOffers20,revoked20,errors20,events20},
            full=new{measurements18,resources18,drains18,failed18},
            localPreview=new { clean17,processed17,displayed17,confirmed17,resumed17,resets17,looks17,
                maxWorkerMs=TimeSpan.FromTicks(maxCost18).TotalMilliseconds, held=signal.ProgramHeld },
            ready, coreAttempts, coreStarts, coreChecks, coreViolations, coreFaults, coreStates,
            cleared, rejectedAfterClose, rejectedAfterFence, sourceReleased=AdaptiveSourceImage.Source==null,
            programTimeline,
            files=coreTapes.Select(f=>Path.GetFileName(f)), attempts=coreResults, persistentSourceCopies,
            programPresented, program=EffectiveProgramProtection?.ToString(), resume=ResumeProgramButton.IsEnabled,
            consumer=outputHost is not null || spout is not null || strategicRecorder is not null || StrategicAvActive,
            events=strategicEvents, Stopwatch.Frequency, preferences.Language, startup=preferences.StartupMode.ToString()
        };
        File.WriteAllText(Path.Combine(root,"session.json"),JsonSerializer.Serialize(summary,new JsonSerializerOptions{WriteIndented=true}));
        return ready && coreViolations==0 && coreFaults==0 ? ExitCode : 3;
    }
}

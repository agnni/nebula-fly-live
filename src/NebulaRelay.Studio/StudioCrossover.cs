using System.Diagnostics;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal enum PresentationCrossoverOrder { Aba, Bab }

internal sealed class PresentationCrossover(PresentationCrossoverOrder order)
{
    public static bool Enabled =>
#if PRESENTATION_CROSSOVER_BENCH
        true;
#else
        false;
#endif

    public bool Bounded { get; private set; } = order == PresentationCrossoverOrder.Bab;
    public TaskCompletionSource FirstPicture { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public List<CrossoverWindow> Windows { get; } = [];
    public PresentationCopy Copy => Bounded ? PresentationCopy.Try1 : PresentationCopy.Original;
    public PresentationSchedule Schedule => Bounded ? PresentationSchedule.Coalesced : PresentationSchedule.Rendering;
    public void Switch() => Bounded = !Bounded;
}

internal sealed record CrossoverWindow(string Phase, string Strategy, bool Completed, CrossoverSample Start, CrossoverSample End);

internal sealed record CrossoverSample(double AtMs, long Decoded, long Source, long Program, long Replaced, long Errors,
    long LostJournalEvents, long TransportGeneration, long DecoderGeneration, bool ImageFresh, bool ProgramHeld,
    long AllocatedBytes, double GcPauseMs, int Gen0, int Gen1, int Gen2,
    double HostCpuSeconds, long HostWorkingSet, int? DecoderPid, double? DecoderCpuSeconds, long? DecoderWorkingSet);

internal partial class StudioWindow
{
    private PresentationCrossover? crossover;

    // Both presentation entry points are on the window's Dispatcher. This method owns the switch
    // and waits for the last Background operation before enabling Rendering as the next reader.
    private async Task RunCrossoverAsync(IReceiverSession active, SessionView view, PresentationCrossover run,
        CancellationToken cancellation)
    {
        Dispatcher.VerifyAccess();
        CancellationTokenSource? workerStop = null;
        Task worker = Task.CompletedTask;
        StartWorker();
        try
        {
            await run.FirstPicture.Task.WaitAsync(cancellation);
            await WindowAsync("Warmup", TimeSpan.FromSeconds(2));
            for (int index = 0; index < 3; index++)
            {
                if (index != 0)
                {
                    await StopWorkerAsync();
                    cancellation.ThrowIfCancellationRequested();
                    run.Switch();
                    StartWorker();
                    await WindowAsync("Transition", TimeSpan.FromSeconds(1));
                }
                await WindowAsync("Stable", TimeSpan.FromSeconds(8));
            }
            // Keep the final strategy until the existing replay or physical deadline stops the session.
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally { await StopWorkerAsync(); }

        void StartWorker()
        {
            if (!run.Bounded) return;
            workerStop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            var token = workerStop.Token;
            worker = Task.Run(() => SchedulePresentationAsync(active, token));
        }

        async Task StopWorkerAsync()
        {
            if (workerStop is not { } stop) return;
            workerStop = null;
            using (stop)
            {
                await stop.CancelAsync();
                await worker;
            }
        }

        async Task WindowAsync(string phase, TimeSpan duration)
        {
            var start = Sample();
            nativeJournal?.Write("studio_crossover_window", $"{phase}|{run.Copy}|{run.Schedule}",
                a: TimeSpan.FromMilliseconds(start.AtMs).Ticks, b: start.TransportGeneration, c: start.DecoderGeneration);
            bool completed = false;
            try
            {
                await Task.Delay(duration, cancellation);
                completed = true;
            }
            finally { run.Windows.Add(new(phase, run.Bounded ? "B" : "A", completed, start, Sample())); }
        }

        CrossoverSample Sample()
        {
            Dispatcher.VerifyAccess();
            using var host = Process.GetCurrentProcess();
            var decoder = ReadSingleDecoder(view);
            var now = active.Elapsed;
            return new(now.TotalMilliseconds, view.DecodeCount, sourcePresented, programPresented, active.Dispatcher.Dropped,
                view.Errors, nativeJournal?.Lost ?? 0, view.Generation, view.DecoderGeneration,
                signal.At(now) == ImageFreshness.Fresh, signal.ProgramHeld,
                GC.GetTotalAllocatedBytes(), GC.GetTotalPauseDuration().TotalMilliseconds,
                GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
                host.TotalProcessorTime.TotalSeconds, host.WorkingSet64, decoder.Pid, decoder.CpuSeconds, decoder.WorkingSet);
        }
    }

    private static (int? Pid, double? CpuSeconds, long? WorkingSet) ReadSingleDecoder(SessionView view)
    {
        var pids = view.PendingProcesses.Keys;
        if (pids.Count != 1) return (null, null, null);
        int pid = pids.Single();
        try
        {
            using var process = Process.GetProcessById(pid);
            return (pid, process.TotalProcessorTime.TotalSeconds, process.WorkingSet64);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return (null, null, null);
        }
    }
}

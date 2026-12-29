using System.Diagnostics;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

internal sealed class StudioMeasurement
{
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private readonly double cpuStart = HostCpuSeconds();
    private readonly object gate = new();
    private readonly Dictionary<int, double> decoderCpu = [];
    private double closedDecoderCpu;
    private int lastClosedPid;
    private long hostPeak, decoderPeak, framingTicks, framingMaxTicks, framingCount;

    public void Sample(IEnumerable<int>? decoderPids = null)
    {
        using var host = Process.GetCurrentProcess();
        hostPeak = Math.Max(hostPeak, host.WorkingSet64);
        if (decoderPids is null) return;
        foreach (int pid in decoderPids)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (!process.HasExited) SampleDecoder(new("host_sample", pid, process.WorkingSet64, process.TotalProcessorTime.TotalSeconds));
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    public void SampleDecoder(DecoderProcessSample sample)
    {
        lock (gate)
        {
            if (sample.Code == "host_sample" && sample.Pid == lastClosedPid) return;
            if (sample.Code == "decoder_process_started" && sample.Pid == lastClosedPid) lastClosedPid = 0;
            decoderPeak = Math.Max(decoderPeak, sample.WorkingSetBytes ?? 0);
            double cpu = Math.Max(decoderCpu.GetValueOrDefault(sample.Pid), sample.CpuSeconds ?? 0);
            if (sample.Code == "decoder_process_exited")
            {
                decoderCpu.Remove(sample.Pid);
                closedDecoderCpu += cpu;
                lastClosedPid = sample.Pid;
            }
            else decoderCpu[sample.Pid] = cpu;
        }
    }

    public void Framing(TimeSpan duration)
    {
        framingCount++;
        framingTicks += duration.Ticks;
        framingMaxTicks = Math.Max(framingMaxTicks, duration.Ticks);
    }

    public object Complete(NativeAttemptJournal? journal = null)
    {
        Sample();
        double hostCpu = HostCpuSeconds() - cpuStart;
        double? decoderSeconds = decoderPeak > 0 ? closedDecoderCpu + decoderCpu.Values.Sum() : null;
        journal?.Write("studio_resources", "cpu_ms|rss_bytes", a: (long)(1000 * hostCpu), b: hostPeak,
            c: decoderSeconds is { } seconds ? (long)(1000 * seconds) : null, d: decoderPeak > 0 ? decoderPeak : null);
        return new
        {
            elapsedSeconds = elapsed.Elapsed.TotalSeconds, hostCpuSeconds = hostCpu,
            hostPeakWorkingSet = hostPeak, decoderCpuSeconds = decoderSeconds,
            decoderPeakWorkingSet = decoderPeak > 0 ? decoderPeak : (long?)null,
            framingCount, framingMeanMs = framingCount == 0 ? 0 : TimeSpan.FromTicks(framingTicks / framingCount).TotalMilliseconds,
            framingMaxMs = TimeSpan.FromTicks(framingMaxTicks).TotalMilliseconds
        };
    }

    private static double HostCpuSeconds()
    {
        using var host = Process.GetCurrentProcess();
        return host.TotalProcessorTime.TotalSeconds;
    }
}

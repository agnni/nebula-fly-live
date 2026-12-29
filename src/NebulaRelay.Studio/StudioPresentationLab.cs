using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NebulaRelay.Receiver;

namespace NebulaRelay.Studio;

// Only the offline lab creates this object. Samples keep clocks and counters,
// without retaining video payloads or writing files on either producer thread.
internal sealed class StudioPresentationLab(PresentationLabMode mode, Window? operatorWindow = null)
{
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromMilliseconds(250);
    private readonly Samples<(double AtMs, int Bytes, bool Vcl)> units = new();
    private readonly Samples<(double AtMs, int Bytes)> decoded = new();
    private readonly Samples<(double AtMs, string Code, long Decoder)> lifecycle = new();
    private readonly Samples<(double AtMs, double CompositionMs)> renders = new();
    private readonly Samples<(double AtMs, double WaitMs)> dispatcher = new();
    private readonly Samples<(double AtMs, long Sequence, long Decoder, double AgeMs, double CopyMs,
        int Bytes, bool Source, bool Program, bool ExtraCopy)> frames = new();
    private readonly Samples<(double AtMs, long Sequence, double CopyMs, int Bytes, bool ExtraCopy)> output = new();
    private readonly Samples<(double AtMs, double AgeMs)> drained = new();
    private readonly Samples<(double AtMs, SurfaceCopy Sample)> copies = new();
    private readonly Samples<(double AtMs, double DelayMs)> posts = new();
    private readonly Samples<(double AtMs, bool IsActive, bool IsVisible, WindowState State)>? windowSamples =
        operatorWindow is null ? null : new();
    private object? environment;
    private object? firstRaster;

    public bool DrainOnly => mode == PresentationLabMode.Drain;
    public double? FirstPresentedMs => frames.Items.Select(frame => (double?)frame.AtMs).FirstOrDefault();

    public void ObserveUnit(TimeSpan at, int bytes, bool vcl) => units.Add((at.TotalMilliseconds, bytes, vcl));
    public void ObserveDecoded(TimeSpan at, int width, int height) => decoded.Add((at.TotalMilliseconds, width * height * 4));
    public void ObserveLifecycle(ReceiverTrace trace)
    {
        if (trace.Code is "transport_opened" or "transport_closed" or "decoder_generation_started" or
            "decoder_process_started" or "decoder_process_exited" || trace.Event?.RetiredDecoderGeneration is not null)
            lock (lifecycle)
                lifecycle.Add((trace.Elapsed.TotalMilliseconds, trace.Code, trace.Event?.StartedDecoderGeneration ??
                    trace.Event?.RetiredDecoderGeneration ?? 0));
    }

    public void Render(TimeSpan at, RenderingEventArgs args) => renders.Add((at.TotalMilliseconds, args.RenderingTime.TotalMilliseconds));
    public void Copy(TimeSpan at, SurfaceCopy sample) => copies.Add((at.TotalMilliseconds, sample));
    public void Scheduled(TimeSpan at, TimeSpan delay) => posts.Add((at.TotalMilliseconds, delay.TotalMilliseconds));

    public void Presented(TimeSpan at, DecodedFrame frame, TimeSpan age, TimeSpan copy, bool source, bool program, bool extraCopy)
    {
        var sar = frame.InputFormat?.SampleAspect;
        firstRaster ??= new { frame.Width, frame.Height, sarN = sar?.Numerator ?? 1, sarD = sar?.Denominator ?? 1 };
        frames.Add((at.TotalMilliseconds, frame.Sequence, frame.DecoderGeneration, age.TotalMilliseconds,
            copy.TotalMilliseconds, frame.Pixels.Length, source, program, extraCopy));
    }

    public void OutputCopy(TimeSpan at, DecodedFrame frame, TimeSpan copy, bool extraCopy) =>
        output.Add((at.TotalMilliseconds, frame.Sequence, copy.TotalMilliseconds, frame.Pixels.Length, extraCopy));

    public void ReadEnvironment(Window window)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        var topology = new WindowsDisplayTopology(() => new WindowInteropHelper(window).Handle);
        IReadOnlyList<NebulaRelay.Output.OutputDisplay>? displays = null;
        string? displayError = null;
        try { displays = topology.Read(); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
        {
            displayError = error.Message;
        }
        using var process = Process.GetCurrentProcess();
        environment = new
        {
            state = window.WindowState.ToString(), widthDip = window.ActualWidth, heightDip = window.ActualHeight,
            dpiScaleX = dpi.DpiScaleX, dpiScaleY = dpi.DpiScaleY, tier = RenderCapability.Tier >> 16,
            wpf = typeof(Window).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            processSession = process.SessionId, interactive = Environment.UserInteractive,
            displays, displayError
        };
    }

    public async Task SampleDispatcherAsync(Dispatcher ui, IReceiverSession receiver, CancellationToken stop)
    {
        try
        {
            using var timer = new PeriodicTimer(ProbeInterval);
            while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
            {
                long posted = Stopwatch.GetTimestamp();
                await ui.InvokeAsync(() =>
                {
                    double at = receiver.Elapsed.TotalMilliseconds;
                    dispatcher.Add((at, Stopwatch.GetElapsedTime(posted).TotalMilliseconds));
                    if (operatorWindow is { } window)
                        windowSamples?.Add((at, window.IsActive, window.IsVisible, window.WindowState));
                }, DispatcherPriority.Normal, stop).Task.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    public async Task DrainAsync(IReceiverSession active, CancellationToken stop)
    {
        try
        {
            await foreach (var frame in active.Dispatcher.Frames.ReadAllAsync(stop).ConfigureAwait(false))
                using (frame)
                {
                    var at = active.Elapsed;
                    drained.Add((at.TotalMilliseconds, (at - frame.DecodedAtHost).TotalMilliseconds));
                }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    public object Result() => new
    {
        mode = mode.ToString(), environment, firstRaster,
        droppedSamples = units.Dropped + decoded.Dropped + lifecycle.Dropped + renders.Dropped +
            dispatcher.Dropped + frames.Dropped + output.Dropped + drained.Dropped + copies.Dropped + posts.Dropped +
            (windowSamples?.Dropped ?? 0),
        units = units.Items.Select(s => new { s.AtMs, s.Bytes, s.Vcl }),
        decoded = decoded.Items.Select(s => new { s.AtMs, s.Bytes }),
        lifecycle = lifecycle.Items.Select(s => new { s.AtMs, s.Code, s.Decoder }),
        renders = renders.Items.Select(s => new { s.AtMs, s.CompositionMs }),
        dispatcher = dispatcher.Items.Select(s => new { s.AtMs, s.WaitMs }),
        frames = frames.Items.Select(s => new { s.AtMs, s.Sequence, s.Decoder, s.AgeMs, s.CopyMs,
            s.Bytes, s.Source, s.Program, s.ExtraCopy }),
        output = output.Items.Select(s => new { s.AtMs, s.Sequence, s.CopyMs, s.Bytes, s.ExtraCopy }),
        drained = drained.Items.Select(s => new { s.AtMs, s.AgeMs }),
        copies = copies.Items.Select(s => new { s.AtMs, Outcome = s.Sample.Outcome.ToString(), s.Sample.TotalMs,
            s.Sample.AcquireMs, s.Sample.TransferMs, s.Sample.DirtyMs, s.Sample.UnlockMs }),
        posts = posts.Items.Select(s => new { s.AtMs, s.DelayMs }),
        windowSamples = windowSamples?.Items.Select(s => new { s.AtMs, s.IsActive, s.IsVisible, state = s.State.ToString() })
    };

    // Each stream has one writer. Read only after the session and lab tasks end.
    private sealed class Samples<T> where T : struct
    {
        private const int Capacity = 8192;
        private readonly T[] buffer = new T[Capacity];
        private int count;
        public int Dropped { get; private set; }
        public IEnumerable<T> Items => buffer.Take(count);

        public void Add(T item)
        {
            if (count < Capacity) buffer[count++] = item;
            else Dropped++;
        }
    }
}

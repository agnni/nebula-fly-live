using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using NebulaRelay.Output;
using NebulaRelay.Receiver;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private SpoutOutput? spout;
    private SpoutOutput.State? spoutReceipt;
    private Task? spoutClosing;
    private TextBlock? spoutStatus;
    private Button? spoutToggle;
    private readonly List<string> spoutChecks = [];

    private void InstallSpout05()
    {
        if (ProtectedPhysical08 || OutputControls.Content is not StackPanel panel) return;
        spoutToggle = new Button { Margin = new Thickness(0, 8, 0, 0) };
        spoutStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        spoutToggle.Click += (_, _) =>
        {
            if (spout is null && spoutClosing?.IsCompleted != false) StartSpout05();
            else _ = StopSpout05();
        };
        panel.Children.Add(spoutToggle);
        panel.Children.Add(spoutStatus);
        RefreshSpout05();
    }

    private void StartSpout05()
    {
        if (physicalPersistent || closing || spout is not null) return;
        spout = new("Nebula-Test-" + Guid.NewGuid().ToString("N")[..10]);
        ProtectSpout05();
        RefreshSpout05();
    }

    private Task StopSpout05()
    {
        if (spout is not { } active) return spoutClosing ?? Task.CompletedTask;
        spout = null;
        active.Stop();
        return spoutClosing = Finish();
        async Task Finish()
        {
            spoutReceipt = await active.Completion;
            RefreshSpout05();
        }
    }

    private void ProtectSpout05()
    {
        if (spout is null) return;
        var safe = signal.ManualProgramMode == OutputMode.Bars ? OutputMode.Bars : OutputMode.Black;
        var raster = lastPlan?.Output ?? SafeProgramRaster;
        if (raster.Width is < 32 or > 3840 || raster.Height is < 32 or > 3840) raster = new(1440, 1080);
        spout.Protect(safe, raster.Width, raster.Height);
    }

    private void RefreshSpout05()
    {
        if (spoutToggle is null) return;
        // The producer is disabled if the active Program framing cannot be shared faithfully.
        if (spout is not null && (signal.ProgramHeld || receiver is null || lastPlan is not { } plan ||
            plan.Image != new FramingRect(0, 0, 1, 1) ||
            signal.At(receiver.Elapsed) is ImageFreshness.Expired or ImageFreshness.Waiting))
            ProtectSpout05();
        var receipt = spout?.Snapshot ?? spoutReceipt;
        spoutToggle.Content = text[spout is null ? "I05SpoutStart" : "I05SpoutStop"];
        spoutToggle.IsEnabled = !closing && (spout is not null || spoutClosing?.IsCompleted != false);
        spoutStatus!.Text = receipt is null ? text["I05SpoutScope"] :
            $"{receipt.Name} · {receipt.Width} × {receipt.Height} · {receipt.Adapter} · {text[receipt.Closed ? "OutputOff" : receipt.Mode == OutputMode.Bars ? "I05Bars" : receipt.Mode == OutputMode.Black ? "I05Black" : "Program"]}"
            + (receipt.Failure is { } error ? $"\n{error}" : "");
    }

    private void PublishSpoutProgram(BgraBufferLease lease, int width, int height, int stride,
        IReceiverSession active, TimeSpan frameAt, FramingPlan plan)
    {
        if (spout is null || physicalPersistent || signal.ProgramHeld || closing ||
            !ReferenceEquals(active, receiver) || !SignalFreshness.Recent(frameAt, active.Elapsed, SignalFreshness.ExpireAfter)) return;
        if (stride == width * 4 && plan.Output.Width == width && plan.Output.Height == height &&
            plan.Image == new FramingRect(0, 0, 1, 1))
            spout.Offer(lease, width, height);
    }

    private async Task CheckStudio05Spout(Func<Func<bool>, string, Task> until)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await until(() => decodedGeometry is { Width: 1440, Height: 1080 }, "native raster");
        Click(OutputTab);
        Click(spoutToggle!);
        Require(spout is not null && signal.ProgramHeld, "explicit independent Spout start");
        await Observe("black", 1440, 1080);
        ProgramProtectionPicker.SelectedIndex = 1;
        SetManualProgramProtection();
        await Observe("bars", 1440, 1080);
        EnableStrategicAvForTest(true);
        await until(() => ConfirmCameraButton.IsEnabled, "explicit camera confirmation");
        Click(ConfirmCameraButton);
        await until(() => ResumeProgramButton.IsEnabled, "resume held production");
        Click(ResumeProgramButton);
        await Observe("live", 1440, 1080);
        ProgramProtectionPicker.SelectedIndex = 0;
        SetManualProgramProtection();
        await Observe("black", 1440, 1080);
        if (strategicPlan?.Case == "spout-extended")
        {
            preferences = preferences with { Framing = new(FramingMode.Fit, ProductionFormat.NineSixteen) };
            ApplyFraming();
            await Observe("black", 1080, 1920);
            preferences = preferences with { Framing = new() };
            ApplyFraming();
            await Observe("black", 1440, 1080);
        }
        await StopSpout05();
        Require(signal.ProgramHeld && spoutReceipt is { Closed: true, Failure: null }, "Spout closed with held Program");

        async Task Observe(string mode, int width, int height)
        {
            string name = spout!.Snapshot.Name;
            var args = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SpoutReceive.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (string value in new[] { name, mode, width.ToString(), height.ToString() }) args.ArgumentList.Add(value);
            using var receiverProbe = Process.Start(args) ?? throw new InvalidOperationException("Spout receiver unavailable.");
            string log = await receiverProbe.StandardOutput.ReadToEndAsync();
            await receiverProbe.WaitForExitAsync();
            Require(receiverProbe.ExitCode == 0, $"independent Spout receiver expected {mode} ({receiverProbe.ExitCode}): {spout?.Snapshot}");
            spoutChecks.Add(log.Trim());
        }
    }
}

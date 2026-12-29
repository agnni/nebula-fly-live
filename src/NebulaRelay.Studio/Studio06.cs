using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private readonly FrameHub hub06 = new();
    private GpuPreviewHost? preview06;
    private CheckBox? nativeOption06;
    private TextBlock? gpuStatus06;
    private long nativePresented06, nativeBusy06, nativeRevoked06, readbacks06, effectFrames06, lastGpu06;
    private int nativeStatus06;
    private int occluded06;
    private readonly Spent nativeSubmit06 = new();
    private double maxNativeSubmit06;
    private bool previewFailed06;
    private bool native06 => !physicalPersistent && (strategicPlan?.Case.StartsWith("perf-dxgi", StringComparison.Ordinal) == true || nativeOption06?.IsChecked == true);
    private bool arrival06 => !physicalPersistent && (native06 || strategicPlan?.Case == "interactive" ||
        strategicPlan?.Case.StartsWith("perf-fast", StringComparison.Ordinal) == true);
    private bool PreviewVisible06 => preview06 is { Visibility: Visibility.Visible };

    private void InstallGpu06()
    {
        if (physicalPersistent) return;
        var panel = new StackPanel();
        nativeOption06 = new CheckBox { IsChecked = native06 };
        nativeOption06.SetResourceReference(ContentControl.ContentProperty, "I06GpuPreview");
        nativeOption06.Click += (_, _) =>
        {
            ClearStrategicAv();
            previewFailed06 = false;
            occluded06 = 0;
        };
        gpuStatus06 = new TextBlock { TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(nativeOption06);
        panel.Children.Add(gpuStatus06);
        AddSprintSection(VideoEngineSettings, "I06GpuPath", panel);
    }

    private void RefreshGpu06()
    {
        if (gpuStatus06 is null) return;
        nativeOption06!.IsEnabled = receiver is null && sessionSettled is null && !closing && !Portable05;
        string effective = previewFailed06 ? "I06GpuFallback" : signal.ProgramHeld || lastGpu06 == 0 ||
            Stopwatch.GetElapsedTime(lastGpu06) > TimeSpan.FromMilliseconds(750) ? "I06GpuIdle" :
            PreviewVisible06 ? "I06GpuNative" : "I06GpuReadback";
        if (gpuStatus06.Text != text[effective]) gpuStatus06.Text = text[effective];
    }

    private bool CanUsePreview06(int width, int height, FramingPlan plan) => native06 && !previewFailed06 &&
        !Portable05 && ProgramViewport.IsVisible && plan.Output.Width == width && plan.Output.Height == height &&
        plan.Image == new FramingRect(0, 0, 1, 1);

    private bool PresentGpu06(StrategicProgramGpu gpu, FramingPlan plan)
    {
        if (preview06 is null)
        {
            preview06 = new GpuPreviewHost
            {
                Visibility = Visibility.Visible, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Focusable = false, IsHitTestVisible = false
            };
            ProgramViewport.Children.Add(preview06);
            ProgramViewport.UpdateLayout();
        }
        var view = VideoMonitor.GetViewport(ProgramViewport.RenderSize, plan.Output.DisplayAspect);
        if (view.Width <= 0 || view.Height <= 0 || preview06.Window == 0) return false;
        preview06.Width = view.Width;
        preview06.Height = view.Height;
        long started = Stopwatch.GetTimestamp();
        int hr = nativeStatus06 = gpu.Present06(preview06.Window);
        double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        maxNativeSubmit06 = Math.Max(maxNativeSubmit06, elapsed);
        if (renderingSample) nativeSubmit06.Add(elapsed);
        if (hr == 0x087A0001) ++occluded06;
        else occluded06 = 0;
        if (hr < 0 && hr != unchecked((int)0x887A000A) || occluded06 >= 3)
        {
            previewFailed06 = true;
            HidePreview06();
            return false;
        }
        if (hr != 0) { ++nativeBusy06; return false; }
        preview06.Visibility = Visibility.Visible;
        ++nativePresented06;
        return true;
    }

    private void HidePreview06()
    {
        if (preview06 is not { } old) return;
        ++nativeRevoked06;
        old.Visibility = Visibility.Collapsed;
        ProgramViewport.Children.Remove(old);
        old.Dispose();
        preview06 = null;
    }

    private async Task DrainHub06(Task finished)
    {
        await finished;
        if (hub06.Take() is not { } work) return;
        using var frame = work.Frame;
        if (!closing && !stopping && ReferenceEquals(receiver, work.Receiver) && work.Revision == strategicAvRevision)
            QueueStrategicAv(frame, work.Receiver);
    }

    private object GpuReceipt06() => new
    {
        NativeAccepted = nativePresented06, NativeBusy = nativeBusy06, Revoked = nativeRevoked06,
        HexStatus = $"0x{nativeStatus06:X8}", Failed = previewFailed06, Effects = effectFrames06,
        Readbacks = readbacks06, HostLive = PreviewVisible06, Replaced = hub06.Replaced, HubRevoked = hub06.Revoked
    };
}

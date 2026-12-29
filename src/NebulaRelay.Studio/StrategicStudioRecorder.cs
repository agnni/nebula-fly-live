using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using NebulaRelay.Receiver;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private const string RecorderRuntime = "artifacts/phase-strategic-native/bench-03/" +
        "ffmpeg-n8.1.4-43-gfc652537fd-win64-lgpl-shared-8.1/bin/ffmpeg.exe";
    private ComboBox? recorderEncoder;
    private TextBox? recorderRate;
    private string Bank05 => Directory.Exists(Path.Combine(AppContext.BaseDirectory, "laboratory"))
        ? Path.Combine(AppContext.BaseDirectory, "laboratory") : "artifacts/phase-strategic-native/bench-13";
    private static string Encoder05 => Path.Combine(AppContext.BaseDirectory, "runtime", "ffmpeg.exe");
    private StrategicRecorder? strategicRecorder;
    private StrategicRecorder.Receipt? recorderReceipt;
    private Task? recorderObserved;
    private Button? recordButton;
    private Button? stopRecordButton;
    private TextBlock? recorderState;
    private string? recorderTestFile;

    private void InstallStrategicRecorder(string output)
    {
        var panel = new StackPanel();
        recordButton = new Button { Margin = new Thickness(0, 0, 0, 4) };
        stopRecordButton = new Button();
        recordButton.SetResourceReference(ContentControl.ContentProperty, "SprintRecordStart");
        stopRecordButton.SetResourceReference(ContentControl.ContentProperty, "SprintRecordStop");
        recordButton.Click += (_, _) => BeginRecording(output);
        stopRecordButton.Click += (_, _) => StopStrategicRecording("operator_stop");
        recorderState = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        AutomationProperties.SetLiveSetting(recorderState, AutomationLiveSetting.Polite);
        recorderEncoder = new ComboBox { SelectedIndex = 0 };
        recorderEncoder.Items.Add("H.264 Media Foundation · SW");
        recorderEncoder.Items.Add("H.264 Media Foundation · HW");
        recorderEncoder.Items.Add("H.264 NVIDIA NVENC");
        recorderEncoder.Items.Add("H.264 Intel Quick Sync");
        recorderEncoder.SelectedIndex = 0;
        AutomationProperties.SetName(recorderEncoder, "H.264 encoder");
        recorderRate = new TextBox { Text = "12", Width = 58 };
        AutomationProperties.SetName(recorderRate, "Video Mb/s");
        var rateRow = new WrapPanel();
        rateRow.Children.Add(recorderRate);
        rateRow.Children.Add(new TextBlock { Text = "Mb/s", Margin = new Thickness(5, 0, 0, 0) });
        panel.Children.Add(recorderEncoder);
        panel.Children.Add(rateRow);
        panel.Children.Add(recordButton);
        panel.Children.Add(stopRecordButton);
        panel.Children.Add(recorderState);
        AddSprintSection(StrategicTools, "SprintRecord", panel);
        RefreshStrategicRecorder();
    }

    private bool CanRecordProgram => !ProtectedPhysical08 && Strategic && recordButton is not null && !closing && !stopping &&
        !signal.ProgramHeld && receiver is { } active && lastVerified && integratedPresented is not null &&
        (preferences.Framing.Mode is FramingMode.Native or FramingMode.Fit) && lastPlan is not null &&
        (signal.At(active.Elapsed) is ImageFreshness.Fresh or ImageFreshness.Delayed) &&
        (StrategicAvActive ? strategicProgramBitmap is not null || PreviewVisible06 : bitmap is not null);

    private void BeginRecording(string output)
    {
        if (!CanRecordProgram || strategicRecorder is not null) return;
        string? path = recorderTestFile;
        if (path is null)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "MP4 (*.mp4)|*.mp4", AddExtension = true, DefaultExt = ".mp4",
                InitialDirectory = output, FileName = "Nebula Fly LIVE.mp4"
            };
            if (dialog.ShowDialog(this) != true || !CanRecordProgram) return;
            path = dialog.FileName;
        }
        try
        {
            string fullPath = Path.GetFullPath(path);
            string root = Path.GetFullPath(Bank05) + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetExtension(fullPath).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Recorder path outside offline bank.");
            for (string? directory = Path.GetDirectoryName(fullPath); directory is not null &&
                 directory.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
                 directory = Path.GetDirectoryName(directory))
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Recorder path contains a filesystem redirect.");
            }
            using var authority = Integrated?.EnterPublication(integratedPresented);
            var surface = StrategicAvActive ? strategicProgramBitmap : bitmap;
            var capture = surface is null && PreviewVisible06 ? decodedGeometry : null;
            if (authority is null || surface is null && capture is null) return;
            if (!int.TryParse(recorderRate!.Text, out int rate) || rate is < 2 or > 40)
                throw new ArgumentException("Recorder bitrate must be between 2 and 40 Mb/s.");
            strategicRecorder = new(fullPath, Encoder05, surface?.PixelWidth ?? capture!.Value.Width, surface?.PixelHeight ?? capture!.Value.Height, lastPlan!.Value,
                (StrategicRecorder.Backend)recorderEncoder!.SelectedIndex, rate, LegacyPerformance);
            recorderObserved = ObserveRecording(strategicRecorder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            recorderReceipt = new(Path.GetFileName(path), "start_failed", 0, 0, 0, false, null, error.Message, null);
        }
        RefreshStrategicRecorder();
    }

    private async Task ObserveRecording(StrategicRecorder recording)
    {
        recorderReceipt = await recording.Completion;
        if (ReferenceEquals(strategicRecorder, recording)) strategicRecorder = null;
        RefreshStrategicRecorder();
    }

    private void OfferStrategicRecording(ReadOnlySpan<byte> pixels, int width, int height, int stride, TimeSpan decodedAt,
        IReceiverSession active, BgraBufferLease? shared = null)
    {
        // The caller holds the integrated publication fence for the copied frame.
        if (strategicRecorder is { Accepting: true } recording && !signal.ProgramHeld && !closing && !stopping &&
            ReferenceEquals(active, receiver) && SignalFreshness.Recent(decodedAt, active.Elapsed, SignalFreshness.ExpireAfter))
        {
            if (lastPlan == recording.Framing && preferences.Framing.Mode is FramingMode.Native or FramingMode.Fit)
                recording.Offer(pixels, width, height, stride, decodedAt, shared);
            else recording.Stop("framing_changed");
        }
    }

    private void StopStrategicRecording(string reason)
    {
        strategicRecorder?.Stop(reason);
        RefreshStrategicRecorder();
    }

    private void RefreshStrategicRecorder()
    {
        if (recordButton is null) return;
        bool active = strategicRecorder is { Accepting: true };
        recordButton.IsEnabled = strategicRecorder is null && CanRecordProgram;
        ToolTipService.SetShowOnDisabled(recordButton, true);
        recordButton.ToolTip = recordButton.IsEnabled ? null : text[strategicRecorder is null ? "I06RecordGuard" : "I06RecordBusy"];
        stopRecordButton!.IsEnabled = active;
        recorderEncoder!.IsEnabled = recorderRate!.IsEnabled = strategicRecorder is null;
        string key = active ? "SprintRecording" : strategicRecorder is not null ? "SprintRecordFinalizing" :
            recorderReceipt is { Finalized: true } ? "SprintRecordSaved" :
            recorderReceipt is { Error: not null } ? "SprintRecordFailed" : "SprintRecordIdle";
        string label = text[key];
        if (strategicRecorder is { } live) label += "\n" + live.Summary;
        else if (recorderReceipt is { Finalized: true } saved) label += "\n" + saved.Name;
        if (recorderState!.Text != label) recorderState.Text = label;
        AutomationProperties.SetHelpText(recorderState, recorderReceipt?.Error ?? "");
    }
}

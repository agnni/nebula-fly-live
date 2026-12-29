using System.Windows;
using System.Windows.Controls;
using NebulaRelay.Output;

namespace NebulaRelay.Studio;

internal partial class StudioWindow
{
    private static readonly OutputMode[] ProgramSafetyPatterns = [OutputMode.Black, OutputMode.Standby, OutputMode.Bars];

    private void ProtectProgram(object sender, RoutedEventArgs args) => SetManualProgramProtection();

    private void ProgramPatternChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!IsLoaded || Internal18) return;
        if (continuousProgramLab && ProgramProtectionPicker.SelectedIndex >= 0)
        {
            preferences = preferences with { SafeProgramPattern = ProgramProtectionPicker.SelectedIndex == 1 ? OutputMode.Bars : OutputMode.Black };
            DeferSave();
            if (signal.ProgramHeld) SetManualProgramProtection();
            else UpdateContinuousProtection();
            return;
        }
        if (signal.ManualProgramMode.HasValue) SetManualProgramProtection();
    }

    private void SetManualProgramProtection()
    {
        if(Internal18) { ManualPlate(LossMode); return; }
        int selected = ProgramProtectionPicker.SelectedIndex;
        if (!options.ManualProgramProtection || stopping || closing || selected < 0) return;
        var mode = continuousProgramLab ? SelectedProgramProtection : options.IntegratedNative ? OutputMode.Black : ProgramSafetyPatterns[selected];
        signal.ProtectProgram(mode);
        SynchronizeR1Protection(subscriptionProbe);
        nativeJournal?.Write("studio_manual_program_protected", mode.ToString(),
            b: signal.Last?.Session, c: signal.Last?.Decoder, d: signal.Last?.Sequence);
        if (continuousProgramLab)
        {
            TrackProgram("operator_protect", mode, SafeProgramRaster);
            UpdateContinuousProtection();
        }
        outputHost?.ProtectProgram(signal.ProgramHeld, signal.ManualProgramMode);
        ApplyFraming();
        Refresh();
    }

    private void ConfirmCamera(object sender, RoutedEventArgs args)
    {
        if(Internal18) { Intent17(false); return; }
        if (!options.ManualProgramProtection || stopping || closing ||
            receiver is not { } active || current is not { } view) return;
        var now = active.Elapsed;
        UpdateSignal(now, view);
        var integrated = Integrated;
        using var publication = integrated?.EnterPublication(integratedPresented);
        if ((integrated is null || publication is not null) &&
            CurrentVideoReady(view, now) && signal.ConfirmCamera(active.Elapsed))
            nativeJournal?.Write("studio_camera_confirmed", "operator", a: now.Ticks,
                b: signal.Last?.Session, c: signal.Last?.Decoder, d: signal.Last?.Sequence);
        Refresh();
    }

    private bool CurrentVideoReady(SessionView? view, TimeSpan now) =>
        view is { DecoderGeneration: > 0 } && signal.Last is { } frame &&
        frame.Session == view.Generation && frame.Decoder == view.DecoderGeneration && signal.VideoReady(now);

    private void RefreshManualProgramControls(SessionView? view, TimeSpan now, bool live)
    {
        if (!options.ManualProgramProtection) return;
        ManualProgramControls.Visibility = Visibility.Visible;
        ProtectProgramButton.IsEnabled = !stopping && !closing && signal.ManualProgramMode is null;
        ProgramProtectionPicker.IsEnabled = !ColdLaboratory && (continuousProgramLab || !options.IntegratedNative) && !stopping && !closing;
        bool video = live && CurrentVideoReady(view, now);
        bool camera = video && signal.CameraReady(now);
        ConfirmCameraButton.IsEnabled = video && !camera;
        RefreshProgramProtectionVisual();

        string status = string.Format(text.Culture, text["SignalReadiness"],
            text[live && view?.Confirmed == true ? "Confirmed" : "NotConfirmed"],
            text[video ? "Confirmed" : "NotConfirmed"],
            text[camera ? "Confirmed" : "SmartUnknown"]);
        if (SourceOnly) status = text["CoreProtection"];
        if (SignalReadinessText.Text != status) SignalReadinessText.Text = status;
    }

    private void RefreshProgramProtectionVisual()
    {
        if (continuousProgramLab)
        {
            UpdateContinuousProtection();
            return;
        }
        if (signal.ManualProgramMode is { } mode)
        {
            ProgramProtectionPattern.Change(mode);
            ProgramProtectionPattern.Visibility = Visibility.Visible;
        }
        else ProgramProtectionPattern.Visibility = Visibility.Collapsed;
    }
}

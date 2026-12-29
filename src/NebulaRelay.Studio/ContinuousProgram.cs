using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using NebulaRelay.Output;
using NebulaRelay.VideoFraming;

namespace NebulaRelay.Studio;

/// <summary>Shared immutable pattern for the two simulated presentations.</summary>
internal sealed record ProgramPlate(OutputMode Mode, VideoGeometry Raster, Drawing Drawing)
{
    private static readonly Brush[] Palette = [Brushes.White, Brushes.Yellow, Brushes.Cyan,
        Brushes.Lime, Brushes.Magenta, Brushes.Red, Brushes.Blue];

    internal static ProgramPlate Create(OutputMode mode, VideoGeometry raster)
    {
        var pattern = new DrawingGroup();
        using (var context = pattern.Open())
        {
            context.DrawRectangle(Brushes.Black, null, new Rect(0, 0, raster.Width, raster.Height));
            if (mode == OutputMode.Bars)
            {
                for (int i = 0; i < Palette.Length; i++)
                {
                    int start = i * raster.Width / Palette.Length;
                    int end = (i + 1) * raster.Width / Palette.Length;
                    context.DrawRectangle(Palette[i], null, new Rect(start, 0, end - start, raster.Height * 4 / 5));
                }
            }
        }
        pattern.Freeze();
        return new(mode, raster, pattern);
    }
}

internal partial class StudioWindow
{
    private bool continuousProgramLab;
    private bool SimulatedProgramAuthorization => continuousProgramLab && standbyMonitor is not null &&
        options.RecoveryLab && options.Capture is not null && !options.PhysicalBatteryBench && outputHost is { Simulated: true };
    private bool InternalProgramAuthorization => SimulatedProgramAuthorization || PhysicalProgramAuthorization;
    private static readonly VideoGeometry DeclaredFallbackRaster = new(1920, 1080);
    private VideoGeometry? lastAuthorizedProgramRaster;
    private ProgramPlate? safePlate;
    private int plateBuilds;
    private readonly List<ProgramEvent> programTimeline = [];
    private sealed record ProgramEvent(long Tick, Guid Production, Guid? Reception, string Reason, string Mode, VideoGeometry Raster);

    private OutputMode SelectedProgramProtection => Internal18
        ? (view20!=null ? signal.ManualProgramMode ?? LossMode : LossMode)
        : !ColdLaboratory && preferences.SafeProgramPattern == OutputMode.Bars ? OutputMode.Bars : OutputMode.Black;
    private OutputMode? EffectiveProgramProtection => signal.ProgramHeld
        ? continuousProgramLab ? signal.ManualProgramMode ?? SelectedProgramProtection : signal.ManualProgramMode : null;

    private VideoGeometry SafeProgramRaster => preferences.Framing is { Mode: not FramingMode.Native, Format: not ProductionFormat.Native } config
        ? FramingLayout.Calculate(DeclaredFallbackRaster, config).Output : lastAuthorizedProgramRaster ?? DeclaredFallbackRaster;

    private string SafeRasterOrigin => preferences.Framing is { Mode: not FramingMode.Native, Format: not ProductionFormat.Native }
        ? "ProgramRasterConfigured" : lastAuthorizedProgramRaster.HasValue ? "ProgramRasterRetained" : "ProgramRasterFallback";

    private void TrackProgram(string reason, OutputMode mode, VideoGeometry raster)
    {
        Guid? attempt = Integrated?.Read().Generation.Attempt.Value;
        var row = new ProgramEvent(Stopwatch.GetTimestamp(), productionSession, attempt, reason, mode.ToString(), raster);
        programTimeline.Add(row);
        nativeJournal?.Write("continuous_program", $"{reason}|{mode}", a: row.Tick, b: raster.Width, c: raster.Height);
    }

    private void UpdateContinuousProtection()
    {
        if (!continuousProgramLab) return;
        bool protectedProgram = EffectiveProgramProtection is not null;
        var raster = SafeProgramRaster;
        var mode = EffectiveProgramProtection ?? SelectedProgramProtection;
        if (safePlate is null || safePlate.Mode != mode || safePlate.Raster != raster)
        {
            safePlate = ProgramPlate.Create(mode, raster);
            plateBuilds++;
        }
        ProgramProtectionPattern.UsePlate(safePlate);
        outputHost?.UsePlate(safePlate);
        if (protectedProgram)
        {
            // Project the immutable drawing only, with no operator overlays or Source bitmap.
            if (view20 != null && (view20.Source is not DrawingImage image || image.Drawing != safePlate.Drawing))
            {
                copy20 = null;
                view20.Source = new DrawingImage(safePlate.Drawing);
            }
            HidePreview06();
            ProgramProtectionPattern.Change(mode);
            ProgramProtectionPattern.Visibility = Visibility.Visible;
            ProgramRaster.Show(MetricAvailability.Current, RasterLabel(raster));
            ProgramRaster.Detail = text[SafeRasterOrigin];
        }
        else
        {
            ProgramProtectionPattern.Visibility = Visibility.Collapsed;
            if (lastAuthorizedProgramRaster is { } authorized)
            {
                ProgramRaster.Show(MetricAvailability.Current, RasterLabel(authorized));
                ProgramRaster.Detail = text["ProgramRasterStrict"];
            }
        }
        var observed = protectedProgram ? mode : OutputMode.Live;
        var geometry = protectedProgram ? raster : lastAuthorizedProgramRaster ?? raster;
        if (programTimeline.Count == 0 || programTimeline[^1].Mode != observed.ToString() || programTimeline[^1].Raster != geometry)
            TrackProgram("surface", observed, geometry);
        outputHost?.ProtectProgram(protectedProgram, EffectiveProgramProtection);
    }

    private void OpenContinuousProgramControls()
    {
        if (!InternalProgramAuthorization) throw new InvalidOperationException("Program requires an authorized bench.");
        ProgramProtectionPicker.Items.RemoveAt(1);
        ProgramProtectionPicker.SelectedIndex = SelectedProgramProtection == OutputMode.Bars ? 1 : 0;
        RefreshProgramProtectionVisual();
    }

    private string ContinuousConsumerLabel(OutputMode? mode) => text[mode switch
    {
        OutputMode.Live => "ContinuousConsumerLive", OutputMode.Bars => "ContinuousConsumerBars",
        OutputMode.Black => "ReceptionConsumerBlack", _ => "ReceptionConsumerInactive"
    }];
}

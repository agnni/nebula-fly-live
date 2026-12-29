using System.Windows;
using System.Windows.Controls;

namespace NebulaRelay.Studio;

public enum MetricAvailability { Unknown, Current, Stale, NotApplicable }
public enum TelemetryTone { Neutral, Connecting, Healthy, Warning, Error }

public sealed class MetricTile : Control
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(MetricTile));
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(MetricTile));
    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(nameof(Unit), typeof(string), typeof(MetricTile));
    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(nameof(Detail), typeof(string), typeof(MetricTile));
    public static readonly DependencyProperty AvailabilityProperty = DependencyProperty.Register(nameof(Availability), typeof(MetricAvailability), typeof(MetricTile));

    public string? Label { get => (string?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string? Value { get => (string?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string? Unit { get => (string?)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public string? Detail { get => (string?)GetValue(DetailProperty); set => SetValue(DetailProperty, value); }
    public MetricAvailability Availability { get => (MetricAvailability)GetValue(AvailabilityProperty); set => SetValue(AvailabilityProperty, value); }

    internal void Show(MetricAvailability availability, string? value = null)
    {
        if (Availability != availability) Availability = availability;
        if (Value != value) Value = value;
    }
}

public sealed class StatusIndicator : Control
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(StatusIndicator));
    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(nameof(Description), typeof(string), typeof(StatusIndicator));
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(nameof(Tone), typeof(TelemetryTone), typeof(StatusIndicator));

    public string? Label { get => (string?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string? Description { get => (string?)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public TelemetryTone Tone { get => (TelemetryTone)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }

    internal void Show(TelemetryTone tone, string description)
    {
        if (Tone != tone) Tone = tone;
        if (Description != description) Description = description;
    }
}

public sealed class SignalPipeline : ItemsControl { }
public sealed class TechnicalDetail : Expander { }
public sealed class MetricGroup : Grid { }

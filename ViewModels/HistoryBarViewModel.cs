using System;

namespace tinypod.ViewModels;

/// <summary>One bar of the chart of the listening time.</summary>
public sealed class HistoryBarViewModel
{
    public HistoryBarViewModel(
        DateOnly from, DateOnly to, TimeSpan value, double height,
        string label, string axisLabel, string tooltip)
    {
        From = from;
        To = to;
        Value = value;
        Height = height;
        Label = label;
        AxisLabel = axisLabel;
        Tooltip = tooltip;
    }

    /// <summary>The day the bar starts at.</summary>
    public DateOnly From { get; }

    /// <summary>The day the bar ends at.</summary>
    public DateOnly To { get; }

    /// <summary>The time that was heard in the time the bar covers.</summary>
    public TimeSpan Value { get; }

    /// <summary>The height of the bar, in pixels.</summary>
    public double Height { get; }

    /// <summary>The name of the time the bar covers, e.g. "11-09".</summary>
    public string Label { get; }

    /// <summary>
    /// The name of the time the bar covers, on the axis under the chart — the
    /// empty string for the bars that stand between two labels.
    /// </summary>
    public string AxisLabel { get; }

    /// <summary>The text that is shown when the bar is pointed at.</summary>
    public string Tooltip { get; }

    /// <summary>True when something was heard in the time the bar covers.</summary>
    public bool HasValue => Value > TimeSpan.Zero;
}

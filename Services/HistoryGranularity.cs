namespace tinypod.Services;

/// <summary>The size of one bar of the chart of the listening time.</summary>
public enum HistoryGranularity
{
    /// <summary>One bar per day, the last 30 days.</summary>
    Day,

    /// <summary>One bar per week, the last 27 weeks.</summary>
    Week,

    /// <summary>One bar per month, the last 36 months.</summary>
    Month,

    /// <summary>One bar per year, the last 12 years.</summary>
    Year,
}

using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>Formats a timestamp as a localised, relative description.</summary>
public static class RelativeTime
{
    public static string Describe(DateTimeOffset? when)
    {
        if (when is null)
        {
            return LocalizationService.Translate("L.Time.Unknown");
        }

        var delta = DateTimeOffset.Now - when.Value;

        if (delta < TimeSpan.Zero)
        {
            delta = TimeSpan.Zero;
        }

        if (delta < TimeSpan.FromHours(1))
        {
            return LocalizationService.Translate("L.Time.JustNow");
        }

        if (delta < TimeSpan.FromDays(1))
        {
            var hours = (int)delta.TotalHours;
            return hours == 1
                ? LocalizationService.Translate("L.Time.OneHourAgo")
                : LocalizationService.Format("L.Time.HoursAgo", hours);
        }

        if (delta < TimeSpan.FromDays(7))
        {
            var days = (int)delta.TotalDays;
            return days == 1
                ? LocalizationService.Translate("L.Time.OneDayAgo")
                : LocalizationService.Format("L.Time.DaysAgo", days);
        }

        if (delta < TimeSpan.FromDays(30))
        {
            var weeks = (int)delta.TotalDays / 7;
            return weeks == 1
                ? LocalizationService.Translate("L.Time.OneWeekAgo")
                : LocalizationService.Format("L.Time.WeeksAgo", weeks);
        }

        if (delta < TimeSpan.FromDays(365))
        {
            var months = (int)delta.TotalDays / 30;
            return months == 1
                ? LocalizationService.Translate("L.Time.OneMonthAgo")
                : LocalizationService.Format("L.Time.MonthsAgo", months);
        }

        return when.Value.ToLocalTime().ToString("yyyy-MM-dd");
    }
}

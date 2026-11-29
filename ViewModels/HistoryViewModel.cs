using System;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>
/// Drives the history page: the time that was listened to, what was transcribed
/// and translated, and the chart of the listening time.
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject
{
    /// <summary>The height of the tallest bar of the chart, in pixels.</summary>
    private const double ChartHeight = 170;

    /// <summary>The height of a bar that covers a time in which nothing was heard.</summary>
    private const double MinimumBarHeight = 2;

    /// <summary>
    /// The totals the scale of the chart can be drawn on, in minutes. The
    /// chart has four divisions, and every total is a multiple of four, so the
    /// three labels between the top and zero are round numbers as well.
    /// </summary>
    private static readonly double[] AxisTotals =
    {
        4, 8, 12, 20, 40, 60, 120, 240, 480, 960, 1920, 2880, 5760,
        11520, 23040, 46080, 92160, 184320, 368640, 737280,
    };

    private readonly HistoryService _history;
    private readonly SubscriptionService _service;
    private readonly TranscriptService _transcripts;
    private readonly DownloadedLibrary _library;

    /// <summary>
    /// The lengths of the files that carry no stored measurement — the files whose
    /// episode the app has forgotten, and the ones that were downloaded before the
    /// length was read. They are read from the file once and kept for the next
    /// refresh; the paths are the keys.
    /// </summary>
    private readonly ConcurrentDictionary<string, TimeSpan> _fileDurations = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public HistoryViewModel(
        HistoryService history,
        SubscriptionService service,
        TranscriptService transcripts,
        DownloadedLibrary library)
    {
        _history = history;
        _service = service;
        _transcripts = transcripts;
        _library = library;
    }

    /// <summary>The bars of the chart.</summary>
    public ObservableCollection<HistoryBarViewModel> Bars { get; } = new();

    /// <summary>How many bars the chart has.</summary>
    public int BarCount => Bars.Count;

    /// <summary>The size of one bar of the chart.</summary>
    [ObservableProperty]
    private HistoryGranularity _granularity = HistoryGranularity.Day;

    /// <summary>The time that was heard this week.</summary>
    public HistoryAmount WeekListening { get; private set; }

    /// <summary>The time that was heard this month.</summary>
    public HistoryAmount MonthListening { get; private set; }

    /// <summary>The time that was heard this year.</summary>
    public HistoryAmount YearListening { get; private set; }

    /// <summary>The time that was heard in all.</summary>
    public HistoryAmount TotalListening { get; private set; }

    /// <summary>How many episodes were transcribed.</summary>
    public HistoryAmount Transcribed { get; private set; }

    /// <summary>How many episodes were translated.</summary>
    public HistoryAmount Translated { get; private set; }

    /// <summary>How many episodes were downloaded.</summary>
    public HistoryAmount DownloadedCount { get; private set; }

    /// <summary>How long the downloaded episodes are.</summary>
    public HistoryAmount DownloadedDuration { get; private set; }

    /// <summary>How much room the downloaded episodes take.</summary>
    public HistoryAmount DownloadedSize { get; private set; }

    /// <summary>The time the chart covers, e.g. "10-11 ~ 11-09".</summary>
    public string RangeText { get; private set; } = string.Empty;

    /// <summary>The time that was heard in the time the chart covers.</summary>
    public string ChartTotalText { get; private set; } = string.Empty;

    /// <summary>True when something was heard in the time the chart covers.</summary>
    public bool HasChartData { get; private set; }

    /// <summary>The label of the top of the scale of the chart.</summary>
    public string AxisTopText { get; private set; } = string.Empty;

    /// <summary>The label of the line three quarters up the scale.</summary>
    public string AxisHighText { get; private set; } = string.Empty;

    /// <summary>The label of the line halfway up the scale.</summary>
    public string AxisMidText { get; private set; } = string.Empty;

    /// <summary>The label of the line a quarter up the scale.</summary>
    public string AxisLowText { get; private set; } = string.Empty;

    /// <summary>The label of the line the bars stand on.</summary>
    public string AxisZeroText { get; private set; } = string.Empty;

    // ------------------------------------------------------ the size of a bar

    /// <summary>True when the chart shows one bar per day.</summary>
    public bool IsDayView
    {
        get => Granularity == HistoryGranularity.Day;
        set
        {
            if (value)
            {
                Granularity = HistoryGranularity.Day;
            }
            else if (Granularity == HistoryGranularity.Day)
            {
                // The chip cannot be turned off: another one takes its place.
                OnPropertyChanged(nameof(IsDayView));
            }
        }
    }

    /// <summary>True when the chart shows one bar per week.</summary>
    public bool IsWeekView
    {
        get => Granularity == HistoryGranularity.Week;
        set
        {
            if (value)
            {
                Granularity = HistoryGranularity.Week;
            }
            else if (Granularity == HistoryGranularity.Week)
            {
                OnPropertyChanged(nameof(IsWeekView));
            }
        }
    }

    /// <summary>True when the chart shows one bar per month.</summary>
    public bool IsMonthView
    {
        get => Granularity == HistoryGranularity.Month;
        set
        {
            if (value)
            {
                Granularity = HistoryGranularity.Month;
            }
            else if (Granularity == HistoryGranularity.Month)
            {
                OnPropertyChanged(nameof(IsMonthView));
            }
        }
    }

    /// <summary>True when the chart shows one bar per year.</summary>
    public bool IsYearView
    {
        get => Granularity == HistoryGranularity.Year;
        set
        {
            if (value)
            {
                Granularity = HistoryGranularity.Year;
            }
            else if (Granularity == HistoryGranularity.Year)
            {
                OnPropertyChanged(nameof(IsYearView));
            }
        }
    }

    partial void OnGranularityChanged(HistoryGranularity value)
    {
        Rebuild();

        OnPropertyChanged(nameof(IsDayView));
        OnPropertyChanged(nameof(IsWeekView));
        OnPropertyChanged(nameof(IsMonthView));
        OnPropertyChanged(nameof(IsYearView));
    }

    // ------------------------------------------------------------- the numbers

    /// <summary>Reads the numbers of the page again.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await _service.EnsureLoadedAsync(ct);

        var today = HistoryService.Today();

        WeekListening = FormatDuration(_history.ListenedSince(HistoryService.StartOfWeek(today)));
        MonthListening = FormatDuration(_history.ListenedSince(new DateOnly(today.Year, today.Month, 1)));
        YearListening = FormatDuration(_history.ListenedSince(new DateOnly(today.Year, 1, 1)));
        TotalListening = FormatDuration(_history.ListenedSince(DateOnly.MinValue));

        var episodes = new List<PodcastEpisode>();

        foreach (var subscription in _service.Subscriptions)
        {
            episodes.AddRange(subscription.Episodes);
        }

        // The three numbers of the downloads are the audio files that are on the
        // disk, grouped by `DownloadedLibrary`: a podcast that was unsubscribed
        // keeps its audio in the download folder, and those files are downloaded
        // episodes just like the ones of a subscription. The flags in the store
        // are not the truth here — the files are.
        var downloaded = _library.Discover()
            .SelectMany(podcast => podcast.Episodes)
            .Where(EpisodeDownloadService.IsOnDisk)
            .ToList();

        // The transcripts are read from the disk, not from the flags of the
        // subscriptions: the file is the truth, and a flag can be out of step
        // with it — an older version did not store the flags, and a transcript
        // that was written again carries no translation.
        var (transcribed, translated) = await Task.Run(() => CountTranscripts(episodes), ct);

        Transcribed = FormatCount(transcribed);
        Translated = FormatCount(translated);
        DownloadedCount = FormatCount(downloaded.Count);

        var length = await Task.Run(() => TotalDuration(downloaded), ct);

        DownloadedDuration = FormatDuration(length);

        DownloadedSize = FormatSize(SizeOf(downloaded));

        NotifyNumbers();

        Rebuild();
    }

    /// <summary>
    /// How many episodes have a transcript, and how many of those are translated
    /// whole. The file next to the audio is the truth here — it is read, not the
    /// flag in the subscriptions, which can be out of step with it — and a
    /// transcript is still there after its audio was cleaned away.
    /// </summary>
    private (int Transcribed, int Translated) CountTranscripts(IEnumerable<PodcastEpisode> episodes)
    {
        var transcribed = 0;
        var translated = 0;

        foreach (var episode in episodes)
        {
            var state = _transcripts.Read(episode);

            if (!state.HasTranscript)
            {
                continue;
            }

            transcribed++;

            if (state.IsTranslated)
            {
                translated++;
            }
        }

        return (transcribed, translated);
    }

    /// <summary>
    /// How long the downloaded files play. The length that was measured when the
    /// file was downloaded is used first; a file that carries none — one whose
    /// episode the app has forgotten, or one downloaded before the length was
    /// read — is measured now, and the measurement is kept for the next refresh.
    /// The estimate of the feed is the last resort, for a file of a format the
    /// reader does not know.
    /// </summary>
    private TimeSpan TotalDuration(IEnumerable<PodcastEpisode> episodes)
    {
        var total = TimeSpan.Zero;

        foreach (var episode in episodes)
        {
            var stored = episode.MeasuredDuration ?? episode.LocalDuration;

            if (stored is { } known)
            {
                total += known;
                continue;
            }

            var path = episode.LocalPath;

            if (!_fileDurations.TryGetValue(path, out var measured))
            {
                measured = AudioDurationReader.ReadDuration(path) ??
                           episode.Duration ??
                           TimeSpan.Zero;

                if (measured > TimeSpan.Zero)
                {
                    _fileDurations[path] = measured;
                }
            }

            total += measured;
        }

        return total;
    }

    /// <summary>How much room the downloaded episodes take on the disk.</summary>
    private static long SizeOf(IEnumerable<PodcastEpisode> episodes)
    {
        var size = 0L;

        foreach (var episode in episodes)
        {
            if (episode.LocalPath.Length == 0)
            {
                continue;
            }

            try
            {
                var info = new FileInfo(episode.LocalPath);

                if (info.Exists)
                {
                    size += info.Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file that cannot be read takes no room that can be counted.
            }
        }

        return size;
    }

    /// <summary>Tells the view that the numbers of the page have changed.</summary>
    private void NotifyNumbers()
    {
        OnPropertyChanged(nameof(WeekListening));
        OnPropertyChanged(nameof(MonthListening));
        OnPropertyChanged(nameof(YearListening));
        OnPropertyChanged(nameof(TotalListening));
        OnPropertyChanged(nameof(Transcribed));
        OnPropertyChanged(nameof(Translated));
        OnPropertyChanged(nameof(DownloadedCount));
        OnPropertyChanged(nameof(DownloadedDuration));
        OnPropertyChanged(nameof(DownloadedSize));
    }

    // ---------------------------------------------------------------- the chart

    /// <summary>Builds the bars of the chart again.</summary>
    private void Rebuild()
    {
        var buckets = _history.Buckets(Granularity, DateTimeOffset.Now);
        var max = buckets.Count == 0 ? 0 : buckets.Max(b => b.Value.TotalSeconds);

        HasChartData = max > 0;

        // The bars are measured against a round total the tallest one fits
        // into, so the chart has headroom and the scale has labels that can be
        // read — a bar of the tallest time reaches the top only by accident.
        var totalMinutes = AxisTotal(max / 60.0);
        var totalSeconds = totalMinutes * 60;
        var labelInterval = AxisLabelInterval();

        Bars.Clear();

        for (var i = 0; i < buckets.Count; i++)
        {
            var bucket = buckets[i];
            var height = bucket.Value > TimeSpan.Zero
                ? Math.Max(MinimumBarHeight, bucket.Value.TotalSeconds / totalSeconds * ChartHeight)
                : 0;

            var label = Label(bucket);

            // Only every few bars carry a label under the chart, and the last
            // one always does: thirty dates side by side would run into each
            // other, and the newest day is the one that is looked for.
            var axisLabel = i % labelInterval == 0 || i == buckets.Count - 1 ? label : string.Empty;

            Bars.Add(new HistoryBarViewModel(
                bucket.From,
                bucket.To,
                bucket.Value,
                height,
                label,
                axisLabel,
                $"{label} · {FormatDuration(bucket.Value).Value} {FormatDuration(bucket.Value).Unit}"));
        }

        NotifyAxis(totalMinutes);

        if (buckets.Count > 0)
        {
            RangeText = $"{Label(buckets[0])} ~ {Label(buckets[^1])}";
            var total = TimeSpan.Zero;

            foreach (var bucket in buckets)
            {
                total += bucket.Value;
            }

            ChartTotalText = LocalizationService.Format(
                "L.History.ChartTotal",
                FormatDuration(total).Value,
                FormatDuration(total).Unit);
        }
        else
        {
            RangeText = string.Empty;
            ChartTotalText = string.Empty;
        }

        OnPropertyChanged(nameof(BarCount));
        OnPropertyChanged(nameof(RangeText));
        OnPropertyChanged(nameof(ChartTotalText));
    }

    /// <summary>Tells the view that the scale of the chart has changed.</summary>
    private void NotifyAxis(double totalMinutes)
    {
        AxisTopText = HasChartData ? AxisText(totalMinutes) : string.Empty;
        AxisHighText = HasChartData ? AxisText(totalMinutes * 0.75) : string.Empty;
        AxisMidText = HasChartData ? AxisText(totalMinutes * 0.5) : string.Empty;
        AxisLowText = HasChartData ? AxisText(totalMinutes * 0.25) : string.Empty;
        AxisZeroText = HasChartData ? "0" : string.Empty;

        OnPropertyChanged(nameof(HasChartData));
        OnPropertyChanged(nameof(AxisTopText));
        OnPropertyChanged(nameof(AxisHighText));
        OnPropertyChanged(nameof(AxisMidText));
        OnPropertyChanged(nameof(AxisLowText));
        OnPropertyChanged(nameof(AxisZeroText));
    }

    /// <summary>
    /// The total the scale of the chart is drawn on: the smallest round total
    /// that the tallest bar fits into. It is a multiple of four, because the
    /// chart divides it in four.
    /// </summary>
    private static double AxisTotal(double minutes)
    {
        if (minutes <= 0)
        {
            return AxisTotals[0];
        }

        foreach (var total in AxisTotals)
        {
            if (total >= minutes)
            {
                return total;
            }
        }

        // More than the list reaches: the chart goes by whole days from there.
        return Math.Ceiling(minutes / 1440) * 1440;
    }

    /// <summary>
    /// How many bars stand between two labels of the axis under the chart.
    /// Thirty dates side by side do not fit — the year view has room for all
    /// twelve, the day view for one in five.
    /// </summary>
    private int AxisLabelInterval() => Granularity switch
    {
        HistoryGranularity.Day => 5,
        HistoryGranularity.Week => 4,
        HistoryGranularity.Month => 6,
        HistoryGranularity.Year => 1,
        _ => 5,
    };

    /// <summary>A time of the scale as the chart shows it.</summary>
    private static string AxisText(double minutes)
    {
        var culture = CultureInfo.CurrentCulture;

        if (minutes >= 2880)
        {
            return $"{(minutes / 1440).ToString("0.#", culture)} {LocalizationService.Translate("L.Common.Days")}";
        }

        if (minutes >= 60)
        {
            return $"{(minutes / 60).ToString("0.#", culture)} {LocalizationService.Translate("L.Common.Hours")}";
        }

        return $"{minutes.ToString("0.#", culture)} {LocalizationService.Translate("L.Common.Minutes")}";
    }

    /// <summary>The name of the time a bar covers.</summary>
    private string Label(HistoryBucket bucket) => Granularity switch
    {
        HistoryGranularity.Day => bucket.From.ToString("MM-dd", CultureInfo.InvariantCulture),
        HistoryGranularity.Week => bucket.From.ToString("MM-dd", CultureInfo.InvariantCulture),
        HistoryGranularity.Month => bucket.From.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        HistoryGranularity.Year => bucket.From.ToString("yyyy", CultureInfo.InvariantCulture),
        _ => bucket.From.ToString("MM-dd", CultureInfo.InvariantCulture),
    };

    // ------------------------------------------------------------- the formats

    /// <summary>A time as the cards show it: the number and its unit.</summary>
    private static HistoryAmount FormatDuration(TimeSpan value)
    {
        if (value.TotalHours >= 1)
        {
            return new HistoryAmount(
                value.TotalHours.ToString("0.#", CultureInfo.CurrentCulture),
                LocalizationService.Translate("L.Common.Hours"));
        }

        return new HistoryAmount(
            value.TotalMinutes.ToString("0", CultureInfo.CurrentCulture),
            LocalizationService.Translate("L.Common.Minutes"));
    }

    /// <summary>A count as the cards show it.</summary>
    private static HistoryAmount FormatCount(int count) => new(
        count.ToString(CultureInfo.CurrentCulture),
        LocalizationService.Translate("L.Common.Episodes"));

    /// <summary>A size as the cards show it.</summary>
    private static HistoryAmount FormatSize(long bytes)
    {
        const double Megabyte = 1024 * 1024;
        const double Gigabyte = 1024 * 1024 * 1024;

        if (bytes >= Gigabyte)
        {
            return new HistoryAmount(
                (bytes / Gigabyte).ToString("0.0", CultureInfo.CurrentCulture),
                LocalizationService.Translate("L.Common.Gigabytes"));
        }

        if (bytes >= Megabyte)
        {
            return new HistoryAmount(
                (bytes / Megabyte).ToString("0.0", CultureInfo.CurrentCulture),
                LocalizationService.Translate("L.Common.Megabytes"));
        }

        return new HistoryAmount(
            (bytes / 1024).ToString("0", CultureInfo.CurrentCulture),
            LocalizationService.Translate("L.Common.Kilobytes"));
    }
}

/// <summary>A number with its unit, the way a card of the page shows it.</summary>
public readonly record struct HistoryAmount(string Value, string Unit);

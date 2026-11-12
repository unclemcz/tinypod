using System.IO;
using System.Text.Json;
using tinypod.Models;

namespace tinypod.Services;

/// <summary>
/// Keeps the record of what was listened to.
///
/// The records live in their own small file next to the subscriptions, so the
/// subscriptions file stays about the subscriptions. One record is one episode
/// and one day; the time that was heard is added up in it.
/// </summary>
public sealed class HistoryService
{
    private const string Folder = "tinypod";
    private const string FileName = "history.json";

    /// <summary>How many records are kept; the oldest ones fall off the end.</summary>
    private const int MaxRecords = 5000;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly List<PlaybackRecord> _records = new();

    public HistoryService()
    {
        Load();
    }

    /// <summary>The records that were made.</summary>
    public IReadOnlyList<PlaybackRecord> Records => _records;

    /// <summary>
    /// Adds the time that was heard to the record of the episode. The time is
    /// added to the record of today, so an episode that is listened to over
    /// several days has a record for each of them.
    /// </summary>
    public void Record(PodcastEpisode episode, string podcastTitle, string podcastId, TimeSpan listened)
    {
        if (listened <= TimeSpan.Zero)
        {
            return;
        }

        var day = Today();
        var record = _records.FirstOrDefault(r =>
            r.PodcastId == podcastId && r.EpisodeId == episode.Id && r.Day == day);

        if (record is null)
        {
            record = new PlaybackRecord
            {
                PodcastId = podcastId,
                PodcastTitle = podcastTitle,
                EpisodeId = episode.Id,
                EpisodeTitle = episode.Title,
                Day = day,
            };

            _records.Add(record);
        }
        else if (record.PodcastTitle.Length == 0)
        {
            record.PodcastTitle = podcastTitle;
        }

        record.Seconds += listened.TotalSeconds;

        Trim();
        Save();
    }

    /// <summary>The time that was heard since the day, in seconds.</summary>
    public TimeSpan ListenedSince(DateOnly from)
    {
        var seconds = 0.0;

        foreach (var record in _records)
        {
            if (record.Day >= from)
            {
                seconds += record.Seconds;
            }
        }

        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>
    /// The listening time of every bar of the chart, oldest first. The number of
    /// bars and the time they cover depend on the size of a bar.
    /// </summary>
    public IReadOnlyList<HistoryBucket> Buckets(HistoryGranularity granularity, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.Date);
        var start = FirstDay(granularity, today);

        var buckets = new List<HistoryBucket>(BucketCount(granularity));

        for (var i = 0; i < BucketCount(granularity); i++)
        {
            var from = Advance(start, granularity, i);
            var to = Advance(start, granularity, i + 1);
            var seconds = 0.0;

            foreach (var record in _records)
            {
                if (record.Day >= from && record.Day < to)
                {
                    seconds += record.Seconds;
                }
            }

            buckets.Add(new HistoryBucket(from, to, TimeSpan.FromSeconds(seconds)));
        }

        return buckets;
    }

    /// <summary>How many bars the chart has for that size of a bar.</summary>
    public static int BucketCount(HistoryGranularity granularity) => granularity switch
    {
        HistoryGranularity.Day => 30,
        HistoryGranularity.Week => 27,
        HistoryGranularity.Month => 36,
        HistoryGranularity.Year => 12,
        _ => 30,
    };

    /// <summary>The first day the chart reaches back to.</summary>
    public static DateOnly FirstDay(HistoryGranularity granularity, DateOnly today) => granularity switch
    {
        HistoryGranularity.Day => today.AddDays(-29),
        HistoryGranularity.Week => StartOfWeek(today).AddDays(-7 * 26),
        HistoryGranularity.Month => new DateOnly(today.Year, today.Month, 1).AddMonths(-35),
        HistoryGranularity.Year => new DateOnly(today.Year, 1, 1).AddYears(-11),
        _ => today.AddDays(-29),
    };

    /// <summary>The Monday of the week the day is in.</summary>
    public static DateOnly StartOfWeek(DateOnly day)
    {
        // The week starts on Monday: Sunday is the last day of the week before.
        var offset = ((int)day.DayOfWeek + 6) % 7;

        return day.AddDays(-offset);
    }

    /// <summary>The day a bar of that size starts at.</summary>
    private static DateOnly Advance(DateOnly start, HistoryGranularity granularity, int index) =>
        granularity switch
        {
            HistoryGranularity.Day => start.AddDays(index),
            HistoryGranularity.Week => start.AddDays(7 * index),
            HistoryGranularity.Month => start.AddMonths(index),
            HistoryGranularity.Year => start.AddYears(index),
            _ => start.AddDays(index),
        };

    /// <summary>Today, as the day of the calendar of the machine.</summary>
    public static DateOnly Today() => DateOnly.FromDateTime(DateTime.Now);

    /// <summary>The file the records are kept in.</summary>
    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Folder,
        FileName);

    /// <summary>Drops the oldest records when there are too many.</summary>
    private void Trim()
    {
        if (_records.Count <= MaxRecords)
        {
            return;
        }

        _records.RemoveRange(0, _records.Count - MaxRecords);
    }

    /// <summary>Reads the records from disk.</summary>
    private void Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return;
            }

            var json = File.ReadAllText(FilePath);
            var records = JsonSerializer.Deserialize<List<PlaybackRecord>>(json, Options);

            if (records is null)
            {
                return;
            }

            _records.AddRange(records.Where(r => r.EpisodeId.Length > 0));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A history that cannot be read is treated as one that is not there.
        }
    }

    /// <summary>Writes the records to disk.</summary>
    private void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(FilePath);

            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Written to a temporary file first, so a crash cannot leave a broken file.
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_records, Options));

            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember a record is no reason to complain about it.
        }
    }
}

/// <summary>One bar of the chart: the time it covers and what was heard in it.</summary>
public sealed record HistoryBucket(DateOnly From, DateOnly To, TimeSpan Value);

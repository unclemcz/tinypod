using System.Text.RegularExpressions;
using tinypod.Models;

namespace tinypod.Services;

/// <summary>
/// Reads the timeline out of the notes of an episode.
///
/// The timeline is a run of lines that begin with a time — "00:02:14 最近的新尝试" —
/// and the publisher does not say where it begins: there is no marker line that can
/// be relied on (the same podcast writes "时间轴：", "时间线：" and "你将会听到：" in
/// different episodes, sometimes with an emoji in front of it). So the notes are
/// scanned for the longest run of such lines, and a run of at least
/// <see cref="MinimumEntries"/> lines is the timeline.
///
/// The times are read the way <see cref="PodcastFeedClient.ParseDuration"/> reads
/// them: two parts are minutes and seconds, three parts are hours, minutes and
/// seconds. A publisher that writes "2:53" means two minutes and fifty-three
/// seconds, and one that writes "1:03:03" means an hour — the parts are not summed
/// up as seconds.
///
/// The minutes of an "MM:SS" time may run past 59: 机核兴趣频道 writes the whole
/// length of a long episode that way ("61:28", "112:16") instead of rolling it into
/// hours. Refusing those lines used to cut the timeline in half at the first one.
/// </summary>
public static class ChapterParser
{
    /// <summary>How many lines a run needs before it is taken for a timeline.</summary>
    public const int MinimumEntries = 2;

    /// <summary>
    /// A line that begins with a time: "00:02:14 标题" — the space between the
    /// time and the title may be missing. The first part has up to three digits,
    /// so "112:16" (minutes and seconds) is read as a time too.
    /// </summary>
    private static readonly Regex Timestamp =
        new(@"^(\d{1,3}:\d{2}(?::\d{2})?)\s*(.*)$", RegexOptions.Compiled);

    /// <summary>
    /// A line that only separates: "—————————半场分割线—————————". It does not
    /// end the run.
    /// </summary>
    private static readonly Regex Divider =
        new(@"[—–\-_~＝=]{3,}", RegexOptions.Compiled);

    /// <summary>
    /// The timeline of the notes, in the order of the time. Empty when the notes
    /// carry none.
    /// </summary>
    public static IReadOnlyList<PodcastChapter> Parse(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return Array.Empty<PodcastChapter>();
        }

        var run = new List<PodcastChapter>();
        var best = new List<PodcastChapter>();

        foreach (var raw in notes.Split('\n'))
        {
            var line = raw.Trim();

            // An empty line and a divider do not end the run: some episodes put a
            // blank line between the lines of their timeline, and one of them puts
            // a divider in the middle of it.
            if (line.Length == 0 || Divider.IsMatch(line))
            {
                continue;
            }

            if (TryRead(line, out var chapter))
            {
                run.Add(chapter);
                continue;
            }

            // Any other line ends the run.
            if (run.Count > best.Count)
            {
                best = new List<PodcastChapter>(run);
            }

            run.Clear();
        }

        if (run.Count > best.Count)
        {
            best = new List<PodcastChapter>(run);
        }

        // A line without a title says nothing, so it is not an entry of the
        // timeline — but it does not break the run either.
        var chapters = best
            .Where(c => c.Title.Length > 0)
            .OrderBy(c => c.Start)
            .ToList();

        // The publisher does not always write the times in order; sorting them
        // keeps the playback from stepping backwards.
        return chapters.Count >= MinimumEntries
            ? chapters
            : Array.Empty<PodcastChapter>();
    }

    /// <summary>Reads one line of the timeline.</summary>
    private static bool TryRead(string line, out PodcastChapter chapter)
    {
        chapter = null!;

        var match = Timestamp.Match(line);
        if (!match.Success)
        {
            return false;
        }

        var value = match.Groups[1].Value;
        if (!IsTime(value))
        {
            return false;
        }

        if (PodcastFeedClient.ParseDuration(value) is not { } start)
        {
            return false;
        }

        chapter = new PodcastChapter
        {
            Start = start,
            Title = match.Groups[2].Value.Trim(),
        };

        return true;
    }

    /// <summary>
    /// True when the parts of the time are in range. The seconds of a time are
    /// always below 60, and so are the minutes of an "HH:MM:SS" time — it keeps a
    /// line like "25:61" from being taken for a time. The minutes of an "MM:SS"
    /// time may run past 59, because some publishers write the whole length of an
    /// episode as minutes ("61:28" is an hour and a minute, not 61 seconds).
    /// </summary>
    private static bool IsTime(string value)
    {
        var parts = value.Split(':');

        return parts.Length switch
        {
            3 => int.Parse(parts[1]) < 60 && int.Parse(parts[2]) < 60,
            2 => int.Parse(parts[1]) < 60,
            _ => false,
        };
    }
}

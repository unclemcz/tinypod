using System.Text.Json;
using tinypod.Models;

namespace tinypod.Services;

/// <summary>
/// Keeps the transcript of an episode on disk.
///
/// The transcript lives next to the audio file — the same name with a .json extension —
/// so it is found again after a restart and the subscriptions file stays small.
/// </summary>
public sealed class TranscriptService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>The file the transcript of the episode is stored in.</summary>
    public string PathFor(PodcastEpisode episode)
    {
        var path = episode.LocalPath;
        return path.Length == 0 ? string.Empty : Path.ChangeExtension(path, ".json");
    }

    /// <summary>
    /// The file the summary of the episode is stored in: next to the transcript, with
    /// the name of the audio and a <c>.summary.json</c> extension.
    /// </summary>
    public string SummaryPathFor(PodcastEpisode episode)
    {
        var path = PathFor(episode);
        return path.Length == 0 ? string.Empty : Path.ChangeExtension(path, ".summary.json");
    }

    /// <summary>True when the episode has a transcript on disk.</summary>
    public bool Exists(PodcastEpisode episode)
    {
        var path = PathFor(episode);
        return path.Length > 0 && File.Exists(path);
    }

    /// <summary>
    /// What the transcript on the disk holds: the text, and the translation with it.
    ///
    /// The files are the truth: a transcript that was removed by hand is gone, even
    /// when the subscriptions still say that it is there.
    /// </summary>
    public TranscriptState Read(PodcastEpisode episode)
    {
        var segments = Load(episode);

        if (segments.Count == 0)
        {
            return new TranscriptState(false, false);
        }

        var translated = segments.All(s => !string.IsNullOrWhiteSpace(s.Translation));

        return new TranscriptState(true, translated);
    }

    /// <summary>Reads the transcript of the episode; empty when there is none.</summary>
    public IReadOnlyList<TranscriptSegment> Load(PodcastEpisode episode)
    {
        var path = PathFor(episode);
        if (path.Length == 0 || !File.Exists(path))
        {
            return Array.Empty<TranscriptSegment>();
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<List<TranscriptSegment>>(json, Options)
                   ?? new List<TranscriptSegment>();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A transcript that cannot be read is treated as one that is not there.
            return Array.Empty<TranscriptSegment>();
        }
    }

    /// <summary>Writes the transcript of the episode.</summary>
    public void Save(PodcastEpisode episode, IReadOnlyList<TranscriptSegment> segments)
    {
        var path = PathFor(episode);
        if (path.Length == 0)
        {
            return;
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Written to a temporary file first, so a crash cannot leave a broken file.
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(segments, Options));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>
    /// The summary that was written for the transcript, or an empty string when it
    /// was never written. It is kept next to the transcript, in a file of its own:
    /// the transcript is an array of segments, and a summary is one piece of text.
    /// </summary>
    public string ReadSummary(PodcastEpisode episode)
    {
        var path = SummaryPathFor(episode);
        if (path.Length == 0 || !File.Exists(path))
        {
            return string.Empty;
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<StoredSummary>(json, Options)?.Text ?? string.Empty;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A summary that cannot be read is treated as one that is not there.
            return string.Empty;
        }
    }

    /// <summary>Writes the summary of the episode.</summary>
    public void SaveSummary(PodcastEpisode episode, string summary)
    {
        var path = SummaryPathFor(episode);
        if (path.Length == 0)
        {
            return;
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Written to a temporary file first, so a crash cannot leave a broken file.
        var temporary = path + ".tmp";
        File.WriteAllText(
            temporary,
            JsonSerializer.Serialize(new StoredSummary { Text = summary }, Options));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Removes the summary of the episode, when there is one.</summary>
    public void DeleteSummary(PodcastEpisode episode)
    {
        var path = SummaryPathFor(episode);
        if (path.Length == 0 || !File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A summary that stays behind is not worth a complaint.
        }
    }

    /// <summary>Removes the transcript of the episode, and the summary that belongs to it.</summary>
    public bool Delete(PodcastEpisode episode)
    {
        var deleted = false;
        var path = PathFor(episode);

        if (path.Length > 0 && File.Exists(path))
        {
            try
            {
                File.Delete(path);
                deleted = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The file stays; the summary is still removed.
            }
        }

        DeleteSummary(episode);
        return deleted;
    }

    /// <summary>The summary as it is kept in its file.</summary>
    private sealed class StoredSummary
    {
        public string Text { get; set; } = string.Empty;
    }
}

/// <summary>What the transcript of an episode holds on the disk.</summary>
/// <param name="HasTranscript">True when there is a transcript with lines in it.</param>
/// <param name="IsTranslated">True when every line of it is translated.</param>
public sealed record TranscriptState(bool HasTranscript, bool IsTranslated);

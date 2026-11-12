using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using tinypod.Models;

namespace tinypod.Services;

/// <summary>What the app keeps on the disk.</summary>
public sealed record StorageUsage(
    long AudioBytes,
    int AudioFiles,
    long TranscriptBytes,
    int TranscriptFiles)
{
    /// <summary>The audio and the transcripts together.</summary>
    public long TotalBytes => AudioBytes + TranscriptBytes;
}

/// <summary>What a clean-up freed.</summary>
public sealed record StorageCleanResult(int DeletedFiles, long FreedBytes);

/// <summary>
/// Measures what the app has on the disk and cleans the downloaded audio away.
///
/// Only the audio is removed. The transcript of an episode lives in the file next to
/// the audio file, and it is the text the user wants to keep — the audio is only the
/// source the text was made from.
/// </summary>
public sealed class StorageService
{
    private readonly TranscriptService _transcripts;

    public StorageService(TranscriptService transcripts)
    {
        _transcripts = transcripts;
    }

    /// <summary>Measures what the episodes of the subscriptions take up.</summary>
    public StorageUsage Measure(IEnumerable<PodcastSubscription> subscriptions)
    {
        long audio = 0;
        long transcripts = 0;
        var audioFiles = 0;
        var transcriptFiles = 0;

        foreach (var episode in Episodes(subscriptions))
        {
            var path = episode.LocalPath;

            if (path.Length == 0)
            {
                continue;
            }

            // The audio of the episode.
            if (File.Exists(path))
            {
                audioFiles++;
                audio += Length(path);
            }

            // The transcript next to it, with the translation in it.
            var transcript = _transcripts.PathFor(episode);

            if (transcript.Length > 0 && File.Exists(transcript))
            {
                transcriptFiles++;
                transcripts += Length(transcript);
            }
        }

        return new StorageUsage(audio, audioFiles, transcripts, transcriptFiles);
    }

    /// <summary>
    /// Deletes the audio of the episodes that are on the disk. The transcript next to
    /// it is kept, and the episode keeps its path, so the text is still found.
    /// </summary>
    public StorageCleanResult CleanAudio(IEnumerable<PodcastSubscription> subscriptions)
    {
        var deleted = 0;
        var freed = 0L;

        foreach (var episode in Episodes(subscriptions))
        {
            var path = episode.LocalPath;

            if (path.Length == 0 || !File.Exists(path))
            {
                continue;
            }

            var size = Length(path);

            try
            {
                // Only the audio file: the transcript has the name of the same file
                // with a .json extension, and it is left alone.
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The file is in use, or the folder cannot be written to: the file
                // stays, and the clean-up does not count it.
                continue;
            }

            deleted++;
            freed += size;

            // The episode is not downloaded any more, but it keeps its path: the
            // transcript is found through it.
            episode.IsDownloaded = false;
        }

        return new StorageCleanResult(deleted, freed);
    }

    /// <summary>Every episode of every podcast.</summary>
    private static IEnumerable<PodcastEpisode> Episodes(IEnumerable<PodcastSubscription> subscriptions) =>
        subscriptions.SelectMany(subscription => subscription.Episodes);

    /// <summary>The length of a file; zero when it cannot be read.</summary>
    private static long Length(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}

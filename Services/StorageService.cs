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
/// One podcast with audio on the disk, and what that audio takes up.
///
/// The podcast is the one of <see cref="DownloadedPodcast"/>: a podcast that is
/// still subscribed, or the folder that stands for one that was unsubscribed.
/// </summary>
public sealed class StoragePodcast
{
    public StoragePodcast(DownloadedPodcast source, int audioFiles, long audioBytes)
    {
        Source = source;
        AudioFiles = audioFiles;
        AudioBytes = audioBytes;
    }

    /// <summary>The podcast as the library found it, with its episodes.</summary>
    public DownloadedPodcast Source { get; }

    /// <summary>The title of the podcast, or the name of its folder.</summary>
    public string Title => Source.Podcast.Title;

    /// <summary>False when the podcast was unsubscribed and only its files remain.</summary>
    public bool IsSubscribed => Source.IsSubscribed;

    /// <summary>The episodes of it — the ones the store knows and the files it forgot.</summary>
    public IReadOnlyList<PodcastEpisode> Episodes => Source.Episodes;

    /// <summary>How many audio files of the podcast are on the disk.</summary>
    public int AudioFiles { get; }

    /// <summary>How much room they take.</summary>
    public long AudioBytes { get; }
}

/// <summary>What is on the disk, and the podcasts the audio belongs to.</summary>
public sealed record StorageSnapshot(
    IReadOnlyList<StoragePodcast> Podcasts,
    StorageUsage Usage);

/// <summary>
/// Measures what the app has on the disk and cleans the downloaded audio away.
///
/// Only the audio is removed. The transcript of an episode lives in the file next to
/// the audio file, and it is the text the user wants to keep — the audio is only the
/// source the text was made from.
///
/// The files are the source, not the subscriptions: a podcast that was unsubscribed
/// still has its audio in the download folder, and it is measured and cleaned like
/// the ones that are still subscribed.
/// </summary>
public sealed class StorageService
{
    private readonly TranscriptService _transcripts;

    public StorageService(TranscriptService transcripts)
    {
        _transcripts = transcripts;
    }

    /// <summary>
    /// Measures what the podcasts of the library keep on the disk. The podcasts with
    /// audio are returned with their share of it; the transcripts are counted for
    /// every episode the library holds, whether its audio is still there or not.
    /// </summary>
    public StorageSnapshot Measure(IEnumerable<DownloadedPodcast> library)
    {
        var podcasts = new List<StoragePodcast>();

        long audioBytes = 0;
        long transcriptBytes = 0;
        var audioFiles = 0;
        var transcriptFiles = 0;

        foreach (var group in library)
        {
            long groupAudioBytes = 0;
            var groupAudioFiles = 0;

            foreach (var episode in group.Episodes)
            {
                var path = episode.LocalPath;

                if (path.Length == 0)
                {
                    continue;
                }

                // The audio of the episode.
                if (File.Exists(path))
                {
                    groupAudioFiles++;
                    groupAudioBytes += Length(path);
                }

                // The transcript next to it, with the translation in it.
                var transcript = _transcripts.PathFor(episode);

                if (transcript.Length > 0 && File.Exists(transcript))
                {
                    transcriptFiles++;
                    transcriptBytes += Length(transcript);
                }
            }

            // A podcast whose audio is gone has nothing to clean up; its transcript
            // is counted above all the same.
            if (groupAudioFiles == 0)
            {
                continue;
            }

            podcasts.Add(new StoragePodcast(group, groupAudioFiles, groupAudioBytes));

            audioFiles += groupAudioFiles;
            audioBytes += groupAudioBytes;
        }

        return new StorageSnapshot(
            podcasts,
            new StorageUsage(audioBytes, audioFiles, transcriptBytes, transcriptFiles));
    }

    /// <summary>
    /// Deletes the audio of the episodes of the picked podcasts. The transcript next
    /// to it is kept, and the episode keeps its path, so the text is still found.
    /// </summary>
    public StorageCleanResult CleanAudio(IEnumerable<StoragePodcast> podcasts)
    {
        var deleted = 0;
        var freed = 0L;

        foreach (var episode in podcasts.SelectMany(podcast => podcast.Episodes))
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

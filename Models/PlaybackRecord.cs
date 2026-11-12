namespace tinypod.Models;

/// <summary>
/// One episode that was listened to: the day it was listened to and how much of
/// it was heard.
///
/// The records are kept per day, so an episode that is listened to over several
/// days has a record for each of them.
/// </summary>
public sealed class PlaybackRecord
{
    /// <summary>The id of the podcast the episode belongs to.</summary>
    public string PodcastId { get; set; } = string.Empty;

    /// <summary>The name of the podcast.</summary>
    public string PodcastTitle { get; set; } = string.Empty;

    /// <summary>The id of the episode.</summary>
    public string EpisodeId { get; set; } = string.Empty;

    /// <summary>The name of the episode.</summary>
    public string EpisodeTitle { get; set; } = string.Empty;

    /// <summary>The day the episode was listened to.</summary>
    public DateOnly Day { get; set; }

    /// <summary>How much of the episode was heard, in seconds.</summary>
    public double Seconds { get; set; }
}

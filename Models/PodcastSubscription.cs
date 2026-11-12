namespace tinypod.Models;

/// <summary>
/// A podcast the user subscribes to. <see cref="Category"/> is a free-form label;
/// an empty value means "uncategorised".
/// </summary>
public sealed class PodcastSubscription
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Display title, taken from the feed and editable by the user.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// True when the user has renamed the podcast. A refresh then keeps the user's title
    /// instead of replacing it with the one from the feed.
    /// </summary>
    public bool HasCustomTitle { get; set; }

    public string FeedUrl { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;

    public string ImageUrl { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    /// <summary>Publication date of the most recent episode in the feed.</summary>
    public DateTimeOffset? LatestEpisodeAt { get; set; }

    /// <summary>When the feed was last fetched successfully.</summary>
    public DateTimeOffset? LastRefreshedAt { get; set; }

    /// <summary>Number of episodes the feed advertises.</summary>
    public int EpisodeCount { get; set; }

    public int DownloadedCount { get; set; }

    public int TranscribedCount { get; set; }

    /// <summary>Message from the last failed refresh; null when the feed is healthy.</summary>
    public string? LastError { get; set; }

    public List<PodcastEpisode> Episodes { get; set; } = new();
}

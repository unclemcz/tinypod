namespace tinypod.Models;

/// <summary>
/// A podcast returned by the iTunes search API. It carries everything needed to
/// subscribe: the display title, the author and — most importantly — the RSS address
/// the feed lives at.
/// </summary>
public sealed class PodcastSearchResult
{
    /// <summary>The iTunes collection id, e.g. 1592646595.</summary>
    public long CollectionId { get; set; }

    /// <summary>The podcast's display name.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>The author or network behind the podcast.</summary>
    public string Author { get; set; } = string.Empty;

    /// <summary>The RSS address of the feed.</summary>
    public string FeedUrl { get; set; } = string.Empty;

    /// <summary>Cover art served by the iTunes artwork service.</summary>
    public string? ArtworkUrl { get; set; }

    /// <summary>The storefront the podcast was found in, e.g. "CHN".</summary>
    public string? Country { get; set; }

    /// <summary>The main genre, e.g. "Comedy".</summary>
    public string? Genre { get; set; }

    /// <summary>Number of episodes the podcast has published.</summary>
    public int EpisodeCount { get; set; }

    /// <summary>The podcast's page on the Apple Podcasts store.</summary>
    public string? ViewUrl { get; set; }
}

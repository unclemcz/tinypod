using tinypod.Models;

namespace tinypod.Services;

/// <summary>
/// Owns the user's subscription list: loading and saving it, adding and removing
/// subscriptions, and refreshing feeds over the network.
/// </summary>
public sealed class SubscriptionService
{
    private readonly ISubscriptionStore _store;
    private readonly PodcastFeedClient _client;
    private readonly ShownoteService _shownotes;
    private readonly List<PodcastSubscription> _subscriptions = new();

    public SubscriptionService(ISubscriptionStore store, PodcastFeedClient client, ShownoteService shownotes)
    {
        _store = store;
        _client = client;
        _shownotes = shownotes;
    }

    /// <summary>Feeds a brand-new installation starts with.</summary>
    private static readonly (string Url, string Category)[] SeedFeeds =
    {
        ("https://feeds.megaphone.fm/darknetdiaries", "technology"),
        ("https://rss.art19.com/apology-line", "culture"),
        ("https://feeds.npr.org/500005/podcast.xml", "news"),
    };

    public IReadOnlyList<PodcastSubscription> Subscriptions => _subscriptions;

    private bool _loaded;

    /// <summary>
    /// Loads the stored subscriptions once. Safe to call repeatedly — the second and
    /// later calls return immediately.
    /// </summary>
    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        if (_loaded)
        {
            return;
        }

        await LoadAsync(ct);
        _loaded = true;
    }

    /// <summary>Loads the stored subscriptions, seeding a fresh installation.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        _subscriptions.Clear();
        _subscriptions.AddRange(await _store.LoadAsync(ct));

        // The notes of the episodes are kept in a file of their own: they are put
        // into the episodes that were read.
        ApplyShownotes();

        if (_subscriptions.Count == 0)
        {
            foreach (var (url, category) in SeedFeeds)
            {
                var subscription = new PodcastSubscription
                {
                    Title = url,
                    FeedUrl = url,
                    Category = category,
                };

                await RefreshAsync(subscription, ct);
                _subscriptions.Add(subscription);
            }

            await SaveAsync(ct);
        }
    }

    /// <summary>Puts the notes of the episodes into the episodes they belong to.</summary>
    private void ApplyShownotes()
    {
        foreach (var subscription in _subscriptions)
        {
            foreach (var episode in subscription.Episodes)
            {
                var note = _shownotes.Get(subscription.Id, episode.Id);
                episode.Shownote = note?.Text ?? string.Empty;
                episode.ShownoteHtml = note?.Html ?? string.Empty;
            }
        }
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        // A copy of the list: the store writes it while the work goes on — the
        // batch page writes the store from several episodes at once — and the
        // list must not change under it.
        var copy = _subscriptions.ToList();

        await _store.SaveAsync(copy, ct);
    }

    /// <summary>True when a feed address is already subscribed to.</summary>
    public bool IsSubscribed(string feedUrl) =>
        _subscriptions.Any(s => string.Equals(s.FeedUrl, feedUrl.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Adds a subscription for a podcast found through the iTunes search. The title from
    /// the search result is kept, so a later refresh does not replace the name the user
    /// picked with the one from the feed. The category is the podcast's own genre
    /// unless the caller names one. Throws when the feed cannot be read.
    /// </summary>
    public async Task<PodcastSubscription> AddAsync(
        PodcastSearchResult result,
        string? category = null,
        CancellationToken ct = default)
    {
        var url = result.FeedUrl.Trim();
        if (url.Length == 0)
        {
            throw new FeedException("The search result has no feed address.");
        }

        if (IsSubscribed(url))
        {
            throw new FeedException("That feed is already subscribed to.");
        }

        var subscription = new PodcastSubscription
        {
            Title = result.Title,
            HasCustomTitle = true,
            FeedUrl = url,
            Category = (string.IsNullOrWhiteSpace(category) ? result.Genre : category)?.Trim() ?? string.Empty,
            ImageUrl = result.ArtworkUrl ?? string.Empty,
        };

        await RefreshAsync(subscription, ct);

        if (subscription.LastError is not null)
        {
            throw new FeedException(subscription.LastError);
        }

        _subscriptions.Add(subscription);
        await SaveAsync(ct);
        return subscription;
    }

    /// <summary>
    /// Re-reads a feed and updates the subscription in place. Failures are recorded on the
    /// subscription rather than thrown, so one broken feed cannot abort a batch refresh.
    /// </summary>
    public async Task RefreshAsync(PodcastSubscription subscription, CancellationToken ct = default)
    {
        try
        {
            var feed = await _client.FetchAsync(subscription.FeedUrl, ct);

            if (!subscription.HasCustomTitle)
            {
                subscription.Title = string.IsNullOrWhiteSpace(feed.Title)
                    ? subscription.Title
                    : feed.Title;
            }
            subscription.Description = feed.Description;
            subscription.ImageUrl = feed.ImageUrl ?? subscription.ImageUrl;
            subscription.LastError = null;
            subscription.LastRefreshedAt = DateTimeOffset.Now;

            var previous = new Dictionary<string, PodcastEpisode>(StringComparer.Ordinal);
            foreach (var episode in subscription.Episodes)
            {
                // Feeds do repeat episode ids; keep the first one instead of failing.
                previous.TryAdd(episode.Id, episode);
            }
            subscription.Episodes = feed.Episodes
                .Select(episode => new PodcastEpisode
                {
                    Id = episode.Id,
                    Title = episode.Title,
                    PublishedAt = episode.PublishedAt,
                    Duration = episode.Duration,
                    AudioUrl = episode.AudioUrl,
                    SizeBytes = episode.SizeBytes,
                    ImageUrl = episode.ImageUrl,
                    // Keep local state for episodes we already know about.
                    IsDownloaded = previous.TryGetValue(episode.Id, out var known) && known.IsDownloaded,
                    LocalPath = previous.TryGetValue(episode.Id, out known) ? known.LocalPath : string.Empty,
                    MeasuredDuration = previous.TryGetValue(episode.Id, out known) ? known.MeasuredDuration : null,
                    IsTranscribed = previous.TryGetValue(episode.Id, out known) && known.IsTranscribed,
                    IsTranslated = previous.TryGetValue(episode.Id, out known) && known.IsTranslated,
                    // The notes of the episode: the feed knows them, with the markup
                    // the transcript page shows and the text the tooltip uses.
                    Shownote = ShownoteService.Readable(episode.Shownote),
                    ShownoteHtml = episode.Shownote?.Trim() ?? string.Empty,
                })
                .Where(e => !string.IsNullOrEmpty(e.Id))
                .ToList();

            // The notes are kept in a file of their own, and the ones of the episodes
            // that are gone are forgotten with them.
            _shownotes.Set(
                subscription.Id,
                feed.Episodes.Select(e => (e.Id, e.Shownote)).ToList());

            _shownotes.Save();

            subscription.EpisodeCount = subscription.Episodes.Count;
            subscription.DownloadedCount = subscription.Episodes.Count(e => e.IsDownloaded);
            subscription.TranscribedCount = subscription.Episodes.Count(e => e.IsTranscribed);
            subscription.LatestEpisodeAt = subscription.Episodes
                .Where(e => e.PublishedAt is not null)
                .Select(e => e.PublishedAt!.Value)
                .DefaultIfEmpty()
                .Max();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            subscription.LastError = ex.Message;
        }
    }

    /// <summary>Applies edits made by the user to a subscription.</summary>
    public async Task UpdateAsync(
        PodcastSubscription subscription,
        string title,
        string category,
        string feedUrl,
        CancellationToken ct = default)
    {
        var url = feedUrl.Trim();
        if (!string.Equals(url, subscription.FeedUrl, StringComparison.OrdinalIgnoreCase))
        {
            // A different address means a different feed: clear the cached episodes.
            subscription.Episodes.Clear();
            subscription.EpisodeCount = 0;
            subscription.DownloadedCount = 0;
            subscription.TranscribedCount = 0;
            subscription.LatestEpisodeAt = null;
            subscription.FeedUrl = url;
        }

        var newTitle = title.Trim();
        if (!string.Equals(newTitle, subscription.Title, StringComparison.Ordinal))
        {
            subscription.HasCustomTitle = true;
        }

        subscription.Title = newTitle;
        subscription.Category = category.Trim();

        await RefreshAsync(subscription, ct);
        await SaveAsync(ct);
    }

    public async Task RemoveAsync(PodcastSubscription subscription, CancellationToken ct = default)
    {
        _subscriptions.Remove(subscription);

        // The notes of the podcast are not of use any more.
        _shownotes.Remove(subscription.Id);
        _shownotes.Save();

        await SaveAsync(ct);
    }

    /// <summary>Every category currently in use, sorted alphabetically.</summary>
    public IReadOnlyList<string> Categories => _subscriptions
        .Select(s => s.Category)
        .Where(c => !string.IsNullOrWhiteSpace(c))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
        .ToList();
}

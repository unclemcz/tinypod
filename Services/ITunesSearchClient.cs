using System.Text.Json;
using tinypod.Models;

namespace tinypod.Services;

/// <summary>
/// Searches the iTunes Search API for podcasts.
///
/// The API is documented at https://performance-partners.apple.com/search-api and
/// answers with a JSON envelope holding <c>resultCount</c> and a <c>results</c> array.
/// For <c>media=podcast&amp;entity=podcast</c> each entry describes one podcast and
/// — when the podcast has a feed — carries its <c>feedUrl</c>.
/// </summary>
public sealed class ITunesSearchClient
{
    private const string SearchEndpoint = "https://itunes.apple.com/search";

    /// <summary>Number of podcasts one search returns.</summary>
    private const int ResultLimit = 10;

    private readonly HttpClient _http;

    public ITunesSearchClient(HttpClient? http = null)
    {
        _http = http ?? HttpClientProvider.Create(TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// Searches for podcasts matching <paramref name="term"/>. Results without a feed
    /// address are dropped, because they cannot be subscribed to.
    /// </summary>
    public async Task<IReadOnlyList<PodcastSearchResult>> SearchAsync(
        string term,
        CancellationToken ct = default)
    {
        var query = term.Trim();
        if (query.Length == 0)
        {
            return Array.Empty<PodcastSearchResult>();
        }

        var url = $"{SearchEndpoint}?term={Uri.EscapeDataString(query)}" +
                  $"&media=podcast&entity=podcast&limit={ResultLimit}";

        using var response = await _http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new SearchException(
                $"The search server returned {(int)response.StatusCode} {response.ReasonPhrase}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        if (!document.RootElement.TryGetProperty("results", out var results) ||
            results.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<PodcastSearchResult>();
        }

        var list = new List<PodcastSearchResult>();
        foreach (var item in results.EnumerateArray())
        {
            var result = Parse(item);
            if (result is not null && result.FeedUrl.Length > 0)
            {
                list.Add(result);
            }
        }

        return list;
    }

    /// <summary>Reads one entry of the <c>results</c> array.</summary>
    private static PodcastSearchResult? Parse(JsonElement item)
    {
        var title = Text(item, "collectionName") ?? Text(item, "trackName");
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        return new PodcastSearchResult
        {
            CollectionId = LongNumber(item, "collectionId") ?? LongNumber(item, "trackId") ?? 0,
            Title = title,
            Author = Text(item, "artistName") ?? Text(item, "collectionArtistName") ?? string.Empty,
            FeedUrl = Text(item, "feedUrl") ?? string.Empty,
            ArtworkUrl = Text(item, "artworkUrl100") ?? Text(item, "artworkUrl60"),
            Country = Text(item, "country"),
            Genre = Text(item, "primaryGenreName"),
            EpisodeCount = (int)(Number(item, "trackCount") ?? 0),
            ViewUrl = Text(item, "collectionViewUrl") ?? Text(item, "trackViewUrl"),
        };
    }

    /// <summary>Reads a string property, or null when it is missing or not a string.</summary>
    private static string? Text(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>Reads a numeric property, or null when it is missing or not a number.</summary>
    private static double? Number(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.String when double.TryParse(value.GetString(), out var parsed) => parsed,
            _ => null,
        };
    }

    /// <summary>Reads an integral property, or null when it is missing or not a number.</summary>
    private static long? LongNumber(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetInt64(out var parsed) ? parsed : null,
            JsonValueKind.String when long.TryParse(value.GetString(), out var parsed) => parsed,
            _ => null,
        };
    }
}

/// <summary>Raised when the iTunes search cannot be reached or answers with an error.</summary>
public sealed class SearchException : Exception
{
    public SearchException(string message) : base(message)
    {
    }

    public SearchException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

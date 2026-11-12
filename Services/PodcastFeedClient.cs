using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace tinypod.Services;

/// <summary>An episode as read from a feed, before it is stored.</summary>
public sealed record FeedEpisode(
    string Id,
    string Title,
    DateTimeOffset? PublishedAt,
    TimeSpan? Duration,
    string AudioUrl,
    long SizeBytes,
    string? ImageUrl,
    string Shownote);

/// <summary>Everything the client could read out of a feed.</summary>
public sealed record FeedInfo(
    string Title,
    string Description,
    string? ImageUrl,
    IReadOnlyList<FeedEpisode> Episodes);

/// <summary>
/// Fetches and parses podcast feeds (RSS 2.0 and Atom).
///
/// Feeds are parsed with a streaming <see cref="XmlReader"/>: podcast feeds routinely run
/// to tens of megabytes, and loading one into an <see cref="XDocument"/> would use several
/// times that in memory. Only one &lt;item&gt; is materialised at a time.
/// </summary>
public sealed class PodcastFeedClient
{
    private readonly HttpClient _http;

    /// <summary>Upper bound for reading one feed — download and parse together.</summary>
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(120);

    public PodcastFeedClient(HttpClient? http = null)
    {
        _http = http ?? HttpClientProvider.Create(TimeSpan.FromSeconds(120));
    }

    /// <summary>Fetches a feed and parses it. Throws on network or parse failures.</summary>
    public async Task<FeedInfo> FetchAsync(string feedUrl, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(feedUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new FeedException("The address must be a http(s) URL.");
        }

        // The body is streamed, so the client's own timeout no longer covers it: bound
        // the whole operation — download and parse — with a token of our own.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(FetchTimeout);

        try
        {
            using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, budget.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new FeedException($"The server returned {(int)response.StatusCode} {response.ReasonPhrase}.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(budget.Token);

            // Parsing a feed of tens of megabytes takes seconds. Doing that on the UI
            // thread freezes the window, so the parse runs on the thread pool instead.
            return await Task.Run(
                () => Parse(XmlReader.Create(stream, ReaderSettings()), budget.Token),
                budget.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FeedException("The feed took too long to load.");
        }
    }

    /// <summary>Parses a feed document held in memory.</summary>
    public static FeedInfo Parse(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), ReaderSettings());
        return Parse(reader);
    }

    private static XmlReaderSettings ReaderSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        IgnoreWhitespace = true,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CloseInput = false,
    };

    private static FeedInfo Parse(XmlReader reader, CancellationToken ct = default)
    {
        // MoveToContent skips the XML declaration, whitespace and comments.
        reader.MoveToContent();
        if (reader.NodeType != XmlNodeType.Element)
        {
            throw new FeedException("The feed is empty.");
        }

        return reader.LocalName switch
        {
            "rss" or "RDF" => ParseRss(reader, ct),
            "feed" => ParseAtom(reader, ct),
            _ => throw new FeedException($"Unsupported feed format '{reader.LocalName}'."),
        };
    }

    private static FeedInfo ParseRss(XmlReader reader, CancellationToken ct)
    {
        string? title = null;
        string? description = null;
        string? imageUrl = null;
        var episodes = new List<FeedEpisode>();

        // Step into <channel>.
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "channel")
            {
                break;
            }
        }

        if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "channel")
        {
            throw new FeedException("The RSS feed has no <channel> element.");
        }

        // Step into the channel's content.
        reader.Read();

        // Note: XNode.ReadFrom and XmlReader.Skip both advance the reader past the current
        // element, so the loop must not read again after calling them — doing so would skip
        // the element that follows. Every branch therefore has to move the reader on, even
        // when it has nothing left to record: a feed that carries both <title> and
        // <itunes:title> would otherwise be read over and over, and never finish.
        while (!reader.EOF)
        {
            ct.ThrowIfCancellationRequested();

            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.LocalName)
                {
                    case "item":
                    {
                        var item = (XElement)XNode.ReadFrom(reader);
                        var episode = ParseRssItem(item);
                        if (episode is not null)
                        {
                            episodes.Add(episode);
                        }
                        continue;
                    }

                    case "title":
                    {
                        var text = TextOf(reader);
                        title ??= text;
                        continue;
                    }

                    case "description":
                    {
                        var text = TextOf(reader);
                        description ??= text;
                        continue;
                    }

                    case "image":
                    {
                        // Either <image><url>…</url></image> or <itunes:image href="…"/>.
                        var image = (XElement)XNode.ReadFrom(reader);
                        imageUrl ??= image.Attribute("href")?.Value.Trim()
                                  ?? image.Elements()
                                         .FirstOrDefault(e => e.Name.LocalName == "url")?.Value.Trim();
                        continue;
                    }

                    default:
                        reader.Skip();
                        continue;
                }
            }

            if (!reader.Read())
            {
                break;
            }
        }

        return new FeedInfo(
            Title: title ?? string.Empty,
            Description: description ?? string.Empty,
            ImageUrl: string.IsNullOrWhiteSpace(imageUrl) ? null : imageUrl,
            Episodes: episodes);
    }

    private static FeedEpisode? ParseRssItem(XElement item)
    {
        var enclosure = item.Elements().FirstOrDefault(e => e.Name.LocalName == "enclosure");
        var audioUrl = enclosure?.Attribute("url")?.Value.Trim() ?? string.Empty;

        var id = Element(item, "guid")?.Value.Trim();
        if (string.IsNullOrEmpty(id))
        {
            id = audioUrl;
        }

        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        var published = ParseDate(Element(item, "pubDate")?.Value.Trim())
                       ?? ParseDate(Element(item, "dc:date")?.Value.Trim());

        return new FeedEpisode(
            Id: id,
            Title: Element(item, "title")?.Value.Trim() ?? string.Empty,
            PublishedAt: published,
            Duration: ParseDuration(Element(item, "itunes:duration")?.Value.Trim()),
            AudioUrl: audioUrl,
            SizeBytes: ParseLong(enclosure?.Attribute("length")?.Value),
            ImageUrl: Element(item, "itunes:image")?.Attribute("href")?.Value.Trim(),
            Shownote: ShownoteOf(item));
    }

    /// <summary>
    /// The notes of an episode: what the feed says about it.
    ///
    /// The description is the shownote itself; the summary of iTunes is the short
    /// version of it, and the encoded content is the full page of the episode.
    /// </summary>
    private static string ShownoteOf(XElement item) =>
        Element(item, "description")?.Value
        ?? Element(item, "itunes:summary")?.Value
        ?? Element(item, "content:encoded")?.Value
        ?? string.Empty;

    private static FeedInfo ParseAtom(XmlReader reader, CancellationToken ct)
    {
        string? title = null;
        string? description = null;
        string? imageUrl = null;
        var episodes = new List<FeedEpisode>();

        // Step into the feed's content.
        reader.Read();

        // As in the RSS reader, every branch has to move the reader on, even when it has
        // nothing left to record — otherwise a feed with both <subtitle> and <summary>
        // would be read forever.
        while (!reader.EOF)
        {
            ct.ThrowIfCancellationRequested();

            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.LocalName)
                {
                    case "entry":
                    {
                        var entry = (XElement)XNode.ReadFrom(reader);
                        var episode = ParseAtomEntry(entry);
                        if (episode is not null)
                        {
                            episodes.Add(episode);
                        }
                        continue;
                    }

                    case "title":
                    {
                        var text = TextOf(reader);
                        title ??= text;
                        continue;
                    }

                    case "subtitle":
                    case "summary":
                    {
                        var text = TextOf(reader);
                        description ??= text;
                        continue;
                    }

                    case "icon":
                    case "logo":
                    {
                        // <icon>https://…</icon> holds the address as text, some feeds
                        // use an href attribute instead.
                        var image = (XElement)XNode.ReadFrom(reader);
                        imageUrl ??= image.Attribute("href")?.Value.Trim()
                                  ?? NullIfEmpty(image.Value.Trim());
                        continue;
                    }

                    default:
                        reader.Skip();
                        continue;
                }
            }

            if (!reader.Read())
            {
                break;
            }
        }

        return new FeedInfo(
            Title: title ?? string.Empty,
            Description: description ?? string.Empty,
            ImageUrl: string.IsNullOrWhiteSpace(imageUrl) ? null : imageUrl,
            Episodes: episodes);
    }

    private static FeedEpisode? ParseAtomEntry(XElement entry)
    {
        var link = entry.Elements().FirstOrDefault(e =>
                       e.Name.LocalName == "link" &&
                       string.Equals(e.Attribute("rel")?.Value, "enclosure", StringComparison.OrdinalIgnoreCase))
                   ?? entry.Elements().FirstOrDefault(e =>
                       e.Name.LocalName == "link" && e.Attribute("rel") is null);

        var id = Element(entry, "id")?.Value.Trim();
        if (string.IsNullOrEmpty(id))
        {
            id = link?.Attribute("href")?.Value.Trim();
        }

        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        var published = ParseDate(Element(entry, "published")?.Value.Trim())
                       ?? ParseDate(Element(entry, "updated")?.Value.Trim());

        return new FeedEpisode(
            Id: id,
            Title: Element(entry, "title")?.Value.Trim() ?? string.Empty,
            PublishedAt: published,
            Duration: null,
            AudioUrl: link?.Attribute("href")?.Value.Trim() ?? string.Empty,
            SizeBytes: ParseLong(link?.Attribute("length")?.Value),
            ImageUrl: null,
            Shownote: Element(entry, "summary")?.Value
                      ?? Element(entry, "content")?.Value
                      ?? string.Empty);
    }

    /// <summary>Reads the current element as a subtree and returns its text.</summary>
    private static string TextOf(XmlReader reader)
    {
        var element = (XElement)XNode.ReadFrom(reader);
        return element.Value.Trim();
    }

    /// <summary>Returns null for an empty string, so that "not found" stays null.</summary>
    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    /// <summary>
    /// Finds a child element by name. Namespace-prefixed names (itunes:duration) are matched
    /// on the prefix — passing such a name to LINQ to XML directly throws, because it tries
    /// to resolve the prefix as an XML name.
    /// </summary>
    private static XElement? Element(XElement parent, string name)
    {
        var parts = name.Split(':');
        var localName = parts[^1];
        var prefix = parts.Length > 1 ? parts[0] : null;

        var candidates = parent.Elements()
            .Where(e => e.Name.LocalName == localName)
            .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        if (prefix is null)
        {
            // Prefer an element that is in no namespace over a prefixed one of the same name.
            return candidates.FirstOrDefault(e => e.Name.NamespaceName.Length == 0) ?? candidates[0];
        }

        return candidates.FirstOrDefault(e =>
                   string.Equals(e.GetPrefixOfNamespace(e.Name.Namespace), prefix, StringComparison.OrdinalIgnoreCase))
               ?? candidates[0];
    }

    private static DateTimeOffset? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            return parsed;
        }

        // RFC 822 dates, e.g. "Tue, 20 Oct 2026 07:00:00 -0000".
        return DateTimeOffset.TryParseExact(
            value,
            "ddd, dd MMM yyyy HH:mm:ss zzz",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out parsed)
            ? parsed
            : null;
    }

    /// <summary>Parses an iTunes duration: "HH:MM:SS", "MM:SS" or a plain number of seconds.</summary>
    public static TimeSpan? ParseDuration(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        value = value.Trim();

        if (value.Contains(':'))
        {
            var parts = value.Split(':');
            if (parts.Length is not (2 or 3) ||
                !parts.All(p => int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)))
            {
                return null;
            }

            var numbers = parts
                .Select(p => int.Parse(p, CultureInfo.InvariantCulture))
                .ToArray();

            // "HH:MM:SS" and "MM:SS" — the parts are hours, minutes and seconds, in that
            // order. Adding them up as seconds would turn "00:49:59" into 1:48.
            return numbers.Length == 3
                ? new TimeSpan(numbers[0], numbers[1], numbers[2])
                : new TimeSpan(0, numbers[0], numbers[1]);
        }

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            ? TimeSpan.FromSeconds(seconds)
            : null;
    }

    private static long ParseLong(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
}

/// <summary>Raised when a feed cannot be fetched or parsed.</summary>
public sealed class FeedException : Exception
{
    public FeedException(string message) : base(message)
    {
    }

    public FeedException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

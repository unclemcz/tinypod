using System.Text.Json;
using System.Text.Json.Serialization;

namespace tinypod.Services;

/// <summary>
/// Keeps the notes of the episodes: the details a feed carries with them.
///
/// The notes live in a file of their own next to the subscriptions. There is one
/// for every episode of every podcast, and the subscriptions are written every
/// time a download finishes — that file has to stay small.
///
/// The notes are kept whole, because the timeline of an episode is in them and it
/// lies past the part that fits into a tooltip. The places that show the notes cut
/// them off themselves — see <see cref="Truncate"/>. The markup of the feed is kept
/// as well, so the transcript page can show the notes with their formatting
/// (bold, links, the items of a list) instead of plain text.
///
/// The file is written the way the subscriptions are: into a temporary file
/// first, then moved into place, so a crash cannot truncate it.
/// </summary>
public sealed class ShownoteService
{
    /// <summary>The most characters the notes of an episode are shown at.</summary>
    public const int MaxLength = 600;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        Converters = { new ShownoteEntryConverter() },
    };

    private readonly string _path;

    /// <summary>The notes of the episodes, by the podcast and then the episode.</summary>
    private readonly Dictionary<string, Dictionary<string, ShownoteEntry>> _notes =
        new(StringComparer.Ordinal);

    public ShownoteService(string? path = null)
    {
        _path = path ?? DefaultPath();
    }

    /// <summary>%APPDATA%\tinypod\shownotes.json on Windows, ~/.config/tinypod/shownotes.json on Linux.</summary>
    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "tinypod",
        "shownotes.json");

    /// <summary>Reads the file. Does nothing when it is not there.</summary>
    public void Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return;
            }

            var json = File.ReadAllText(_path);
            var notes = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, ShownoteEntry>>>(
                json, Options);

            if (notes is null)
            {
                return;
            }

            _notes.Clear();

            foreach (var (podcast, episodes) in notes)
            {
                _notes[podcast] = episodes;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A missing or unreadable file must not stop the app from starting.
        }
    }

    /// <summary>The notes of an episode, or null when it has none.</summary>
    public ShownoteEntry? Get(string podcastId, string episodeId)
    {
        if (podcastId.Length == 0 || episodeId.Length == 0)
        {
            return null;
        }

        return _notes.TryGetValue(podcastId, out var episodes) &&
               episodes.TryGetValue(episodeId, out var note) &&
               note.Text.Length > 0
            ? note
            : null;
    }

    /// <summary>
    /// Turns the notes a feed carries into text that is easy to read: the markup is
    /// gone, the paragraphs are kept.
    ///
    /// The notes are kept whole: the timeline of an episode is in them, and it
    /// lies past the part that is shown in a tooltip. The text that is shown is
    /// cut off where it is shown — see <see cref="Truncate"/>.
    /// </summary>
    public static string Readable(string? description) => FeedText.Shownote(description);

    /// <summary>
    /// Remembers the notes of the episodes of a podcast. The episodes that are gone
    /// are forgotten with them.
    /// </summary>
    /// <param name="episodes">The id of every episode and the notes the feed gave.</param>
    public void Set(string podcastId, IReadOnlyList<(string EpisodeId, string Description)> episodes)
    {
        if (podcastId.Length == 0)
        {
            return;
        }

        var kept = new Dictionary<string, ShownoteEntry>(StringComparer.Ordinal);

        foreach (var (episodeId, description) in episodes)
        {
            if (episodeId.Length == 0)
            {
                continue;
            }

            var html = description?.Trim() ?? string.Empty;
            var text = Readable(html);

            if (text.Length > 0)
            {
                kept[episodeId] = new ShownoteEntry(text, html);
            }
        }

        if (kept.Count == 0)
        {
            _notes.Remove(podcastId);
            return;
        }

        _notes[podcastId] = kept;
    }

    /// <summary>Forgets the notes of a podcast that is gone.</summary>
    public void Remove(string podcastId) => _notes.Remove(podcastId);

    /// <summary>Writes the file.</summary>
    public void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Write to a temporary file first, so a crash cannot break it.
            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(_notes, Options));

            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember the notes is no reason to complain about it.
        }
    }

    /// <summary>
    /// Cuts the notes off at the given length. The cut is made at a paragraph or at
    /// a word, so that the text does not end in the middle of one.
    ///
    /// The notes are kept whole on the disk; this is for the places that show
    /// them — a tooltip, for instance, which cannot hold a page of text.
    /// </summary>
    public static string Truncate(string notes)
    {
        if (notes.Length <= MaxLength)
        {
            return notes;
        }

        var cut = notes.LastIndexOf('\n', MaxLength);

        if (cut < MaxLength / 2)
        {
            cut = notes.LastIndexOf(' ', MaxLength);
        }

        if (cut < MaxLength / 2)
        {
            cut = MaxLength;
        }

        return notes[..cut].TrimEnd() + "…";
    }

    /// <summary>
    /// Reads an entry: the object the file holds now, and the plain string it held
    /// before the markup was kept — the text of a string is the whole note, and its
    /// HTML is empty.
    /// </summary>
    private sealed class ShownoteEntryConverter : JsonConverter<ShownoteEntry>
    {
        public override ShownoteEntry Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType is JsonTokenType.String or JsonTokenType.Null)
            {
                return new ShownoteEntry(reader.GetString() ?? string.Empty, string.Empty);
            }

            if (reader.TokenType != JsonTokenType.StartObject)
            {
                throw new JsonException("The notes of an episode are a string or an object.");
            }

            var text = string.Empty;
            var html = string.Empty;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    return new ShownoteEntry(text, html);
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    continue;
                }

                var name = reader.GetString();
                reader.Read();

                if (string.Equals(name, "text", StringComparison.OrdinalIgnoreCase))
                {
                    text = reader.TokenType == JsonTokenType.String
                        ? reader.GetString() ?? string.Empty
                        : string.Empty;
                }
                else if (string.Equals(name, "html", StringComparison.OrdinalIgnoreCase))
                {
                    html = reader.TokenType == JsonTokenType.String
                        ? reader.GetString() ?? string.Empty
                        : string.Empty;
                }
                else
                {
                    reader.Skip();
                }
            }

            throw new JsonException("The notes of an episode are not closed.");
        }

        public override void Write(
            Utf8JsonWriter writer, ShownoteEntry value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("text", value.Text);
            writer.WriteString("html", value.Html);
            writer.WriteEndObject();
        }
    }
}

/// <summary>What is kept of the notes of one episode: the text and the markup.</summary>
/// <param name="Text">The notes as plain text, for the tooltip and the timeline.</param>
/// <param name="Html">The notes as the feed wrote them; empty for an older entry.</param>
public sealed record ShownoteEntry(string Text, string Html);

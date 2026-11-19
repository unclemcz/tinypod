using System.IO;
using System.Text;
using System.Text.Json;
using tinypod.Models;

namespace tinypod.Services;

/// <summary>
/// Looks a word up in the dictionary API of the settings.
///
/// The API is a POST with <c>{"word":"hello"}</c> and answers with an array of
/// entries: <c>[{"phonetic":"hә'lәu","translation":"interj. 喂, 嘿","word":"hello"}]</c>.
/// An empty array means that the dictionary does not know the word — that is an
/// answer, not a failure.
///
/// The address is read for every request, so a change of the setting applies to the
/// next lookup without a restart.
/// </summary>
public sealed class DictionaryClient
{
    private readonly HttpClient _http;

    public DictionaryClient(HttpClient? http = null)
    {
        _http = http ?? HttpClientProvider.Create(TimeSpan.FromSeconds(15), "application/json");
    }

    /// <summary>
    /// Asks the dictionary about a word. The answer is the entries it holds for it;
    /// an empty list means it knows none.
    /// </summary>
    public async Task<DictionaryAnswer> LookupAsync(string word, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            return DictionaryAnswer.Ok(Array.Empty<DictionaryEntry>());
        }

        try
        {
            var body = JsonSerializer.Serialize(new { word });
            using var request = new HttpRequestMessage(
                HttpMethod.Post, SettingsService.DictionaryEndpoint)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };

            using var response = await _http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                return DictionaryAnswer.Failed(Error(response, text));
            }

            return Parse(text);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The client gave up on the request (its own timeout).
            return DictionaryAnswer.Failed("The request timed out.");
        }
        catch (HttpRequestException ex)
        {
            return DictionaryAnswer.Failed(ex.Message);
        }
        catch (Exception ex) when (ex is UriFormatException or InvalidOperationException or IOException)
        {
            // The endpoint of the settings is not a URL that can be posted to, or
            // the answer could not be read.
            return DictionaryAnswer.Failed(ex.Message);
        }
    }

    /// <summary>Turns the JSON of the API into the entries it holds.</summary>
    private static DictionaryAnswer Parse(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);

            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return DictionaryAnswer.Failed(
                    "The API answered with something that is not a list of entries.");
            }

            var entries = new List<DictionaryEntry>();

            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var word = Text(item, "word");
                var phonetic = Text(item, "phonetic");
                var translation = Text(item, "translation");

                if (word.Length == 0 && translation.Length == 0)
                {
                    continue;
                }

                entries.Add(new DictionaryEntry(word, phonetic, translation));
            }

            return DictionaryAnswer.Ok(entries);
        }
        catch (JsonException)
        {
            return DictionaryAnswer.Failed("The API answered with something that is not JSON.");
        }
    }

    /// <summary>Reads a string out of one entry; a missing or other value is empty.</summary>
    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? string.Empty).Trim()
            : string.Empty;

    /// <summary>Turns an error answer into one line that says what went wrong.</summary>
    private static string Error(HttpResponseMessage response, string body)
    {
        var status = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd();
        var detail = Detail(body);

        return detail.Length > 0 ? $"{status} - {detail}" : status;
    }

    /// <summary>
    /// Reads the message the API put into its error. Not every answer is JSON, so
    /// the raw text is the detail when there is nothing else to read.
    /// </summary>
    private static string Detail(string body)
    {
        if (body.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.String)
                {
                    return error.GetString() ?? string.Empty;
                }

                if (error.TryGetProperty("message", out var message) &&
                    message.ValueKind == JsonValueKind.String)
                {
                    return message.GetString() ?? string.Empty;
                }
            }
        }
        catch (JsonException)
        {
            // The answer is not JSON: the raw text is the only detail there is.
        }

        return body.Length > 300 ? body[..300] : body;
    }
}

/// <summary>What the dictionary API answered.</summary>
public sealed record DictionaryAnswer(
    bool Succeeded,
    IReadOnlyList<DictionaryEntry> Entries,
    string Error)
{
    /// <summary>The API answered; the entries may be empty.</summary>
    public static DictionaryAnswer Ok(IReadOnlyList<DictionaryEntry> entries) =>
        new(true, entries, string.Empty);

    /// <summary>The API did not answer, or the answer could not be used.</summary>
    public static DictionaryAnswer Failed(string error) =>
        new(false, Array.Empty<DictionaryEntry>(), error);
}

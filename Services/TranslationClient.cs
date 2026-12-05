using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace tinypod.Services;

/// <summary>
/// Talks to a translation API that speaks the OpenAI chat completion protocol.
///
/// The protocol is the one every provider of that kind implements: a POST to the
/// endpoint with the model, the messages and the key in the Authorization header. The
/// answer carries the text in <c>choices[0].message.content</c>.
///
/// A request that comes back with a rate limit, or with a service that is busy, is
/// tried again: the wait grows every time, and the service is asked how long to wait
/// when it says it.
/// </summary>
public sealed class TranslationClient
{
    /// <summary>How many times a request is tried before it is given up.</summary>
    private const int MaxAttempts = 5;

    /// <summary>How long the first wait is; every wait after it is twice as long.</summary>
    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(2);

    /// <summary>The longest wait between two attempts.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;

    public TranslationClient(HttpClient? http = null)
    {
        _http = http ?? HttpClientProvider.Create(TimeSpan.FromSeconds(60), "application/json");
    }

    /// <summary>
    /// Asks the API for a short answer. The answer of the API is handed back as it is:
    /// the text of the model on success, the reason of the failure otherwise.
    /// </summary>
    public async Task<TranslationAnswer> CheckAsync(
        string endpoint,
        string apiKey,
        string model,
        string provider,
        CancellationToken ct = default)
    {
        return await CompleteAsync(
            "Reply with the single word: OK.",
            endpoint,
            apiKey,
            model,
            provider,
            maxTokens: 16,
            ct: ct);
    }

    /// <summary>
    /// Sends a message to the API and returns the text of its answer.
    ///
    /// A rate limit or a busy service is waited out and the request is made again.
    ///
    /// <paramref name="jsonMode"/> tells the API that the answer is a JSON object.
    /// It is used by the word lookup, whose answer is read as one; the translation
    /// and the summary are plain text and do not ask for it. DeepSeek and Ollama
    /// are given <c>response_format</c>; a custom service is not, because a
    /// compatible API is not required to know that field.
    /// </summary>
    public async Task<TranslationAnswer> CompleteAsync(
        string prompt,
        string endpoint,
        string apiKey,
        string model,
        string provider,
        int maxTokens = 4096,
        bool jsonMode = false,
        CancellationToken ct = default)
    {
        var body = RequestBody(prompt, model, maxTokens, provider, jsonMode);

        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            // A request cannot be sent twice, so every attempt gets its own.
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            HttpResponseMessage response;

            try
            {
                response = await _http.SendAsync(request, ct);
            }
            catch (Exception ex) when (attempt < MaxAttempts && IsTransient(ex, ct))
            {
                // The service did not answer at all: the connection broke, or the
                // request took longer than the client allows.
                await Task.Delay(Backoff(attempt), ct);
                continue;
            }

            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(ct);

                if (!response.IsSuccessStatusCode)
                {
                    if (attempt < MaxAttempts && IsTransientStatus(response.StatusCode))
                    {
                        // The service is rate limiting us or it is busy: it is waited
                        // out, and the request is made again.
                        await Task.Delay(Backoff(attempt, RetryAfter(response)), ct);
                        continue;
                    }

                    return TranslationAnswer.Failed(Error(response, text));
                }

                var reply = Reply(text);
                return reply is null
                    ? TranslationAnswer.WithoutMessage(WithoutMessage(text))
                    : TranslationAnswer.Ok(reply);
            }
        }
    }

    /// <summary>
    /// The body of a request. The service is told not to spend the budget of the
    /// answer on reasoning before it: those tokens come out of <c>max_tokens</c>, and
    /// with a small budget the answer comes back empty (<c>content</c> is "" and
    /// <c>finish_reason</c> is "length"). DeepSeek is told with its own
    /// <c>thinking</c> object. Ollama is told with <c>reasoning_effort: none</c>,
    /// which its OpenAI-compatible API understands — its models reason by default,
    /// and a local model is asked for a translation, not for its thoughts.
    /// </summary>
    private static string RequestBody(
        string prompt,
        string model,
        int maxTokens,
        string provider,
        bool jsonMode)
    {
        var messages = new[]
        {
            new { role = "user", content = prompt },
        };

        var body = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["messages"] = messages,
            ["max_tokens"] = maxTokens,
            ["stream"] = false,
        };

        if (TranslationPresets.IsOllama(provider))
        {
            body["reasoning_effort"] = "none";
        }
        else
        {
            body["thinking"] = new { type = "disabled" };
        }

        if (jsonMode)
        {
            // The answer is read as JSON: a temperature of zero keeps it stable,
            // and the services that know the field are asked for a JSON object.
            body["temperature"] = 0;

            if (SupportsJsonMode(provider))
            {
                body["response_format"] = new { type = "json_object" };
            }
        }

        return JsonSerializer.Serialize(body);
    }

    /// <summary>
    /// True when the service understands <c>response_format</c>. DeepSeek and
    /// Ollama do; a custom service is not asked, because the field is not part of
    /// the protocol it has to speak.
    /// </summary>
    private static bool SupportsJsonMode(string provider) =>
        TranslationPresets.IsOllama(provider) ||
        string.Equals(TranslationPresets.DeepSeek.Name, provider, StringComparison.Ordinal);

    /// <summary>
    /// True when the status is one that comes again when the request is repeated:
    /// the service is busy, or it is rate limiting us.
    /// </summary>
    private static bool IsTransientStatus(HttpStatusCode status) =>
        status is HttpStatusCode.TooManyRequests
            or HttpStatusCode.RequestTimeout
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    /// <summary>
    /// True when the failure is one that comes again when the request is repeated.
    /// The work being cancelled is not one of them.
    /// </summary>
    private static bool IsTransient(Exception ex, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return false;
        }

        // The client gave up on the request (its own timeout), or the connection broke.
        return ex is TaskCanceledException or HttpRequestException;
    }

    /// <summary>How long to wait before the next attempt.</summary>
    private static TimeSpan Backoff(int attempt, TimeSpan? retryAfter = null)
    {
        // The service says how long to wait, when it says it. A wait of zero means
        // the request is made again right away.
        if (retryAfter is { } told)
        {
            var asked = told > TimeSpan.Zero ? told : TimeSpan.Zero;
            return asked > LongestWait ? LongestWait : asked;
        }

        // Twice as long every time, with a spread so the requests do not come back
        // in one wave.
        var wait = FirstWait.TotalMilliseconds * Math.Pow(2, attempt - 1);
        var capped = Math.Min(wait, LongestWait.TotalMilliseconds);
        var half = capped / 2;

        return TimeSpan.FromMilliseconds(half + Random.Shared.NextDouble() * half);
    }

    /// <summary>How long the service asked the client to wait, when it said it.</summary>
    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;

        if (header is null)
        {
            return null;
        }

        if (header.Delta is { } delta)
        {
            return delta;
        }

        if (header.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    /// <summary>Turns an error answer into one line that says what went wrong.</summary>
    private static string Error(HttpResponseMessage response, string body)
    {
        var status = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd();
        var detail = Detail(body);

        return detail.Length > 0 ? $"{status} - {detail}" : status;
    }

    /// <summary>
    /// Reads the message the API put into its error. Not every answer is JSON, so the
    /// raw text is the detail when there is nothing else to read.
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

    /// <summary>Reads the text of the answer out of the JSON of the API.</summary>
    private static string? Reply(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var choice in choices.EnumerateArray())
            {
                if (!choice.TryGetProperty("message", out var message) ||
                    !message.TryGetProperty("content", out var content) ||
                    content.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var text = content.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text.Trim();
                }
            }
        }
        catch (JsonException)
        {
            // The answer is not JSON: there is no reply to show.
        }

        return null;
    }

    /// <summary>
    /// The reason why the answer had no message. A model that reasons about its
    /// answer spends its tokens on that, and the answer itself is cut short when the
    /// budget runs out — that is the reason that is worth telling.
    /// </summary>
    private static string WithoutMessage(string body)
    {
        var reason = FinishReason(body);

        if (reason == "length")
        {
            return "The answer was cut short: the model ran out of room.";
        }

        return reason is null
            ? "The API answered without a message."
            : $"The API answered without a message ({reason}).";
    }

    /// <summary>Why the model stopped, as the API says it.</summary>
    private static string? FinishReason(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var choice in choices.EnumerateArray())
            {
                if (choice.TryGetProperty("finish_reason", out var reason) &&
                    reason.ValueKind == JsonValueKind.String)
                {
                    return reason.GetString();
                }
            }
        }
        catch (JsonException)
        {
            // The answer is not JSON: there is no reason to read.
        }

        return null;
    }
}

/// <summary>What the translation API answered.</summary>
public sealed record TranslationAnswer(bool Succeeded, string Text, string Error)
{
    /// <summary>
    /// True when the API answered, but the answer carried no message. The request is
    /// worth repeating with less in it: the model may have run out of room.
    /// </summary>
    public bool NoMessage { get; init; }

    /// <summary>The API answered with a text.</summary>
    public static TranslationAnswer Ok(string text) => new(true, text, string.Empty);

    /// <summary>The API answered with an error.</summary>
    public static TranslationAnswer Failed(string error) => new(false, string.Empty, error);

    /// <summary>The API answered, but there was no message in the answer.</summary>
    public static TranslationAnswer WithoutMessage(string reason) =>
        new(false, string.Empty, reason) { NoMessage = true };
}

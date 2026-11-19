using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using tinypod.Models;

namespace tinypod.Services;

/// <summary>
/// Translates a transcript with the API of the settings.
///
/// The lines go to the API in batches, numbered, and the answer is read back by
/// the number: an answer with a different number of lines is refused instead of
/// being put on the wrong lines.
///
/// The batches do not depend on each other, so several of them are on their way to
/// the API at the same time — as many as the settings allow
/// (<see cref="SettingsService.TranslationConcurrency"/>).
/// </summary>
public sealed partial class TranscriptTranslator
{
    /// <summary>How many segments go into one request.</summary>
    private const int BatchSize = 15;

    private readonly TranslationClient _client;

    public TranscriptTranslator(TranslationClient client)
    {
        _client = client;
    }

    /// <summary>
    /// Translates the segments into the language and puts the translation into
    /// the segments themselves.
    /// </summary>
    /// <param name="segments">The segments of the transcript.</param>
    /// <param name="language">The language the transcript is translated into.</param>
    /// <param name="progress">The share of the transcript that is translated.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <exception cref="TranslationException">
    /// The API answered with something that cannot be used.
    /// </exception>
    public async Task TranslateAsync(
        IReadOnlyList<TranscriptSegment> segments,
        string language,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (segments.Count == 0)
        {
            return;
        }

        var provider = SettingsService.TranslationProvider;
        var endpoint = SettingsService.TranslationEndpoint;
        var key = SettingsService.TranslationApiKey;
        var model = SettingsService.TranslationModel;

        // The batches are cut out first, so the workers do not fight over the list.
        var batches = new List<List<TranscriptSegment>>();

        for (var offset = 0; offset < segments.Count; offset += BatchSize)
        {
            batches.Add(segments.Skip(offset).Take(BatchSize).ToList());
        }

        // A batch that fails stops the requests that are still on their way — but it
        // is the failure that is reported, not the cancellation it caused.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var next = -1;
        var translated = 0;
        Exception? failure = null;

        async Task WorkerAsync()
        {
            while (true)
            {
                budget.Token.ThrowIfCancellationRequested();

                var index = Interlocked.Increment(ref next);

                if (index >= batches.Count)
                {
                    return;
                }

                var batch = batches[index];

                try
                {
                    await TranslateBatchAsync(batch, language, budget.Token);
                }
                catch (OperationCanceledException)
                {
                    // The work was cancelled, or another batch failed and this one was
                    // stopped with it. Either way there is nothing to report here.
                    throw;
                }
                catch (Exception ex)
                {
                    // The first failure is the one that is reported, and the requests
                    // that are still on their way are stopped.
                    if (Interlocked.CompareExchange(ref failure, ex, null) is null)
                    {
                        budget.Cancel();
                    }

                    throw;
                }

                var finished = Interlocked.Add(ref translated, batch.Count);
                progress?.Report(Math.Min(1, (double)finished / segments.Count));
            }
        }

        /// <summary>
        /// Translates the lines of one batch.
        ///
        /// When the model cannot answer with all of them — the answer has no message
        /// at all, or it has fewer lines than were asked for — the batch is cut in
        /// half and the halves are translated instead. A model that reasons about its
        /// answer spends its tokens on that, so a smaller batch leaves it more room
        /// for the answer itself.
        /// </summary>
        async Task TranslateBatchAsync(List<TranscriptSegment> batch, string target, CancellationToken token)
        {
            try
            {
                var answer = await _client.CompleteAsync(
                    BuildPrompt(batch, target),
                    endpoint,
                    key,
                    model,
                    provider,
                    ct: token);

                if (!answer.Succeeded)
                {
                    throw new TranslationException(answer.Error) { AnswerDidNotFit = answer.NoMessage };
                }

                var lines = ParseTranslation(answer.Text, batch.Count);

                // Every batch has its own lines, so no two workers write to the
                // same one.
                for (var i = 0; i < batch.Count; i++)
                {
                    batch[i].Translation = lines[i];
                }
            }
            catch (TranslationException ex) when (ex.AnswerDidNotFit && batch.Count > 1)
            {
                // The batch was too much for the answer: the halves are translated
                // instead, one after the other — so the number of requests that are on
                // their way does not grow.
                var middle = batch.Count / 2;

                await TranslateBatchAsync(batch.Take(middle).ToList(), target, token);
                await TranslateBatchAsync(batch.Skip(middle).ToList(), target, token);
            }
        }

        // How many requests may be on their way at the same time is a setting of the
        // app. It is read here, so a change of it applies to the next translation
        // and not to the one that is running.
        var workers = Math.Min(SettingsService.TranslationConcurrency, batches.Count);

        try
        {
            await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => WorkerAsync()));
        }
        catch (Exception)
        {
            // The failure that stopped the work is the one that is reported — not the
            // cancellation of the requests that were on their way because of it.
            if (failure is not null)
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }

            throw;
        }

        ct.ThrowIfCancellationRequested();
    }

    /// <summary>Asks the API to translate the segments, keeping their numbering.</summary>
    private static string BuildPrompt(IReadOnlyList<TranscriptSegment> batch, string language)
    {
        var builder = new StringBuilder();

        builder.AppendLine(
            $"Translate every line below into {language}. Keep the numbering, put one " +
            "translated line on each line, and write nothing else.");

        for (var i = 0; i < batch.Count; i++)
        {
            builder.AppendLine();
            builder.AppendLine($"{i + 1}. {batch[i].Text}");
        }

        return builder.ToString();
    }

    /// <summary>Reads the translated lines out of the answer of the API.</summary>
    private static List<string> ParseTranslation(string answer, int count)
    {
        var lines = answer
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();

        // The API is asked to keep the numbering; when it does, the numbered lines are
        // the ones that carry a translation.
        var numbered = new List<string>();
        var plain = new List<string>();

        foreach (var line in lines)
        {
            var match = NumberedLine().Match(line);

            if (match.Success)
            {
                numbered.Add(match.Groups["text"].Value.Trim());
            }

            plain.Add(match.Success ? match.Groups["text"].Value.Trim() : line);
        }

        var result = numbered.Count == count ? numbered : plain;

        if (result.Count != count)
        {
            // The answer does not hold every line that was asked for: the model ran
            // out of room, or it lost a line. A smaller batch has a chance of being
            // answered.
            throw new TranslationException(
                $"The API answered with {result.Count} lines instead of {count}.")
            {
                AnswerDidNotFit = true,
            };
        }

        return result;
    }

    [GeneratedRegex(@"^\s*\d+\s*[.、)）]\s*(?<text>.*)$")]
    private static partial Regex NumberedLine();
}

/// <summary>Raised when the API does not answer with the lines that were asked for.</summary>
public sealed class TranslationException : Exception
{
    public TranslationException(string message) : base(message)
    {
    }

    /// <summary>
    /// True when the answer was there, but did not hold every line that was asked
    /// for: the model ran out of room. A smaller batch has a chance of being
    /// answered.
    /// </summary>
    public bool AnswerDidNotFit { get; init; }
}

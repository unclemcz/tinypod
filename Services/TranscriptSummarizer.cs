using System.Text;

namespace tinypod.Services;

/// <summary>
/// Writes the summary of a transcript with the API of the translation settings.
///
/// The whole text goes to the API in one request: a summary is one piece of text,
/// not a translation line by line. The service, the model and the key are the ones
/// of the translation (<see cref="SettingsService.TranslationEndpoint"/> and the
/// rest), and <see cref="TranslationClient"/> tells the model not to spend its budget
/// on reasoning before the answer.
/// </summary>
public sealed class TranscriptSummarizer
{
    private readonly TranslationClient _client;

    public TranscriptSummarizer(TranslationClient client)
    {
        _client = client;
    }

    /// <summary>
    /// Asks the model to condense the transcript into a summary in the given language.
    /// </summary>
    /// <param name="text">The text of the transcript.</param>
    /// <param name="language">The language the summary is written in.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <exception cref="TranslationException">The API did not answer with a summary.</exception>
    public async Task<string> SummarizeAsync(string text, string language, CancellationToken ct)
    {
        var provider = SettingsService.TranslationProvider;
        var endpoint = SettingsService.TranslationEndpoint;
        var key = SettingsService.TranslationApiKey;
        var model = SettingsService.TranslationModel;

        var answer = await _client.CompleteAsync(
            BuildPrompt(text, language),
            endpoint,
            key,
            model,
            provider,
            maxTokens: 2048,
            ct: ct);

        if (!answer.Succeeded)
        {
            throw new TranslationException(answer.Error);
        }

        return answer.Text;
    }

    /// <summary>The message the model is asked to answer.</summary>
    private static string BuildPrompt(string text, string language)
    {
        var builder = new StringBuilder();

        builder.Append("Summarize the transcript below in ").Append(language).Append(". ");
        builder.Append("Write the main points as a short summary of a few paragraphs, ");
        builder.Append("at most 300 words. Write nothing else.");
        builder.AppendLine().AppendLine().Append(text);

        return builder.ToString();
    }
}

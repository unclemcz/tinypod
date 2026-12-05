namespace tinypod.Services;

/// <summary>
/// Looks a word of the transcript up in the source the user picked: the dictionary
/// API of the settings, or the translation API (an AI model).
///
/// Both sources answer with the same entries, so the card of the transcript page
/// does not have to know which one answered. The <see cref="CacheKey"/> names the
/// source and the configuration behind it: a cached answer of one source must not
/// be shown for another, and a change of the target language of the AI is another
/// set of answers as well.
/// </summary>
public sealed class WordLookupService
{
    private readonly DictionaryClient _dictionary;
    private readonly AiDictionaryClient _ai;

    public WordLookupService(DictionaryClient dictionary, AiDictionaryClient ai)
    {
        _dictionary = dictionary;
        _ai = ai;
    }

    /// <summary>True when the AI of the translation settings answers the lookups.</summary>
    public bool UsesAi => SettingsService.LookupSource == LookupSource.Ai;

    /// <summary>
    /// What the answers of the current source depend on. The card empties its cache
    /// when this changes.
    /// </summary>
    public string CacheKey => UsesAi
        ? string.Join(
            ":",
            "ai",
            SettingsService.TranslationProvider,
            SettingsService.TranslationEndpoint,
            SettingsService.TranslationModel,
            SettingsService.TranslationTargetLanguage)
        : "dictionary:" + SettingsService.DictionaryEndpoint;

    /// <summary>Looks the word up in the source that is in use.</summary>
    public Task<DictionaryAnswer> LookupAsync(string word, CancellationToken ct = default) =>
        UsesAi
            ? _ai.LookupAsync(word, ct)
            : _dictionary.LookupAsync(word, ct);
}

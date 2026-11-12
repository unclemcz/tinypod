namespace tinypod.Services;

/// <summary>The languages the transcript can be translated into.</summary>
public static class TranslationLanguages
{
    /// <summary>The language that is in use when nothing was chosen.</summary>
    public const string Default = "zh-Hans";

    /// <summary>
    /// The language codes, in the order the picker shows them. The picker of the
    /// settings page follows the same order.
    /// </summary>
    public static readonly IReadOnlyList<string> Codes = new[] { "zh-Hans", "en", "ja", "ko" };

    /// <summary>The name of the language, as the API is told about it.</summary>
    public static string NameOf(string? code) => code switch
    {
        "zh-Hans" => "Simplified Chinese",
        "en" => "English",
        "ja" => "Japanese",
        "ko" => "Korean",
        _ => code ?? string.Empty,
    };
}

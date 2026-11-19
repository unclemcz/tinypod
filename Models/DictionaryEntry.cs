namespace tinypod.Models;

/// <summary>
/// One entry of the dictionary: a word, how it is said and what it means.
///
/// The entry is what the dictionary API of the settings answers with — see
/// <see cref="Services.DictionaryClient"/>.
/// </summary>
public sealed record DictionaryEntry(string Word, string Phonetic, string Translation)
{
    /// <summary>True when the dictionary says how the word is said.</summary>
    public bool HasPhonetic => Phonetic.Length > 0;
}

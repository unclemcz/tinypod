namespace tinypod.Services;

/// <summary>Where a word selected in the transcript is looked up.</summary>
public enum LookupSource
{
    /// <summary>The dictionary API of the settings.</summary>
    Dictionary,

    /// <summary>The translation API of the settings: an AI model.</summary>
    Ai,
}

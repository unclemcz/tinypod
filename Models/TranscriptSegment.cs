namespace tinypod.Models;

/// <summary>One piece of a transcript: a sentence with its place in the audio.</summary>
public sealed class TranscriptSegment
{
    /// <summary>Where the segment starts in the audio.</summary>
    public TimeSpan Start { get; set; }

    /// <summary>Where the segment ends in the audio.</summary>
    public TimeSpan End { get; set; }

    /// <summary>The text as it was spoken.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>The text in the target language; empty when it was not translated yet.</summary>
    public string Translation { get; set; } = string.Empty;
}

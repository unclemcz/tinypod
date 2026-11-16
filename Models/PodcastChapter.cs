namespace tinypod.Models;

/// <summary>
/// One entry of the timeline of an episode: a time and what is said there.
///
/// The timeline is read out of the notes of the episode — see
/// <see cref="Services.ChapterParser"/>.
/// </summary>
public sealed class PodcastChapter
{
    /// <summary>Where the entry starts in the audio.</summary>
    public TimeSpan Start { get; set; }

    /// <summary>What is said there: the title of the chapter.</summary>
    public string Title { get; set; } = string.Empty;
}

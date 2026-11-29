using System.Text.Json.Serialization;

namespace tinypod.Models;

/// <summary>A single episode as advertised by a podcast feed.</summary>
public sealed class PodcastEpisode
{
    /// <summary>Stable identifier taken from the feed's guid (or the enclosure URL).</summary>
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public DateTimeOffset? PublishedAt { get; set; }

    public TimeSpan? Duration { get; set; }

    /// <summary>
    /// The length measured from the downloaded file. The duration a feed publishes is an
    /// estimate, and it can be wrong by minutes; the file itself is right.
    /// </summary>
    public TimeSpan? MeasuredDuration { get; set; }

    /// <summary>
    /// The length of the audio file on disk, when it has been measured.
    ///
    /// The length the feed advertises is not always the length of the audio the host
    /// serves — an ad server in front of the publisher can splice an ad into the file
    /// while the feed keeps describing the episode without it. The measured length is
    /// the one that is shown, because it is the length of the audio that is played.
    /// </summary>
    public TimeSpan? LocalDuration { get; set; }

    public string AudioUrl { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public string? ImageUrl { get; set; }

    /// <summary>True once the audio has been downloaded locally.</summary>
    public bool IsDownloaded { get; set; }

    /// <summary>
    /// Where the downloaded audio lives on disk. Empty when the episode has not been
    /// downloaded yet, or when the file was removed behind the app's back.
    /// </summary>
    public string LocalPath { get; set; } = string.Empty;

    /// <summary>True once Whisper has produced a transcript for this episode.</summary>
    public bool IsTranscribed { get; set; }

    /// <summary>True once the transcript has been translated into the target language.</summary>
    public bool IsTranslated { get; set; }

    /// <summary>
    /// The notes of the episode: what the feed says about it.
    ///
    /// They are not part of the subscriptions file — there is one set of notes for
    /// every episode of every podcast, and that file is written every time a
    /// download finishes. <see cref="Services.ShownoteService"/> keeps them.
    /// </summary>
    [JsonIgnore]
    public string Shownote { get; set; } = string.Empty;

    /// <summary>
    /// The notes as the feed wrote them: the markup is kept, so the transcript page
    /// can show the formatting (bold, links, lists) instead of plain text. It lives
    /// with <see cref="Shownote"/> in <see cref="Services.ShownoteService"/> and is not
    /// part of the subscriptions file either.
    /// </summary>
    [JsonIgnore]
    public string ShownoteHtml { get; set; } = string.Empty;
}

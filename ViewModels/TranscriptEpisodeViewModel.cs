using CommunityToolkit.Mvvm.ComponentModel;
using tinypod.Models;

namespace tinypod.ViewModels;

/// <summary>
/// One episode the transcript page can show. Only the episodes that are on disk can be
/// transcribed, so the picker of the page lists these and nothing else.
/// </summary>
public sealed partial class TranscriptEpisodeViewModel : ObservableObject
{
    public TranscriptEpisodeViewModel(PodcastEpisode model, string podcastTitle, string podcastId)
    {
        Model = model;
        PodcastTitle = podcastTitle;
        PodcastId = podcastId;
    }

    /// <summary>The episode this row shows.</summary>
    public PodcastEpisode Model { get; }

    /// <summary>The podcast the episode belongs to.</summary>
    public string PodcastTitle { get; }

    /// <summary>The id of the podcast; two podcasts can carry an episode with the same id.</summary>
    public string PodcastId { get; }

    /// <summary>The key of the episode: the podcast it belongs to and the episode itself.</summary>
    public string Key => PodcastId + ":" + Model.Id;

    /// <summary>The title of the episode.</summary>
    public string Title => Model.Title;

    /// <summary>The title and the podcast, as the picker shows them.</summary>
    public string DisplayText => PodcastTitle.Length > 0
        ? $"{Title} · {PodcastTitle}"
        : Title;

    /// <summary>The length of the episode, e.g. "45:12".</summary>
    public string DurationText =>
        Model.MeasuredDuration is { } duration
            ? PlayerViewModel.Format(duration)
            : Model.Duration is { } published
                ? PlayerViewModel.Format(published)
                : string.Empty;

    /// <summary>True when the episode has a transcript on disk.</summary>
    [ObservableProperty]
    private bool _hasTranscript;

    /// <summary>True when the transcript was translated into the target language.</summary>
    [ObservableProperty]
    private bool _isTranslated;
}

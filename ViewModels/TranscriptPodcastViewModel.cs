using CommunityToolkit.Mvvm.ComponentModel;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>
/// One podcast in the picker of the transcript page. Only the podcasts that own at
/// least one audio file on the disk are listed — a podcast whose audio was cleaned
/// away has nothing to transcribe or play, even when its transcripts are kept.
/// </summary>
public sealed partial class TranscriptPodcastViewModel : ObservableObject
{
    public TranscriptPodcastViewModel(PodcastSubscription model, IReadOnlyList<PodcastEpisode> episodes)
    {
        Model = model;
        Episodes = episodes;
    }

    /// <summary>The podcast this row shows.</summary>
    public PodcastSubscription Model { get; }

    /// <summary>
    /// The episodes of the podcast that are on the disk. They are not necessarily
    /// the ones of <see cref="Model"/>: the files of the episodes that a refresh
    /// dropped from the feed are here, and the model no longer carries them.
    /// </summary>
    public IReadOnlyList<PodcastEpisode> Episodes { get; }

    /// <summary>How many of its episodes are on disk.</summary>
    public int EpisodeCount => Episodes.Count;

    /// <summary>The name of the podcast.</summary>
    public string Title => Model.Title;

    /// <summary>"12 集" — how many of its episodes can be transcribed.</summary>
    public string CountText => LocalizationService.Format("L.Transcript.EpisodeCount", EpisodeCount);
}

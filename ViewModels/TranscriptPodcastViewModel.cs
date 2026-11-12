using CommunityToolkit.Mvvm.ComponentModel;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>
/// One podcast in the picker of the transcript page. Only the podcasts that own at
/// least one episode on disk are listed — the other ones have nothing to transcribe.
/// </summary>
public sealed partial class TranscriptPodcastViewModel : ObservableObject
{
    public TranscriptPodcastViewModel(PodcastSubscription model, int episodeCount)
    {
        Model = model;
        EpisodeCount = episodeCount;
    }

    /// <summary>The podcast this row shows.</summary>
    public PodcastSubscription Model { get; }

    /// <summary>How many of its episodes are on disk.</summary>
    public int EpisodeCount { get; }

    /// <summary>The name of the podcast.</summary>
    public string Title => Model.Title;

    /// <summary>"12 集" — how many of its episodes can be transcribed.</summary>
    public string CountText => LocalizationService.Format("L.Transcript.EpisodeCount", EpisodeCount);
}

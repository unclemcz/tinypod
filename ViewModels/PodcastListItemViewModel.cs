using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>One podcast in the list on the left of the subscriptions page.</summary>
public sealed partial class PodcastListItemViewModel : ObservableObject
{
    private static readonly string[] CoverColors =
    {
        "#3F51B5", "#00897B", "#C2410C", "#7C3AED", "#0F766E", "#B45309", "#B91C1C", "#0369A1",
    };

    public PodcastListItemViewModel(PodcastSubscription model, SubscriptionsViewModel parent)
    {
        Model = model;
        Parent = parent;
        CoverColor = CoverColors[Math.Abs(model.Title.GetHashCode()) % CoverColors.Length];
    }

    public PodcastSubscription Model { get; }

    /// <summary>The page that owns this row; row actions are delegated to it.</summary>
    public SubscriptionsViewModel Parent { get; }

    /// <summary>Cover art, loaded asynchronously once the feed has been read.</summary>
    public IImage? Cover { get; private set; }

    public string CoverColor { get; }

    /// <summary>First character of the title, shown when no cover art is available.</summary>
    public string Initial => string.IsNullOrEmpty(Model.Title) ? "?" : Model.Title[..1];

    public string Title => Model.Title;

    /// <summary>How many episodes the feed advertises.</summary>
    public int EpisodeCount => Model.Episodes.Count;

    /// <summary>How many of them are on disk.</summary>
    public int DownloadedCount => Model.Episodes.Count(e => EpisodeDownloadService.IsOnDisk(e));

    /// <summary>"更新于 2 小时前" — when the newest episode appeared.</summary>
    public string UpdatedText =>
        LocalizationService.Format("L.Subs.UpdatedAt", RelativeTime.Describe(Model.LatestEpisodeAt));

    /// <summary>The description of the podcast, with the episode count behind it.</summary>
    public string DescriptionText
    {
        get
        {
            var count = LocalizationService.Format("L.Subs.EpisodeTotal", EpisodeCount);
            var description = FeedText.Plain(Model.Description);

            return description.Length == 0
                ? count
                : $"{description} · {count}";
        }
    }

    /// <summary>True when this podcast is the one whose episodes are shown.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>True while the feed of this podcast is being refreshed.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>True when no cover art is available.</summary>
    public bool HasNoCover => Cover is null;

    /// <summary>Stores the downloaded cover art.</summary>
    public void SetCover(IImage? cover)
    {
        Cover = cover;
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(HasNoCover));
    }

    /// <summary>Re-reads every display value from the model.</summary>
    public void Reload()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(EpisodeCount));
        OnPropertyChanged(nameof(DownloadedCount));
        OnPropertyChanged(nameof(UpdatedText));
        OnPropertyChanged(nameof(DescriptionText));
    }

    /// <summary>Re-resolves the localised strings after the UI language changed.</summary>
    public void Relocalise()
    {
        OnPropertyChanged(nameof(UpdatedText));
        OnPropertyChanged(nameof(DescriptionText));
    }

    /// <summary>Reads the feed of this podcast again.</summary>
    [RelayCommand]
    private Task RefreshAsync() => Parent.RefreshPodcastAsync(this);
}

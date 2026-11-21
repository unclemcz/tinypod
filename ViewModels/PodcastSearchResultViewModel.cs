using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>One podcast in the iTunes search results.</summary>
public sealed partial class PodcastSearchResultViewModel : ObservableObject
{
    private static readonly string[] CoverColors =
    {
        "#3F51B5", "#00897B", "#C2410C", "#7C3AED", "#0F766E", "#B45309", "#B91C1C", "#0369A1",
    };

    public PodcastSearchResultViewModel(PodcastSearchResult model)
    {
        Model = model;
        CoverColor = CoverColors[Math.Abs(model.Title.GetHashCode()) % CoverColors.Length];
    }

    public PodcastSearchResult Model { get; }

    /// <summary>The page that owns this row; row actions are delegated to it.</summary>
    public ManageViewModel? Parent { get; set; }

    public string Title => Model.Title;

    /// <summary>The RSS address the podcast is subscribed to.</summary>
    public string FeedUrl => Model.FeedUrl;

    /// <summary>Author, genre and episode count on one line.</summary>
    public string MetaLine
    {
        get
        {
            var parts = new List<string>(3);

            if (!string.IsNullOrWhiteSpace(Model.Author))
            {
                parts.Add(Model.Author);
            }

            if (!string.IsNullOrWhiteSpace(Model.Genre))
            {
                parts.Add(Model.Genre);
            }

            if (Model.EpisodeCount > 0)
            {
                parts.Add(EpisodeSummary);
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>"272 episodes" — localised episode count.</summary>
    public string EpisodeSummary => Model.EpisodeCount == 1
        ? LocalizationService.Translate("L.Manage.EpisodeCountOne")
        : LocalizationService.Format("L.Manage.EpisodeCount", Model.EpisodeCount);

    /// <summary>Cover art, downloaded once the search result is shown.</summary>
    public IImage? Cover { get; private set; }

    public string CoverColor { get; }

    /// <summary>First character of the title, shown when no cover art is available.</summary>
    public string Initial => string.IsNullOrEmpty(Model.Title) ? "?" : Model.Title[..1];

    /// <summary>True when the podcast is already in the subscription list.</summary>
    [ObservableProperty]
    private bool _isSubscribed;

    /// <summary>True while the podcast is being added.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>True while the row can still be added.</summary>
    public bool CanAdd => !IsSubscribed && !IsBusy;

    partial void OnIsSubscribedChanged(bool value) => OnPropertyChanged(nameof(CanAdd));

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanAdd));

    /// <summary>Stores the downloaded cover art.</summary>
    public void SetCover(IImage? cover)
    {
        Cover = cover;
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(HasNoCover));
    }

    /// <summary>True while no cover art has been downloaded.</summary>
    public bool HasNoCover => Cover is null;

    /// <summary>Re-resolves the localised strings after the UI language changed.</summary>
    public void Relocalise()
    {
        OnPropertyChanged(nameof(EpisodeSummary));
        OnPropertyChanged(nameof(MetaLine));
    }

    [RelayCommand]
    private Task AddResultAsync() => Parent?.AddSearchResultAsync(this) ?? Task.CompletedTask;
}

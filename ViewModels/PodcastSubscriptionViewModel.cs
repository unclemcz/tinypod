using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>The transcription state of a subscription, as shown in the management table.</summary>
public enum SubscriptionStatus
{
    /// <summary>The feed could not be read.</summary>
    Failed,

    /// <summary>Nothing has been downloaded yet.</summary>
    NotStarted,

    /// <summary>Downloaded episodes are waiting to be transcribed.</summary>
    Pending,

    /// <summary>Transcription is under way.</summary>
    Transcribing,

    /// <summary>Every downloaded episode has been transcribed.</summary>
    Completed,
}

/// <summary>One row of the subscription management table.</summary>
public sealed partial class PodcastSubscriptionViewModel : ObservableObject
{
    private static readonly string[] CoverColors =
    {
        "#3F51B5", "#00897B", "#C2410C", "#7C3AED", "#0F766E", "#B45309", "#B91C1C", "#0369A1",
    };

    public PodcastSubscriptionViewModel(PodcastSubscription model)
    {
        Model = model;
        CoverColor = CoverColors[Math.Abs(model.Title.GetHashCode()) % CoverColors.Length];
    }

    public PodcastSubscription Model { get; }

    /// <summary>The page that owns this row; row actions are delegated to it.</summary>
    public ManageViewModel? Parent { get; set; }

    /// <summary>Whether this row is part of the current selection.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Whether a refresh is currently running for this row.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Cover art, loaded asynchronously once the feed has been read.</summary>
    public IImage? Cover { get; private set; }

    public string CoverColor { get; }

    /// <summary>First character of the title, shown when no cover art is available.</summary>
    public string Initial => string.IsNullOrEmpty(Model.Title) ? "?" : Model.Title[..1];

    public string Title => Model.Title;

    public string FeedUrl => Model.FeedUrl;

    public string Category => Model.Category;

    public int EpisodeCount => Model.EpisodeCount;

    public int DownloadedCount => Model.DownloadedCount;

    public int TranscribedCount => Model.TranscribedCount;

    public string? LastError => Model.LastError;

    public bool HasError => !string.IsNullOrEmpty(Model.LastError);

    public DateTimeOffset? LatestEpisodeAt => Model.LatestEpisodeAt;

    /// <summary>Downloaded episodes that still need a transcript.</summary>
    public int PendingTranscriptionCount => Math.Max(0, DownloadedCount - TranscribedCount);

    public SubscriptionStatus Status
    {
        get
        {
            if (HasError)
            {
                return SubscriptionStatus.Failed;
            }

            if (DownloadedCount == 0)
            {
                return SubscriptionStatus.NotStarted;
            }

            return TranscribedCount >= DownloadedCount
                ? SubscriptionStatus.Completed
                : SubscriptionStatus.Pending;
        }
    }

    /// <summary>Locale key for the status pill.</summary>
    public string StatusKey => Status switch
    {
        SubscriptionStatus.Failed => "L.Status.UpdateFailed",
        SubscriptionStatus.NotStarted => "L.Status.NotStarted",
        SubscriptionStatus.Pending => "L.Status.PendingCount",
        SubscriptionStatus.Transcribing => "L.Status.Transcribing",
        _ => "L.Status.Done",
    };

    /// <summary>Status pill text, including the pending count where it applies.</summary>
    public string StatusText => Status switch
    {
        SubscriptionStatus.Pending => LocalizationService.Format("L.Status.PendingCount", PendingTranscriptionCount),
        _ => LocalizationService.Translate(StatusKey),
    };

    /// <summary>True when the status pill should use the "success" tone.</summary>
    public bool IsCompleted => Status == SubscriptionStatus.Completed;

    /// <summary>True when the status pill should use the "warning" tone.</summary>
    public bool IsPending => Status is SubscriptionStatus.Pending or SubscriptionStatus.Transcribing;

    /// <summary>True when the status pill should use the "error" tone.</summary>
    public bool IsFailed => Status == SubscriptionStatus.Failed;

    /// <summary>"3 / 182" — downloaded episodes out of the ones the feed advertises.</summary>
    public string DownloadSummary => $"{DownloadedCount} / {EpisodeCount}";

    /// <summary>Relative time of the most recent episode, e.g. "2 hours ago".</summary>
    public string LastUpdatedText => RelativeTime.Describe(LatestEpisodeAt);

    /// <summary>Re-reads every display value from the model.</summary>
    public void Reload()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(FeedUrl));
        OnPropertyChanged(nameof(Category));
        OnPropertyChanged(nameof(EpisodeCount));
        OnPropertyChanged(nameof(DownloadedCount));
        OnPropertyChanged(nameof(TranscribedCount));
        OnPropertyChanged(nameof(LastError));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(LatestEpisodeAt));
        OnPropertyChanged(nameof(PendingTranscriptionCount));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusKey));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(IsPending));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(DownloadSummary));
        OnPropertyChanged(nameof(LastUpdatedText));
    }

    /// <summary>Re-resolves the localised strings after the UI language changed.</summary>
    public void Relocalise()
    {
        OnPropertyChanged(nameof(StatusText));
    }

    /// <summary>Stores the downloaded cover art.</summary>
    public void SetCover(IImage? cover)
    {
        Cover = cover;
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(HasNoCover));
    }

    /// <summary>True while no cover art has been downloaded.</summary>
    public bool HasNoCover => Cover is null;

    [RelayCommand]
    private void EditRow() => Parent?.Edit(this);
}

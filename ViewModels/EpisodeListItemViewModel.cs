using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>One episode in the list of the selected podcast.</summary>
public sealed partial class EpisodeListItemViewModel : ObservableObject
{
    /// <summary>How wide the lines of the tooltip are, in columns.</summary>
    private const int TooltipColumns = 60;

    private readonly SubscriptionsViewModel _parent;
    private readonly PlayerViewModel _player;

    /// <summary>
    /// The token of the download that is running, so it can be cancelled on its own.
    /// Every row has its own, so cancelling one download does not stop the others.
    /// </summary>
    private CancellationTokenSource? _downloadCancellation;

    public EpisodeListItemViewModel(
        PodcastEpisode model,
        string podcastTitle,
        string podcastId,
        SubscriptionsViewModel parent)
    {
        Model = model;
        PodcastTitle = podcastTitle;
        PodcastId = podcastId;
        _parent = parent;
        _player = parent.Player;
    }

    /// <summary>
    /// The episode this row shows. A refresh replaces the episode objects of a feed, so
    /// the row is pointed at the new one.
    /// </summary>
    public PodcastEpisode Model { get; internal set; }

    /// <summary>The podcast this episode belongs to.</summary>
    public string PodcastTitle { get; internal set; }

    /// <summary>The id of the podcast this episode belongs to.</summary>
    public string PodcastId { get; internal set; } = string.Empty;

    public string Title => Model.Title;

    /// <summary>
    /// The notes of the episode: what the feed says about it. They are shown when
    /// the pointer rests on the row.
    /// </summary>
    public string Shownote => Model.Shownote;

    /// <summary>True when the episode has notes to show.</summary>
    public bool HasShownote => Model.Shownote.Length > 0;

    /// <summary>The tooltip text, built when it is first read.</summary>
    private string? _details;

    /// <summary>
    /// The text of the tooltip of the row: the title of the episode and its notes.
    ///
    /// It is a plain text and not a template on purpose: the tooltip is shown in a
    /// window of its own, and the data context of that window is the one of the
    /// window — not the one of the row. A template would be built with it and would
    /// not match. A text is bound here, where the row is the data context.
    ///
    /// It is built when it is read, not when the row is made: the list virtualizes
    /// its rows, so most of them are never on screen — and the text wraps the notes
    /// of the episode, which is a good deal of work for a row that is not shown.
    /// </summary>
    public string Details => _details ??= BuildDetails();

    /// <summary>The publication date, e.g. "2026-10-12 21:10:00".</summary>
    public string PublishedText =>
        Model.PublishedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
        ?? string.Empty;

    /// <summary>The length of the episode, e.g. "45:12".</summary>
    public string DurationText =>
        EffectiveDuration is { } duration ? PlayerViewModel.Format(duration) : string.Empty;

    /// <summary>
    /// The length of the episode: the one measured from the file when it is on disk, and
    /// the one the feed published otherwise.
    /// </summary>
    public TimeSpan? EffectiveDuration => Model.MeasuredDuration ?? Model.Duration;

    /// <summary>The size of the audio file, e.g. "38.2 MB".</summary>
    public string SizeText => EpisodeDownloadService.FormatSize(Model.SizeBytes);

    /// <summary>True when the feed gave a size for the audio file.</summary>
    public bool HasSize => SizeText.Length > 0;

    /// <summary>True while the episode is being downloaded.</summary>
    [ObservableProperty]
    private bool _isDownloading;

    /// <summary>
    /// True while the row has to name its podcast. A search that spans several
    /// podcasts shows them all in one list, so a row alone does not say where it
    /// is from.
    /// </summary>
    [ObservableProperty]
    private bool _showPodcastName;

    partial void OnShowPodcastNameChanged(bool value) => OnPropertyChanged(nameof(MetaLine));

    /// <summary>How far the download has come, between 0 and 1.</summary>
    [ObservableProperty]
    private double _downloadProgress;

    /// <summary>The reason the last download failed, empty when it worked.</summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>True when the audio file is on disk.</summary>
    public bool IsDownloaded => Model.IsDownloaded && EpisodeDownloadService.IsOnDisk(Model);

    /// <summary>True when the episode is the one that is loaded in the player.</summary>
    public bool IsCurrent =>
        Model.LocalPath.Length > 0 &&
        string.Equals(Model.LocalPath, _player.CurrentFile, StringComparison.Ordinal);

    /// <summary>True while this episode is playing.</summary>
    public bool IsPlaying => IsCurrent && _player.IsPlaying;

    /// <summary>True when the button in the row offers a download.</summary>
    public bool OffersDownload => !IsDownloaded && !IsDownloading;

    /// <summary>True when the button in the row offers to play the episode.</summary>
    public bool OffersPlay => IsDownloaded && !IsPlaying;

    /// <summary>True when the button in the row pauses the playback.</summary>
    public bool OffersPause => IsPlaying;

    /// <summary>True when the button in the row cancels the running download.</summary>
    public bool OffersCancel => IsDownloading;

    /// <summary>"已下载" or "未下载" — the state shown next to the date.</summary>
    public string StateText => IsDownloaded
        ? LocalizationService.Translate("L.Common.Downloaded")
        : LocalizationService.Translate("L.Status.NotDownloaded");

    /// <summary>The date, the length, the state and the size on one line.</summary>
    public string MetaLine
    {
        get
        {
            var parts = new List<string>(5);

            // A search result that spans several podcasts has to say where it is
            // from, because the header no longer names a single podcast.
            if (ShowPodcastName && PodcastTitle.Length > 0)
            {
                parts.Add(PodcastTitle);
            }

            if (PublishedText.Length > 0)
            {
                parts.Add(PublishedText);
            }

            if (DurationText.Length > 0)
            {
                parts.Add(DurationText);
            }

            parts.Add(StateText);

            if (SizeText.Length > 0)
            {
                parts.Add(SizeText);
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>The name of the button in the row, for screen readers.</summary>
    public string ActionName
    {
        get
        {
            if (OffersPause)
            {
                return LocalizationService.Translate("L.Player.PlayPause");
            }

            if (OffersCancel)
            {
                return LocalizationService.Translate("L.Subs.CancelDownload");
            }

            return OffersDownload
                ? LocalizationService.Translate("L.Common.Download")
                : LocalizationService.Translate("L.Common.Play");
        }
    }

    /// <summary>The text of the status pill.</summary>
    public string StatusText
    {
        get
        {
            if (IsDownloading)
            {
                // A negative progress means the server did not say how long the file is.
                return DownloadProgress < 0
                    ? LocalizationService.Translate("L.Subs.DownloadingUnknown")
                    : LocalizationService.Format("L.Subs.Downloading", (int)(DownloadProgress * 100));
            }

            if (ErrorMessage is not null)
            {
                return LocalizationService.Translate("L.Subs.DownloadFailed");
            }

            return IsDownloaded
                ? LocalizationService.Translate("L.Common.Downloaded")
                : LocalizationService.Translate("L.Status.NotDownloaded");
        }
    }

    /// <summary>True when the status pill uses the "success" tone.</summary>
    public bool IsStatusSuccess => IsDownloaded && !IsDownloading;

    /// <summary>True when the status pill uses the "warning" tone.</summary>
    public bool IsStatusWarning => IsDownloading;

    /// <summary>True when the status pill uses the "error" tone.</summary>
    public bool IsStatusDanger => ErrorMessage is not null;

    /// <summary>
    /// True when the row can be acted on. The button stays usable while the download
    /// runs, because that is how the download is cancelled.
    /// </summary>
    public bool CanAct => IsDownloaded || Model.AudioUrl.Length > 0;

    /// <summary>
    /// The command of the button in the row. While the download runs the button is the
    /// cancel button, so it carries the cancel command.
    ///
    /// The two cannot be the same command: an <see cref="AsyncRelayCommand"/> refuses
    /// to run while an execution of it is pending, and the download *is* that pending
    /// execution — Avalonia would disable the button and the click would be swallowed
    /// before it ever reached the command.
    /// </summary>
    public ICommand ActionCommand =>
        IsDownloading ? CancelDownloadCommand : PrimaryActionCommand;

    /// <summary>
    /// The button in the row: downloads the episode when it is not on disk yet, plays
    /// it when it is, and cancels the download while one is running.
    /// </summary>
    [RelayCommand]
    private async Task PrimaryActionAsync()
    {
        if (IsDownloading)
        {
            // The button turns into the cancel button while the download runs.
            CancelDownload();
            return;
        }

        if (!IsDownloaded)
        {
            // The download does not start the playback: the button plays the episode
            // the next time it is pressed.
            await DownloadAsync();
            return;
        }

        _parent.PlayEpisode(this);
    }

    /// <summary>Stops the download that is running and removes the half-written file.</summary>
    [RelayCommand]
    private void CancelDownload() => _downloadCancellation?.Cancel();

    /// <summary>Removes the downloaded file from disk.</summary>
    [RelayCommand]
    private void DeleteDownload()
    {
        if (_parent.RemoveDownload(this))
        {
            ErrorMessage = null;
            Reload();
        }
    }

    /// <summary>Copies the address of the audio file to the clipboard.</summary>
    [RelayCommand]
    private async Task CopyUrlAsync()
    {
        if (Model.AudioUrl.Length == 0)
        {
            return;
        }

        var lifetime = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        var clipboard = lifetime?.MainWindow?.Clipboard;
        if (clipboard is null)
        {
            return;
        }

        try
        {
            await clipboard.SetTextAsync(Model.AudioUrl);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The clipboard can be busy; there is nothing to do about it.
        }
    }

    /// <summary>Downloads the audio file and reports the progress.</summary>
    private async Task<bool> DownloadAsync()
    {
        IsDownloading = true;

        // Negative until the first report: the length of the file is not known yet.
        DownloadProgress = -1;
        ErrorMessage = null;
        Reload();

        // Every download gets a token of its own, so it can be cancelled on its own.
        using var cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(_parent.Cancellation);
        _downloadCancellation = cancellation;

        try
        {
            // Created on the UI thread, so the progress is reported back onto it.
            var progress = new Progress<double>(value =>
            {
                DownloadProgress = value;
                OnPropertyChanged(nameof(StatusText));
            });

            var path = await _parent.Downloads.DownloadAsync(
                Model, PodcastTitle, progress, cancellation.Token);

            Model.LocalPath = path;
            Model.IsDownloaded = true;

            // The feed's duration is an estimate; the file knows better.
            Model.MeasuredDuration = await Task.Run(() => AudioDurationReader.ReadDuration(path));

            await _parent.SaveAsync();
            return true;
        }
        catch (OperationCanceledException)
        {
            // The user cancelled the download. The half-written file is removed by
            // the download service, so there is nothing left to clean up here.
            return false;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            _downloadCancellation = null;
            IsDownloading = false;
            Reload();
        }
    }

    /// <summary>Re-reads every display value from the model.</summary>
    public void Reload()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Shownote));
        OnPropertyChanged(nameof(HasShownote));
        OnPropertyChanged(nameof(PublishedText));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(HasSize));
        OnPropertyChanged(nameof(IsDownloaded));
        OnPropertyChanged(nameof(IsCurrent));
        OnPropertyChanged(nameof(IsPlaying));
        OnPropertyChanged(nameof(OffersDownload));
        OnPropertyChanged(nameof(OffersPlay));
        OnPropertyChanged(nameof(OffersPause));
        OnPropertyChanged(nameof(OffersCancel));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(MetaLine));
        OnPropertyChanged(nameof(ActionName));
        OnPropertyChanged(nameof(IsStatusSuccess));
        OnPropertyChanged(nameof(IsStatusWarning));
        OnPropertyChanged(nameof(IsStatusDanger));
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(ActionCommand));

        // The episode object was replaced: the tooltip belongs to the new one and is
        // built again when it is next read.
        _details = null;
        OnPropertyChanged(nameof(Details));
    }

    /// <summary>
    /// Builds the text of the tooltip: the title of the episode and its notes, with
    /// the lines not too long.
    ///
    /// The notes are kept whole on the disk — the timeline of the episode is in them
    /// — so they are cut off here: a tooltip cannot hold a page of text.
    /// </summary>
    private string BuildDetails()
    {
        var notes = Model.Shownote;

        return notes.Length == 0
            ? string.Empty
            : FeedText.Wrap($"{Title}\n\n{ShownoteService.Truncate(notes)}", TooltipColumns);
    }

    /// <summary>Re-resolves the localised strings after the UI language changed.</summary>
    public void Relocalise()
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(MetaLine));
        OnPropertyChanged(nameof(ActionName));
    }

    /// <summary>True when the episode passes the given filter and search term.</summary>
    public bool Matches(EpisodeFilter filter, string search)
    {
        switch (filter)
        {
            // "Unplayed" means the episode was never fetched, so it was never heard.
            case EpisodeFilter.Unplayed when IsDownloaded:
                return false;
            case EpisodeFilter.Downloaded when !IsDownloaded:
                return false;
        }

        if (search.Length == 0)
        {
            return true;
        }

        // Only the title of the episode is searched. The name of the podcast belongs
        // to the podcast: a search for it lists that podcast on the left, not every
        // one of its episodes here.
        return Title.Contains(search, StringComparison.OrdinalIgnoreCase);
    }
}

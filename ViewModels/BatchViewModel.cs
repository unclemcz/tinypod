using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>Which episodes the list of the batch page shows.</summary>
public enum BatchFilter
{
    /// <summary>Every episode.</summary>
    All,

    /// <summary>The episodes whose audio is on the disk.</summary>
    Downloaded,

    /// <summary>The episodes whose audio is not on the disk.</summary>
    NotDownloaded,

    /// <summary>The episodes that have a transcript.</summary>
    Transcribed,

    /// <summary>The episodes that have no transcript.</summary>
    NotTranscribed,
}

/// <summary>
/// Drives the batch page: the episodes of every podcast, the ones that are picked,
/// and the work that is done on them.
/// </summary>
public sealed partial class BatchViewModel : ObservableObject
{
    private readonly SubscriptionService _service;
    private readonly BatchService _batch;
    private readonly TranscriptService _transcripts;

    private CancellationTokenSource _cancellation = new();

    public BatchViewModel(SubscriptionService service, BatchService batch, TranscriptService transcripts)
    {
        _service = service;
        _batch = batch;
        _transcripts = transcripts;
    }

    /// <summary>Every episode of every podcast.</summary>
    public ObservableCollection<BatchEpisodeViewModel> Episodes { get; } = new();

    /// <summary>The episodes that pass the search and the filter.</summary>
    public ObservableCollection<BatchEpisodeViewModel> Filtered { get; } = new();

    /// <summary>The keyword the list is searched by.</summary>
    [ObservableProperty]
    private string _search = string.Empty;

    /// <summary>
    /// Which episodes the list shows. The page opens with the episodes whose audio is
    /// on the disk: those are the ones a batch can be run on right away.
    /// </summary>
    [ObservableProperty]
    private BatchFilter _filter = BatchFilter.Downloaded;

    /// <summary>True while the work is running.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>The share of the batch that is done.</summary>
    [ObservableProperty]
    private double _progress;

    /// <summary>The message that says what is happening.</summary>
    [ObservableProperty]
    private string _statusMessage = string.Empty;

    /// <summary>How many episodes are picked.</summary>
    public int SelectedCount => Episodes.Count(e => e.IsSelected);

    /// <summary>"已选 3 个节目" — how many episodes are picked.</summary>
    public string SelectedCountText => LocalizationService.Format(
        "L.Batch.SelectedCount", SelectedCount);

    /// <summary>The width of the progress bar of the page, in pixels.</summary>
    public double ProgressTrackWidth { get; set; }

    /// <summary>The width of the filled part of the progress bar of the page.</summary>
    public double ProgressWidth => ProgressTrackWidth * Math.Clamp(Progress, 0, 1);

    /// <summary>How many episodes the list shows.</summary>
    public int Count => Filtered.Count;

    // ------------------------------------------------------------- the filters

    /// <summary>True when every episode is shown.</summary>
    public bool IsAllFilter
    {
        get => Filter == BatchFilter.All;
        set
        {
            if (value)
            {
                SetFilter(BatchFilter.All);
                return;
            }

            // Without a filter every episode is shown, so this chip cannot be turned
            // off: the button is put back into its checked state.
            if (Filter == BatchFilter.All)
            {
                OnPropertyChanged(nameof(IsAllFilter));
            }
        }
    }

    /// <summary>True when the episodes on the disk are shown.</summary>
    public bool IsDownloadedFilter
    {
        get => Filter == BatchFilter.Downloaded;
        set
        {
            if (value)
            {
                SetFilter(BatchFilter.Downloaded);
            }
            else if (Filter == BatchFilter.Downloaded)
            {
                // Turning the chip off shows every episode again.
                SetFilter(BatchFilter.All);
            }
        }
    }

    /// <summary>True when the episodes that are not on the disk are shown.</summary>
    public bool IsNotDownloadedFilter
    {
        get => Filter == BatchFilter.NotDownloaded;
        set
        {
            if (value)
            {
                SetFilter(BatchFilter.NotDownloaded);
            }
            else if (Filter == BatchFilter.NotDownloaded)
            {
                // Turning the chip off shows every episode again.
                SetFilter(BatchFilter.All);
            }
        }
    }

    /// <summary>True when the episodes with a transcript are shown.</summary>
    public bool IsTranscribedFilter
    {
        get => Filter == BatchFilter.Transcribed;
        set
        {
            if (value)
            {
                SetFilter(BatchFilter.Transcribed);
            }
            else if (Filter == BatchFilter.Transcribed)
            {
                // Turning the chip off shows every episode again.
                SetFilter(BatchFilter.All);
            }
        }
    }

    /// <summary>True when the episodes without a transcript are shown.</summary>
    public bool IsNotTranscribedFilter
    {
        get => Filter == BatchFilter.NotTranscribed;
        set
        {
            if (value)
            {
                SetFilter(BatchFilter.NotTranscribed);
            }
            else if (Filter == BatchFilter.NotTranscribed)
            {
                // Turning the chip off shows every episode again.
                SetFilter(BatchFilter.All);
            }
        }
    }

    private void SetFilter(BatchFilter value)
    {
        Filter = value;

        OnPropertyChanged(nameof(IsAllFilter));
        OnPropertyChanged(nameof(IsDownloadedFilter));
        OnPropertyChanged(nameof(IsNotDownloadedFilter));
        OnPropertyChanged(nameof(IsTranscribedFilter));
        OnPropertyChanged(nameof(IsNotTranscribedFilter));

        Rebuild();
    }

    partial void OnSearchChanged(string value) => Rebuild();

    // -------------------------------------------------------------- the list

    /// <summary>Reads the episodes of every podcast again.</summary>
    public async Task InitialiseAsync(CancellationToken ct = default)
    {
        await _service.EnsureLoadedAsync(ct);

        Episodes.Clear();

        // One list of every episode of every podcast, newest first. The list is not
        // grouped by podcast: the rows carry the name of their podcast, and a batch
        // works on what was published last.
        var rows = _service.Subscriptions
            .SelectMany(subscription => subscription.Episodes
                .Select(episode => (Podcast: subscription, Episode: episode)))
            .OrderByDescending(x => x.Episode.PublishedAt ?? DateTimeOffset.MinValue);

        foreach (var (podcast, episode) in rows)
        {
            var row = new BatchEpisodeViewModel(episode, podcast.Title, this, _transcripts);

            row.SelectionChanged += (_, _) => NotifySelection();

            Episodes.Add(row);
        }

        Rebuild();
    }

    /// <summary>Builds the list that is shown again.</summary>
    private void Rebuild()
    {
        var keyword = Search.Trim();

        Filtered.Clear();

        foreach (var episode in Episodes)
        {
            if (!Passes(episode, keyword))
            {
                continue;
            }

            Filtered.Add(episode);
        }

        OnPropertyChanged(nameof(Count));
    }

    /// <summary>True when the episode belongs in the list that is shown.</summary>
    private bool Passes(BatchEpisodeViewModel episode, string keyword)
    {
        var filter = Filter;

        var matches = filter switch
        {
            BatchFilter.Downloaded => episode.IsDownloaded,
            BatchFilter.NotDownloaded => !episode.IsDownloaded,
            BatchFilter.Transcribed => episode.IsTranscribed,
            BatchFilter.NotTranscribed => !episode.IsTranscribed,
            _ => true,
        };

        if (!matches)
        {
            return false;
        }

        if (keyword.Length == 0)
        {
            return true;
        }

        return episode.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
               episode.PodcastTitle.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Picks every episode of the list.</summary>
    [RelayCommand]
    private void SelectAll()
    {
        foreach (var episode in Filtered)
        {
            episode.IsSelected = true;
        }

        NotifySelection();
    }

    /// <summary>Picks nothing.</summary>
    [RelayCommand]
    private void SelectNone()
    {
        foreach (var episode in Episodes)
        {
            episode.IsSelected = false;
        }

        NotifySelection();
    }

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedCountText));
    }

    // ------------------------------------------------------------- the work

    /// <summary>Downloads the picked episodes when they are not on the disk and transcribes them.</summary>
    [RelayCommand]
    private async Task TranscribeAsync()
    {
        var items = Picked().ToList();

        if (items.Count == 0)
        {
            StatusMessage = LocalizationService.Translate("L.Batch.NothingPicked");
            return;
        }

        await RunAsync(items, transcribe: true, translate: false);
    }

    /// <summary>Translates the transcripts of the picked episodes.</summary>
    [RelayCommand]
    private async Task TranslateAsync()
    {
        var picked = PickedRows().ToList();

        if (picked.Count == 0)
        {
            StatusMessage = LocalizationService.Translate("L.Batch.NothingPicked");
            return;
        }

        // An episode that is not transcribed cannot be translated. The file on the
        // disk is the truth: a transcript that was removed by hand is gone, even
        // when the subscriptions still say that it is there.
        var ready = picked
            .Where(row => row.IsTranscribed)
            .Select(row => new BatchItem(row.Episode, row.PodcastTitle))
            .ToList();

        if (ready.Count == 0)
        {
            StatusMessage = LocalizationService.Translate("L.Batch.NothingTranscribed");
            return;
        }

        var skipped = picked.Count - ready.Count;

        await RunAsync(ready, transcribe: false, translate: true);

        if (skipped > 0)
        {
            StatusMessage = LocalizationService.Format("L.Batch.Skipped", skipped);
        }
    }

    /// <summary>The rows of the episodes that are picked.</summary>
    private IEnumerable<BatchEpisodeViewModel> PickedRows() =>
        Episodes.Where(episode => episode.IsSelected);

    /// <summary>The episodes that are picked.</summary>
    private IEnumerable<BatchItem> Picked() =>
        PickedRows().Select(episode => new BatchItem(episode.Episode, episode.PodcastTitle));

    /// <summary>Does the work on the episodes.</summary>
    private async Task RunAsync(IReadOnlyList<BatchItem> items, bool transcribe, bool translate)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Progress = 0;
        _cancellation = new CancellationTokenSource();

        var done = 0;

        // The progress is reported from the thread of the work, so it is put back
        // onto the thread of the interface.
        var progress = new Progress<BatchProgress>(update =>
        {
            var row = RowOf(update.Item);

            if (row is not null)
            {
                row.Stage = update.Stage;
                row.Progress = update.Progress;

                if (update.Error is not null)
                {
                    row.Error = update.Error;
                }
            }

            if (update.Stage is BatchStage.Done or BatchStage.Failed)
            {
                done++;
                Progress = Math.Min(1, (double)done / items.Count);
            }
        });

        try
        {
            StatusMessage = LocalizationService.Format(
                transcribe ? "L.Batch.Transcribing" : "L.Batch.Translating", items.Count);

            await _batch.RunAsync(items, transcribe, translate, progress, _cancellation.Token);

            StatusMessage = LocalizationService.Format("L.Batch.Finished", done, items.Count);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = LocalizationService.Translate("L.Transcript.Cancelled");
        }
        finally
        {
            IsBusy = false;
            Progress = 0;

            foreach (var episode in Episodes)
            {
                episode.Reload();
            }
        }
    }

    /// <summary>Stops the work that is running.</summary>
    [RelayCommand]
    private void Cancel() => _cancellation.Cancel();

    /// <summary>Does the work of one episode alone.</summary>
    public async Task RunOneAsync(BatchEpisodeViewModel row)
    {
        var item = new BatchItem(row.Episode, row.PodcastTitle);

        // An episode that is not transcribed is transcribed first; one that has a
        // transcript is translated.
        var transcribe = !row.Episode.IsTranscribed;
        var translate = row.Episode.IsTranscribed;

        await RunAsync(new[] { item }, transcribe, translate);
    }

    /// <summary>The row of an episode of the batch.</summary>
    private BatchEpisodeViewModel? RowOf(BatchItem item)
    {
        foreach (var episode in Episodes)
        {
            if (ReferenceEquals(episode.Episode, item.Episode))
            {
                return episode;
            }
        }

        return null;
    }
}

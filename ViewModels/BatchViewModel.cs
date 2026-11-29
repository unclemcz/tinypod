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
    /// <summary>Every episode whose audio is on the disk.</summary>
    All,

    /// <summary>The episodes whose audio is on the disk.</summary>
    Downloaded,

    /// <summary>The episodes that have no transcript yet.</summary>
    NotTranscribed,

    /// <summary>The episodes whose transcript is not translated yet.</summary>
    NotTranslated,
}

/// <summary>
/// Drives the batch page: the episodes whose audio is on the disk, the ones that
/// are picked, and the work that is done on them.
/// </summary>
public sealed partial class BatchViewModel : ObservableObject
{
    private readonly SubscriptionService _service;
    private readonly BatchService _batch;
    private readonly TranscriptService _transcripts;

    private CancellationTokenSource _cancellation = new();

    /// <summary>True while the lengths of the files are being read.</summary>
    private bool _measuring;

    public BatchViewModel(SubscriptionService service, BatchService batch, TranscriptService transcripts)
    {
        _service = service;
        _batch = batch;
        _transcripts = transcripts;
    }

    /// <summary>Every episode whose audio is on the disk.</summary>
    public ObservableCollection<BatchEpisodeViewModel> Episodes { get; } = new();

    /// <summary>The episodes that pass the search and the filter.</summary>
    public ObservableCollection<BatchEpisodeViewModel> Filtered { get; } = new();

    /// <summary>The keyword the list is searched by.</summary>
    [ObservableProperty]
    private string _search = string.Empty;

    /// <summary>
    /// Which episodes the list shows. The page opens with 已下载, the chip that is
    /// checked when the page is shown — every row of the page is a file on the disk.
    /// </summary>
    [ObservableProperty]
    private BatchFilter _filter = BatchFilter.Downloaded;

    /// <summary>True while the work is running.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>How many episodes are picked.</summary>
    public int SelectedCount => Episodes.Count(e => e.IsSelected);

    /// <summary>"已选 3 个节目" — how many episodes are picked.</summary>
    public string SelectedCountText => LocalizationService.Format(
        "L.Batch.SelectedCount", SelectedCount);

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

    /// <summary>True when the episodes whose transcript is not translated are shown.</summary>
    public bool IsNotTranslatedFilter
    {
        get => Filter == BatchFilter.NotTranslated;
        set
        {
            if (value)
            {
                SetFilter(BatchFilter.NotTranslated);
            }
            else if (Filter == BatchFilter.NotTranslated)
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
        OnPropertyChanged(nameof(IsNotTranscribedFilter));
        OnPropertyChanged(nameof(IsNotTranslatedFilter));

        Rebuild();
    }

    partial void OnSearchChanged(string value) => Rebuild();

    // -------------------------------------------------------------- the list

    /// <summary>
    /// Builds the list from the files on the disk again: the episodes the
    /// subscriptions know and the files whose episode the app has forgotten.
    /// </summary>
    public async Task InitialiseAsync(CancellationToken ct = default)
    {
        // The rows hold the work that is running; a list that is built again while
        // it runs would lose it, and the progress would have nowhere to go.
        if (IsBusy)
        {
            return;
        }

        await _service.EnsureLoadedAsync(ct);

        // One list of every downloaded episode, newest first. The list is not
        // grouped by podcast: the rows carry the name of their podcast, and a
        // batch works on what was published last. An episode whose feed is gone
        // is dated by its file, so it does not fall out of the order.
        var items = _batch.DiscoverDownloaded()
            .OrderByDescending(item => item.Episode.PublishedAt ?? DateTimeOffset.MinValue);

        Episodes.Clear();

        foreach (var item in items)
        {
            var row = new BatchEpisodeViewModel(item.Episode, item.PodcastTitle, this, _transcripts);

            row.SelectionChanged += (_, _) => NotifySelection();

            Episodes.Add(row);
        }

        Rebuild();
        NotifySelection();

        // The files whose episode the feed no longer describes have no length
        // from the feed; the file itself knows it. Measured in the background.
        _ = MeasureDurationsAsync();
    }

    /// <summary>
    /// Measures the episodes whose length was never read: the files whose episode
    /// the app has forgotten. The feed's estimate is not there for them, and the
    /// length of the file is the one the row should show.
    /// </summary>
    private async Task MeasureDurationsAsync()
    {
        if (_measuring)
        {
            return;
        }

        _measuring = true;

        try
        {
            var pending = Episodes
                .Where(row => row.Episode.MeasuredDuration is null &&
                              row.Episode.LocalDuration is null &&
                              row.Episode.Duration is null &&
                              EpisodeDownloadService.IsOnDisk(row.Episode))
                .ToList();

            if (pending.Count == 0)
            {
                return;
            }

            var measured = await Task.Run(() => pending
                .Select(row => (Row: row, Duration: AudioDurationReader.ReadDuration(row.Episode.LocalPath)))
                .Where(entry => entry.Duration is not null)
                .ToList());

            foreach (var (row, duration) in measured)
            {
                row.SetDuration(duration!.Value);
            }
        }
        finally
        {
            _measuring = false;
        }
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
            BatchFilter.NotTranscribed => !episode.IsTranscribed,
            // An episode that is not transcribed cannot be translated, so only an
            // episode with a transcript is one whose translation is missing.
            BatchFilter.NotTranslated => episode.IsTranscribed && !episode.IsTranslated,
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
            return;
        }

        await RunAsync(ready, transcribe: false, translate: true);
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
        _cancellation = new CancellationTokenSource();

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
        });

        try
        {
            await _batch.RunAsync(items, transcribe, translate, progress, _cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            // The work was stopped; the rows keep the state they reached.
        }
        finally
        {
            IsBusy = false;

            foreach (var episode in Episodes)
            {
                episode.Reload();
            }

            // A filter can name the state the work has just changed (未转写, 未翻译),
            // so the list that is shown is built again.
            Rebuild();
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
        // transcript is translated. The file on the disk says which, not the flag
        // of the store: a file whose episode left the feed has no flag at all.
        var transcribe = !row.IsTranscribed;
        var translate = row.IsTranscribed;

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

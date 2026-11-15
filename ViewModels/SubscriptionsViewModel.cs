using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>The filter applied to the episode list.</summary>
public enum EpisodeFilter
{
    All,
    Unplayed,
    Downloaded,
}

/// <summary>
/// Drives the subscriptions page: the podcasts on the left, the episodes of the
/// selected podcast on the right, and the downloads and playback of those episodes.
/// </summary>
public sealed partial class SubscriptionsViewModel : ObservableObject
{
    private readonly SubscriptionService _service;
    private readonly CoverImageLoader _covers;

    /// <summary>The rows of the episode list, kept so a rebuild does not lose their state.</summary>
    private readonly Dictionary<string, EpisodeListItemViewModel> _episodeRows =
        new(StringComparer.Ordinal);

    private CancellationTokenSource _cancellation = new();

    public SubscriptionsViewModel(
        SubscriptionService service,
        CoverImageLoader covers,
        EpisodeDownloadService downloads,
        PlayerViewModel player)
    {
        _service = service;
        _covers = covers;
        Downloads = downloads;
        Player = player;

        Podcasts = new ObservableCollection<PodcastListItemViewModel>();
        FilteredPodcasts = new ObservableCollection<PodcastListItemViewModel>();
        Episodes = new RangeObservableCollection<EpisodeListItemViewModel>();

        LocalizationService.LanguageChanged += OnLanguageChanged;

        // The player reports from a background thread, but the episode rows it drives
        // live on the UI thread.
        Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerViewModel.CurrentFile) or nameof(PlayerViewModel.IsPlaying))
            {
                Dispatcher.UIThread.Post(ReloadEpisodes);
            }
        };

        Player.PreviousRequested += (_, _) => Step(-1);
        Player.NextRequested += (_, _) => Step(1);
    }

    /// <summary>Every subscribed podcast.</summary>
    public ObservableCollection<PodcastListItemViewModel> Podcasts { get; }

    /// <summary>The podcasts that pass the search, shown in the list on the left.</summary>
    public ObservableCollection<PodcastListItemViewModel> FilteredPodcasts { get; }

    /// <summary>The episodes of the selected podcast that pass the filter.</summary>
    public RangeObservableCollection<EpisodeListItemViewModel> Episodes { get; }

    /// <summary>Downloads episode audio files.</summary>
    public EpisodeDownloadService Downloads { get; }

    /// <summary>The player bar at the bottom of the window.</summary>
    public PlayerViewModel Player { get; }

    /// <summary>Cancelled when the page goes away.</summary>
    public CancellationToken Cancellation => _cancellation.Token;

    /// <summary>True while the length of the downloaded files is being measured.</summary>
    private bool _measuring;

    /// <summary>The podcast whose feed is being read now, empty when none is.</summary>
    private string _refreshingPodcast = string.Empty;

    /// <summary>How many podcasts are still waiting for their feed to be read.</summary>
    private int _refreshingRemaining;

    /// <summary>True when the last refresh is done.</summary>
    private bool _refreshDone;

    /// <summary>How many podcasts own at least one episode that matches the search.</summary>
    private int _matchPodcastCount;

    /// <summary>Keyword typed into the search box.</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>The filter applied to the episode list.</summary>
    [ObservableProperty]
    private EpisodeFilter _filter = EpisodeFilter.All;

    /// <summary>The podcast whose episodes are shown.</summary>
    [ObservableProperty]
    private PodcastListItemViewModel? _selectedPodcast;

    /// <summary>True while the feeds are being refreshed.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Message shown under the episode list.</summary>
    [ObservableProperty]
    private string? _statusMessage;

    /// <summary>
    /// The message shown next to the subtitle of the page: the podcast whose
    /// feed is being read and the podcasts that are still waiting for theirs —
    /// or that the refresh is done.
    /// </summary>
    public string RefreshStatus
    {
        get
        {
            if (_refreshingPodcast.Length > 0)
            {
                var key = _refreshingRemaining == 1 ? "L.Subs.RefreshingOne" : "L.Subs.Refreshing";
                return LocalizationService.Format(key, _refreshingPodcast, _refreshingRemaining);
            }

            return _refreshDone ? LocalizationService.Translate("L.Subs.RefreshDone") : string.Empty;
        }
    }

    /// <summary>True when there is something to say about the refresh.</summary>
    public bool HasRefreshStatus => RefreshStatus.Length > 0;

    /// <summary>True while a feed is being read.</summary>
    public bool IsRefreshing => _refreshingPodcast.Length > 0;

    /// <summary>True when the last refresh is done.</summary>
    public bool IsRefreshDone => !IsRefreshing && _refreshDone;

    /// <summary>Raised when the user asks to add a subscription.</summary>
    public event EventHandler? AddSubscriptionRequested;

    /// <summary>"3 个播客" — the badge next to the page title.</summary>
    public string PodcastCountSummary =>
        LocalizationService.Format("L.Subs.PodcastCountSummary", Podcasts.Count);

    /// <summary>How many podcasts are subscribed to.</summary>
    public int PodcastCount => Podcasts.Count;

    /// <summary>True when there is at least one podcast to show.</summary>
    public bool HasPodcasts => FilteredPodcasts.Count > 0;

    /// <summary>True when there is at least one episode to show.</summary>
    public bool HasEpisodes => Episodes.Count > 0;

    /// <summary>The message shown when the episode list is empty.</summary>
    public string EpisodeListEmptyMessage => HasSearch
        ? LocalizationService.Translate("L.Subs.NoMatches")
        : LocalizationService.Translate("L.Subs.NoEpisodes");

    /// <summary>The message shown when the podcast list is empty.</summary>
    public string PodcastListEmptyMessage => HasSearch
        ? LocalizationService.Translate("L.Subs.NoMatchingPodcasts")
        : LocalizationService.Translate("L.Subs.NoPodcasts");

    /// <summary>True while the search box holds a keyword.</summary>
    public bool HasSearch => SearchText.Trim().Length > 0;

    /// <summary>
    /// True while the header shows the summary of the search instead of a podcast.
    /// That is the case while the matches of every podcast are listed.
    /// </summary>
    public bool ShowSearchSummary => HasSearch && SelectedPodcast is null;

    /// <summary>True while the header names a podcast.</summary>
    public bool ShowPodcastHeader => !ShowSearchSummary;

    /// <summary>The title of the header: the podcast, or the summary of the search.</summary>
    public string HeaderTitle => ShowSearchSummary
        ? LocalizationService.Format("L.Subs.SearchResultTitle", SearchText.Trim())
        : SelectedPodcast?.Title ?? string.Empty;

    /// <summary>The meta line of the header.</summary>
    public string HeaderMeta
    {
        get
        {
            if (!HasSearch)
            {
                return SelectedPodcast?.DescriptionText ?? string.Empty;
            }

            return ShowSearchSummary
                ? LocalizationService.Format("L.Subs.SearchResultCount", Episodes.Count, _matchPodcastCount)
                : LocalizationService.Format("L.Subs.SearchMatchCount", Episodes.Count);
        }
    }

    public bool IsFilterAll
    {
        get => Filter == EpisodeFilter.All;
        set
        {
            if (value)
            {
                Filter = EpisodeFilter.All;
                return;
            }

            // Without a filter every episode is shown, so this chip cannot be turned
            // off: the button is put back into its checked state.
            if (Filter == EpisodeFilter.All)
            {
                OnPropertyChanged(nameof(IsFilterAll));
            }
        }
    }

    public bool IsFilterUnplayed
    {
        get => Filter == EpisodeFilter.Unplayed;
        set
        {
            if (value)
            {
                Filter = EpisodeFilter.Unplayed;
            }
            else if (Filter == EpisodeFilter.Unplayed)
            {
                // Turning the chip off shows every episode again.
                Filter = EpisodeFilter.All;
            }
        }
    }

    public bool IsFilterDownloaded
    {
        get => Filter == EpisodeFilter.Downloaded;
        set
        {
            if (value)
            {
                Filter = EpisodeFilter.Downloaded;
            }
            else if (Filter == EpisodeFilter.Downloaded)
            {
                // Turning the chip off shows every episode again.
                Filter = EpisodeFilter.All;
            }
        }
    }

    // ------------------------------------------------------- property hooks

    /// <summary>
    /// Rebuilds both lists after the keyword changed: the podcasts that match it and
    /// the episodes that carry it.
    /// </summary>
    partial void OnSearchTextChanged(string value)
    {
        RebuildPodcasts();

        if (HasSearch)
        {
            // A search lists the matches of every podcast. Picking one of them
            // narrows the result down to that podcast.
            SelectedPodcast = null;
        }
        else if (SelectedPodcast is null && FilteredPodcasts.Count > 0)
        {
            // The search is over: a podcast is needed to fill the episode list.
            SelectedPodcast = FilteredPodcasts[0];
        }

        RebuildEpisodes();
    }

    partial void OnFilterChanged(EpisodeFilter value)
    {
        RebuildEpisodes();
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterUnplayed));
        OnPropertyChanged(nameof(IsFilterDownloaded));
    }

    partial void OnSelectedPodcastChanged(PodcastListItemViewModel? value)
    {
        foreach (var podcast in Podcasts)
        {
            podcast.IsSelected = ReferenceEquals(podcast, value);
        }

        RebuildEpisodes();
    }

    // -------------------------------------------------------------- loading

    /// <summary>Loads the subscriptions the first time the page is shown.</summary>
    public async Task InitialiseAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            await _service.EnsureLoadedAsync(ct);
            SyncRows();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Measures the episodes that are on disk but have not been measured yet. The length
    /// of a file is more accurate than the length the feed published, and the feed is
    /// sometimes wrong by minutes.
    /// </summary>
    private async Task MeasureDownloadedAsync()
    {
        if (_measuring)
        {
            return;
        }

        _measuring = true;

        try
        {
            var pending = _episodeRows.Values
                .Where(row => row.Model.MeasuredDuration is null &&
                              EpisodeDownloadService.IsOnDisk(row.Model))
                .ToList();

            if (pending.Count == 0)
            {
                return;
            }

            var measured = await Task.Run(() => pending
                .Select(row => (Row: row, Duration: AudioDurationReader.ReadDuration(row.Model.LocalPath)))
                .Where(entry => entry.Duration is not null)
                .ToList());

            foreach (var (row, duration) in measured)
            {
                row.Model.MeasuredDuration = duration;
                row.Reload();
            }
        }
        finally
        {
            _measuring = false;
        }
    }

    /// <summary>Re-reads every feed and updates the lists.</summary>
    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = null;

        var queue = Podcasts.ToList();

        try
        {
            for (var i = 0; i < queue.Count; i++)
            {
                var podcast = queue[i];

                // The podcast that is read now, and the ones that are still waiting.
                ShowRefreshing(podcast.Title, queue.Count - i - 1);

                podcast.IsBusy = true;
                await _service.RefreshAsync(podcast.Model, _cancellation.Token);
                podcast.Reload();
                await LoadCoverAsync(podcast);
                podcast.IsBusy = false;
            }

            await _service.SaveAsync(_cancellation.Token);
            SyncRows();
        }
        catch (OperationCanceledException)
        {
            // The page went away: there is no refresh to report any more.
            ClearRefreshStatus();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Shows the episodes of the given podcast.</summary>
    [RelayCommand]
    public void SelectPodcast(PodcastListItemViewModel? podcast)
    {
        if (podcast is not null)
        {
            SelectedPodcast = podcast;
        }
    }

    /// <summary>
    /// Reads the feed of one podcast again. The row keeps its state while the feed is
    /// being read, and the episodes of the podcast are rebuilt afterwards.
    /// </summary>
    [RelayCommand]
    public async Task RefreshPodcastAsync(PodcastListItemViewModel? podcast)
    {
        if (podcast is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = null;
        podcast.IsBusy = true;

        try
        {
            // Only this podcast is read, so no other one is waiting.
            ShowRefreshing(podcast.Title, 0);

            await _service.RefreshAsync(podcast.Model, _cancellation.Token);
            podcast.Reload();
            await LoadCoverAsync(podcast);

            await SaveAsync();

            // The episodes of the podcast that was read are new now.
            RebuildEpisodes();

            ShowRefreshDone();
        }
        catch (OperationCanceledException)
        {
            // The page went away: there is no refresh to report any more.
            ClearRefreshStatus();
        }
        finally
        {
            podcast.IsBusy = false;
            IsBusy = false;
        }
    }

    // ------------------------------------------------------------- refresh

    /// <summary>
    /// Says that the feed of a podcast is being read, and how many podcasts are
    /// still waiting for theirs.
    /// </summary>
    private void ShowRefreshing(string podcastTitle, int remaining)
    {
        _refreshingPodcast = podcastTitle;
        _refreshingRemaining = remaining;
        _refreshDone = false;

        NotifyRefreshStatus();
    }

    /// <summary>Says that the refresh is done.</summary>
    private void ShowRefreshDone()
    {
        _refreshingPodcast = string.Empty;
        _refreshingRemaining = 0;
        _refreshDone = true;

        NotifyRefreshStatus();
    }

    /// <summary>Says nothing about the refresh any more.</summary>
    private void ClearRefreshStatus()
    {
        _refreshingPodcast = string.Empty;
        _refreshingRemaining = 0;
        _refreshDone = false;

        NotifyRefreshStatus();
    }

    /// <summary>Tells the view that the message about the refresh has changed.</summary>
    private void NotifyRefreshStatus()
    {
        OnPropertyChanged(nameof(RefreshStatus));
        OnPropertyChanged(nameof(HasRefreshStatus));
        OnPropertyChanged(nameof(IsRefreshing));
        OnPropertyChanged(nameof(IsRefreshDone));
    }

    /// <summary>Asks the window to show the subscription management page.</summary>
    [RelayCommand]
    private void AddSubscription() => AddSubscriptionRequested?.Invoke(this, EventArgs.Empty);

    // ------------------------------------------------------------- episodes

    /// <summary>Starts playing an episode that has been downloaded.</summary>
    public void PlayEpisode(EpisodeListItemViewModel episode)
    {
        if (episode.IsCurrent && (Player.IsPlaying || Player.IsPaused))
        {
            Player.TogglePlayPauseCommand.Execute(null);
            return;
        }

        var path = episode.Model.LocalPath;
        if (path.Length == 0 || !File.Exists(path))
        {
            StatusMessage = LocalizationService.Translate("L.Subs.NotDownloaded");
            return;
        }

        if (!Player.PlayEpisode(episode.Model, episode.PodcastTitle, episode.PodcastId, episode.EffectiveDuration))
        {
            StatusMessage = Player.StatusMessage;
            return;
        }

        StatusMessage = null;
    }

    /// <summary>Removes the downloaded file of an episode.</summary>
    public bool RemoveDownload(EpisodeListItemViewModel episode)
    {
        if (!Downloads.Delete(episode.Model))
        {
            return false;
        }

        _ = SaveAsync();
        return true;
    }

    /// <summary>Stores the subscriptions, so the download flags survive a restart.</summary>
    public async Task SaveAsync()
    {
        try
        {
            // The counters the management page shows follow the files on disk.
            foreach (var podcast in Podcasts)
            {
                podcast.Model.DownloadedCount = podcast.Model.Episodes.Count(e => e.IsDownloaded);
                podcast.Model.EpisodeCount = podcast.Model.Episodes.Count;
                podcast.Reload();
            }

            await _service.SaveAsync(_cancellation.Token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = ex.Message;
        }
    }

    /// <summary>Moves one episode up or down in the list and plays it.</summary>
    private void Step(int offset)
    {
        var current = Episodes.FirstOrDefault(e => e.IsCurrent);
        if (current is null)
        {
            var first = Episodes.FirstOrDefault(e => e.IsDownloaded);
            if (first is not null)
            {
                PlayEpisode(first);
            }

            return;
        }

        var index = Episodes.IndexOf(current) + offset;
        if (index < 0 || index >= Episodes.Count)
        {
            return;
        }

        var next = Episodes[index];
        if (next.IsDownloaded)
        {
            PlayEpisode(next);
        }
    }

    // ----------------------------------------------------------------- misc

    private void SyncRows()
    {
        var models = _service.Subscriptions;

        // Remove the rows whose podcast is gone.
        foreach (var row in Podcasts.Where(p => models.All(m => m.Id != p.Model.Id)).ToList())
        {
            Podcasts.Remove(row);
            FilteredPodcasts.Remove(row);
        }

        // Add a row for every new podcast and refresh the ones we already have.
        foreach (var model in models)
        {
            var row = Podcasts.FirstOrDefault(p => p.Model.Id == model.Id);
            if (row is null)
            {
                row = new PodcastListItemViewModel(model, this);
                Podcasts.Add(row);
                _ = LoadCoverAsync(row);
            }
            else
            {
                row.Reload();
            }
        }

        RebuildPodcasts();
        RebuildEpisodes();

        // Show the episodes of the first podcast when nothing is picked yet. A search
        // keeps its own list of matches, so it does not pick one.
        if (SelectedPodcast is null && !HasSearch && FilteredPodcasts.Count > 0)
        {
            SelectedPodcast = FilteredPodcasts[0];
        }

        OnPropertyChanged(nameof(PodcastCountSummary));
        OnPropertyChanged(nameof(PodcastCount));
        OnPropertyChanged(nameof(HasPodcasts));
    }

    /// <summary>Rebuilds the list of podcasts from the search term.</summary>
    private void RebuildPodcasts()
    {
        var search = SearchText.Trim();

        FilteredPodcasts.Clear();
        foreach (var row in Podcasts)
        {
            // A podcast is kept when its own name carries the keyword, and also when
            // one of its episodes does — otherwise the episode that was found would
            // belong to a podcast the user cannot see.
            if (search.Length == 0 ||
                row.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                Matches(row, search).Count > 0)
            {
                FilteredPodcasts.Add(row);
            }
        }

        OnPropertyChanged(nameof(HasPodcasts));
        OnPropertyChanged(nameof(PodcastListEmptyMessage));
    }

    /// <summary>The episodes of the podcast whose title carries the keyword.</summary>
    private static List<PodcastEpisode> Matches(PodcastListItemViewModel podcast, string search) =>
        podcast.Model.Episodes
            .Where(e => e.Title.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>Rebuilds the list of episodes from the selected podcast and the filter.</summary>
    private void RebuildEpisodes()
    {
        var search = SearchText.Trim();
        var filter = Filter;

        // The rows are collected first and put into the list with one change: a feed
        // of thousands of episodes would otherwise raise a change per row, and the
        // list on the page would follow every one of them.
        var rows = new List<EpisodeListItemViewModel>();
        _matchPodcastCount = 0;

        if (search.Length > 0)
        {
            if (SelectedPodcast is { } picked)
            {
                // The result is narrowed down to the podcast that was picked. A podcast
                // whose own name carries the keyword shows all of its episodes — the
                // keyword named the podcast, not one of its episodes.
                var nameMatches = picked.Title.Contains(search, StringComparison.OrdinalIgnoreCase);
                var episodes = nameMatches
                    ? picked.Model.Episodes.ToList()
                    : Matches(picked, search);

                episodes = episodes.OrderByDescending(e => e.PublishedAt ?? DateTimeOffset.MinValue).ToList();

                if (episodes.Count > 0)
                {
                    _matchPodcastCount = 1;
                }

                AddEpisodes(
                    rows,
                    picked,
                    episodes,
                    filter,
                    nameMatches ? string.Empty : search,
                    showPodcastName: false);
            }
            else
            {
                // A search lists every episode that carries the keyword, from every
                // podcast that has one — in one list, newest first.
                var found = new List<(PodcastListItemViewModel Podcast, PodcastEpisode Model)>();

                foreach (var source in FilteredPodcasts)
                {
                    var matches = Matches(source, search);
                    if (matches.Count == 0)
                    {
                        continue;
                    }

                    _matchPodcastCount++;
                    found.AddRange(matches.Select(m => (source, m)));
                }

                foreach (var (podcast, model) in found
                             .OrderByDescending(x => x.Model.PublishedAt ?? DateTimeOffset.MinValue))
                {
                    AddEpisode(rows, podcast, model, filter, search, showPodcastName: ShowSearchSummary);
                }
            }
        }
        else if (SelectedPodcast is { } podcast)
        {
            var prefix = podcast.Model.Id + ":";
            var ids = podcast.Model.Episodes.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);

            // Drop the rows of this podcast whose episode is gone. The rows of the other
            // podcasts are kept: a download that is still running belongs to one of them.
            foreach (var key in _episodeRows.Keys
                         .Where(k => k.StartsWith(prefix, StringComparison.Ordinal) &&
                                     !ids.Contains(k[prefix.Length..]))
                         .ToList())
            {
                _episodeRows.Remove(key);
            }

            AddEpisodes(
                rows,
                podcast,
                podcast.Model.Episodes
                    .OrderByDescending(e => e.PublishedAt ?? DateTimeOffset.MinValue)
                    .ToList(),
                filter,
                search,
                showPodcastName: false);
        }

        // One change for the whole list.
        Episodes.Clear();
        Episodes.AddRange(rows);

        OnPropertyChanged(nameof(HasEpisodes));
        OnPropertyChanged(nameof(EpisodeListEmptyMessage));
        RaiseHeaderChanged();

        // The length of the episodes that are on disk is measured in the background.
        _ = MeasureDownloadedAsync();
    }

    /// <summary>
    /// Puts the episodes of one podcast into the list. The rows are taken from the
    /// cache, so a download that is running keeps its progress.
    /// </summary>
    private void AddEpisodes(
        List<EpisodeListItemViewModel> rows,
        PodcastListItemViewModel podcast,
        IReadOnlyList<PodcastEpisode> models,
        EpisodeFilter filter,
        string search,
        bool showPodcastName)
    {
        foreach (var model in models)
        {
            AddEpisode(rows, podcast, model, filter, search, showPodcastName);
        }
    }

    /// <summary>
    /// Puts one episode into the list. The row is taken from the cache, so a download
    /// that is running keeps its progress.
    /// </summary>
    private void AddEpisode(
        List<EpisodeListItemViewModel> rows,
        PodcastListItemViewModel podcast,
        PodcastEpisode model,
        EpisodeFilter filter,
        string search,
        bool showPodcastName)
    {
        var key = podcast.Model.Id + ":" + model.Id;

        if (!_episodeRows.TryGetValue(key, out var row))
        {
            row = new EpisodeListItemViewModel(model, podcast.Title, podcast.Model.Id, this);
            _episodeRows[key] = row;
        }
        else
        {
            // A refresh replaced the episode; show the new one.
            if (!ReferenceEquals(row.Model, model))
            {
                row.Model = model;
            }

            if (!string.Equals(row.PodcastTitle, podcast.Title, StringComparison.Ordinal))
            {
                row.PodcastTitle = podcast.Title;
            }

            row.Reload();
        }

        row.ShowPodcastName = showPodcastName;

        if (!row.Matches(filter, search))
        {
            return;
        }

        rows.Add(row);
    }

    /// <summary>Reports the parts of the header that depend on the search.</summary>
    private void RaiseHeaderChanged()
    {
        OnPropertyChanged(nameof(HasSearch));
        OnPropertyChanged(nameof(ShowSearchSummary));
        OnPropertyChanged(nameof(ShowPodcastHeader));
        OnPropertyChanged(nameof(HeaderTitle));
        OnPropertyChanged(nameof(HeaderMeta));
    }

    /// <summary>Re-reads the state of every episode row.</summary>
    private void ReloadEpisodes()
    {
        foreach (var row in Episodes)
        {
            row.Reload();
        }
    }

    private async Task LoadCoverAsync(PodcastListItemViewModel row)
    {
        var cover = await _covers.LoadAsync(row.Model.ImageUrl, CancellationToken.None);
        row.SetCover(cover);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var row in Podcasts)
        {
            row.Relocalise();
        }

        foreach (var row in Episodes)
        {
            row.Relocalise();
        }

        OnPropertyChanged(nameof(PodcastCountSummary));
        OnPropertyChanged(nameof(PodcastListEmptyMessage));
        OnPropertyChanged(nameof(EpisodeListEmptyMessage));

        // The message about the refresh is built from the texts of the language.
        NotifyRefreshStatus();

        RaiseHeaderChanged();
    }
}

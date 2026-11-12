using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>The filter applied to the subscription table.</summary>
public enum SubscriptionFilter
{
    All,
    RecentlyUpdated,
    TranscriptionBacklog,
    Broken,
}

/// <summary>Which overlay dialog is currently open.</summary>
public enum ManageDialog
{
    None,
    Edit,
    ConfirmRemove,
}

/// <summary>Drives the subscription management page.</summary>
public sealed partial class ManageViewModel : ObservableObject
{
    private readonly SubscriptionService _service;
    private readonly CoverImageLoader _covers;
    private readonly ITunesSearchClient _search;
    private CancellationTokenSource _cancellation = new();
    private CancellationTokenSource _searchCancellation = new();

    public ManageViewModel(SubscriptionService service, CoverImageLoader covers, ITunesSearchClient search)
    {
        _service = service;
        _covers = covers;
        _search = search;

        Subscriptions = new ObservableCollection<PodcastSubscriptionViewModel>();
        Filtered = new ObservableCollection<PodcastSubscriptionViewModel>();
        Categories = new ObservableCollection<string>();
        SearchResults = new ObservableCollection<PodcastSearchResultViewModel>();

        LocalizationService.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>All rows, including ones hidden by the current filter.</summary>
    public ObservableCollection<PodcastSubscriptionViewModel> Subscriptions { get; }

    /// <summary>The rows that pass the current search and filter; bound to the table.</summary>
    public ObservableCollection<PodcastSubscriptionViewModel> Filtered { get; }

    /// <summary>Categories already in use, offered in the category pickers.</summary>
    public ObservableCollection<string> Categories { get; }

    /// <summary>The podcasts returned by the last iTunes search.</summary>
    public ObservableCollection<PodcastSearchResultViewModel> SearchResults { get; }

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private SubscriptionFilter _filter = SubscriptionFilter.All;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private ManageDialog _dialog = ManageDialog.None;

    /// <summary>Keyword typed into the iTunes search box.</summary>
    [ObservableProperty]
    private string _searchTerm = string.Empty;

    /// <summary>True while the whole search area is open.</summary>
    [ObservableProperty]
    private bool _isAddPanelExpanded;

    /// <summary>True while a search is running.</summary>
    [ObservableProperty]
    private bool _isSearching;

    /// <summary>Message shown under the search box: progress, result count or failure.</summary>
    [ObservableProperty]
    private string _searchStatus = string.Empty;

    [ObservableProperty]
    private PodcastSubscriptionViewModel? _editing;

    [ObservableProperty]
    private string _editTitle = string.Empty;

    [ObservableProperty]
    private string _editCategory = string.Empty;

    [ObservableProperty]
    private string _editFeedUrl = string.Empty;

    // ------------------------------------------------------------- derived

    public int SelectedCount => Subscriptions.Count(s => s.IsSelected);

    /// <summary>"3 selected" — localized summary of the current selection.</summary>
    public string SelectedSummary => LocalizationService.Format("L.Manage.Selected", SelectedCount);

    /// <summary>The question shown in the unsubscribe confirmation dialog.</summary>
    public string RemoveMessage => SelectedCount == 1
        ? LocalizationService.Translate("L.Manage.RemoveMessageOne")
        : LocalizationService.Format("L.Manage.RemoveMessage", SelectedCount);

    /// <summary>True when every visible row is selected.</summary>
    public bool AreAllSelected
    {
        get
        {
            var visible = Filtered.ToList();
            return visible.Count > 0 && visible.All(s => s.IsSelected);
        }
        set
        {
            foreach (var row in Filtered)
            {
                row.IsSelected = value;
            }

            RaiseSelectionChanged();
        }
    }

    public bool IsFilterAll
    {
        get => Filter == SubscriptionFilter.All;
        set
        {
            if (value)
            {
                Filter = SubscriptionFilter.All;
                return;
            }

            // Without a filter every subscription is shown, so this chip cannot be
            // turned off: the button is put back into its checked state.
            if (Filter == SubscriptionFilter.All)
            {
                OnPropertyChanged(nameof(IsFilterAll));
            }
        }
    }

    public bool IsFilterRecentlyUpdated
    {
        get => Filter == SubscriptionFilter.RecentlyUpdated;
        set
        {
            if (value)
            {
                Filter = SubscriptionFilter.RecentlyUpdated;
            }
            else if (Filter == SubscriptionFilter.RecentlyUpdated)
            {
                // Turning the chip off shows every subscription again.
                Filter = SubscriptionFilter.All;
            }
        }
    }

    public bool IsFilterBacklog
    {
        get => Filter == SubscriptionFilter.TranscriptionBacklog;
        set
        {
            if (value)
            {
                Filter = SubscriptionFilter.TranscriptionBacklog;
            }
            else if (Filter == SubscriptionFilter.TranscriptionBacklog)
            {
                // Turning the chip off shows every subscription again.
                Filter = SubscriptionFilter.All;
            }
        }
    }

    public bool IsFilterBroken
    {
        get => Filter == SubscriptionFilter.Broken;
        set
        {
            if (value)
            {
                Filter = SubscriptionFilter.Broken;
            }
            else if (Filter == SubscriptionFilter.Broken)
            {
                // Turning the chip off shows every subscription again.
                Filter = SubscriptionFilter.All;
            }
        }
    }

    public bool IsDialogOpen => Dialog != ManageDialog.None;

    public bool IsEditDialog => Dialog == ManageDialog.Edit;

    public bool IsRemoveDialog => Dialog == ManageDialog.ConfirmRemove;

    /// <summary>"12 subscriptions" — badge next to the page title.</summary>
    public string CountSummary => LocalizationService.Format("L.Manage.CountBadge", Subscriptions.Count);

    /// <summary>Summary shown under the table.</summary>
    public string FooterSummary => LocalizationService.Format(
        "L.Manage.FooterCount",
        Subscriptions.Count,
        Subscriptions.Count(s => s.HasError),
        Subscriptions.Sum(s => s.PendingTranscriptionCount));

    /// <summary>True when there is a message to show under the search box.</summary>
    public bool HasSearchStatus => !string.IsNullOrEmpty(SearchStatus);

    /// <summary>
    /// True while the status belongs in the collapsed header. When the search area is
    /// open the status sits under the search box instead, so it is never shown twice.
    /// </summary>
    public bool IsStatusInHeader => HasSearchStatus && !IsAddPanelExpanded;

    /// <summary>True when the last search returned at least one podcast.</summary>
    public bool HasSearchResults => SearchResults.Count > 0;

    // ------------------------------------------------------- property hooks

    partial void OnSearchTextChanged(string value) => RebuildFilter();

    partial void OnFilterChanged(SubscriptionFilter value)
    {
        RebuildFilter();
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterRecentlyUpdated));
        OnPropertyChanged(nameof(IsFilterBacklog));
        OnPropertyChanged(nameof(IsFilterBroken));
    }

    partial void OnDialogChanged(ManageDialog value)
    {
        OnPropertyChanged(nameof(IsDialogOpen));
        OnPropertyChanged(nameof(IsEditDialog));
        OnPropertyChanged(nameof(IsRemoveDialog));
    }

    partial void OnSearchStatusChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchStatus));
        OnPropertyChanged(nameof(IsStatusInHeader));
    }

    partial void OnIsAddPanelExpandedChanged(bool value) => OnPropertyChanged(nameof(IsStatusInHeader));

    // ------------------------------------------------------------------ add

    /// <summary>
    /// Searches iTunes for podcasts matching the keyword. A new search cancels the one
    /// still running, so the results always belong to the last keyword typed.
    /// </summary>
    [RelayCommand]
    private async Task SearchAsync()
    {
        var term = SearchTerm.Trim();
        if (term.Length == 0)
        {
            SearchResults.Clear();
            OnPropertyChanged(nameof(HasSearchResults));
            SearchStatus = LocalizationService.Translate("L.Manage.NeedKeyword");
            return;
        }

        var cts = new CancellationTokenSource();
        var previous = _searchCancellation;
        _searchCancellation = cts;
        previous.Cancel();

        // A search always shows its outcome, so the area opens even when it was folded.
        IsAddPanelExpanded = true;

        IsSearching = true;
        SearchStatus = LocalizationService.Translate("L.Manage.Searching");

        // Drop the previous hits so the list never shows results for an older keyword.
        SearchResults.Clear();
        OnPropertyChanged(nameof(HasSearchResults));

        try
        {
            var results = await _search.SearchAsync(term, cts.Token);

            foreach (var result in results)
            {
                var row = new PodcastSearchResultViewModel(result) { Parent = this };
                row.IsSubscribed = _service.IsSubscribed(result.FeedUrl);
                SearchResults.Add(row);

                // The cover is decorative: a failed download must not fail the search.
                _ = LoadResultCoverAsync(row);
            }

            OnPropertyChanged(nameof(HasSearchResults));

            SearchStatus = SearchResults.Count > 0
                ? LocalizationService.Format("L.Manage.SearchResultCount", SearchResults.Count)
                : LocalizationService.Translate("L.Manage.NoResults");
        }
        catch (OperationCanceledException) when (!cts.IsCancellationRequested)
        {
            // The request timed out rather than being superseded by a newer search.
            SearchStatus = LocalizationService.Translate("L.Manage.NetworkError");
        }
        catch (OperationCanceledException)
        {
            // A newer search took over; the newer one reports the outcome.
        }
        catch (SearchException ex)
        {
            SearchStatus = ex.Message;
        }
        catch (HttpRequestException)
        {
            SearchStatus = LocalizationService.Translate("L.Manage.NetworkError");
        }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cts))
            {
                IsSearching = false;
            }
        }
    }

    /// <summary>Adds the podcast of a search result to the subscription list.</summary>
    public async Task AddSearchResultAsync(PodcastSearchResultViewModel row)
    {
        if (row.IsSubscribed)
        {
            StatusMessage = LocalizationService.Translate("L.Manage.AlreadySubscribedMessage");
            return;
        }

        row.IsBusy = true;
        StatusMessage = null;
        try
        {
            // The podcast's own genre becomes the subscription's category.
            var subscription = await _service.AddAsync(row.Model, row.Model.Genre, _cancellation.Token);
            SyncRows();
            row.IsSubscribed = true;
            StatusMessage = LocalizationService.Format("L.Manage.Added", subscription.Title);
        }
        catch (FeedException ex)
        {
            StatusMessage = LocalizationService.Format("L.Manage.AddFailed", ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            StatusMessage = LocalizationService.Translate("L.Manage.NetworkError");
        }
        finally
        {
            row.IsBusy = false;
        }
    }

    /// <summary>Opens or closes the whole search area.</summary>
    [RelayCommand]
    private void ToggleAddPanel() => IsAddPanelExpanded = !IsAddPanelExpanded;

    private async Task LoadResultCoverAsync(PodcastSearchResultViewModel row)
    {
        var cover = await _covers.LoadAsync(row.Model.ArtworkUrl, CancellationToken.None);
        row.SetCover(cover);
    }

    // -------------------------------------------------------------- refresh

    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        var targets = Filtered.ToList();
        await RefreshAsync(targets, _cancellation.Token);
    }

    [RelayCommand]
    private async Task RefreshSelectedAsync()
    {
        await RefreshAsync(Subscriptions.Where(s => s.IsSelected).ToList(), _cancellation.Token);
    }

    private async Task RefreshAsync(IReadOnlyList<PodcastSubscriptionViewModel> targets, CancellationToken ct)
    {
        if (targets.Count == 0)
        {
            return;
        }

        IsBusy = true;
        StatusMessage = null;
        try
        {
            foreach (var row in targets)
            {
                row.IsBusy = true;
                await _service.RefreshAsync(row.Model, _cancellation.Token);
                row.Reload();
                await LoadCoverAsync(row, _cancellation.Token);
            }

            await _service.SaveAsync(_cancellation.Token);
            OnPropertyChanged(nameof(FooterSummary));
            OnPropertyChanged(nameof(CountSummary));
            RefreshCategories();
        }
        finally
        {
            foreach (var row in targets)
            {
                row.IsBusy = false;
            }

            IsBusy = false;
        }
    }

    // ---------------------------------------------------------------- batch

    [RelayCommand]
    private void StartRemove()
    {
        if (SelectedCount == 0)
        {
            return;
        }

        Dialog = ManageDialog.ConfirmRemove;
    }

    [RelayCommand]
    private async Task ConfirmRemoveAsync()
    {
        var targets = Subscriptions.Where(s => s.IsSelected).ToList();
        foreach (var row in targets)
        {
            await _service.RemoveAsync(row.Model, _cancellation.Token);
            Subscriptions.Remove(row);
        }

        Dialog = ManageDialog.None;
        RebuildFilter();
        RaiseSelectionChanged();
        OnPropertyChanged(nameof(FooterSummary));
        OnPropertyChanged(nameof(CountSummary));
        RefreshCategories();
    }

    // ----------------------------------------------------------------- edit

    [RelayCommand]
    public void Edit(PodcastSubscriptionViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        Editing = row;
        EditTitle = row.Title;
        EditCategory = row.Category;
        EditFeedUrl = row.FeedUrl;
        Dialog = ManageDialog.Edit;
    }

    [RelayCommand]
    private async Task SaveEditAsync()
    {
        if (Editing is not { } row)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _service.UpdateAsync(row.Model, EditTitle, EditCategory, EditFeedUrl, _cancellation.Token);
            row.Reload();
            await LoadCoverAsync(row, _cancellation.Token);
            await _service.SaveAsync(_cancellation.Token);

            Dialog = ManageDialog.None;
            RefreshCategories();
            OnPropertyChanged(nameof(FooterSummary));
            OnPropertyChanged(nameof(CountSummary));
        }
        catch (FeedException ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CancelDialog()
    {
        Dialog = ManageDialog.None;
        Editing = null;
    }

    [RelayCommand]
    private void ClearStatus()
    {
        StatusMessage = null;
    }

    // ----------------------------------------------------------------- misc

    private bool Matches(PodcastSubscriptionViewModel? row)
    {
        if (row is null)
        {
            return false;
        }

        if (SearchText.Length > 0 &&
            !row.Title.Contains(SearchText, StringComparison.OrdinalIgnoreCase) &&
            !row.FeedUrl.Contains(SearchText, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return Filter switch
        {
            SubscriptionFilter.RecentlyUpdated => row.LatestEpisodeAt is { } date &&
                                                 DateTimeOffset.Now - date < TimeSpan.FromDays(7),
            SubscriptionFilter.TranscriptionBacklog => row.PendingTranscriptionCount > 0,
            SubscriptionFilter.Broken => row.HasError,
            _ => true,
        };
    }

    /// <summary>Loads the stored subscriptions the first time the page is shown.</summary>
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

    /// <summary>Recomputes which rows are visible under the current search and filter.</summary>
    private void RebuildFilter()
    {
        Filtered.Clear();
        foreach (var row in Subscriptions.Where(Matches))
        {
            Filtered.Add(row);
        }

        RaiseSelectionChanged();
    }

    /// <summary>Rebuilds the rows from the service's model list.</summary>
    private void SyncRows()
    {
        var models = _service.Subscriptions;

        // Remove rows whose subscription is gone.
        foreach (var row in Subscriptions.Where(s => models.All(m => m.Id != s.Model.Id)).ToList())
        {
            Subscriptions.Remove(row);
        }

        // Add rows for new subscriptions and refresh the ones we already have.
        foreach (var model in models)
        {
            var row = Subscriptions.FirstOrDefault(s => s.Model.Id == model.Id);
            if (row is null)
            {
                row = new PodcastSubscriptionViewModel(model) { Parent = this };
                row.PropertyChanged += OnRowPropertyChanged;
                Subscriptions.Add(row);
                _ = LoadCoverAsync(row, CancellationToken.None);
            }
            else
            {
                row.Reload();
            }
        }

        RebuildFilter();
        RaiseSelectionChanged();
        OnPropertyChanged(nameof(FooterSummary));
        OnPropertyChanged(nameof(CountSummary));
        RefreshCategories();
        RefreshSubscribedFlags();
    }

    /// <summary>Marks the search results whose podcast is already subscribed to.</summary>
    private void RefreshSubscribedFlags()
    {
        foreach (var row in SearchResults)
        {
            row.IsSubscribed = _service.IsSubscribed(row.Model.FeedUrl);
        }
    }

    private void RefreshCategories()
    {
        var categories = _service.Categories;
        Categories.Clear();
        foreach (var category in categories)
        {
            Categories.Add(category);
        }
    }

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedSummary));
        OnPropertyChanged(nameof(RemoveMessage));
        OnPropertyChanged(nameof(AreAllSelected));
    }

    private void OnRowPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PodcastSubscriptionViewModel.IsSelected))
        {
            RaiseSelectionChanged();
        }
    }

    private async Task LoadCoverAsync(PodcastSubscriptionViewModel row, CancellationToken ct)
    {
        var cover = await _covers.LoadAsync(row.Model.ImageUrl, ct);
        row.SetCover(cover);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var row in Subscriptions)
        {
            row.Relocalise();
        }

        foreach (var row in SearchResults)
        {
            row.Relocalise();
        }

        OnPropertyChanged(nameof(FooterSummary));
        OnPropertyChanged(nameof(CountSummary));
        OnPropertyChanged(nameof(SelectedSummary));
    }
}

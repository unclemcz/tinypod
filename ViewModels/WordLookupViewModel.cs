using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>
/// Drives the card that shows what the lookup answers about the word the user
/// clicked in the original text of the transcript. The source is the one the user
/// picked — the dictionary API or the translation API (an AI model).
///
/// A new lookup cancels the one that is still on its way, and a word that was looked
/// up before is answered from the cache. The source and its configuration are read
/// for every request; a change of either empties the cache.
/// </summary>
public sealed partial class WordLookupViewModel : ObservableObject
{
    /// <summary>How many words the cache keeps before it is emptied.</summary>
    private const int CacheLimit = 256;

    private readonly WordLookupService _lookup;

    /// <summary>The answers of the words that were looked up before.</summary>
    private readonly Dictionary<string, IReadOnlyList<DictionaryEntry>> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The source and configuration the cached answers came from.</summary>
    private string _cacheKey = string.Empty;

    /// <summary>The lookup that is on its way, if one is.</summary>
    private CancellationTokenSource? _cancellation;

    /// <summary>
    /// The lookup that is current. A result that belongs to an older one is
    /// dropped: the user has picked another word since.
    /// </summary>
    private int _generation;

    /// <summary>Why the lookup failed, as the API or the network put it.</summary>
    private string _errorDetail = string.Empty;

    public WordLookupViewModel(WordLookupService lookup)
    {
        _lookup = lookup;

        // The reason of a failure is shown as it arrives; it is put together again
        // when the language changes.
        LocalizationService.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ErrorText));
            OnPropertyChanged(nameof(ProxyHint));
        };
    }

    /// <summary>True while the card is shown.</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>The word that was clicked.</summary>
    [ObservableProperty]
    private string _word = string.Empty;

    /// <summary>True while the source is being asked.</summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>True when the source answered, but has no entry for the word.</summary>
    [ObservableProperty]
    private bool _isNotFound;

    /// <summary>The entries of the word, as the source gave them.</summary>
    public ObservableCollection<DictionaryEntry> Entries { get; } = new();

    /// <summary>True when the card has entries to show.</summary>
    public bool HasEntries => Entries.Count > 0;

    /// <summary>True when the lookup failed.</summary>
    public bool HasError => _errorDetail.Length > 0;

    /// <summary>"查询失败：…" — the reason the lookup failed.</summary>
    public string ErrorText => HasError
        ? LocalizationService.Format("L.Dictionary.Failed", _errorDetail)
        : string.Empty;

    /// <summary>
    /// Whether a proxy is in the way, shown under the reason of a failure. A proxy
    /// that cannot reach the source is a common cause of an SSL error, so the state
    /// of the network setting is what tells the user where to look. A lookup that
    /// works says nothing about the proxy.
    /// </summary>
    public string ProxyHint => HasError ? ProxySettingText() : string.Empty;

    /// <summary>The proxy of the network settings, written out for the card.</summary>
    private static string ProxySettingText() => HttpClientProvider.ProxyMode switch
    {
        ProxyMode.System => LocalizationService.Translate("L.Dictionary.ProxySystem"),
        ProxyMode.Custom => LocalizationService.Format(
            "L.Dictionary.ProxyCustom",
            $"{HttpClientProvider.ProxyHost}:{HttpClientProvider.ProxyPort}"),
        _ => LocalizationService.Translate("L.Dictionary.ProxyNone"),
    };

    /// <summary>
    /// Looks a word up and shows the answer. A lookup that is still on its way is
    /// cancelled, so the card always belongs to the word that was clicked last.
    /// </summary>
    public async Task LookupAsync(string word)
    {
        var query = word.Trim();

        if (query.Length == 0)
        {
            Dismiss();
            return;
        }

        var generation = ++_generation;
        _cancellation?.Cancel();

        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;

        Word = query;
        IsOpen = true;
        IsLoading = true;
        IsNotFound = false;
        SetError(string.Empty);
        ClearEntries();

        try
        {
            // Another source, or another configuration of it, is another set of
            // answers.
            var cacheKey = _lookup.CacheKey;

            if (!string.Equals(_cacheKey, cacheKey, StringComparison.Ordinal))
            {
                _cache.Clear();
                _cacheKey = cacheKey;
            }

            if (_cache.TryGetValue(query, out var cached))
            {
                Show(cached);
                return;
            }

            var answer = await _lookup.LookupAsync(query, cancellation.Token);

            if (generation != _generation)
            {
                // Another word was picked while this one was on its way.
                return;
            }

            if (!answer.Succeeded)
            {
                SetError(answer.Error);
                return;
            }

            Cache(query, answer.Entries);
            Show(answer.Entries);
        }
        catch (OperationCanceledException)
        {
            // Another word was picked, or the card was closed.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The lookup failed in a way the client did not foresee: the card says
            // so instead of standing on "Querying" for ever.
            if (generation == _generation)
            {
                SetError(ex.Message);
            }
        }
        finally
        {
            if (generation == _generation)
            {
                _cancellation = null;
                IsLoading = false;
            }

            cancellation.Dispose();
        }
    }

    /// <summary>Closes the card and stops the lookup that is on its way, if any.</summary>
    public void Dismiss()
    {
        _generation++;
        _cancellation?.Cancel();
        _cancellation = null;
        IsOpen = false;
        IsLoading = false;
    }

    /// <summary>The close button of the card.</summary>
    [RelayCommand]
    private void Close() => Dismiss();

    /// <summary>Puts the entries of an answer into the card.</summary>
    private void Show(IReadOnlyList<DictionaryEntry> entries)
    {
        ClearEntries();

        foreach (var entry in entries)
        {
            Entries.Add(entry);
        }

        OnPropertyChanged(nameof(HasEntries));
        IsNotFound = entries.Count == 0;
    }

    private void ClearEntries()
    {
        Entries.Clear();
        OnPropertyChanged(nameof(HasEntries));
    }

    private void SetError(string detail)
    {
        if (_errorDetail == detail)
        {
            return;
        }

        _errorDetail = detail;
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(ProxyHint));
    }

    private void Cache(string word, IReadOnlyList<DictionaryEntry> entries)
    {
        if (_cache.Count >= CacheLimit)
        {
            _cache.Clear();
        }

        _cache[word] = entries.ToArray();
    }
}

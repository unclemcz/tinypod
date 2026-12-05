using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using tinypod.Services;
using tinypod.ViewModels;

namespace tinypod.Views;

public partial class SettingsPage : UserControl
{
    /// <summary>
    /// True while the page puts the pickers on the settings that are in use. The
    /// selections the XAML makes are reported as well, and applying them would undo
    /// what was restored at startup.
    /// </summary>
    private bool _syncing;

    private readonly SettingsViewModel _viewModel;

    /// <summary>The categories of the nav, in the order they are shown.</summary>
    private readonly List<ToggleButton> _navButtons = new();

    public SettingsPage()
    {
        _syncing = true;

        InitializeComponent();

        _navButtons.AddRange(new ToggleButton[]
        {
            NavGeneral,
            NavNetwork,
            NavDownloads,
            NavTranscription,
            NavTranslation,
            NavLookup,
            NavStorage,
            NavAbout,
        });

        _viewModel = (App.Current as App)?.SettingsViewModel
                     ?? throw new InvalidOperationException("The application is not running.");
        DataContext = _viewModel;

        // The XAML picks the first entry of every box, which is reported as a change
        // of the selection. Put the boxes on the settings that are in use instead.
        SyncThemeSelector();
        SyncLanguageSelector();
        SyncDownloadDirectory();
        SyncModelFolder();
        SyncTranslationSettings();
        SyncProxySettings();

        _syncing = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        SyncThemeSelector();
        SyncLanguageSelector();
        SyncDownloadDirectory();
        SyncModelFolder();
        SyncTranslationSettings();
        SyncProxySettings();

        // The files on the disk are read again: the page may have been left while a
        // download was running.
        _ = _viewModel.RefreshStorageAsync();
    }

    /// <summary>Puts the theme picker on the theme that is in use.</summary>
    private void SyncThemeSelector()
    {
        var index = SettingsService.Theme switch
        {
            AppTheme.Light => 1,
            AppTheme.Dark => 2,
            _ => 0,
        };

        if (ThemeSelector.SelectedIndex != index)
        {
            ThemeSelector.SelectedIndex = index;
        }
    }

    /// <summary>Puts the language picker on the language that is in use.</summary>
    private void SyncLanguageSelector()
    {
        var index = LocalizationService.Language switch
        {
            AppLanguage.English => 1,
            _ => 0,
        };

        if (LanguageSelector.SelectedIndex != index)
        {
            LanguageSelector.SelectedIndex = index;
        }
    }

    /// <summary>Puts the download folder on the folder that is in use.</summary>
    private void SyncDownloadDirectory()
    {
        DownloadDirectoryBox.Text = SettingsService.DisplayPath(SettingsService.DownloadDirectory);
    }

    /// <summary>Puts the model folder on the folder that is in use.</summary>
    private void SyncModelFolder()
    {
        ModelFolderBox.Text = SettingsService.DisplayPath(SettingsService.ModelDirectory);
    }

    /// <summary>Puts the translation settings on the settings that are in use.</summary>
    private void SyncTranslationSettings()
    {
        // The pickers of the translation report the selection they are put on, which
        // would fill the endpoint and the model of the service over again.
        var wasSyncing = _syncing;
        _syncing = true;

        try
        {
            _viewModel.Initialise();

        }
        finally
        {
            _syncing = wasSyncing;
        }
    }

    /// <summary>Puts the proxy settings on the settings that are in use.</summary>
    private void SyncProxySettings()
    {
        var wasSyncing = _syncing;
        _syncing = true;

        try
        {
            var index = SettingsService.ProxyMode switch
            {
                ProxyMode.System => 1,
                ProxyMode.Custom => 2,
                _ => 0,
            };

            if (ProxySelector.SelectedIndex != index)
            {
                ProxySelector.SelectedIndex = index;
            }

            ProxyHostBox.Text = SettingsService.ProxyHost;
            ProxyPortBox.Value = SettingsService.ProxyPort;

            // The address of the proxy is only of use when the proxy of the user is.
            UpdateProxyFields();
        }
        finally
        {
            _syncing = wasSyncing;
        }
    }

    /// <summary>
    /// Enables the address and the port of the proxy only when the proxy of the
    /// user is used.
    /// </summary>
    private void UpdateProxyFields()
    {
        var custom = PickedProxyMode() == ProxyMode.Custom;

        ProxyHostBox.IsEnabled = custom;
        ProxyPortBox.IsEnabled = custom;
    }

    /// <summary>The proxy that is picked in the box.</summary>
    private ProxyMode PickedProxyMode()
    {
        if (ProxySelector.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse<ProxyMode>(tag, out var mode))
        {
            return mode;
        }

        return ProxyMode.None;
    }

    /// <summary>Applies the proxy that was picked in 网络 → 代理.</summary>
    private void OnProxyModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        UpdateProxyFields();

        ApplyProxy(PickedProxyMode());
    }

    /// <summary>Applies the address of the proxy when Enter is pressed in the box.</summary>
    private void OnProxyKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        ApplyProxy();
    }

    /// <summary>Applies the address of the proxy when the box is left.</summary>
    private void OnProxyLostFocus(object? sender, RoutedEventArgs e) => ApplyProxy();

    /// <summary>Applies the port of the proxy when it changes.</summary>
    private void OnProxyPortChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_syncing || e.NewValue is not { } value)
        {
            // The field is empty: nothing is stored, and the setting in use stays.
            return;
        }

        // The number is taken from the event: it reports the change before the
        // binding has put it into the view model.
        ApplyProxy(port: (int)value);
    }

    /// <summary>Stores the proxy settings.</summary>
    private void ApplyProxy(ProxyMode? mode = null, int? port = null)
    {
        SettingsService.SetProxy(
            mode ?? PickedProxyMode(),
            ProxyHostBox.Text,
            port ?? PickedProxyPort());

        // The boxes are put on the stored values: a port that was out of range is
        // shown the way it is kept.
        SyncProxySettings();
    }

    /// <summary>The port that is in the field, or the one that is in use.</summary>
    private int PickedProxyPort() =>
        ProxyPortBox.Value is { } value ? (int)value : SettingsService.ProxyPort;

    /// <summary>Applies the theme picked in 常规 → 界面主题 to the whole app.</summary>
    private void OnThemeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        if (sender is not ComboBox combo || combo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        if (item.Tag is string tag && Enum.TryParse<AppTheme>(tag, out var theme))
        {
            SettingsService.SetTheme(theme);
        }
    }

    /// <summary>Applies the language picked in 常规 → 界面语言 to the whole app.</summary>
    private void OnLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        if (sender is not ComboBox combo || combo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        if (item.Tag is string tag && Enum.TryParse<AppLanguage>(tag, out var language))
        {
            LocalizationService.SetLanguage(language);
        }
    }

    /// <summary>Applies the download folder when Enter is pressed in the box.</summary>
    private void OnDownloadDirectoryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        ApplyDownloadDirectory();
    }

    /// <summary>Lets the user pick the download folder.</summary>
    private async void OnBrowseDownloadDirectory(object? sender, RoutedEventArgs e)
    {
        var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider is null)
        {
            return;
        }

        try
        {
            var folders = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = LocalizationService.Translate("L.Downloads.Directory"),
                AllowMultiple = false,
            });

            var path = folders.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                SettingsService.SetDownloadDirectory(path);
                SyncDownloadDirectory();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The picker can be closed or fail; the folder that is in use stays.
        }
    }

    /// <summary>Stores the folder that was typed into the box.</summary>
    private void ApplyDownloadDirectory()
    {
        SettingsService.SetDownloadDirectory(DownloadDirectoryBox.Text);
        SyncDownloadDirectory();
    }

    /// <summary>Applies the model folder when Enter is pressed in the box.</summary>
    private void OnModelFolderKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        SettingsService.SetModelDirectory(ModelFolderBox.Text);
        SyncModelFolder();
    }

    /// <summary>Applies the translation settings when Enter is pressed in a box.</summary>
    private void OnTranslationKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        _viewModel.ApplyTranslationSettings();
    }

    /// <summary>Applies the translation settings when a box is left.</summary>
    private void OnTranslationLostFocus(object? sender, RoutedEventArgs e)
    {
        _viewModel.ApplyTranslationSettings();
    }

    /// <summary>Applies the dictionary address when Enter is pressed in the box.</summary>
    private void OnDictionaryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        _viewModel.ApplyDictionarySettings();
    }

    /// <summary>Applies the dictionary address when the box is left.</summary>
    private void OnDictionaryLostFocus(object? sender, RoutedEventArgs e)
    {
        _viewModel.ApplyDictionarySettings();
    }

    /// <summary>Fills in the endpoint and the model of the service that was picked.</summary>
    private void OnTranslationServiceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        _viewModel.ApplyServicePreset();
    }

    /// <summary>Stores the target language that was picked.</summary>
    private void OnTranslationLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        _viewModel.ApplyTranslationSettings();
    }

    /// <summary>
    /// Stores the source a word of the transcript is looked up in. The index is
    /// taken from the picker: the selection is reported before the binding has put
    /// it into the view model.
    /// </summary>
    private void OnLookupSourceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing || sender is not ComboBox combo)
        {
            return;
        }

        _viewModel.ApplyLookupSource(combo.SelectedIndex);
    }

    /// <summary>
    /// Stores how many requests may be on their way to the API at the same time.
    /// </summary>
    private void OnTranslationConcurrencyChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        // The number is taken from the field: it reports the change before the
        // binding has put it into the view model.
        _viewModel.ApplyTranslationConcurrency(e.NewValue);
    }

    /// <summary>Stores the engine the transcription runs on.</summary>
    private void OnTranscriptionEngineChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        _viewModel.ApplyTranscriptionEngine();
    }

    /// <summary>
    /// Takes the Whisper model that was picked. When it is not on disk, the app asks
    /// whether it should be downloaded.
    /// </summary>
    private void OnWhisperModelChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing || sender is not ComboBox combo)
        {
            return;
        }

        _viewModel.SelectWhisperModel(combo.SelectedIndex);
    }

    /// <summary>Remembers how wide the progress bar is, so the fill can be sized in pixels.</summary>
    private void OnModelProgressTrackSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        _viewModel.SetProgressTrackWidth(e.NewSize.Width);
    }

    // ------------------------------------------------------------ category nav

    /// <summary>
    /// Marks the category that was picked and scrolls the form to the card of it.
    /// </summary>
    private void OnNavClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button || button.Tag is not string key)
        {
            return;
        }

        // The nav is a group, so only the category that was picked is marked. The
        // button has already turned itself off (or on) when it was clicked.
        foreach (var item in _navButtons)
        {
            item.IsChecked = ReferenceEquals(item, button);
        }

        ScrollToSection(key);
    }

    /// <summary>Scrolls the form to the card of the category with that name.</summary>
    private void ScrollToSection(string key)
    {
        var card = key switch
        {
            "general" => GeneralCard,
            "network" => NetworkCard,
            "downloads" => DownloadsCard,
            "transcription" => TranscriptionCard,
            "translation" => TranslationCard,
            "lookup" => LookupCard,
            "storage" => StorageCard,
            "about" => AboutCard,
            _ => null,
        };

        if (card is null)
        {
            return;
        }

        // The card lies in the content of the scroll viewer, so its position inside
        // that content is the offset the scroll viewer has to be given.
        var position = card.TranslatePoint(new Point(0, 0), SettingsContent);
        if (position is null)
        {
            return;
        }

        // The last card cannot be scrolled to the top: the content ends before it.
        var limit = Math.Max(0, SettingsScroll.Extent.Height - SettingsScroll.Viewport.Height);
        var offset = Math.Min(Math.Max(0, position.Value.Y), limit);

        SettingsScroll.Offset = new Vector(0, offset);
    }
}

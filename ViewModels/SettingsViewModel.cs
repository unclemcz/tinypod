using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>Which overlay dialog of the settings page is open.</summary>
public enum SettingsDialog
{
    None,

    /// <summary>The outcome of a validation — the translation API or the dictionary.</summary>
    ValidationResult,

    ModelDownloadConfirm,
    ModelDownloadFinished,
    ModelDownloadFailed,
    CleanUpConfirm,
    CleanUpDone,
}

/// <summary>Drives the settings page.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    /// <summary>The word the dictionary is asked about when its address is checked.</summary>
    private const string DictionaryTestWord = "hello";

    /// <summary>The validation the result dialog belongs to.</summary>
    private enum ValidationSource
    {
        Translation,
        Dictionary,
        AiLookup,
    }

    private readonly TranslationClient _translation;
    private readonly WordLookupService _lookup;
    private readonly WhisperModelService _models;
    private readonly SubscriptionService _subscriptions;
    private readonly StorageService _storage;
    private readonly DownloadedLibrary _library;
    private CancellationTokenSource _cancellation = new();
    private CancellationTokenSource _modelCancellation = new();

    /// <summary>
    /// What the API answered, kept as it is: the text of the dialog is built from it,
    /// so it can be built again when the language changes.
    /// </summary>
    private bool? _outcome;

    /// <summary>The reply of the API, or the reason it did not answer.</summary>
    private string _detail = string.Empty;

    /// <summary>Which validation <see cref="_detail"/> came from.</summary>
    private ValidationSource _resultSource;

    /// <summary>The width of the progress bar of the model download, in pixels.</summary>
    private double _progressTrackWidth;

    /// <summary>The model the download is about, or was asked about.</summary>
    private WhisperModelInfo? _pendingModel;

    /// <summary>What the app has on the disk, grouped by podcast.</summary>
    private StorageSnapshot _snapshot = new(
        Array.Empty<StoragePodcast>(), new StorageUsage(0, 0, 0, 0));

    public SettingsViewModel(
        TranslationClient translation,
        WordLookupService lookup,
        WhisperModelService models,
        SubscriptionService subscriptions,
        StorageService storage,
        DownloadedLibrary library)
    {
        _translation = translation;
        _lookup = lookup;
        _models = models;
        _subscriptions = subscriptions;
        _storage = storage;
        _library = library;

        LocalizationService.LanguageChanged += OnLanguageChanged;
    }

    // ----------------------------------------------------------- translation

    /// <summary>The translation service in use; the index of the picker.</summary>
    [ObservableProperty]
    private int _translationServiceIndex;

    /// <summary>The address of the translation API.</summary>
    [ObservableProperty]
    private string _translationEndpoint = string.Empty;

    /// <summary>The model the translation API is asked for.</summary>
    [ObservableProperty]
    private string _translationModel = string.Empty;

    /// <summary>
    /// The hint in the model box. Ollama names no model of its own — the one it is
    /// asked for is a model that was pulled on the machine — so the box says what
    /// such a name looks like.
    /// </summary>
    public string TranslationModelPlaceholder =>
        TranslationPresets.IsOllama(ServiceAt(TranslationServiceIndex))
            ? LocalizationService.Translate("L.Translation.OllamaModelHint")
            : string.Empty;

    /// <summary>The key sent to the translation API.</summary>
    [ObservableProperty]
    private string _translationApiKey = string.Empty;

    /// <summary>The language the transcript is translated into; the index of the picker.</summary>
    [ObservableProperty]
    private int _translationTargetLanguageIndex;

    /// <summary>
    /// How many requests to the translation API may be on their way at the same time.
    /// </summary>
    [ObservableProperty]
    private int _translationConcurrency = SettingsService.DefaultTranslationConcurrency;

    // ---------------------------------------------------------------- lookup

    /// <summary>
    /// Where a word of the transcript is looked up. The index of the picker:
    /// 0 is the dictionary API, 1 is the translation API (an AI model).
    /// </summary>
    [ObservableProperty]
    private int _lookupSourceIndex;

    /// <summary>True when the dictionary API answers the lookups.</summary>
    public bool IsDictionaryLookup => LookupSourceIndex == 0;

    /// <summary>True when the translation API answers the lookups.</summary>
    public bool IsAiLookup => LookupSourceIndex == 1;

    /// <summary>The address of the dictionary the transcript page looks words up in.</summary>
    [ObservableProperty]
    private string _dictionaryEndpoint = string.Empty;

    /// <summary>True when the translation settings name an endpoint, a model and a key.</summary>
    public bool IsAiLookupConfigured =>
        TranslationEndpoint.Trim().Length > 0 &&
        TranslationModel.Trim().Length > 0 &&
        TranslationApiKey.Trim().Length > 0;

    /// <summary>
    /// "使用翻译接口：DeepSeek · deepseek-flash · 简体中文" — the service, the
    /// model and the language the AI lookup will use.
    /// </summary>
    public string AiLookupSummary
    {
        get
        {
            var parts = new List<string>(3);

            var name = LookupInterfaceName();
            if (name.Length > 0)
            {
                parts.Add(name);
            }

            var model = TranslationModel.Trim();
            if (model.Length > 0)
            {
                parts.Add(model);
            }

            parts.Add(LanguageNameAt(TranslationTargetLanguageIndex));

            return LocalizationService.Format("L.Lookup.AiSummary", string.Join(" · ", parts));
        }
    }

    /// <summary>
    /// The line under the summary: what the AI lookup is, or that the translation
    /// settings are not filled in yet.
    /// </summary>
    public string AiLookupHint => IsAiLookupConfigured
        ? LocalizationService.Translate("L.Lookup.AiHint")
        : LocalizationService.Translate("L.Lookup.AiMissingConfig");

    /// <summary>
    /// The interface of the AI lookup: the service of the settings, or its address
    /// when the service is a custom one.
    /// </summary>
    private string LookupInterfaceName()
    {
        var provider = ServiceAt(TranslationServiceIndex);

        return provider.Length == 0 || provider == TranslationPresets.Custom.Name
            ? TranslationEndpoint.Trim()
            : provider;
    }

    /// <summary>The name of the target language of the translation, localised.</summary>
    private static string LanguageNameAt(int index) => LanguageAt(index) switch
    {
        "en" => LocalizationService.Translate("L.Language.English"),
        "ja" => LocalizationService.Translate("L.Language.Japanese"),
        "ko" => LocalizationService.Translate("L.Language.Korean"),
        "zh-Hans" => LocalizationService.Translate("L.Language.SimplifiedChinese"),
        var code => TranslationLanguages.NameOf(code),
    };

    // ---------------------------------------------------------- transcription

    /// <summary>The engine the transcription runs on; the index of the picker.</summary>
    [ObservableProperty]
    private int _transcriptionEngineIndex;

    /// <summary>The Whisper model in use; the index of the picker.</summary>
    [ObservableProperty]
    private int _whisperModelIndex;

    /// <summary>The language of the audio; the index of the picker.</summary>
    [ObservableProperty]
    private int _audioLanguageIndex;

    /// <summary>True when the model of the picker is on disk.</summary>
    [ObservableProperty]
    private bool _isModelDownloaded;

    /// <summary>True while the model is being downloaded.</summary>
    [ObservableProperty]
    private bool _isDownloadingModel;

    /// <summary>
    /// The share of the download that is done, between 0 and 1. A negative number means
    /// the server did not say how long the file is.
    /// </summary>
    [ObservableProperty]
    private double _modelProgress;

    // --------------------------------------------------------------- dialog

    /// <summary>Which dialog is open.</summary>
    [ObservableProperty]
    private SettingsDialog _dialog = SettingsDialog.None;

    /// <summary>True while the API is being asked.</summary>
    [ObservableProperty]
    private bool _isValidating;

    /// <summary>True when the API answered as it should.</summary>
    [ObservableProperty]
    private bool _validationSucceeded;

    /// <summary>The headline of the dialog.</summary>
    [ObservableProperty]
    private string _dialogTitle = string.Empty;

    /// <summary>The detail of the dialog.</summary>
    [ObservableProperty]
    private string _dialogMessage = string.Empty;

    // -------------------------------------------------------------- derived

    /// <summary>True when the API answered with an error.</summary>
    public bool ValidationFailed => !IsValidating && !ValidationSucceeded;

    /// <summary>The word on the pill of the dialog.</summary>
    public string ResultPillText => IsValidating
        ? LocalizationService.Translate("L.Translation.ValidatingPill")
        : ValidationSucceeded
            ? LocalizationService.Translate("L.Translation.Success")
            : LocalizationService.Translate("L.Translation.Failed");

    /// <summary>True when the transcription runs on this machine.</summary>
    public bool IsLocalEngine => TranscriptionEngineIndex == 0;

    /// <summary>"已下载" or "未下载" — whether the model of the picker is on disk.</summary>
    public string ModelStateText => IsModelDownloaded
        ? LocalizationService.Translate("L.Common.Downloaded")
        : LocalizationService.Translate("L.Status.NotDownloaded");

    /// <summary>"约 75 MB" — how large the model of the picker is.</summary>
    public string ModelSizeText => LocalizationService.Format(
        "L.Transcription.ModelSize",
        EpisodeDownloadService.FormatSize(ModelAt(WhisperModelIndex).Size));

    /// <summary>The percentage of the download that is done.</summary>
    public string ModelProgressText => ModelProgress < 0
        ? LocalizationService.Translate("L.Transcription.DownloadingModelUnknown")
        : LocalizationService.Format("L.Transcription.DownloadingModel", (int)(ModelProgress * 100));

    /// <summary>The width of the filled part of the progress bar, in pixels.</summary>
    public double ModelProgressWidth =>
        Math.Max(0, _progressTrackWidth * Math.Clamp(ModelProgress, 0, 1));

    // --------------------------------------------------------------- storage

    /// <summary>True while the audio is being cleaned away.</summary>
    [ObservableProperty]
    private bool _isCleaning;

    /// <summary>
    /// The podcasts that have audio on the disk, one row each. They include the
    /// podcasts that were unsubscribed: their files are in the download folder too.
    /// </summary>
    public ObservableCollection<StoragePodcastViewModel> CleanUpPodcasts { get; } = new();

    /// <summary>The audio on the disk: "2.4 GB · 86 个文件".</summary>
    public string AudioUsageText => LocalizationService.Format(
        "L.Storage.AudioDetail", FormatSize(_snapshot.Usage.AudioBytes), _snapshot.Usage.AudioFiles);

    /// <summary>The transcripts on the disk: "48 MB · 12 集".</summary>
    public string TranscriptUsageText => LocalizationService.Format(
        "L.Storage.TranscriptsDetail", FormatSize(_snapshot.Usage.TranscriptBytes), _snapshot.Usage.TranscriptFiles);

    /// <summary>The audio and the transcripts together: "2.4 GB".</summary>
    public string TotalUsageText => FormatSize(_snapshot.Usage.TotalBytes);

    /// <summary>True when there is audio that can be cleaned away.</summary>
    public bool HasAudioToClean => _snapshot.Usage.AudioFiles > 0 && !IsCleaning;

    /// <summary>True when at least one podcast is ticked in the clean-up dialog.</summary>
    public bool CanCleanUpSelected => CleanUpPodcasts.Any(podcast => podcast.IsSelected);

    /// <summary>
    /// "已选 2 个播客 · 12 个文件 · 1.2 GB" — what the clean-up dialog would delete.
    /// </summary>
    public string SelectedCleanUpText
    {
        get
        {
            var selected = CleanUpPodcasts.Where(podcast => podcast.IsSelected).ToList();

            if (selected.Count == 0)
            {
                return LocalizationService.Translate("L.Storage.CleanUpNoneSelected");
            }

            return LocalizationService.Format(
                "L.Storage.CleanUpSelected",
                selected.Count,
                selected.Sum(podcast => podcast.AudioFiles),
                FormatSize(selected.Sum(podcast => podcast.AudioBytes)));
        }
    }

    /// <summary>True when a dialog is open.</summary>
    public bool IsDialogOpen => Dialog != SettingsDialog.None;

    /// <summary>True when the dialog shows the outcome of a validation.</summary>
    public bool IsValidationResult => Dialog == SettingsDialog.ValidationResult;

    /// <summary>True when the dialog asks whether the model should be downloaded.</summary>
    public bool IsModelDownloadConfirm => Dialog == SettingsDialog.ModelDownloadConfirm;

    /// <summary>True when the dialog asks whether the audio should be deleted.</summary>
    public bool IsCleanUpConfirm => Dialog == SettingsDialog.CleanUpConfirm;

    /// <summary>True when the dialog is only closed and not answered.</summary>
    public bool IsPlainDialog => !IsModelDownloadConfirm && !IsCleanUpConfirm;

    // ------------------------------------------------------- property hooks

    partial void OnIsValidatingChanged(bool value)
    {
        OnPropertyChanged(nameof(ResultPillText));
        OnPropertyChanged(nameof(ValidationFailed));
    }

    partial void OnDialogChanged(SettingsDialog value)
    {
        OnPropertyChanged(nameof(IsDialogOpen));
        OnPropertyChanged(nameof(IsValidationResult));
        OnPropertyChanged(nameof(IsModelDownloadConfirm));
        OnPropertyChanged(nameof(IsCleanUpConfirm));
        OnPropertyChanged(nameof(IsPlainDialog));
    }

    partial void OnValidationSucceededChanged(bool value)
    {
        OnPropertyChanged(nameof(ResultPillText));
        OnPropertyChanged(nameof(ValidationFailed));
    }

    partial void OnTranslationServiceIndexChanged(int value)
    {
        OnPropertyChanged(nameof(TranslationModelPlaceholder));
        OnPropertyChanged(nameof(AiLookupSummary));
        OnPropertyChanged(nameof(IsAiLookupConfigured));
        OnPropertyChanged(nameof(AiLookupHint));
    }

    partial void OnTranslationEndpointChanged(string value)
    {
        OnPropertyChanged(nameof(AiLookupSummary));
        OnPropertyChanged(nameof(IsAiLookupConfigured));
        OnPropertyChanged(nameof(AiLookupHint));
    }

    partial void OnTranslationModelChanged(string value)
    {
        OnPropertyChanged(nameof(AiLookupSummary));
        OnPropertyChanged(nameof(IsAiLookupConfigured));
        OnPropertyChanged(nameof(AiLookupHint));
    }

    partial void OnTranslationApiKeyChanged(string value)
    {
        OnPropertyChanged(nameof(IsAiLookupConfigured));
        OnPropertyChanged(nameof(AiLookupHint));
    }

    partial void OnTranslationTargetLanguageIndexChanged(int value) =>
        OnPropertyChanged(nameof(AiLookupSummary));

    partial void OnLookupSourceIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsDictionaryLookup));
        OnPropertyChanged(nameof(IsAiLookup));
        OnPropertyChanged(nameof(AiLookupSummary));
        OnPropertyChanged(nameof(AiLookupHint));
    }

    partial void OnTranscriptionEngineIndexChanged(int value) =>
        OnPropertyChanged(nameof(IsLocalEngine));

    partial void OnWhisperModelIndexChanged(int value)
    {
        OnPropertyChanged(nameof(ModelSizeText));
        OnPropertyChanged(nameof(ModelProgressWidth));
    }

    partial void OnIsModelDownloadedChanged(bool value) => OnPropertyChanged(nameof(ModelStateText));

    partial void OnModelProgressChanged(double value)
    {
        OnPropertyChanged(nameof(ModelProgressText));
        OnPropertyChanged(nameof(ModelProgressWidth));
    }

    partial void OnIsCleaningChanged(bool value) => OnPropertyChanged(nameof(HasAudioToClean));

    // ------------------------------------------------------------ translation

    /// <summary>Reads the stored settings into the page.</summary>
    public void Initialise()
    {
        TranslationServiceIndex = IndexOfService(SettingsService.TranslationProvider);
        TranslationEndpoint = SettingsService.TranslationEndpoint;
        TranslationModel = SettingsService.TranslationModel;
        TranslationApiKey = SettingsService.TranslationApiKey;
        TranslationTargetLanguageIndex = IndexOfLanguage(SettingsService.TranslationTargetLanguage);
        TranslationConcurrency = SettingsService.TranslationConcurrency;

        LookupSourceIndex = SettingsService.LookupSource == LookupSource.Ai ? 1 : 0;
        DictionaryEndpoint = SettingsService.DictionaryEndpoint;

        TranscriptionEngineIndex = SettingsService.TranscriptionEngine == WhisperEngine.OpenAi ? 1 : 0;
        WhisperModelIndex = IndexOfModel(SettingsService.WhisperModel);
        AudioLanguageIndex = 0;

        IsModelDownloaded = _models.IsDownloaded(ModelAt(WhisperModelIndex));
    }

    /// <summary>Stores the translation settings that are on the page.</summary>
    public void ApplyTranslationSettings()
    {
        SettingsService.SetTranslation(
            ServiceAt(TranslationServiceIndex),
            TranslationEndpoint,
            TranslationModel,
            TranslationApiKey,
            LanguageAt(TranslationTargetLanguageIndex));
    }

    /// <summary>
    /// Stores how many requests may be on their way to the API at the same time. The
    /// number is the one the field shows, not the one of the view model: the field
    /// reports its change before the binding has put it into the view model.
    ///
    /// A number outside of what is allowed falls back to the nearest one that is, and
    /// the field shows it.
    /// </summary>
    public void ApplyTranslationConcurrency(decimal? number)
    {
        if (number is not { } value)
        {
            // The field is empty: nothing is stored, and the setting in use stays.
            return;
        }

        var allowed = Math.Clamp(
            (int)value,
            SettingsService.MinTranslationConcurrency,
            SettingsService.MaxTranslationConcurrency);

        if (allowed != TranslationConcurrency)
        {
            TranslationConcurrency = allowed;
        }

        SettingsService.SetTranslationConcurrency(allowed);
    }

    /// <summary>
    /// Puts back the configuration of the service that was picked: the endpoint,
    /// the model and the key that were configured for it the last time, or the ones
    /// its preset is known for when it was never configured. All of them can be
    /// changed afterwards, and the configuration of the service that is left is
    /// kept for the next time it is picked.
    /// </summary>
    public void ApplyServicePreset()
    {
        var preset = TranslationPresets.All[Math.Clamp(TranslationServiceIndex, 0, TranslationPresets.All.Count - 1)];
        var saved = SettingsService.GetTranslationProfile(preset.Name);

        TranslationEndpoint = saved?.Endpoint ?? preset.Endpoint;
        TranslationModel = saved?.Model ?? preset.Model;
        TranslationApiKey = saved?.ApiKey ?? preset.ApiKey;

        ApplyTranslationSettings();
    }

    // ------------------------------------------------------------- dictionary

    /// <summary>
    /// Stores the address of the dictionary. An empty box falls back to the default
    /// address, and the box shows the one that is in use.
    /// </summary>
    public void ApplyDictionarySettings()
    {
        SettingsService.SetDictionaryEndpoint(DictionaryEndpoint);
        DictionaryEndpoint = SettingsService.DictionaryEndpoint;
    }

    /// <summary>Stores the source the lookup of the transcript page uses.</summary>
    public void ApplyLookupSource(int index)
    {
        var picked = index == 1 ? 1 : 0;

        if (LookupSourceIndex != picked)
        {
            LookupSourceIndex = picked;
        }

        SettingsService.SetLookupSource(
            picked == 1 ? LookupSource.Ai : LookupSource.Dictionary);
    }

    // ---------------------------------------------------------- transcription

    /// <summary>Stores the engine the transcription runs on.</summary>
    public void ApplyTranscriptionEngine()
    {
        SettingsService.SetTranscriptionEngine(
            TranscriptionEngineIndex == 0 ? WhisperEngine.Local : WhisperEngine.OpenAi);
    }

    /// <summary>
    /// Takes the model that was picked. The model is remembered, and when it is not on
    /// disk the app asks whether it should be downloaded.
    /// </summary>
    public void SelectWhisperModel(int index)
    {
        WhisperModelIndex = index;

        var model = ModelAt(index);
        SettingsService.SetWhisperModel(model.Name);

        IsModelDownloaded = _models.IsDownloaded(model);
        ModelProgress = 0;

        if (IsModelDownloaded || !IsLocalEngine)
        {
            return;
        }

        // The model is not on disk: ask whether it should be downloaded.
        _pendingModel = model;

        DialogTitle = LocalizationService.Translate("L.Transcription.ModelConfirmTitle");
        DialogMessage = LocalizationService.Format(
            "L.Transcription.ModelConfirmMessage",
            model.Name,
            EpisodeDownloadService.FormatSize(model.Size));

        Dialog = SettingsDialog.ModelDownloadConfirm;
    }

    /// <summary>Remembers how wide the progress bar is, so the fill can be sized in pixels.</summary>
    public void SetProgressTrackWidth(double width)
    {
        _progressTrackWidth = Math.Max(0, width);
        OnPropertyChanged(nameof(ModelProgressWidth));
    }

    // -------------------------------------------------------------- validate

    /// <summary>
    /// Asks the API whether the settings work. The outcome is shown in a dialog: what
    /// the API answered when it works, why it did not answer when it does not.
    /// </summary>
    [RelayCommand]
    private async Task ValidateTranslationAsync()
    {
        ApplyTranslationSettings();

        BeginValidation(ValidationSource.Translation);

        try
        {
            var endpoint = TranslationEndpoint.Trim();
            var model = TranslationModel.Trim();
            var key = TranslationApiKey.Trim();

            if (endpoint.Length == 0 || model.Length == 0 || key.Length == 0)
            {
                ShowResult(false, LocalizationService.Translate("L.Translation.MissingConfig"));
                return;
            }

            if (!IsHttpEndpoint(endpoint))
            {
                ShowResult(false, LocalizationService.Translate("L.Translation.BadEndpoint"));
                return;
            }

            var answer = await _translation.CheckAsync(
                endpoint,
                key,
                model,
                ServiceAt(TranslationServiceIndex),
                _cancellation.Token);
            ShowResult(answer.Succeeded, answer.Succeeded ? answer.Text : answer.Error);
        }
        catch (OperationCanceledException) when (!_cancellation.IsCancellationRequested)
        {
            // The request timed out rather than being cancelled.
            ShowResult(false, LocalizationService.Translate("L.Translation.Timeout"));
        }
        catch (OperationCanceledException)
        {
            ShowResult(false, LocalizationService.Translate("L.Translation.Cancelled"));
        }
        catch (HttpRequestException ex)
        {
            ShowResult(false, ex.Message);
        }
        catch (UriFormatException)
        {
            ShowResult(false, LocalizationService.Translate("L.Translation.BadEndpoint"));
        }
        finally
        {
            IsValidating = false;
        }
    }

    /// <summary>
    /// Asks the source the lookup uses whether it works. The dictionary is tried
    /// with one short word; an answer without entries still proves that the
    /// dictionary is there, so it is a success with a note that the entry was
    /// empty. The AI is asked to look the same word up, so the validation is the
    /// request the transcript page makes — not only a check that the chat API is
    /// reachable.
    /// </summary>
    [RelayCommand]
    private async Task ValidateLookupAsync()
    {
        ApplyLookupSource(LookupSourceIndex);

        var source = IsAiLookup
            ? ValidationSource.AiLookup
            : ValidationSource.Dictionary;

        BeginValidation(source);

        try
        {
            if (IsAiLookup)
            {
                // The fields of the page are the configuration the lookup will
                // use, so they are stored before the model is asked.
                ApplyTranslationSettings();

                var endpoint = TranslationEndpoint.Trim();
                var model = TranslationModel.Trim();
                var key = TranslationApiKey.Trim();

                if (endpoint.Length == 0 || model.Length == 0 || key.Length == 0)
                {
                    ShowResult(
                        false,
                        LocalizationService.Translate("L.Translation.MissingConfig"));
                    return;
                }

                if (!IsHttpEndpoint(endpoint))
                {
                    ShowResult(
                        false,
                        LocalizationService.Translate("L.Translation.BadEndpoint"));
                    return;
                }
            }
            else
            {
                ApplyDictionarySettings();

                if (!IsHttpEndpoint(DictionaryEndpoint.Trim()))
                {
                    ShowResult(
                        false,
                        LocalizationService.Translate("L.Dictionary.BadEndpoint"));
                    return;
                }
            }

            var answer = await _lookup.LookupAsync(DictionaryTestWord, _cancellation.Token);

            ShowResult(
                answer.Succeeded,
                answer.Succeeded ? Describe(answer.Entries) : answer.Error);
        }
        catch (OperationCanceledException) when (!_cancellation.IsCancellationRequested)
        {
            ShowResult(false, LocalizationService.Translate("L.Dictionary.Timeout"));
        }
        catch (OperationCanceledException)
        {
            ShowResult(false, LocalizationService.Translate("L.Translation.Cancelled"));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowResult(false, ex.Message);
        }
        finally
        {
            IsValidating = false;
        }
    }

    // ------------------------------------------------------------ model files

    /// <summary>Downloads the model the dialog is about.</summary>
    [RelayCommand]
    private async Task ConfirmModelDownloadAsync()
    {
        if (_pendingModel is not { } model)
        {
            Dialog = SettingsDialog.None;
            return;
        }

        Dialog = SettingsDialog.None;

        await DownloadModelAsync(model);
    }

    /// <summary>Leaves the model alone.</summary>
    [RelayCommand]
    private void CancelModelDownload()
    {
        _pendingModel = null;
        Dialog = SettingsDialog.None;
    }

    /// <summary>Stops the download that is running.</summary>
    [RelayCommand]
    private void CancelModelDownloadProgress() => _modelCancellation.Cancel();

    /// <summary>Closes the dialog.</summary>
    [RelayCommand]
    private void CloseDialog() => Dialog = SettingsDialog.None;

    /// <summary>Downloads the model and reports the progress.</summary>
    private async Task DownloadModelAsync(WhisperModelInfo model)
    {
        IsDownloadingModel = true;
        ModelProgress = 0;

        _modelCancellation = new CancellationTokenSource();

        try
        {
            // Created on the UI thread, so the progress is reported back onto it.
            var progress = new Progress<double>(value => ModelProgress = value);

            await _models.DownloadAsync(model, progress, _modelCancellation.Token);

            IsModelDownloaded = true;
            ModelProgress = 1;

            DialogTitle = LocalizationService.Translate("L.Transcription.ModelDownloadedTitle");
            DialogMessage = LocalizationService.Format("L.Transcription.ModelDownloadedMessage", model.Name);
            Dialog = SettingsDialog.ModelDownloadFinished;
        }
        catch (OperationCanceledException)
        {
            // A cancelled download is not a failure: the model is simply not there.
            IsModelDownloaded = _models.IsDownloaded(model);
        }
        catch (Exception ex) when (ex is HttpRequestException or ModelException or IOException)
        {
            IsModelDownloaded = _models.IsDownloaded(model);

            DialogTitle = LocalizationService.Translate("L.Transcription.ModelDownloadFailedTitle");
            DialogMessage = LocalizationService.Format("L.Transcription.ModelDownloadFailed", ex.Message);
            Dialog = SettingsDialog.ModelDownloadFailed;
        }
        finally
        {
            IsDownloadingModel = false;
        }
    }

    // --------------------------------------------------------------- storage

    /// <summary>Reads what is on the disk again.</summary>
    public async Task RefreshStorageAsync()
    {
        // The subscriptions hold the paths of the files, so they have to be there
        // before anything can be measured.
        await _subscriptions.EnsureLoadedAsync();

        // The library walks the download folder as well as the subscriptions, so the
        // audio of a podcast that was unsubscribed is measured too.
        _snapshot = _storage.Measure(_library.Discover());

        OnPropertyChanged(nameof(AudioUsageText));
        OnPropertyChanged(nameof(TranscriptUsageText));
        OnPropertyChanged(nameof(TotalUsageText));
        OnPropertyChanged(nameof(HasAudioToClean));
    }

    /// <summary>
    /// Lists the podcasts whose audio is on the disk and asks which of them to clean:
    /// the ones that are dropped from the store as well as the ones still subscribed.
    /// </summary>
    [RelayCommand]
    private async Task CleanUpAsync()
    {
        // The dialog quotes what is on the disk right now: a download may have run
        // while the page was open.
        await RefreshStorageAsync();

        BuildCleanUpPodcasts();

        if (CleanUpPodcasts.Count == 0)
        {
            DialogTitle = LocalizationService.Translate("L.Storage.CleanUpTitle");
            DialogMessage = LocalizationService.Translate("L.Storage.NothingToClean");
            Dialog = SettingsDialog.CleanUpDone;
            return;
        }

        var files = CleanUpPodcasts.Sum(podcast => podcast.AudioFiles);
        var bytes = CleanUpPodcasts.Sum(podcast => podcast.AudioBytes);

        // The audio is deleted, the text is kept: the dialog says so before it
        // happens, not afterwards.
        DialogTitle = LocalizationService.Translate("L.Storage.CleanUpTitle");
        DialogMessage = LocalizationService.Format(
            "L.Storage.CleanUpConfirm",
            CleanUpPodcasts.Count,
            files,
            FormatSize(bytes));
        Dialog = SettingsDialog.CleanUpConfirm;
    }

    /// <summary>Deletes the downloaded audio of the ticked podcasts, keeping the transcripts.</summary>
    [RelayCommand]
    private async Task ConfirmCleanUpAsync()
    {
        if (IsCleaning)
        {
            return;
        }

        var selected = CleanUpPodcasts.Where(podcast => podcast.IsSelected).ToList();

        if (selected.Count == 0)
        {
            return;
        }

        IsCleaning = true;
        Dialog = SettingsDialog.None;

        try
        {
            var result = _storage.CleanAudio(selected.Select(podcast => podcast.Source));

            // The flags of the episodes changed, so the counters of the podcasts —
            // which the management page shows — follow them.
            foreach (var podcast in _subscriptions.Subscriptions)
            {
                podcast.DownloadedCount = podcast.Episodes.Count(e => e.IsDownloaded);
            }

            // The flags are stored, so the episodes are not downloaded any more after
            // a restart.
            await _subscriptions.SaveAsync();

            await RefreshStorageAsync();

            DialogTitle = LocalizationService.Translate("L.Storage.CleanUpTitle");
            DialogMessage = LocalizationService.Format(
                "L.Storage.CleanUpDone", result.DeletedFiles, FormatSize(result.FreedBytes));
            Dialog = SettingsDialog.CleanUpDone;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DialogTitle = LocalizationService.Translate("L.Storage.CleanUpTitle");
            DialogMessage = ex.Message;
            Dialog = SettingsDialog.CleanUpDone;
        }
        finally
        {
            IsCleaning = false;
        }
    }

    /// <summary>Fills the list of the clean-up dialog from what was measured.</summary>
    private void BuildCleanUpPodcasts()
    {
        foreach (var row in CleanUpPodcasts)
        {
            row.PropertyChanged -= OnCleanUpPodcastChanged;
        }

        CleanUpPodcasts.Clear();

        foreach (var podcast in _snapshot.Podcasts)
        {
            var row = new StoragePodcastViewModel(podcast);

            UpdateCleanUpPodcast(row);

            row.PropertyChanged += OnCleanUpPodcastChanged;
            CleanUpPodcasts.Add(row);
        }

        NotifyCleanUpSelection();
    }

    /// <summary>Puts the size of a podcast into the row, in the language that is on.</summary>
    private static void UpdateCleanUpPodcast(StoragePodcastViewModel row)
    {
        row.Detail = LocalizationService.Format(
            "L.Storage.CleanUpPodcastDetail", row.AudioFiles, FormatSize(row.AudioBytes));
    }

    /// <summary>A tick in the list changes what the dialog would delete.</summary>
    private void OnCleanUpPodcastChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StoragePodcastViewModel.IsSelected))
        {
            NotifyCleanUpSelection();
        }
    }

    private void NotifyCleanUpSelection()
    {
        OnPropertyChanged(nameof(CanCleanUpSelected));
        OnPropertyChanged(nameof(SelectedCleanUpText));
    }

    /// <summary>Leaves the audio alone.</summary>
    [RelayCommand]
    private void CancelCleanUp() => Dialog = SettingsDialog.None;

    /// <summary>A size with its unit, the way the cards of the history page show it.</summary>
    private static string FormatSize(long bytes)
    {
        const double Megabyte = 1024 * 1024;
        const double Gigabyte = 1024 * 1024 * 1024;

        if (bytes >= Gigabyte)
        {
            return (bytes / Gigabyte).ToString("0.0", CultureInfo.CurrentCulture) + " " +
                   LocalizationService.Translate("L.Common.Gigabytes");
        }

        if (bytes >= Megabyte)
        {
            return (bytes / Megabyte).ToString("0.0", CultureInfo.CurrentCulture) + " " +
                   LocalizationService.Translate("L.Common.Megabytes");
        }

        if (bytes >= 1024)
        {
            return (bytes / 1024.0).ToString("0.0", CultureInfo.CurrentCulture) + " " +
                   LocalizationService.Translate("L.Common.Kilobytes");
        }

        return bytes.ToString(CultureInfo.CurrentCulture) + " " +
               LocalizationService.Translate("L.Common.Bytes");
    }

    // ------------------------------------------------------------ validation

    /// <summary>Opens the result dialog for a validation that is about to run.</summary>
    private void BeginValidation(ValidationSource source)
    {
        _resultSource = source;
        _outcome = null;
        _detail = string.Empty;
        ValidationSucceeded = false;
        IsValidating = true;

        DialogTitle = LocalizationService.Translate(TitleKey(source));
        DialogMessage = LocalizationService.Translate(ValidatingKey(source));
        Dialog = SettingsDialog.ValidationResult;
    }

    private static string TitleKey(ValidationSource source) => source switch
    {
        ValidationSource.AiLookup => "L.Lookup.AiResultTitle",
        ValidationSource.Dictionary => "L.Dictionary.ResultTitle",
        _ => "L.Translation.ResultTitle",
    };

    private static string ValidatingKey(ValidationSource source) => source switch
    {
        ValidationSource.AiLookup => "L.Lookup.AiValidatingHint",
        ValidationSource.Dictionary => "L.Dictionary.ValidatingHint",
        _ => "L.Translation.ValidatingHint",
    };

    /// <summary>True when the address is one the HTTP client can post to.</summary>
    private static bool IsHttpEndpoint(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// One line about what the source answered for the test word — what the result
    /// dialog shows when the source works.
    /// </summary>
    private static string Describe(IReadOnlyList<DictionaryEntry> entries)
    {
        if (entries.Count == 0)
        {
            return LocalizationService.Translate("L.Dictionary.EmptyResult");
        }

        var entry = entries[0];
        var parts = new List<string>(3);

        if (entry.Word.Length > 0)
        {
            parts.Add(entry.Word);
        }

        if (entry.Phonetic.Length > 0)
        {
            parts.Add($"[{entry.Phonetic}]");
        }

        if (entry.Translation.Length > 0)
        {
            parts.Add(entry.Translation.Replace("\n", " / "));
        }

        var summary = string.Join(" · ", parts);

        if (summary.Length == 0)
        {
            return LocalizationService.Translate("L.Dictionary.EmptyResult");
        }

        const int maxSummary = 240;

        return summary.Length <= maxSummary ? summary : summary[..maxSummary] + "…";
    }

    /// <summary>Remembers the outcome and shows it.</summary>
    private void ShowResult(bool succeeded, string detail)
    {
        _outcome = succeeded;
        _detail = detail;

        UpdateResultText();
    }

    /// <summary>Builds the text of the dialog from the outcome of the validation.</summary>
    private void UpdateResultText()
    {
        if (_outcome is null && !IsValidating)
        {
            // No validation has run since the app started.
            return;
        }

        DialogTitle = LocalizationService.Translate(TitleKey(_resultSource));

        if (_outcome is not { } outcome)
        {
            // The validation is still running: the hint is the text of the dialog.
            DialogMessage = LocalizationService.Translate(ValidatingKey(_resultSource));
            return;
        }

        DialogMessage = LocalizationService.Format(
            _resultSource switch
            {
                ValidationSource.AiLookup => outcome
                    ? "L.Lookup.AiValidateSucceeded"
                    : "L.Lookup.AiValidateFailed",
                ValidationSource.Dictionary => outcome
                    ? "L.Dictionary.ValidateSucceeded"
                    : "L.Dictionary.ValidateFailed",
                _ => outcome
                    ? "L.Translation.ValidateSucceeded"
                    : "L.Translation.ValidateFailed",
            },
            _detail);

        ValidationSucceeded = outcome;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(ResultPillText));
        OnPropertyChanged(nameof(TranslationModelPlaceholder));
        OnPropertyChanged(nameof(ModelStateText));
        OnPropertyChanged(nameof(ModelSizeText));
        OnPropertyChanged(nameof(ModelProgressText));
        OnPropertyChanged(nameof(AudioUsageText));
        OnPropertyChanged(nameof(TranscriptUsageText));
        OnPropertyChanged(nameof(TotalUsageText));
        OnPropertyChanged(nameof(AiLookupSummary));
        OnPropertyChanged(nameof(AiLookupHint));

        foreach (var row in CleanUpPodcasts)
        {
            UpdateCleanUpPodcast(row);
        }

        NotifyCleanUpSelection();
        UpdateResultText();
    }

    // -------------------------------------------------------------- helpers

    /// <summary>The index of the service with that name; the first one when there is none.</summary>
    private static int IndexOfService(string? name)
    {
        for (var i = 0; i < TranslationPresets.All.Count; i++)
        {
            if (string.Equals(TranslationPresets.All[i].Name, name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>The name of the service at that index.</summary>
    private static string ServiceAt(int index) =>
        TranslationPresets.All[Math.Clamp(index, 0, TranslationPresets.All.Count - 1)].Name;

    /// <summary>The index of the language with that code; the first one when there is none.</summary>
    private static int IndexOfLanguage(string? code)
    {
        for (var i = 0; i < TranslationLanguages.Codes.Count; i++)
        {
            if (string.Equals(TranslationLanguages.Codes[i], code, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>The code of the language at that index.</summary>
    private static string LanguageAt(int index) =>
        TranslationLanguages.Codes[Math.Clamp(index, 0, TranslationLanguages.Codes.Count - 1)];

    /// <summary>The index of the model with that name; the first one when there is none.</summary>
    private static int IndexOfModel(string? name)
    {
        for (var i = 0; i < WhisperModelService.Models.Count; i++)
        {
            if (string.Equals(WhisperModelService.Models[i].Name, name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>The model at that index.</summary>
    private static WhisperModelInfo ModelAt(int index) =>
        WhisperModelService.Models[Math.Clamp(index, 0, WhisperModelService.Models.Count - 1)];
}

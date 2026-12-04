using System.Collections.ObjectModel;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>Which panes the transcript page shows.</summary>
public enum TranscriptViewMode
{
    /// <summary>Only the text as it was spoken.</summary>
    Original,

    /// <summary>The text and its translation, side by side.</summary>
    Bilingual,

    /// <summary>Only the translation.</summary>
    Translation,

    /// <summary>The notes the publisher put into the feed of the episode.</summary>
    Shownotes,

    /// <summary>The summary of the text, written by the model of the settings.</summary>
    Summary,
}

/// <summary>Drives the transcript page: the episode that is shown, its transcript and
/// the work that produces it.</summary>
public sealed partial class TranscriptViewModel : ObservableObject
{
    private readonly SubscriptionService _service;
    private readonly DownloadedLibrary _library;
    private readonly TranscriptService _transcripts;
    private readonly WhisperModelService _models;
    private readonly WhisperTranscriber _transcriber;
    private readonly TranscriptTranslator _translator;
    private readonly TranscriptSummarizer _summarizer;
    private readonly AudioConverter _converter;
    private readonly PlayerViewModel _player;

    private CancellationTokenSource _cancellation = new();

    /// <summary>The episode the page should show as soon as the list of them is there.</summary>
    private PodcastEpisode? _pendingEpisode;

    /// <summary>
    /// True while the page changes the selection itself. The player is then left
    /// alone: the page follows the player, it does not lead it.
    /// </summary>
    private bool _syncingSelection;

    /// <summary>The width of the progress bar, in pixels.</summary>
    private double _progressTrackWidth;

    /// <summary>The segment the playback is at; the panes follow it.</summary>
    private TranscriptSegmentViewModel? _currentSegment;

    /// <summary>
    /// True when a scroll of the user turned the follow of the playback off.
    /// The follow is then put on again when the panes are scrolled back to the
    /// end — unless the user has put it off with the checkbox itself.
    /// </summary>
    private bool _scrollTurnedFollowOff;

    /// <summary>
    /// The segment the playback is at. The page scrolls its panes to it when
    /// they get a height, so the page does not open at the top of the transcript.
    /// </summary>
    public TranscriptSegmentViewModel? CurrentSegment => _currentSegment;

    /// <summary>
    /// The word the user clicked in the original text, and what the dictionary says
    /// about it. The page opens its card from this.
    /// </summary>
    public WordLookupViewModel Lookup { get; }

    public TranscriptViewModel(
        SubscriptionService service,
        DownloadedLibrary library,
        TranscriptService transcripts,
        WhisperModelService models,
        WhisperTranscriber transcriber,
        TranscriptTranslator translator,
        TranscriptSummarizer summarizer,
        AudioConverter converter,
        PlayerViewModel player,
        DictionaryClient dictionary)
    {
        _service = service;
        _library = library;
        _transcripts = transcripts;
        _models = models;
        _transcriber = transcriber;
        _translator = translator;
        _summarizer = summarizer;
        _converter = converter;
        _player = player;
        Lookup = new WordLookupViewModel(dictionary);

        // The playback moves on the thread of the player, but the panes live on the UI
        // thread.
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.DisplayPosition))
            {
                Dispatcher.UIThread.Post(UpdateCurrentSegment);
            }
            else if (e.PropertyName == nameof(PlayerViewModel.CurrentEpisode))
            {
                // Another episode is loaded in the player: the page shows that one.
                Dispatcher.UIThread.Post(FollowPlayer);
            }
        };

        // The languages and the services are settings: they can be changed while
        // the page is open, so the text that shows them is read again when that
        // happens.
        SettingsService.Changed += (_, _) => Dispatcher.UIThread.Post(NotifySettings);

        // The runtime that is used is only known once a model has been loaded:
        // the page is told about it right away, so the user sees what the
        // transcription runs on while it runs.
        WhisperRuntime.RuntimeLoaded += _ => Dispatcher.UIThread.Post(NotifyRuntime);
    }

    /// <summary>
    /// Tells the page that the user has scrolled the panes.
    ///
    /// A pane that is taken over is not moved by the playback any more: the
    /// follow of the playback is put off with it, and the checkbox says so —
    /// it is the only thing that tells the user that the panes have left the
    /// line of the playback. The panes are scrolled back to the end, the
    /// playback takes them over again — unless the user has put the follow off
    /// with the checkbox itself.
    /// </summary>
    /// <param name="takenOver">True when a pane is not at the end any more.</param>
    public void NotifyUserScroll(bool takenOver)
    {
        if (takenOver)
        {
            if (AutoScroll)
            {
                AutoScroll = false;

                // The setter calls the hook below, which clears the flag: it is
                // set again here, because this turn off came from a scroll.
                _scrollTurnedFollowOff = true;
            }

            return;
        }

        if (_scrollTurnedFollowOff)
        {
            _scrollTurnedFollowOff = false;
            AutoScroll = true;
        }
    }

    /// <summary>Tells the view that the settings the page shows have changed.</summary>
    private void NotifySettings()
    {
        OnPropertyChanged(nameof(AudioLanguageName));
        OnPropertyChanged(nameof(OriginalColumnText));
        OnPropertyChanged(nameof(TranslationColumnText));
        OnPropertyChanged(nameof(TargetInfoText));
        OnPropertyChanged(nameof(HeaderMeta));
        OnPropertyChanged(nameof(ServiceInfoText));
        OnPropertyChanged(nameof(TranslationInterfaceText));
        OnPropertyChanged(nameof(SummaryInterfaceText));
        OnPropertyChanged(nameof(SummaryPromptMessage));
        OnPropertyChanged(nameof(SummaryErrorText));
        OnPropertyChanged(nameof(EngineInfoText));
    }

    /// <summary>The podcasts that own at least one episode on disk.</summary>
    public ObservableCollection<TranscriptPodcastViewModel> Podcasts { get; } = new();

    /// <summary>The episodes of the selected podcast that are on disk.</summary>
    public ObservableCollection<TranscriptEpisodeViewModel> Episodes { get; } = new();

    /// <summary>The pieces of the transcript of the selected episode.</summary>
    public RangeObservableCollection<TranscriptSegmentViewModel> Segments { get; } = new();

    /// <summary>The podcast whose episodes are listed.</summary>
    [ObservableProperty]
    private TranscriptPodcastViewModel? _selectedPodcast;

    /// <summary>The episode the page shows.</summary>
    [ObservableProperty]
    private TranscriptEpisodeViewModel? _selectedEpisode;

    /// <summary>Which panes the page shows.</summary>
    [ObservableProperty]
    private TranscriptViewMode _viewMode = TranscriptViewMode.Bilingual;

    /// <summary>True when the panes follow the playback.</summary>
    [ObservableProperty]
    private bool _autoScroll = true;

    /// <summary>
    /// True when the line that is heard is repeated: the playback goes back to
    /// the start of the line every time it reaches the end of it.
    /// </summary>
    [ObservableProperty]
    private bool _isLoopCurrent;

    /// <summary>The line the loop repeats, or null when the loop is off.</summary>
    private TranscriptSegmentViewModel? _loopSegment;

    /// <summary>
    /// True when the current line can be repeated: the transcript is there and
    /// the audio of the episode is still on the disk.
    /// </summary>
    public bool CanLoopCurrent => HasSegments && HasAudio;

    /// <summary>
    /// The loop was put on: the line that is heard now is the one it repeats.
    ///
    /// A position that is already past the end of that line — a pause between
    /// two lines, or the very end of it — starts the line again right away.
    /// Nothing is started while the playback is stopped or paused: the loop
    /// waits for the audio to go on.
    /// </summary>
    partial void OnIsLoopCurrentChanged(bool value)
    {
        if (!value)
        {
            _loopSegment = null;
            return;
        }

        _loopSegment = SegmentAt(_player.Position);

        if (_player.IsPlaying && _loopSegment is { } loop &&
            loop.Model.End > loop.Model.Start &&
            _player.Position >= loop.Model.End)
        {
            PlaySegment(loop);
        }
    }

    /// <summary>True while the transcript is being written or translated.</summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>True while the audio of the episode is being transcribed.</summary>
    [ObservableProperty]
    private bool _isTranscribing;

    /// <summary>
    /// True while the transcript is being translated. The work that runs is
    /// one of the two, never both: the audio is transcribed first, and the
    /// text that came out of it is translated afterwards.
    /// </summary>
    public bool IsTranslating => IsBusy && !IsTranscribing && !IsSummarizing;

    /// <summary>How far the work has come, between 0 and 1.</summary>
    [ObservableProperty]
    private double _progress;

    /// <summary>The message shown under the transcript.</summary>
    [ObservableProperty]
    private string _statusMessage = string.Empty;

    // -------------------------------------------------------------- derived

    /// <summary>True when the transcript of the selected episode has text.</summary>
    public bool HasSegments => Segments.Count > 0;

    /// <summary>True when there is an episode to show at all.</summary>
    public bool HasEpisodes => Episodes.Count > 0;

    /// <summary>True when there is a podcast to show at all.</summary>
    public bool HasPodcasts => Podcasts.Count > 0;

    /// <summary>The title of the episode the page shows.</summary>
    public string HeaderTitle => SelectedEpisode?.Title ?? string.Empty;

    /// <summary>The line under the title: the podcast and the length of the episode.</summary>
    public string HeaderMeta
    {
        get
        {
            if (SelectedEpisode is not { } episode)
            {
                return string.Empty;
            }

            var parts = new List<string>(4);

            if (episode.PodcastTitle.Length > 0)
            {
                parts.Add(episode.PodcastTitle);
            }

            if (episode.DurationText.Length > 0)
            {
                parts.Add(episode.DurationText);
            }

            parts.Add(LocalizationService.Translate("L.Transcript.OriginalLanguage") + " " + AudioLanguageName);

            // The audio was cleaned away: the text is still here, but the episode
            // cannot be transcribed again.
            if (!HasAudio)
            {
                parts.Add(LocalizationService.Translate("L.Transcript.AudioCleaned"));
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>The language of the audio, as it is shown in the header.</summary>
    public string AudioLanguageName
    {
        get
        {
            var language = SettingsService.AudioLanguage;
            return language == "auto"
                ? LocalizationService.Translate("L.Common.AutoDetect")
                : TranslationLanguages.NameOf(language);
        }
    }

    /// <summary>The headline of the column with the original text.</summary>
    public string OriginalColumnText => LocalizationService.Format(
        "L.Transcript.OriginalColumn", AudioLanguageName);

    /// <summary>The headline of the column with the translation.</summary>
    public string TranslationColumnText => LocalizationService.Format(
        "L.Transcript.TranslationColumn", TranslationLanguages.NameOf(SettingsService.TranslationTargetLanguage));

    /// <summary>True when the selected episode can be transcribed.</summary>
    public bool CanTranscribe => SelectedEpisode is not null && !IsBusy && HasAudio;

    /// <summary>True when the transcript of the selected episode can be translated.</summary>
    public bool CanTranslate => HasSegments && !IsBusy;

    /// <summary>
    /// True when the audio of the selected episode is still on the disk. The audio can
    /// be cleaned away while the transcript stays — then the episode cannot be
    /// transcribed again, but its text can still be read and translated.
    /// </summary>
    public bool HasAudio => SelectedEpisode is { } row &&
                            row.Model.LocalPath.Length > 0 &&
                            File.Exists(row.Model.LocalPath);

    /// <summary>How many segments the transcript has.</summary>
    public int SegmentCount => Segments.Count;

    /// <summary>"共 12 段" — the number of segments of the transcript.</summary>
    public string SegmentCountText =>
        LocalizationService.Format("L.Transcript.SegmentCount", SegmentCount);

    /// <summary>The width of the progress bar, in pixels.</summary>
    public double ProgressWidth => _progressTrackWidth * Math.Clamp(Progress, 0, 1);

    /// <summary>True when the original text is shown.</summary>
    public bool ShowOriginal =>
        ViewMode is TranscriptViewMode.Original or TranscriptViewMode.Bilingual;

    /// <summary>True when both panes are shown.</summary>
    public bool ShowBilingual => ViewMode == TranscriptViewMode.Bilingual;

    /// <summary>True when the translation is shown.</summary>
    public bool ShowTranslation =>
        ViewMode is TranscriptViewMode.Translation or TranscriptViewMode.Bilingual;

    /// <summary>True when the pane with the notes of the episode is shown.</summary>
    public bool ShowShownotes => ViewMode == TranscriptViewMode.Shownotes;

    /// <summary>True when the pane with the summary is shown.</summary>
    public bool ShowSummary => ViewMode == TranscriptViewMode.Summary;

    /// <summary>True when the two panes of the transcript are shown.</summary>
    public bool ShowTranscriptPane => HasEpisodes && (ShowOriginal || ShowTranslation);

    /// <summary>True when the notes of the episode are shown.</summary>
    public bool ShowShownotesPane => HasEpisodes && ShowShownotes;

    /// <summary>True when the summary is shown.</summary>
    public bool ShowSummaryPane => HasEpisodes && ShowSummary;

    /// <summary>The notes of the episode: the details the feed carries with it.</summary>
    public string ShownoteText => SelectedEpisode?.Model.Shownote ?? string.Empty;

    /// <summary>The notes as the feed wrote them, markup and all.</summary>
    public string ShownoteHtml => SelectedEpisode?.Model.ShownoteHtml ?? string.Empty;

    /// <summary>True when the episode has notes to show.</summary>
    public bool HasShownote => ShownoteText.Trim().Length > 0;

    /// <summary>The summary of the episode, as it was written to the disk.</summary>
    [ObservableProperty]
    private string _summaryText = string.Empty;

    partial void OnSummaryTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasSummary));
        OnPropertyChanged(nameof(ShowSummaryEmptyHint));
        OnPropertyChanged(nameof(ShowSummaryGenerate));
    }

    /// <summary>True when a summary was written for the episode.</summary>
    public bool HasSummary => SummaryText.Length > 0;

    /// <summary>True while the summary is being written.</summary>
    [ObservableProperty]
    private bool _isSummarizing;

    partial void OnIsSummarizingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsTranslating));
        OnPropertyChanged(nameof(CanSummarize));
        OnPropertyChanged(nameof(ShowSummaryEmptyHint));
        OnPropertyChanged(nameof(ShowSummaryGenerate));
        OnPropertyChanged(nameof(ShowSummaryNoTranscript));
    }

    /// <summary>True when the summary can be asked for.</summary>
    public bool CanSummarize => HasSegments && !IsBusy;

    /// <summary>True when the summary pane says that there is no summary yet.</summary>
    public bool ShowSummaryEmptyHint => !HasSummary && !IsSummarizing && !HasSummaryError;

    /// <summary>True when the summary pane offers to write the summary.</summary>
    public bool ShowSummaryGenerate => !HasSummary && !IsSummarizing;

    /// <summary>True when the summary pane says that there is nothing to summarize yet.</summary>
    public bool ShowSummaryNoTranscript => !HasSegments && !IsSummarizing;

    /// <summary>Why the summary could not be written, as the API put it.</summary>
    private string _summaryErrorDetail = string.Empty;

    /// <summary>True when writing the summary failed.</summary>
    public bool HasSummaryError => _summaryErrorDetail.Length > 0;

    /// <summary>"总结失败：…" — the reason the summary failed.</summary>
    public string SummaryErrorText => HasSummaryError
        ? LocalizationService.Format("L.Transcript.SummaryFailed", _summaryErrorDetail)
        : string.Empty;

    /// <summary>True when the page asks whether the summary should be written.</summary>
    [ObservableProperty]
    private bool _isSummaryPromptOpen;

    /// <summary>"将调用 … 把原文提炼成总结。是否继续？" — what the question says.</summary>
    public string SummaryPromptMessage =>
        LocalizationService.Format("L.Transcript.SummaryPromptMessage", InterfaceAndModel());

    /// <summary>Puts the reason of a failed summary into the pane.</summary>
    private void SetSummaryError(string detail)
    {
        if (_summaryErrorDetail == detail)
        {
            return;
        }

        _summaryErrorDetail = detail;
        OnPropertyChanged(nameof(HasSummaryError));
        OnPropertyChanged(nameof(SummaryErrorText));
        OnPropertyChanged(nameof(ShowSummaryEmptyHint));
    }

    /// <summary>"已翻译" or "未翻译" — the state of the translation.</summary>
    public string TranslationStateText => Segments.Count > 0 && Segments.All(s => s.IsTranslated)
        ? LocalizationService.Translate("L.Transcript.TranslatedState")
        : LocalizationService.Translate("L.Transcript.NotTranslated");

    /// <summary>"转写引擎：whisper.net · tiny" — the engine and the model in use.</summary>
    public string EngineInfoText => LocalizationService.Format(
        "L.Transcript.EngineInfo",
        "whisper.net",
        SettingsService.WhisperModel);

    /// <summary>"运行在 CUDA" — the runtime the transcription runs on.</summary>
    /// <remarks>
    /// The runtime is only known once a model has been loaded, so the text is
    /// empty until the first transcription.
    /// </remarks>
    public string RuntimeInfoText
    {
        get
        {
            var runtime = WhisperRuntime.RuntimeName;

            if (runtime.Length > 0)
            {
                return LocalizationService.Format("L.Transcript.Runtime", runtime);
            }

            // The driver of NVIDIA is installed but the CUDA runtime is not: the
            // transcription falls back to a much slower path, and the user
            // should hear about it.
            if (WhisperRuntime.HasDriver && !WhisperRuntime.CudaAvailable)
            {
                return LocalizationService.Translate("L.Transcript.RuntimeMissing");
            }

            // The card and its runtime are there, but the app carries no CUDA
            // build of whisper.cpp: the transcription runs on the processor.
            if (WhisperRuntime.HasDriver && WhisperRuntime.CudaAvailable && !WhisperRuntime.HasCudaBackend)
            {
                return LocalizationService.Translate("L.Transcript.RuntimeNoBuild");
            }

            return string.Empty;
        }
    }

    /// <summary>True when the runtime of the transcription is known.</summary>
    public bool HasRuntime => RuntimeInfoText.Length > 0;

    /// <summary>"翻译服务：DeepSeek" — the service the translation goes to.</summary>
    public string ServiceInfoText => LocalizationService.Format(
        "L.Transcript.ServiceInfo",
        SettingsService.TranslationProvider);

    /// <summary>
    /// "翻译接口：DeepSeek · deepseek-flash" — the interface the transcript is
    /// translated with: the service of the settings and the model that does the
    /// work. It is what the page shows while the translation runs, so that the
    /// runtime of the transcription is not shown in its place.
    /// </summary>
    public string TranslationInterfaceText => InterfaceText("L.Transcript.TranslationInterface");

    /// <summary>
    /// "总结接口：DeepSeek · deepseek-flash" — the interface the summary is written
    /// with. It is the one of the translation, and it is shown while the summary
    /// runs, so the user sees which model the text goes to.
    /// </summary>
    public string SummaryInterfaceText => InterfaceText("L.Transcript.SummaryInterface");

    /// <summary>The service and the model, e.g. "DeepSeek · deepseek-flash".</summary>
    private static string InterfaceAndModel()
    {
        var parts = new List<string>(2);

        var name = InterfaceName();

        if (name.Length > 0)
        {
            parts.Add(name);
        }

        var model = SettingsService.TranslationModel;

        if (model.Length > 0)
        {
            parts.Add(model);
        }

        return string.Join(" · ", parts);
    }

    /// <summary>A line naming the interface, or an empty string when it has no name.</summary>
    private static string InterfaceText(string key)
    {
        var text = InterfaceAndModel();

        return text.Length == 0 ? string.Empty : LocalizationService.Format(key, text);
    }

    /// <summary>
    /// The name of the interface the transcript goes to: the service of the
    /// settings, or its address when the service is a custom one — "Custom" is
    /// not a name that says which API the transcript is sent to.
    /// </summary>
    private static string InterfaceName()
    {
        var provider = SettingsService.TranslationProvider;

        if (provider.Length == 0 || provider == TranslationPresets.Custom.Name)
        {
            return SettingsService.TranslationEndpoint;
        }

        return provider;
    }

    /// <summary>"目标语言：简体中文" — the language the transcript is translated into.</summary>
    public string TargetInfoText => LocalizationService.Format(
        "L.Transcript.TargetInfo",
        TranslationLanguages.NameOf(SettingsService.TranslationTargetLanguage));

    /// <summary>"共 12 段 · 1,284 字" — the size of the transcript.</summary>
    public string StatsText => LocalizationService.Format(
        "L.Transcript.Stats",
        SegmentCount,
        Segments.Sum(s => s.Text.Length));

    /// <summary>The size of the text of the transcript; the rows follow it.</summary>
    [ObservableProperty]
    private double _fontSize = SettingsService.DefaultTranscriptFontSize;

    /// <summary>The size of the text of the transcript, as it is shown to the user.</summary>
    public string FontSizeText => $"{FontSize:0}";

    /// <summary>The height of a line in the panes that are not made of rows.</summary>
    public double BodyLineHeight => Math.Round(FontSize * 1.6);

    partial void OnFontSizeChanged(double value)
    {
        // The size is remembered, so the next start looks the same.
        SettingsService.SetTranscriptFontSize(value);

        foreach (var row in Segments)
        {
            row.SetFontSize(value);
        }

        OnPropertyChanged(nameof(FontSizeText));
        OnPropertyChanged(nameof(BodyLineHeight));

        IncreaseFontSizeCommand.NotifyCanExecuteChanged();
        DecreaseFontSizeCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Makes the text of the transcript larger.</summary>
    [RelayCommand(CanExecute = nameof(CanIncreaseFontSize))]
    private void IncreaseFontSize() =>
        FontSize = Math.Min(SettingsService.MaxTranscriptFontSize, FontSize + 1);

    /// <summary>Makes the text of the transcript smaller.</summary>
    [RelayCommand(CanExecute = nameof(CanDecreaseFontSize))]
    private void DecreaseFontSize() =>
        FontSize = Math.Max(SettingsService.MinTranscriptFontSize, FontSize - 1);

    /// <summary>True when the text of the transcript can be made larger.</summary>
    private bool CanIncreaseFontSize() => FontSize < SettingsService.MaxTranscriptFontSize;

    /// <summary>True when the text of the transcript can be made smaller.</summary>
    private bool CanDecreaseFontSize() => FontSize > SettingsService.MinTranscriptFontSize;

    // ------------------------------------------------------ the view mode

    // The chips are fields of their own, kept in step with the view mode, and not
    // values computed from it: a ToggleButton writes its own state while it is
    // clicked, and a notification raised in that moment is lost. A chip that has to
    // be put back — the one of the mode that is shown, which cannot be turned off —
    // is put back by setting the field, so the binding sees the value it wrote
    // change. A computed property raised a notification the control never followed,
    // and the chip stayed unchecked.

    /// <summary>The chip of the original text.</summary>
    [ObservableProperty]
    private bool _isOriginalView;

    partial void OnIsOriginalViewChanged(bool value)
    {
        if (value)
        {
            ViewMode = TranscriptViewMode.Original;
        }
        else
        {
            KeepChip(TranscriptViewMode.Original, () => IsOriginalView = true);
        }
    }

    /// <summary>
    /// The chip of the bilingual view. It is on at the start, as the mode is: the
    /// chips follow a change of the mode, and nothing has changed yet when the page
    /// is built.
    /// </summary>
    [ObservableProperty]
    private bool _isBilingualView = true;

    partial void OnIsBilingualViewChanged(bool value)
    {
        if (value)
        {
            ViewMode = TranscriptViewMode.Bilingual;
        }
        else
        {
            KeepChip(TranscriptViewMode.Bilingual, () => IsBilingualView = true);
        }
    }

    /// <summary>The chip of the translation.</summary>
    [ObservableProperty]
    private bool _isTranslationView;

    partial void OnIsTranslationViewChanged(bool value)
    {
        if (value)
        {
            ViewMode = TranscriptViewMode.Translation;
        }
        else
        {
            KeepChip(TranscriptViewMode.Translation, () => IsTranslationView = true);
        }
    }

    /// <summary>The chip of the notes of the episode.</summary>
    [ObservableProperty]
    private bool _isShownotesView;

    partial void OnIsShownotesViewChanged(bool value)
    {
        if (value)
        {
            ViewMode = TranscriptViewMode.Shownotes;
        }
        else
        {
            KeepChip(TranscriptViewMode.Shownotes, () => IsShownotesView = true);
        }
    }

    /// <summary>
    /// The chip of the summary. A summary that is there is shown; one that is not
    /// is asked for first — the chip goes back when the question is answered with no.
    /// </summary>
    [ObservableProperty]
    private bool _isSummaryView;

    partial void OnIsSummaryViewChanged(bool value)
    {
        if (value)
        {
            if (ViewMode != TranscriptViewMode.Summary)
            {
                RequestSummary();
            }

            return;
        }

        // The chip cannot be turned off while the summary is shown: the mode is put
        // back.
        KeepChip(TranscriptViewMode.Summary, () => IsSummaryView = true);
    }

    /// <summary>
    /// Puts a chip that cannot be turned off back on, after the click that turned it
    /// off is over.
    ///
    /// A ToggleButton writes its own state while it is clicked, and a value that is
    /// set in that moment is not followed by the binding — the chip stayed unchecked.
    /// The value is set once the click is done, and only when the page still shows
    /// the mode of that chip: a click on another chip in the meantime is a mode of
    /// its own.
    /// </summary>
    private void KeepChip(TranscriptViewMode mode, Action restore)
    {
        if (ViewMode != mode)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (ViewMode == mode)
            {
                restore();
            }
        });
    }

    // ------------------------------------------------------- property hooks

    partial void OnSelectedEpisodeChanged(TranscriptEpisodeViewModel? value)
    {
        // The card belongs to the text that was on the screen: another transcript
        // is another text.
        Lookup.Dismiss();

        LoadSegments(value);
        LoadSummary(value);

        // The episode that is picked here is the one the player bar holds, so
        // the play button of the bar plays the episode that is shown. The
        // episode that is already playing keeps playing.
        //
        // The page does not change the selection of the player itself: it
        // follows the player. Only a pick of the user in the picker hands the
        // episode to the player — and that one stops the playback of the
        // episode before it, so the bar and the sound belong to the same
        // episode.
        //
        // The page was opened with nothing in the bar as well: the episode it
        // shows is put into the bar then, so the play button plays what is on
        // the screen without the user picking the episode again. An episode that
        // is already loaded is never replaced — the page follows the player. The
        // episode the page picks by itself is only handed over when its audio is
        // on the disk: the page also lists the transcripts whose audio was
        // cleaned away, and there is nothing for the play button to play then. A
        // pick of the user is handed over as it is — the bar says why it cannot
        // play it.
        var local = value?.Model.LocalPath ?? string.Empty;
        var playable = local.Length > 0 && File.Exists(local);

        if (value is not null && (!_syncingSelection || (!_player.HasEpisode && playable)))
        {
            _player.LoadEpisode(
                value.Model,
                value.PodcastTitle,
                value.PodcastId,
                value.Model.MeasuredDuration ?? value.Model.Duration);
        }

        // The segment the playback is at belongs to the episode that is shown.
        UpdateCurrentSegment();

        OnPropertyChanged(nameof(HeaderTitle));
        OnPropertyChanged(nameof(HeaderMeta));
        OnPropertyChanged(nameof(HasSegments));
        OnPropertyChanged(nameof(CanLoopCurrent));
        OnPropertyChanged(nameof(CanTranscribe));
        OnPropertyChanged(nameof(CanTranslate));
        OnPropertyChanged(nameof(CanSummarize));
        OnPropertyChanged(nameof(SegmentCount));
        OnPropertyChanged(nameof(SegmentCountText));
        OnPropertyChanged(nameof(StatsText));
        OnPropertyChanged(nameof(TranslationStateText));
        OnPropertyChanged(nameof(ShownoteText));
        OnPropertyChanged(nameof(ShownoteHtml));
        OnPropertyChanged(nameof(HasShownote));
        NotifyPanes();
    }

    /// <summary>Tells the view which of the body panes is shown.</summary>
    private void NotifyPanes()
    {
        OnPropertyChanged(nameof(ShowTranscriptPane));
        OnPropertyChanged(nameof(ShowShownotesPane));
        OnPropertyChanged(nameof(ShowSummaryPane));
    }

    partial void OnSelectedPodcastChanged(TranscriptPodcastViewModel? value)
    {
        RebuildEpisodes();
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanTranscribe));
        OnPropertyChanged(nameof(CanTranslate));
        OnPropertyChanged(nameof(CanSummarize));
        OnPropertyChanged(nameof(IsTranslating));
    }

    partial void OnIsTranscribingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsTranslating));
    }

    partial void OnViewModeChanged(TranscriptViewMode value)
    {
        // The question belongs to the mode it was asked from: another mode is
        // another answer.
        IsSummaryPromptOpen = false;

        // The chips follow the mode they stand for.
        IsOriginalView = value == TranscriptViewMode.Original;
        IsBilingualView = value == TranscriptViewMode.Bilingual;
        IsTranslationView = value == TranscriptViewMode.Translation;
        IsShownotesView = value == TranscriptViewMode.Shownotes;
        IsSummaryView = value == TranscriptViewMode.Summary;

        OnPropertyChanged(nameof(ShowOriginal));
        OnPropertyChanged(nameof(ShowBilingual));
        OnPropertyChanged(nameof(ShowTranslation));
        OnPropertyChanged(nameof(ShowShownotes));
        OnPropertyChanged(nameof(ShowSummary));
        NotifyPanes();
    }

    partial void OnProgressChanged(double value) => OnPropertyChanged(nameof(ProgressWidth));

    partial void OnAutoScrollChanged(bool value)
    {
        // The checkbox was used: the follow is what the user asks for now, and
        // not what a scroll of the panes left behind.
        _scrollTurnedFollowOff = false;

        // The panes jump to the place the playback is at when they start following it.
        if (value && _currentSegment is not null)
        {
            SegmentChanged?.Invoke(this, _currentSegment);
        }
    }

    /// <summary>Remembers how wide the progress bar is, so the fill can be sized in pixels.</summary>
    public void SetProgressTrackWidth(double width)
    {
        _progressTrackWidth = Math.Max(0, width);
        OnPropertyChanged(nameof(ProgressWidth));
    }

    // -------------------------------------------------------------- loading

    /// <summary>Loads the episodes that can be transcribed.</summary>
    public async Task InitialiseAsync(CancellationToken ct = default)
    {
        await _service.EnsureLoadedAsync(ct);

        // The CUDA runtime of the machine is made findable here, so the page can
        // say what the transcription will run on before it is started.
        WhisperRuntime.Prepare();

        NotifyRuntime();

        // The settings are read after the view models are built, so the stored
        // size of the text is only known here.
        FontSize = SettingsService.TranscriptFontSize;

        RebuildPodcasts();
    }

    /// <summary>
    /// Rebuilds the list of podcasts from what is on the disk.
    ///
    /// The files are the source, not the feeds: a podcast that was unsubscribed
    /// is listed while its files are still there, and an episode that a refresh
    /// dropped from the feed stays in the list of its podcast.
    ///
    /// The podcast that owns the episode the page should show comes first: the
    /// page opens on the episode of the player.
    /// </summary>
    private void RebuildPodcasts()
    {
        var selected = SelectedPodcast?.Model.Id;

        Podcasts.Clear();

        foreach (var podcast in _library.Discover())
        {
            // A podcast whose audio has all been cleaned away has nothing left to
            // transcribe or play. Its transcripts are kept on the disk — an episode
            // that was cleaned while its podcast still has other audio stays listed —
            // but the podcast itself does not belong in the picker any more.
            if (!podcast.HasAudio)
            {
                continue;
            }

            Podcasts.Add(new TranscriptPodcastViewModel(podcast.Podcast, podcast.Episodes));
        }

        // The episode that is asked for comes first, then the one that is playing.
        var wanted = _pendingEpisode ?? _player.CurrentEpisode;

        var target = wanted is null ? null : PodcastOf(wanted);

        // The podcast that was shown stays shown.
        var restore = selected is not null
            ? Podcasts.FirstOrDefault(p => p.Model.Id == selected)
            : null;

        // Nothing was shown yet: the first podcast is shown, so the page is not empty.
        Syncing(() => SelectedPodcast = target ?? restore ?? Podcasts.FirstOrDefault());

        OnPropertyChanged(nameof(HasPodcasts));
    }

    /// <summary>
    /// Rebuilds the list of episodes of the selected podcast.
    ///
    /// The episode that is asked for comes first, then the one that is playing:
    /// the page opens on the episode of the player, and the playback that runs
    /// is not interrupted.
    /// </summary>
    private void RebuildEpisodes()
    {
        var selected = SelectedEpisode?.Key;

        Episodes.Clear();

        if (SelectedPodcast is not { } podcast)
        {
            OnPropertyChanged(nameof(HasEpisodes));
            NotifyPanes();
            return;
        }

        // The episodes belong to the podcast row: they are the ones the library
        // found on the disk for it, including the files of the episodes the feed
        // no longer carries.
        foreach (var episode in podcast.Episodes
                     .OrderByDescending(e => e.PublishedAt ?? DateTimeOffset.MinValue))
        {
            Episodes.Add(new TranscriptEpisodeViewModel(episode, podcast.Title, podcast.Model.Id)
            {
                HasTranscript = _transcripts.Exists(episode),
            });
        }

        // The episode that is asked for wins over the one that was shown before.
        var target = FindEpisode(_pendingEpisode) ?? FindEpisode(_player.CurrentEpisode);

        var restore = selected is not null
            ? Episodes.FirstOrDefault(e => e.Key == selected)
            : null;

        // Nothing was shown yet: the newest episode is shown, so the page is not empty.
        SelectedEpisode = target ?? restore ?? Episodes.FirstOrDefault();

        if (target is not null)
        {
            // The episode that was asked for is shown: it does not have to be
            // remembered any more.
            _pendingEpisode = null;
        }

        OnPropertyChanged(nameof(HasEpisodes));
        NotifyPanes();
    }

    /// <summary>
    /// Shows the episode that is playing. The page may not have its list yet, so the
    /// episode is remembered until it does.
    /// </summary>
    public void ShowEpisode(PodcastEpisode? episode)
    {
        if (episode is null)
        {
            return;
        }

        _pendingEpisode = episode;
        ApplyPendingEpisode();
    }

    /// <summary>
    /// Puts the episode that was asked for into the picker.
    ///
    /// The list of the episodes may not be there yet — the page is opened for
    /// the first time — so the episode is remembered until it can be put in.
    /// </summary>
    private void ApplyPendingEpisode()
    {
        if (_pendingEpisode is not { } episode)
        {
            return;
        }

        var row = FindEpisode(episode);

        if (row is null)
        {
            // The episode belongs to another podcast: the picker follows it.
            var podcast = PodcastOf(episode);

            if (podcast is not null && !ReferenceEquals(podcast, SelectedPodcast))
            {
                Syncing(() => SelectedPodcast = podcast);

                row = FindEpisode(episode);
            }
        }

        if (row is null)
        {
            // The episode is not in the list — it may not be built yet. It is
            // remembered until it is.
            return;
        }

        _pendingEpisode = null;

        Syncing(() => SelectedEpisode = row);
    }

    // -------------------------------------------------------------- helpers

    /// <summary>
    /// Runs the given action with the page in charge of the selection: the
    /// player is left alone, because the page follows the player and does not
    /// lead it.
    ///
    /// The flag is inherited by the rebuilds that follow from the action, so a
    /// list that is rebuilt because of it does not take the playback either.
    /// </summary>
    private void Syncing(Action action)
    {
        var previous = _syncingSelection;
        _syncingSelection = true;

        try
        {
            action();
        }
        finally
        {
            _syncingSelection = previous;
        }
    }

    /// <summary>The row of the given episode in the list, or null.</summary>
    private TranscriptEpisodeViewModel? FindEpisode(PodcastEpisode? episode)
    {
        if (episode is null)
        {
            return null;
        }

        // The podcast of the episode tells two podcasts apart when they carry
        // the same file.
        var podcastId = PodcastOf(episode)?.Model.Id;

        return Episodes.FirstOrDefault(e =>
            (podcastId is null || e.PodcastId == podcastId) &&
            SameEpisode(e.Model, episode));
    }

    /// <summary>The podcast the episode belongs to, or null when it is not known.</summary>
    private TranscriptPodcastViewModel? PodcastOf(PodcastEpisode episode)
    {
        // The player knows the podcast of the episode it holds.
        if (ReferenceEquals(episode, _player.CurrentEpisode) && _player.CurrentPodcastId.Length > 0)
        {
            var known = Podcasts.FirstOrDefault(p => p.Model.Id == _player.CurrentPodcastId);

            if (known is not null)
            {
                return known;
            }
        }

        // Otherwise the podcast that owns the file of the episode.
        return Podcasts.FirstOrDefault(p => Owns(p, episode));
    }

    /// <summary>True when the podcast owns the given episode.</summary>
    private static bool Owns(TranscriptPodcastViewModel podcast, PodcastEpisode episode) =>
        podcast.Episodes.Any(e => SameEpisode(e, episode));

    /// <summary>
    /// True when two episodes are the same one: the same file, or — when the
    /// file was cleaned away — the same episode of the same podcast.
    /// </summary>
    private static bool SameEpisode(PodcastEpisode left, PodcastEpisode right)
    {
        if (left.LocalPath.Length > 0 && right.LocalPath.Length > 0)
        {
            return string.Equals(left.LocalPath, right.LocalPath, StringComparison.Ordinal);
        }

        return string.Equals(left.Id, right.Id, StringComparison.Ordinal) &&
               string.Equals(left.AudioUrl, right.AudioUrl, StringComparison.Ordinal);
    }

    // ------------------------------------------------------- following the play

    /// <summary>
    /// Shows the episode that plays, when it is not the one that is shown.
    ///
    /// The picker follows the player — but only when the player changed the
    /// episode. A choice of the user in the picker is not overruled: the picker
    /// clears itself while it is rebuilt, and that is not a choice.
    /// </summary>
    private void FollowPlayer()
    {
        if (_player.CurrentEpisode is { } episode && !IsSameEpisode(episode, SelectedEpisode))
        {
            ShowEpisode(episode);
        }

        UpdateCurrentSegment();
    }

    /// <summary>
    /// Marks the segment the playback is at and asks the panes to follow it.
    ///
    /// The loop of the current line is kept here as well: the playback of the
    /// line is over when its end is reached, and the audio goes back to the
    /// beginning of it. The line stays the one that is marked — the playback
    /// never really entered the line after it — and the panes stay where they
    /// are.
    /// </summary>
    private void UpdateCurrentSegment()
    {
        // The loop is told about the end of the line by the playback itself,
        // not by the position the seek bar shows: a drag that passes the end
        // would restart the line before the drag is over.
        if (IsLoopCurrent && _loopSegment is { } loop &&
            loop.Model.End > loop.Model.Start &&
            _player.CurrentEpisode is { } playing && IsSameEpisode(playing, SelectedEpisode) &&
            _player.Position >= loop.Model.End)
        {
            PlaySegment(loop);

            // The audio could not be started: there is nothing to repeat.
            if (!_player.IsPlaying)
            {
                IsLoopCurrent = false;
            }

            return;
        }

        var segment = SegmentAt(_player.DisplayPosition);

        if (ReferenceEquals(segment, _currentSegment))
        {
            // The list was made again and the loop has no line yet: the one the
            // playback is in is the line it repeats from now on.
            if (IsLoopCurrent && _loopSegment is null)
            {
                _loopSegment = segment;
            }

            return;
        }

        if (_currentSegment is not null)
        {
            _currentSegment.IsCurrent = false;
        }

        _currentSegment = segment;

        if (segment is not null)
        {
            segment.IsCurrent = true;

            if (IsLoopCurrent && _loopSegment is null)
            {
                _loopSegment = segment;
            }
        }

        if (segment is not null && AutoScroll)
        {
            SegmentChanged?.Invoke(this, segment);
        }
    }

    /// <summary>
    /// The segment the position falls into: the last one that had begun. A pause
    /// between two segments therefore keeps the line that was being spoken
    /// marked, instead of dropping the mark for a moment.
    /// </summary>
    private TranscriptSegmentViewModel? SegmentAt(TimeSpan position)
    {
        TranscriptSegmentViewModel? current = null;

        foreach (var segment in Segments)
        {
            if (segment.Model.Start > position)
            {
                break;
            }

            current = segment;
        }

        return current;
    }

    /// <summary>True when the episode is the one that is shown.</summary>
    private static bool IsSameEpisode(PodcastEpisode episode, TranscriptEpisodeViewModel? row) =>
        row is not null && SameEpisode(row.Model, episode);

    /// <summary>
    /// Plays the audio from the start of a line of the transcript — the time in
    /// front of it was clicked.
    ///
    /// The episode that is shown is the one the player bar holds, so a click
    /// moves the playback that belongs to the text. A bar that holds another
    /// episode is handed the shown one first: the line was clicked next to a
    /// text, and it is that text that should be heard. Nothing happens when the
    /// audio of the episode is not on the disk — the page lists the transcripts
    /// whose audio was cleaned away as well — and the status bar says so.
    /// </summary>
    public void PlaySegment(TranscriptSegmentViewModel segment)
    {
        if (SelectedEpisode is not { } row)
        {
            return;
        }

        if (!HasAudio)
        {
            StatusMessage = LocalizationService.Translate("L.Transcript.PlayNoAudio");
            return;
        }

        // The line that was picked is the one the loop repeats: the click and
        // the repeat must not fight over which line is heard.
        if (IsLoopCurrent)
        {
            _loopSegment = segment;
        }

        // The bar has another episode, or none at all: the shown one is put into
        // it, so the click does not move the playback of a text that is not on
        // the screen.
        if (_player.CurrentEpisode is not { } current || !SameEpisode(current, row.Model))
        {
            _player.LoadEpisode(
                row.Model,
                row.PodcastTitle,
                row.PodcastId,
                row.Model.MeasuredDuration ?? row.Model.Duration);
        }

        // The playback that is running is moved to the line; one that is paused
        // or stopped is started at it. The player says why when it cannot play.
        _player.PlayAt(segment.Model.Start);
    }

    /// <summary>Raised when the playback moved on to another segment.</summary>
    public event EventHandler<TranscriptSegmentViewModel>? SegmentChanged;

    /// <summary>Reads the transcript of the episode and puts it on the page.</summary>
    private void LoadSegments(TranscriptEpisodeViewModel? row)
    {
        Segments.Clear();

        // The rows the loop was repeating are gone with the old list: the line
        // the playback is in becomes the one it repeats once the rows are there.
        _loopSegment = null;

        if (row is not null)
        {
            // The lines are made first and put in with one change: a transcript of an
            // hour has thousands of them.
            var lines = new List<TranscriptSegmentViewModel>();

            foreach (var segment in _transcripts.Load(row.Model))
            {
                var line = new TranscriptSegmentViewModel(segment, PlaySegment);

                // The rows carry the size of the text, so they all look the same.
                line.SetFontSize(FontSize);

                lines.Add(line);
            }

            Segments.AddRange(lines);
        }

        OnPropertyChanged(nameof(HasSegments));
        OnPropertyChanged(nameof(CanLoopCurrent));
        OnPropertyChanged(nameof(CanTranslate));
        OnPropertyChanged(nameof(CanSummarize));
        OnPropertyChanged(nameof(ShowSummaryNoTranscript));
        OnPropertyChanged(nameof(SegmentCount));
        OnPropertyChanged(nameof(SegmentCountText));
        OnPropertyChanged(nameof(StatsText));
        OnPropertyChanged(nameof(TranslationStateText));
    }

    /// <summary>Reads the summary of the episode, when one was written before.</summary>
    private void LoadSummary(TranscriptEpisodeViewModel? row)
    {
        SetSummaryError(string.Empty);
        SummaryText = row is null ? string.Empty : _transcripts.ReadSummary(row.Model);
    }

    // ---------------------------------------------------------- transcribing

    /// <summary>
    /// Transcribes the selected episode: the audio is converted into the format
    /// Whisper.net reads, and the model writes the transcript.
    /// </summary>
    [RelayCommand]
    private async Task TranscribeAsync()
    {
        if (SelectedEpisode is not { } row || IsBusy)
        {
            return;
        }

        var model = WhisperModelService.Find(SettingsService.WhisperModel);
        if (model is null || !_models.IsDownloaded(model))
        {
            StatusMessage = LocalizationService.Translate("L.Transcript.NoModel");
            return;
        }

        if (!_converter.IsAvailable)
        {
            StatusMessage = LocalizationService.Translate("L.Transcript.NoConverter");
            return;
        }

        // The kind of the work is known before the work starts: the page shows
        // the runtime of the transcription, not the interface of a translation.
        IsTranscribing = true;
        IsBusy = true;
        Progress = 0;
        StatusMessage = LocalizationService.Format("L.Transcript.Transcribing", row.Title);

        _cancellation = new CancellationTokenSource();

        // The converted file is big, so it goes to the temporary folder.
        var wave = Path.Combine(Path.GetTempPath(), $"tinypod-{Guid.NewGuid():N}.wav");

        try
        {
            await _converter.ConvertAsync(row.Model.LocalPath, wave, _cancellation.Token);

            // Created on the UI thread, so the progress is reported back onto it.
            var progress = new Progress<double>(value => Progress = value);

            // Whisper.net does its work on the thread it is called from, and that takes
            // minutes — so it runs on the thread pool and the window stays alive.
            var segments = await Task.Run(() => _transcriber.TranscribeAsync(
                model, wave, WhisperLanguage(), progress, _cancellation.Token));

            _transcripts.Save(row.Model, segments);

            // The summary belonged to the text that was transcribed before.
            _transcripts.DeleteSummary(row.Model);

            row.Model.IsTranscribed = true;
            row.HasTranscript = true;

            // A new transcript carries no translation: the flag of the old one
            // would say that it was translated.
            row.Model.IsTranslated = false;
            row.IsTranslated = false;

            await SaveStateAsync();

            LoadSegments(row);
            LoadSummary(row);

            // The runtime is only known once a model has been loaded.
            NotifyRuntime();

            StatusMessage = LocalizationService.Format("L.Transcript.Transcribed", segments.Count);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = LocalizationService.Translate("L.Transcript.Cancelled");
        }
        catch (Exception ex) when (ex is ModelException or AudioConversionException
                                       or IOException or UnauthorizedAccessException)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsTranscribing = false;
            IsBusy = false;
            TryDelete(wave);
        }
    }

    /// <summary>Stops the work that is running.</summary>
    [RelayCommand]
    private void Cancel() => _cancellation.Cancel();

    // ----------------------------------------------------------- translating

    /// <summary>Translates the transcript of the selected episode.</summary>
    [RelayCommand]
    private async Task TranslateAsync()
    {
        if (SelectedEpisode is not { } row || !HasSegments || IsBusy)
        {
            return;
        }

        var language = TranslationLanguages.NameOf(SettingsService.TranslationTargetLanguage);

        if (SettingsService.TranslationApiKey.Length == 0)
        {
            StatusMessage = LocalizationService.Translate("L.Translation.MissingConfig");
            return;
        }

        IsBusy = true;
        Progress = 0;
        StatusMessage = LocalizationService.Translate("L.Transcript.Translating");

        _cancellation = new CancellationTokenSource();

        try
        {
            // The rows on the page hold the transcript, so they are the ones that
            // are translated and the ones that are written back.
            var rows = Segments.ToList();
            var models = rows.Select(r => r.Model).ToList();

            var progress = new Progress<double>(value => Progress = value);

            await _translator.TranslateAsync(models, language, progress, _cancellation.Token);

            // The translator puts the translation into the model of the row, so the
            // rows are read again: their setter sees the value that is already
            // there and would not tell the pane about it.
            foreach (var line in rows)
            {
                line.Refresh();
            }

            _transcripts.Save(row.Model, models);

            row.Model.IsTranslated = true;
            row.IsTranslated = true;

            await SaveStateAsync();

            OnPropertyChanged(nameof(TranslationStateText));

            StatusMessage = LocalizationService.Translate("L.Transcript.Translated");
        }
        catch (OperationCanceledException)
        {
            StatusMessage = LocalizationService.Translate("L.Transcript.Cancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or TranslationException)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ----------------------------------------------------------- summarizing

    /// <summary>
    /// Shows the summary that was written before, or asks whether one should be
    /// written. The question is only asked when there is nothing to show: a summary
    /// that is on the disk is what the chip opens.
    /// </summary>
    [RelayCommand]
    private void RequestSummary()
    {
        if (SelectedEpisode is null)
        {
            IsSummaryView = false;
            return;
        }

        // The card of the dictionary belongs to the text that was on the screen.
        Lookup.Dismiss();

        // A summary that is there is shown; an episode without a transcript has
        // nothing to summarize, and its pane says what is missing.
        if (HasSummary || !HasSegments)
        {
            ViewMode = TranscriptViewMode.Summary;
            return;
        }

        if (IsBusy)
        {
            IsSummaryView = false;
            return;
        }

        if (SettingsService.TranslationApiKey.Length == 0)
        {
            StatusMessage = LocalizationService.Translate("L.Translation.MissingConfig");
            IsSummaryView = false;
            return;
        }

        // The question is put together when it opens: the service and the model are
        // read then, so the words are the ones of the settings in use.
        OnPropertyChanged(nameof(SummaryPromptMessage));
        IsSummaryPromptOpen = true;
    }

    /// <summary>The question was answered with yes: the summary is written.</summary>
    [RelayCommand]
    private async Task ConfirmSummaryAsync()
    {
        IsSummaryPromptOpen = false;

        if (SelectedEpisode is not { } row || IsBusy || !HasSegments)
        {
            // Nothing is shown: the chip goes back to the mode the page is in.
            IsSummaryView = false;
            return;
        }

        ViewMode = TranscriptViewMode.Summary;

        IsSummarizing = true;
        IsBusy = true;
        Progress = 0;
        SetSummaryError(string.Empty);
        StatusMessage = LocalizationService.Translate("L.Transcript.Summarizing");

        _cancellation = new CancellationTokenSource();

        try
        {
            var text = string.Join("\n", Segments.Select(segment => segment.Text));
            var language = TranslationLanguages.NameOf(SettingsService.TranslationTargetLanguage);

            var summary = await _summarizer.SummarizeAsync(text, language, _cancellation.Token);

            // The summary belongs to the episode that was asked for, whatever the
            // page shows now.
            try
            {
                _transcripts.SaveSummary(row.Model, summary);
                StatusMessage = LocalizationService.Translate("L.Transcript.Summarized");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The summary is shown anyway; it is gone after a restart.
                StatusMessage = ex.Message;
            }

            if (ReferenceEquals(SelectedEpisode, row))
            {
                SummaryText = summary;
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = LocalizationService.Translate("L.Transcript.Cancelled");
        }
        catch (Exception ex) when (ex is TranslationException or IOException or UnauthorizedAccessException)
        {
            SetSummaryError(ex.Message);
            StatusMessage = LocalizationService.Format("L.Transcript.SummaryFailed", ex.Message);
        }
        finally
        {
            IsSummarizing = false;
            IsBusy = false;
        }
    }

    /// <summary>The question was answered with no: nothing is written.</summary>
    [RelayCommand]
    private void CancelSummary()
    {
        IsSummaryPromptOpen = false;

        // The chip put itself on when it was clicked, before the question was
        // answered; the page still shows the mode it was in, so the chip goes
        // back to that mode. The field is set back rather than a notification
        // raised: only the value the control wrote changing gets it to follow.
        IsSummaryView = false;
    }

    /// <summary>Closes the question of the summary — the page is being taken apart.</summary>
    public void CloseSummaryPrompt()
    {
        IsSummaryPromptOpen = false;
        IsSummaryView = false;
    }

    // -------------------------------------------------------------- helpers

    /// <summary>
    /// Stores the subscriptions, so the flags of what was transcribed and
    /// translated are still there after a restart: they are the state of the
    /// episodes, like the flags of the downloads.
    ///
    /// A store that cannot be written is not a failed transcription: the
    /// transcript itself is on the disk, and that is the file that matters.
    /// </summary>
    private async Task SaveStateAsync()
    {
        try
        {
            await _service.SaveAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The flag is only a shortcut of the file, and the file is saved.
        }
    }

    /// <summary>Tells the view that the runtime of the transcription is known.</summary>
    private void NotifyRuntime()
    {
        OnPropertyChanged(nameof(RuntimeInfoText));
        OnPropertyChanged(nameof(HasRuntime));
    }

    /// <summary>The language Whisper.net is told about, or null when it detects it.</summary>
    private static string? WhisperLanguage()
    {
        var language = SettingsService.AudioLanguage;
        return language == "auto" ? null : language;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporary file that stays behind is not worth a complaint.
        }
    }
}

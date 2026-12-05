using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using tinypod.Services;
using tinypod.ViewModels;

namespace tinypod;

public partial class App : Application
{
    /// <summary>Owns the user's podcast subscriptions.</summary>
    public SubscriptionService Subscriptions { get; }

    /// <summary>Keeps the notes of the episodes — the details the feeds carry.</summary>
    public ShownoteService Shownotes { get; }

    /// <summary>Downloads and caches podcast cover art.</summary>
    public CoverImageLoader Covers { get; }

    /// <summary>Searches the iTunes catalogue for podcasts.</summary>
    public ITunesSearchClient PodcastSearch { get; }

    /// <summary>Downloads episode audio files to disk.</summary>
    public EpisodeDownloadService Downloads { get; }

    /// <summary>Plays the downloaded audio files.</summary>
    public AudioPlayerService Player { get; }

    /// <summary>Talks to the translation API.</summary>
    public TranslationClient Translation { get; }

    /// <summary>Looks words up in the dictionary API.</summary>
    public DictionaryClient Dictionary { get; }

    /// <summary>Looks words up with the translation API: an AI model.</summary>
    public AiDictionaryClient AiDictionary { get; }

    /// <summary>Looks words up in the source the user picked.</summary>
    public WordLookupService WordLookup { get; }

    /// <summary>Translates a transcript with the API.</summary>
    public TranscriptTranslator Translator { get; }

    /// <summary>Writes the summary of a transcript with the same API.</summary>
    public TranscriptSummarizer Summarizer { get; }

    /// <summary>Keeps the Whisper models on disk and downloads them.</summary>
    public WhisperModelService Models { get; }

    /// <summary>Transcribes audio with Whisper.net.</summary>
    public WhisperTranscriber Transcriber { get; }

    /// <summary>Keeps the transcript of an episode on disk.</summary>
    public TranscriptService Transcripts { get; }

    /// <summary>Turns the audio of an episode into the format Whisper.net reads.</summary>
    public AudioConverter Converter { get; }

    /// <summary>Keeps the record of what was listened to.</summary>
    public HistoryService History { get; }

    /// <summary>Remembers where each episode was left, so it can be continued.</summary>
    public PlaybackPositionService PlaybackPositions { get; }

    /// <summary>Does the work of a batch: the download, the transcription and the translation.</summary>
    public BatchService Batch { get; }

    /// <summary>Measures what is on the disk and cleans the downloaded audio away.</summary>
    public StorageService Storage { get; }

    /// <summary>View model for the subscription management page.</summary>
    public ManageViewModel ManageViewModel { get; }

    /// <summary>View model for the subscriptions page.</summary>
    public SubscriptionsViewModel SubscriptionsViewModel { get; }

    /// <summary>View model for the player bar.</summary>
    public PlayerViewModel PlayerViewModel { get; }

    /// <summary>View model for the settings page.</summary>
    public SettingsViewModel SettingsViewModel { get; }

    /// <summary>View model for the transcript page.</summary>
    public TranscriptViewModel TranscriptViewModel { get; }

    /// <summary>View model for the history page.</summary>
    public HistoryViewModel HistoryViewModel { get; }

    /// <summary>View model for the batch page.</summary>
    public BatchViewModel BatchViewModel { get; }

    public App()
    {
        Shownotes = new ShownoteService();
        Subscriptions = new SubscriptionService(new JsonSubscriptionStore(), new PodcastFeedClient(), Shownotes);
        Covers = new CoverImageLoader();
        PodcastSearch = new ITunesSearchClient();
        Downloads = new EpisodeDownloadService();
        Player = new AudioPlayerService();
        Translation = new TranslationClient();
        Dictionary = new DictionaryClient();
        AiDictionary = new AiDictionaryClient(Translation);
        WordLookup = new WordLookupService(Dictionary, AiDictionary);
        Translator = new TranscriptTranslator(Translation);
        Summarizer = new TranscriptSummarizer(Translation);
        Models = new WhisperModelService();
        Transcriber = new WhisperTranscriber(Models);
        Transcripts = new TranscriptService();
        Converter = new AudioConverter();
        History = new HistoryService();
        PlaybackPositions = new PlaybackPositionService();

        // The episodes that are on the disk, grouped by podcast: both the batch
        // page and the picker of the transcript page read their list from it.
        var library = new DownloadedLibrary(Subscriptions, Downloads, Transcripts);

        Batch = new BatchService(
            Subscriptions, Downloads, library, Converter, Models, Transcriber, Transcripts, Translator);
        Storage = new StorageService(Transcripts);

        ManageViewModel = new ManageViewModel(Subscriptions, Covers, PodcastSearch);
        PlayerViewModel = new PlayerViewModel(Player, History, PlaybackPositions);
        SubscriptionsViewModel = new SubscriptionsViewModel(Subscriptions, Covers, Downloads, PlayerViewModel);
        SettingsViewModel = new SettingsViewModel(
            Translation, WordLookup, Models, Subscriptions, Storage, library);
        TranscriptViewModel = new TranscriptViewModel(
            Subscriptions, library, Transcripts, Models, Transcriber, Translator, Summarizer,
            Converter, PlayerViewModel, WordLookup);
        HistoryViewModel = new HistoryViewModel(History, Subscriptions, Transcripts, library);
        BatchViewModel = new BatchViewModel(Subscriptions, Batch, Transcripts);

        // The folders and the proxy are settings, so they follow them when they change.
        SettingsService.Changed += (_, _) =>
        {
            Downloads.RootDirectory = SettingsService.DownloadDirectory;
            Models.RootDirectory = SettingsService.ModelDirectory;

            // Every request that goes out follows the proxy.
            ApplyProxy();
        };
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // The app-level XAML asks for the system theme; the stored choice overrides it.
        SettingsService.Initialise();

        // The stored download folder only becomes known now that the settings are read.
        Downloads.RootDirectory = SettingsService.DownloadDirectory;
        Models.RootDirectory = SettingsService.ModelDirectory;

        // The notes of the episodes are read before the feeds are: the episodes
        // that are already known get their notes back.
        Shownotes.Load();

        ApplyProxy();
    }

    /// <summary>Puts the proxy of the settings into the HTTP layer.</summary>
    private void ApplyProxy()
    {
        HttpClientProvider.ProxyMode = SettingsService.ProxyMode;
        HttpClientProvider.ProxyHost = SettingsService.ProxyHost;
        HttpClientProvider.ProxyPort = SettingsService.ProxyPort;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();

            // The time that was heard is written into the history from time to
            // time; the last of it is written when the app goes. The position of
            // the playback is written with it, so the episode is continued from
            // where it was left the next time it is played.
            desktop.ShutdownRequested += (_, _) =>
            {
                PlayerViewModel.SavePlaybackPosition();
                PlayerViewModel.CommitListening();
            };

            // The player is a program of its own: it does not stop when the app
            // goes, so the episode would keep playing in the background. It is
            // stopped here, when the app is on its way out — and the time that
            // was heard and the position that was reached are written first.
            desktop.Exit += (_, _) =>
            {
                PlayerViewModel.SavePlaybackPosition();
                PlayerViewModel.CommitListening();
                Player.Dispose();
            };

            // The model of the transcription stays in memory while the app runs,
            // so that a batch of episodes does not read it from the disk again
            // and again. It gives the memory back when the app goes.
            desktop.Exit += (_, _) => Transcriber.Dispose();
        }

        // The runtime stops the app when it is told to (a signal, the end of
        // the session): the player has to go with it there as well, and the time
        // that was heard and the position that was reached are written first.
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            PlayerViewModel.SavePlaybackPosition();
            PlayerViewModel.CommitListening();
            Player.Dispose();
        };

        base.OnFrameworkInitializationCompleted();
    }
}

using System.Text.Json;
using Avalonia;
using Avalonia.Styling;

namespace tinypod.Services;

/// <summary>
/// The endpoint, model and key that belong to one translation service. The values
/// are kept as they were configured, so an empty model (Ollama's) stays empty.
/// </summary>
public sealed record TranslationProfile(string? Endpoint, string? Model, string? ApiKey);

/// <summary>
/// The settings of the app: the theme of the interface, the folder the episode audio is
/// downloaded into and the settings of the translation.
///
/// They all live in one small file, so changing one of them cannot overwrite the other.
/// The file is written the way the subscriptions are: into a temporary file first, then
/// moved into place.
/// </summary>
public static class SettingsService
{
    private const string SettingsFolder = "tinypod";
    private const string SettingsFile = "settings.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// The configuration of every translation service, by the name of the service.
    ///
    /// The service in use keeps its own in <see cref="TranslationEndpoint"/> and the
    /// fields beside it; this is what the other services are remembered by, so a
    /// switch away and back does not lose what was configured for them.
    /// </summary>
    private static readonly Dictionary<string, TranslationProfile> Profiles =
        new(StringComparer.Ordinal);

    /// <summary>The theme in use.</summary>
    public static AppTheme Theme { get; private set; } = AppTheme.System;

    /// <summary>The folder the episode audio is downloaded into.</summary>
    public static string DownloadDirectory { get; private set; } = EpisodeDownloadService.DefaultRootDirectory();

    /// <summary>The folder the speech models are kept in.</summary>
    public static string ModelDirectory { get; private set; } = DefaultModelDirectory();

    /// <summary>The translation service in use: the name of one of the presets.</summary>
    public static string TranslationProvider { get; private set; } = TranslationPresets.DeepSeek.Name;

    /// <summary>The address of the translation API.</summary>
    public static string TranslationEndpoint { get; private set; } = TranslationPresets.DeepSeek.Endpoint;

    /// <summary>The model the translation API is asked for.</summary>
    public static string TranslationModel { get; private set; } = TranslationPresets.DeepSeek.Model;

    /// <summary>The key sent to the translation API.</summary>
    public static string TranslationApiKey { get; private set; } = string.Empty;

    /// <summary>The language the transcript is translated into.</summary>
    public static string TranslationTargetLanguage { get; private set; } = TranslationLanguages.Default;

    /// <summary>The address of the dictionary the transcript page looks words up in.</summary>
    public static string DictionaryEndpoint { get; private set; } = DefaultDictionaryEndpoint;

    /// <summary>The dictionary API when nothing else was chosen.</summary>
    public const string DefaultDictionaryEndpoint = "https://ecdict.gkzenti.cn/dict/";

    /// <summary>
    /// Where the transcript page looks a word up: the dictionary API, or the
    /// translation API (an AI model). The dictionary is the default, so an
    /// installation that is updated keeps the behaviour it had.
    /// </summary>
    public static LookupSource LookupSource { get; private set; } = LookupSource.Dictionary;

    /// <summary>
    /// How many requests to the translation API may be on their way at the same time.
    /// </summary>
    public static int TranslationConcurrency { get; private set; } = DefaultTranslationConcurrency;

    /// <summary>The number of requests that are on their way when nothing is chosen.</summary>
    public const int DefaultTranslationConcurrency = 10;

    /// <summary>The fewest requests that may be on their way at the same time.</summary>
    public const int MinTranslationConcurrency = 1;

    /// <summary>The most requests that may be on their way at the same time.</summary>
    public const int MaxTranslationConcurrency = 100;

    /// <summary>The engine the transcription runs on.</summary>
    public static WhisperEngine TranscriptionEngine { get; private set; } = WhisperEngine.Local;

    /// <summary>The Whisper model the transcription uses.</summary>
    public static string WhisperModel { get; private set; } = "tiny";

    /// <summary>
    /// The language of the audio: a language code, or "auto" when the model detects it.
    /// </summary>
    public static string AudioLanguage { get; private set; } = "auto";

    /// <summary>The size of the text of the transcript, in points.</summary>
    public static double TranscriptFontSize { get; private set; } = DefaultTranscriptFontSize;

    /// <summary>How the app reaches the internet.</summary>
    public static ProxyMode ProxyMode { get; private set; } = ProxyMode.None;

    /// <summary>The address of the proxy of the user.</summary>
    public static string ProxyHost { get; private set; } = DefaultProxyHost;

    /// <summary>The port of the proxy of the user.</summary>
    public static int ProxyPort { get; private set; } = DefaultProxyPort;

    /// <summary>The address of the proxy of the user when nothing else was chosen.</summary>
    public const string DefaultProxyHost = HttpClientProvider.DefaultProxyHost;

    /// <summary>The port of the proxy of the user when nothing else was chosen.</summary>
    public const int DefaultProxyPort = HttpClientProvider.DefaultProxyPort;

    /// <summary>The size of the text of the transcript when nothing was chosen.</summary>
    public const double DefaultTranscriptFontSize = 13;

    /// <summary>The smallest size the text of the transcript can have.</summary>
    public const double MinTranscriptFontSize = 11;

    /// <summary>The largest size the text of the transcript can have.</summary>
    public const double MaxTranscriptFontSize = 28;

    /// <summary>
    /// The default folder for the speech models:
    /// ~/.local/share/tinypod/models on Linux, %LOCALAPPDATA%\tinypod\models on Windows.
    /// </summary>
    public static string DefaultModelDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "tinypod",
        "models");

    /// <summary>Raised when a setting changed.</summary>
    public static event EventHandler? Changed;

    /// <summary>
    /// Reads the stored settings and applies the theme. Called once, when the app
    /// starts, after the app-level XAML has been loaded (the XAML asks for the system
    /// theme, which the stored choice then overrides).
    /// </summary>
    public static void Initialise()
    {
        Load();
        ApplyTheme(Theme);
    }

    /// <summary>Applies a theme. Does nothing when it is already active.</summary>
    public static void SetTheme(AppTheme theme)
    {
        if (theme == Theme)
        {
            return;
        }

        Theme = theme;
        ApplyTheme(theme);
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Sets the folder the episode audio is downloaded into. An empty value falls back
    /// to the default folder.
    /// </summary>
    public static void SetDownloadDirectory(string? directory)
    {
        var path = Expand(directory);
        if (path.Length == 0)
        {
            path = EpisodeDownloadService.DefaultRootDirectory();
        }

        if (string.Equals(path, DownloadDirectory, StringComparison.Ordinal))
        {
            return;
        }

        DownloadDirectory = path;
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Sets the folder the speech models are kept in. An empty value falls back to the
    /// default folder.
    /// </summary>
    public static void SetModelDirectory(string? directory)
    {
        var path = Expand(directory);
        if (path.Length == 0)
        {
            path = DefaultModelDirectory();
        }

        if (string.Equals(path, ModelDirectory, StringComparison.Ordinal))
        {
            return;
        }

        ModelDirectory = path;
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Stores how the app reaches the internet. An empty address falls back to the
    /// default one, and a port outside of what is allowed falls back to the nearest
    /// one that is.
    /// </summary>
    public static void SetProxy(ProxyMode mode, string? host, int? port)
    {
        var newHost = host?.Trim() ?? string.Empty;

        if (newHost.Length == 0)
        {
            newHost = DefaultProxyHost;
        }

        var newPort = Math.Clamp(port ?? DefaultProxyPort, 1, 65535);

        if (mode == ProxyMode &&
            string.Equals(newHost, ProxyHost, StringComparison.Ordinal) &&
            newPort == ProxyPort)
        {
            return;
        }

        ProxyMode = mode;
        ProxyHost = newHost;
        ProxyPort = newPort;

        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// The configuration that is kept for a service, or null when it was never
    /// configured. The values are handed back as they are — Ollama's model is
    /// empty on purpose — so the caller only falls back when it gets null.
    /// </summary>
    public static TranslationProfile? GetTranslationProfile(string? provider) =>
        !string.IsNullOrEmpty(provider) &&
        Profiles.TryGetValue(provider, out var profile)
            ? profile
            : null;

    /// <summary>
    /// Stores the settings of the translation. An empty endpoint, model or key falls
    /// back to the one of the service that is in use, so a half-filled form still
    /// works. Ollama's model has no fallback: it is the one the user pulled, and only
    /// the user knows its name.
    ///
    /// The configuration of every service is kept: switching the provider saves the
    /// one that is being left under its own name and reads the one that is being
    /// picked, so switching back puts the endpoint, the model and the key back.
    /// </summary>
    public static void SetTranslation(
        string? provider,
        string? endpoint,
        string? model,
        string? apiKey,
        string? targetLanguage)
    {
        var preset = TranslationPresets.Find(provider) ?? TranslationPresets.DeepSeek;

        var newEndpoint = endpoint?.Trim() ?? string.Empty;
        var newModel = model?.Trim() ?? string.Empty;
        var newKey = apiKey?.Trim() ?? string.Empty;
        var newLanguage = targetLanguage?.Trim() ?? string.Empty;

        if (newEndpoint.Length == 0)
        {
            newEndpoint = preset.Endpoint;
        }

        if (newModel.Length == 0)
        {
            newModel = preset.Model;
        }

        if (newKey.Length == 0)
        {
            newKey = preset.ApiKey;
        }

        if (newLanguage.Length == 0)
        {
            newLanguage = TranslationLanguages.Default;
        }

        if (preset.Name == TranslationProvider &&
            newEndpoint == TranslationEndpoint &&
            newModel == TranslationModel &&
            newKey == TranslationApiKey &&
            newLanguage == TranslationTargetLanguage)
        {
            return;
        }

        // The service is being switched: keep what the one that is left was
        // configured with, so it is put back when it is picked again.
        if (!string.Equals(preset.Name, TranslationProvider, StringComparison.Ordinal))
        {
            Profiles[TranslationProvider] = new TranslationProfile(
                TranslationEndpoint,
                TranslationModel,
                TranslationApiKey);
        }

        TranslationProvider = preset.Name;
        TranslationEndpoint = newEndpoint;
        TranslationModel = newModel;
        TranslationApiKey = newKey;
        TranslationTargetLanguage = newLanguage;

        Profiles[TranslationProvider] = new TranslationProfile(
            TranslationEndpoint,
            TranslationModel,
            TranslationApiKey);

        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Stores how many requests to the translation API may be on their way at the same
    /// time. A number outside of what is allowed falls back to the nearest one that is.
    /// </summary>
    public static void SetTranslationConcurrency(int concurrency)
    {
        var value = Math.Clamp(
            concurrency,
            MinTranslationConcurrency,
            MaxTranslationConcurrency);

        if (value == TranslationConcurrency)
        {
            return;
        }

        TranslationConcurrency = value;
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Stores the address of the dictionary API. An empty value falls back to the
    /// default one, so the box can be cleared without turning the lookup off.
    /// </summary>
    public static void SetDictionaryEndpoint(string? endpoint)
    {
        var newEndpoint = endpoint?.Trim() ?? string.Empty;

        if (newEndpoint.Length == 0)
        {
            newEndpoint = DefaultDictionaryEndpoint;
        }

        if (string.Equals(newEndpoint, DictionaryEndpoint, StringComparison.Ordinal))
        {
            return;
        }

        DictionaryEndpoint = newEndpoint;
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Stores where a word of the transcript is looked up.</summary>
    public static void SetLookupSource(LookupSource source)
    {
        if (source == LookupSource)
        {
            return;
        }

        LookupSource = source;
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Stores the engine the transcription runs on.</summary>
    public static void SetTranscriptionEngine(WhisperEngine engine)
    {
        if (engine == TranscriptionEngine)
        {
            return;
        }

        TranscriptionEngine = engine;
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Stores the Whisper model the transcription uses.</summary>
    public static void SetWhisperModel(string? model)
    {
        var name = model?.Trim() ?? string.Empty;
        if (name.Length == 0 || WhisperModelService.Find(name) is null)
        {
            return;
        }

        if (string.Equals(name, WhisperModel, StringComparison.Ordinal))
        {
            return;
        }

        WhisperModel = name;
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Stores the language of the audio.</summary>
    public static void SetAudioLanguage(string? language)
    {
        var name = language?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            name = "auto";
        }

        if (string.Equals(name, AudioLanguage, StringComparison.Ordinal))
        {
            return;
        }

        AudioLanguage = name;
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Stores the size of the text of the transcript. A size outside of what the
    /// text can be read at falls back to the nearest one that can.
    /// </summary>
    public static void SetTranscriptFontSize(double size)
    {
        var value = Math.Clamp(size, MinTranscriptFontSize, MaxTranscriptFontSize);

        if (Math.Abs(value - TranscriptFontSize) < 0.01)
        {
            return;
        }

        TranscriptFontSize = value;
        Save();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Hands the theme to Avalonia.</summary>
    private static void ApplyTheme(AppTheme theme)
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        app.RequestedThemeVariant = theme switch
        {
            AppTheme.Light => ThemeVariant.Light,
            AppTheme.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    /// <summary>Turns a path into one that is easier to read: the home folder becomes "~".</summary>
    public static string DisplayPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0 && path.StartsWith(home, StringComparison.Ordinal))
        {
            return "~" + path[home.Length..];
        }

        return path;
    }

    /// <summary>Turns a path that starts with "~" into the full path again.</summary>
    public static string Expand(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var trimmed = path.Trim();
        if (trimmed == "~")
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (trimmed.StartsWith("~/", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, trimmed[2..]);
        }

        return trimmed;
    }

    /// <summary>The value, or the fallback when it is missing or empty.</summary>
    private static string ValueOr(string? value, string fallback)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        return trimmed.Length == 0 ? fallback : trimmed;
    }

    /// <summary>%APPDATA%\tinypod\settings.json on Windows, ~/.config/tinypod/settings.json on Linux.</summary>
    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        SettingsFolder,
        SettingsFile);

    private static void Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return;
            }

            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<Settings>(json, Options);
            if (settings is null)
            {
                return;
            }

            // The configuration of the services that are not in use. A profile that
            // was written by hand may have been left half-filled, so a missing value
            // falls back to the one of the preset — but an empty model stays empty
            // when the preset names none (Ollama).
            Profiles.Clear();

            if (settings.TranslationProfiles is not null)
            {
                foreach (var (name, profile) in settings.TranslationProfiles)
                {
                    if (profile is null || TranslationPresets.Find(name) is not { } known)
                    {
                        continue;
                    }

                    Profiles[name] = new TranslationProfile(
                        ValueOr(profile.Endpoint, known.Endpoint),
                        ValueOr(profile.Model, known.Model),
                        ValueOr(profile.ApiKey, known.ApiKey));
                }
            }

            if (settings.Theme is { } theme && Enum.TryParse<AppTheme>(theme, out var parsed))
            {
                Theme = parsed;
            }

            var directory = Expand(settings.DownloadDirectory);
            if (directory.Length > 0)
            {
                DownloadDirectory = directory;
            }

            var models = Expand(settings.ModelDirectory);
            if (models.Length > 0)
            {
                ModelDirectory = models;
            }

            var provider = TranslationPresets.Find(settings.TranslationProvider);
            if (provider is not null)
            {
                TranslationProvider = provider.Name;
            }

            var endpoint = settings.TranslationEndpoint?.Trim();
            if (!string.IsNullOrEmpty(endpoint))
            {
                TranslationEndpoint = endpoint;
            }
            else if (provider is not null)
            {
                TranslationEndpoint = provider.Endpoint;
            }

            var model = settings.TranslationModel?.Trim();
            if (!string.IsNullOrEmpty(model))
            {
                TranslationModel = model;
            }
            else if (provider is not null)
            {
                // A model that is empty on purpose has to be read back as it is:
                // Ollama's preset names none, and keeping the model of another
                // service would send its name to the local API.
                TranslationModel = provider.Model;
            }

            var apiKey = settings.TranslationApiKey?.Trim();
            TranslationApiKey = string.IsNullOrEmpty(apiKey) && provider is not null
                ? provider.ApiKey
                : apiKey ?? string.Empty;

            // The flat fields are the configuration of the service that was in use
            // when the file was written: they are the truth about that service, and
            // they are the profile an older file (one without profiles) has.
            Profiles[TranslationProvider] = new TranslationProfile(
                TranslationEndpoint,
                TranslationModel,
                TranslationApiKey);

            var language = settings.TranslationTargetLanguage?.Trim();
            if (!string.IsNullOrEmpty(language))
            {
                TranslationTargetLanguage = language;
            }

            // A number that was written by hand may be out of range: it falls back to
            // the nearest one that is allowed.
            if (settings.TranslationConcurrency is { } concurrency)
            {
                TranslationConcurrency = Math.Clamp(
                    concurrency,
                    MinTranslationConcurrency,
                    MaxTranslationConcurrency);
            }

            var dictionary = settings.DictionaryEndpoint?.Trim();
            if (!string.IsNullOrEmpty(dictionary))
            {
                DictionaryEndpoint = dictionary;
            }

            if (Enum.TryParse<LookupSource>(settings.LookupSource, ignoreCase: true, out var lookupSource))
            {
                LookupSource = lookupSource;
            }

            if (Enum.TryParse<WhisperEngine>(settings.TranscriptionEngine, out var engine))
            {
                TranscriptionEngine = engine;
            }

            var whisper = settings.WhisperModel?.Trim();
            if (!string.IsNullOrEmpty(whisper) && WhisperModelService.Find(whisper) is not null)
            {
                WhisperModel = whisper;
            }

            var audio = settings.AudioLanguage?.Trim();
            if (!string.IsNullOrEmpty(audio))
            {
                AudioLanguage = audio;
            }

            if (settings.TranscriptFontSize is { } size)
            {
                TranscriptFontSize = Math.Clamp(size, MinTranscriptFontSize, MaxTranscriptFontSize);
            }

            if (Enum.TryParse<ProxyMode>(settings.ProxyMode, out var proxyMode))
            {
                ProxyMode = proxyMode;
            }

            var proxyHost = settings.ProxyHost?.Trim();
            if (!string.IsNullOrEmpty(proxyHost))
            {
                ProxyHost = proxyHost;
            }

            if (settings.ProxyPort is { } proxyPort)
            {
                ProxyPort = Math.Clamp(proxyPort, 1, 65535);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A missing or unreadable settings file must not stop the app from starting.
        }
    }

    private static void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var settings = new Settings(
                Theme.ToString(),
                DownloadDirectory,
                ModelDirectory,
                TranslationProvider,
                TranslationEndpoint,
                TranslationModel,
                TranslationApiKey,
                TranslationTargetLanguage,
                TranslationConcurrency,
                new Dictionary<string, TranslationProfile>(Profiles, StringComparer.Ordinal),
                DictionaryEndpoint,
                LookupSource.ToString(),
                TranscriptionEngine.ToString(),
                WhisperModel,
                AudioLanguage,
                TranscriptFontSize,
                ProxyMode.ToString(),
                ProxyHost,
                ProxyPort);

            // Write to a temporary file first, so a crash cannot leave a broken file.
            var temporary = SettingsPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Options));

            File.Move(temporary, SettingsPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember a setting is no reason to complain about it.
        }
    }

    /// <summary>What is written to the settings file.</summary>
    private sealed record Settings(
        string? Theme,
        string? DownloadDirectory,
        string? ModelDirectory,
        string? TranslationProvider,
        string? TranslationEndpoint,
        string? TranslationModel,
        string? TranslationApiKey,
        string? TranslationTargetLanguage,
        int? TranslationConcurrency,
        Dictionary<string, TranslationProfile>? TranslationProfiles,
        string? DictionaryEndpoint,
        string? LookupSource,
        string? TranscriptionEngine,
        string? WhisperModel,
        string? AudioLanguage,
        double? TranscriptFontSize,
        string? ProxyMode,
        string? ProxyHost,
        int? ProxyPort);
}

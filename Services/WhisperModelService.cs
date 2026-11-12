namespace tinypod.Services;

/// <summary>One Whisper model the app can use.</summary>
/// <param name="Name">The name shown in the picker.</param>
/// <param name="FileName">The name of the file the model is stored under.</param>
/// <param name="Url">Where the model is downloaded from.</param>
/// <param name="Size">How large the model is, roughly.</param>
public sealed record WhisperModelInfo(string Name, string FileName, string Url, long Size);

/// <summary>
/// Keeps the Whisper models on disk and downloads the ones that are missing.
///
/// The models are the ggml files of whisper.cpp — the format Whisper.net reads — and
/// they come from the repository of whisper.cpp itself:
/// <c>huggingface.co/ggerganov/whisper.cpp</c>.
///
/// The app downloads the file itself instead of handing the job to
/// <c>WhisperGgmlDownloader</c> for two reasons: the download has to report a
/// percentage, and the library hands out a stream without the length of the file; and
/// the CDNs in front of the models answer 403 to a client that does not look like a
/// browser — the same rule the podcast feeds obey.
/// </summary>
public sealed class WhisperModelService
{
    /// <summary>
    /// Where the models are downloaded from: the ggml files of whisper.cpp, the format
    /// Whisper.net reads.
    /// </summary>
    private const string Repository = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main";

    /// <summary>Upper bound for one download; the largest model is 1.6 GB.</summary>
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(60);

    /// <summary>The models, in the order the picker shows them.</summary>
    public static readonly IReadOnlyList<WhisperModelInfo> Models =
    [
        new WhisperModelInfo("tiny", "ggml-tiny.bin", $"{Repository}/ggml-tiny.bin?download=true", 77_691_713),
        new WhisperModelInfo("tiny.en", "ggml-tiny.en.bin", $"{Repository}/ggml-tiny.en.bin?download=true", 77_691_713),
        new WhisperModelInfo("base", "ggml-base.bin", $"{Repository}/ggml-base.bin?download=true", 147_951_465),
        new WhisperModelInfo("base.en", "ggml-base.en.bin", $"{Repository}/ggml-base.en.bin?download=true", 147_951_465),
        new WhisperModelInfo("small", "ggml-small.bin", $"{Repository}/ggml-small.bin?download=true", 487_601_967),
        new WhisperModelInfo("small.en", "ggml-small.en.bin", $"{Repository}/ggml-small.en.bin?download=true", 487_601_967),
        new WhisperModelInfo("medium", "ggml-medium.bin", $"{Repository}/ggml-medium.bin?download=true", 1_532_063_223),
        new WhisperModelInfo("medium.en", "ggml-medium.en.bin", $"{Repository}/ggml-medium.en.bin?download=true", 1_532_063_223),
        new WhisperModelInfo(
            "turbo",
            "ggml-large-v3-turbo.bin",
            $"{Repository}/ggml-large-v3-turbo.bin?download=true",
            1_623_683_558),
    ];

    private readonly HttpClient _http;

    public WhisperModelService(HttpClient? http = null)
    {
        _http = http ?? HttpClientProvider.Create(TimeSpan.FromMinutes(60));
    }

    /// <summary>The folder the models are kept in.</summary>
    public string RootDirectory { get; set; } = DefaultRootDirectory();

    /// <summary>
    /// ~/.local/share/tinypod/models on Linux, %LOCALAPPDATA%\tinypod\models on Windows.
    /// </summary>
    public static string DefaultRootDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "tinypod",
        "models");

    /// <summary>The model with that name, or null when there is none.</summary>
    public static WhisperModelInfo? Find(string? name)
    {
        foreach (var model in Models)
        {
            if (string.Equals(model.Name, name, StringComparison.Ordinal))
            {
                return model;
            }
        }

        return null;
    }

    /// <summary>The path the model is stored under.</summary>
    public string PathFor(WhisperModelInfo model) => Path.Combine(RootDirectory, model.FileName);

    /// <summary>True when the model is on disk.</summary>
    public bool IsDownloaded(WhisperModelInfo model)
    {
        var path = PathFor(model);

        try
        {
            return File.Exists(path) && new FileInfo(path).Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Downloads the model into the model folder. The progress callback reports a value
    /// between 0 and 1 — or a negative number when the server does not say how long the
    /// file is.
    /// </summary>
    public async Task DownloadAsync(
        WhisperModelInfo model,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(RootDirectory);

        var path = PathFor(model);
        var temporary = path + ".part";

        // The body is streamed, so the client's own timeout no longer covers it: bound
        // the whole transfer with a token of our own.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(DownloadTimeout);

        try
        {
            using var response = await _http.GetAsync(
                model.Url, HttpCompletionOption.ResponseHeadersRead, budget.Token);

            if (!response.IsSuccessStatusCode)
            {
                throw new ModelException(
                    $"The server returned {(int)response.StatusCode} {response.ReasonPhrase}.");
            }

            var total = response.Content.Headers.ContentLength ?? 0;

            await using var source = await response.Content.ReadAsStreamAsync(budget.Token);
            await using var target = File.Create(temporary);

            var buffer = new byte[81920];
            long written = 0;
            int read;

            while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), budget.Token)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), budget.Token);
                written += read;

                // A server that does not send a length leaves the download without a
                // percentage; the caller is told so with a negative value.
                progress?.Report(total > 0
                    ? Math.Clamp((double)written / total, 0, 1)
                    : -1);
            }

            progress?.Report(1);

            File.Move(temporary, path, overwrite: true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryDelete(temporary);
            throw new ModelException("The download took too long.");
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Removes the model from disk. Returns true when a file was deleted.</summary>
    public bool Delete(WhisperModelInfo model) => TryDelete(PathFor(model));

    private static bool TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Raised when a model cannot be downloaded.</summary>
public sealed class ModelException : Exception
{
    public ModelException(string message) : base(message)
    {
    }

    public ModelException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

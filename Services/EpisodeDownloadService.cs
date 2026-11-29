using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using tinypod.Models;

namespace tinypod.Services;

/// <summary>
/// Downloads episode audio to disk.
///
/// The file is written under a temporary name and moved into place only once the
/// download has finished, so an interrupted transfer never leaves a truncated file
/// behind that looks like a complete episode.
/// </summary>
public sealed class EpisodeDownloadService
{
    /// <summary>Extensions we recognise as audio; anything else is stored as .mp3.</summary>
    private static readonly string[] KnownExtensions =
    {
        ".mp3", ".m4a", ".mp4", ".aac", ".ogg", ".opus", ".wav", ".flac",
    };

    /// <summary>Upper bound for one download.</summary>
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);

    private readonly HttpClient _http;

    public EpisodeDownloadService(HttpClient? http = null)
    {
        _http = http ?? HttpClientProvider.Create(TimeSpan.FromMinutes(30));
    }

    /// <summary>The folder the audio files are written to.</summary>
    public string RootDirectory { get; set; } = DefaultRootDirectory();

    /// <summary>%LOCALAPPDATA%\tinypod\media on Windows, ~/.local/share/tinypod/media on Linux.</summary>
    public static string DefaultRootDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "tinypod",
        "media");

    /// <summary>
    /// Downloads the episode's audio file and returns the path it was written to.
    /// The progress callback reports a value between 0 and 1 — or a negative number
    /// when the server does not say how long the file is.
    /// </summary>
    public async Task<string> DownloadAsync(
        PodcastEpisode episode,
        string podcastTitle,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var url = episode.AudioUrl.Trim();
        if (url.Length == 0)
        {
            throw new DownloadException("The episode has no audio address.");
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new DownloadException("The audio address is not a http(s) URL.");
        }

        var directory = Path.Combine(RootDirectory, SafeName(podcastTitle));
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, FileName(episode));
        var temporary = path + ".part";

        // The body is streamed, so the client's own timeout no longer covers it: bound
        // the whole transfer with a token of our own.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(DownloadTimeout);

        try
        {
            using var response = await _http.GetAsync(
                uri, HttpCompletionOption.ResponseHeadersRead, budget.Token);

            if (!response.IsSuccessStatusCode)
            {
                throw new DownloadException(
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
            return path;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryDelete(temporary);
            throw new DownloadException("The download took too long.");
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Removes the downloaded file. Returns true when a file was deleted.</summary>
    public bool Delete(PodcastEpisode episode)
    {
        if (string.IsNullOrWhiteSpace(episode.LocalPath))
        {
            return false;
        }

        var deleted = TryDelete(episode.LocalPath);
        episode.LocalPath = string.Empty;
        episode.IsDownloaded = false;
        return deleted;
    }

    /// <summary>True when the episode's audio file is still on disk.</summary>
    public static bool IsOnDisk(PodcastEpisode episode) =>
        !string.IsNullOrWhiteSpace(episode.LocalPath) && File.Exists(episode.LocalPath);

    /// <summary>True when the path carries the extension of an audio file the app downloads.</summary>
    public static bool IsAudioFile(string path) =>
        KnownExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every audio file under the download folder, with the name of the podcast
    /// folder it lives in.
    ///
    /// The files are what the app has downloaded, and the app is not asked: an
    /// episode that left the feed — or whose podcast was unsubscribed — keeps its
    /// audio here, and the batch page works on the files that are there.
    /// </summary>
    public IEnumerable<(string PodcastFolder, string Path)> EnumerateAudioFiles()
    {
        if (string.IsNullOrWhiteSpace(RootDirectory) || !Directory.Exists(RootDirectory))
        {
            yield break;
        }

        string[] directories;

        try
        {
            directories = Directory.GetDirectories(RootDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var directory in directories)
        {
            string[] files;

            try
            {
                files = Directory.GetFiles(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder that cannot be read contributes nothing.
                continue;
            }

            foreach (var file in files)
            {
                if (IsAudioFile(file))
                {
                    yield return (Path.GetFileName(directory), file);
                }
            }
        }
    }

    /// <summary>
    /// The file name an episode is stored under. The title is kept for readability and a
    /// hash of the episode id keeps two episodes with the same title apart.
    /// </summary>
    public static string FileName(PodcastEpisode episode)
    {
        var name = SafeName(episode.Title);
        if (name.Length == 0)
        {
            name = "episode";
        }

        return $"{Hash(episode.Id)}-{name}{Extension(episode.AudioUrl)}";
    }

    /// <summary>
    /// The title that was written into the file name of an episode. The name starts
    /// with the hash of the episode id (<c>1a2b3c4d-Title.mp3</c>), which is dropped
    /// here: what is left is the title the file was downloaded under.
    /// </summary>
    public static string TitleFromFileName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);

        if (name.Length > 9 && name[8] == '-' && IsHash(name.AsSpan(0, 8)))
        {
            return name[9..];
        }

        return name;
    }

    /// <summary>True when the text is the eight hex digits of the hash in a file name.</summary>
    private static bool IsHash(ReadOnlySpan<char> text)
    {
        foreach (var character in text)
        {
            if (!char.IsAsciiHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The extension of an audio address, e.g. ".mp3".</summary>
    private static string Extension(string audioUrl)
    {
        if (Uri.TryCreate(audioUrl, UriKind.Absolute, out var uri))
        {
            var extension = Path.GetExtension(uri.AbsolutePath);
            if (extension.Length > 0 &&
                KnownExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                return extension.ToLowerInvariant();
            }
        }

        return ".mp3";
    }

    /// <summary>The first eight hex digits of the episode id's hash.</summary>
    private static string Hash(string id)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(id ?? string.Empty));
        return Convert.ToHexString(bytes, 0, 4).ToLowerInvariant();
    }

    /// <summary>
    /// Turns a title into something that can be used as a file name: no path separators,
    /// no characters the file system rejects, and short enough for every platform.
    /// </summary>
    public static string SafeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(name.Length);
        var invalid = Path.GetInvalidFileNameChars();

        foreach (var character in name.Trim())
        {
            builder.Append(invalid.Contains(character) || character is '/' or '\\' ? '_' : character);
        }

        var cleaned = builder.ToString().Replace("  ", " ").Trim(' ', '.', '_');

        return cleaned.Length <= 60 ? cleaned : cleaned[..60].TrimEnd();
    }

    /// <summary>Formats a byte count the way the episode list shows it.</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes <= 0)
        {
            return string.Empty;
        }

        const double Megabyte = 1024 * 1024;
        const double Gigabyte = 1024 * 1024 * 1024;

        if (bytes >= Gigabyte)
        {
            return (bytes / Gigabyte).ToString("0.0", CultureInfo.CurrentCulture) + " GB";
        }

        return (bytes / Megabyte).ToString("0.0", CultureInfo.CurrentCulture) + " MB";
    }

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

/// <summary>Raised when an episode cannot be downloaded.</summary>
public sealed class DownloadException : Exception
{
    public DownloadException(string message) : base(message)
    {
    }

    public DownloadException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

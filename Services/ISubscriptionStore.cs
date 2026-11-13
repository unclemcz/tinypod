using System.Text.Json;
using tinypod.Models;

namespace tinypod.Services;

/// <summary>Persists the user's subscriptions.</summary>
public interface ISubscriptionStore
{
    Task<IReadOnlyList<PodcastSubscription>> LoadAsync(CancellationToken ct = default);

    Task SaveAsync(IReadOnlyList<PodcastSubscription> subscriptions, CancellationToken ct = default);
}

/// <summary>Stores subscriptions as a JSON document in the user's application-data folder.</summary>
public sealed class JsonSubscriptionStore : ISubscriptionStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
    };

    private readonly string _path;

    // Only one write at a time: the temporary file has a fixed name, and two
    // writers would put their content into the same file. The batch page
    // writes the store from several episodes at once.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonSubscriptionStore(string? path = null)
    {
        _path = path ?? DefaultPath();
    }

    /// <summary>%APPDATA%\tinypod on Windows, ~/.config/tinypod on Linux, ~/Library/Application Support/tinypod on macOS.</summary>
    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "tinypod",
        "subscriptions.json");

    public string FilePath => _path;

    public async Task<IReadOnlyList<PodcastSubscription>> LoadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_path))
        {
            return Array.Empty<PodcastSubscription>();
        }

        try
        {
            await using var stream = File.OpenRead(_path);
            return await JsonSerializer.DeserializeAsync<List<PodcastSubscription>>(stream, Options, ct)
                   ?? new List<PodcastSubscription>();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A corrupt or unreadable store should not stop the app from starting.
            return Array.Empty<PodcastSubscription>();
        }
    }

    public async Task SaveAsync(IReadOnlyList<PodcastSubscription> subscriptions, CancellationToken ct = default)
    {
        var directory = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await _gate.WaitAsync(ct);
        try
        {
            // Write to a temporary file first so a crash mid-write cannot corrupt the store.
            var temporary = _path + ".tmp";
            await using (var stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, subscriptions, Options, ct);
            }

            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}

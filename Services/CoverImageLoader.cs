using System.Collections.Concurrent;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace tinypod.Services;

/// <summary>
/// Downloads and caches podcast cover art. Failures are cached as null so a broken
/// image URL is not retried on every repaint.
/// </summary>
public sealed class CoverImageLoader
{
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, Task<IImage?>> _cache = new(StringComparer.Ordinal);

    public CoverImageLoader(HttpClient? http = null)
    {
        _http = http ?? HttpClientProvider.Create(TimeSpan.FromSeconds(20));
    }

    public Task<IImage?> LoadAsync(string? url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return Task.FromResult<IImage?>(null);
        }

        return _cache.GetOrAdd(url, key => DownloadAsync(key, ct));
    }

    private async Task<IImage?> DownloadAsync(string url, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, ct);
            memory.Position = 0;

            return new Bitmap(memory);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }
}

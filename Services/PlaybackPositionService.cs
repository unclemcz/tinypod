using System.IO;
using System.Text.Json;

namespace tinypod.Services;

/// <summary>
/// Remembers where each episode was left, so playing it again continues from there.
///
/// The positions live in a file of their own next to the subscriptions. They change
/// while the playback runs, and the subscriptions file is large and written on other
/// occasions (every finished download); keeping them apart is the same reason the
/// notes and the history have files of their own.
///
/// A position belongs to the audio file, not to an episode of a feed. The file is
/// what is played: it is the same file after a refresh, which replaces every
/// episode object, and after the podcast it belongs to was unsubscribed.
/// </summary>
public sealed class PlaybackPositionService
{
    private const string Folder = "tinypod";
    private const string FileName = "positions.json";

    /// <summary>How many positions are kept; the oldest ones fall off the end.</summary>
    private const int MaxRecords = 5000;

    /// <summary>
    /// A position that differs from the stored one by less than this is the same
    /// position: the player reports the progression of the playback, and storing
    /// every report would write the file again and again.
    /// </summary>
    private static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(0.5);

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Windows paths are not case-sensitive; the paths of the other platforms are.</summary>
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly object _gate = new();
    private readonly Dictionary<string, PositionRecord> _positions = new(PathComparer);
    private bool _dirty;

    public PlaybackPositionService()
    {
        Load();
    }

    /// <summary>The position the file was left at, or null when it has none.</summary>
    public TimeSpan? Get(string? file)
    {
        var path = Normalize(file);
        if (path.Length == 0)
        {
            return null;
        }

        lock (_gate)
        {
            if (!_positions.TryGetValue(path, out var record) || record.Seconds <= 0)
            {
                return null;
            }

            return TimeSpan.FromSeconds(record.Seconds);
        }
    }

    /// <summary>Remembers where the file was left.</summary>
    public void Set(string? file, TimeSpan position)
    {
        var path = Normalize(file);
        if (path.Length == 0 || position <= TimeSpan.Zero)
        {
            return;
        }

        lock (_gate)
        {
            if (_positions.TryGetValue(path, out var record) &&
                Math.Abs(record.Seconds - position.TotalSeconds) < Tolerance.TotalSeconds)
            {
                return;
            }

            _positions[path] = new PositionRecord
            {
                File = path,
                Seconds = position.TotalSeconds,
                UpdatedAt = DateTimeOffset.Now,
            };

            _dirty = true;
            Trim();
        }
    }

    /// <summary>Forgets where the file was left — the episode played to its end.</summary>
    public void Clear(string? file)
    {
        var path = Normalize(file);
        if (path.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            if (_positions.Remove(path))
            {
                _dirty = true;
            }
        }
    }

    /// <summary>Writes the positions that changed since the last write.</summary>
    public void Save()
    {
        lock (_gate)
        {
            if (!_dirty)
            {
                return;
            }

            try
            {
                var directory = Path.GetDirectoryName(FilePath);

                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // Written to a temporary file first, so a crash cannot leave a broken file.
                var temporary = FilePath + ".tmp";
                File.WriteAllText(
                    temporary,
                    JsonSerializer.Serialize(_positions.Values.ToList(), Options));

                File.Move(temporary, FilePath, overwrite: true);
                _dirty = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not being able to remember a position is no reason to complain.
            }
        }
    }

    /// <summary>The file the positions are kept in.</summary>
    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Folder,
        FileName);

    /// <summary>The full path of a file, so the same file is found again after a restart.</summary>
    private static string Normalize(string? file)
    {
        var path = file?.Trim() ?? string.Empty;
        if (path.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is
            ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return path;
        }
    }

    /// <summary>Drops the oldest positions when there are too many.</summary>
    private void Trim()
    {
        if (_positions.Count <= MaxRecords)
        {
            return;
        }

        foreach (var key in _positions
                     .OrderBy(entry => entry.Value.UpdatedAt)
                     .Take(_positions.Count - MaxRecords)
                     .Select(entry => entry.Key)
                     .ToList())
        {
            _positions.Remove(key);
        }
    }

    /// <summary>Reads the positions from disk.</summary>
    private void Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return;
            }

            var json = File.ReadAllText(FilePath);
            var records = JsonSerializer.Deserialize<List<PositionRecord>>(json, Options);

            if (records is null)
            {
                return;
            }

            foreach (var record in records)
            {
                if (record.Seconds <= 0)
                {
                    continue;
                }

                var path = Normalize(record.File);
                if (path.Length == 0)
                {
                    continue;
                }

                // A position of a file that is gone is of no use: the audio may have
                // been cleaned away, and a position that is kept for it would only
                // make the file grow.
                if (!File.Exists(path))
                {
                    _dirty = true;
                    continue;
                }

                _positions[path] = new PositionRecord
                {
                    File = path,
                    Seconds = record.Seconds,
                    UpdatedAt = record.UpdatedAt,
                };
            }

            if (_positions.Count > MaxRecords)
            {
                Trim();
                _dirty = true;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A file that cannot be read is treated as one that is not there.
        }
    }

    /// <summary>One file and the position it was left at.</summary>
    private sealed class PositionRecord
    {
        public string File { get; set; } = string.Empty;

        public double Seconds { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }
    }
}

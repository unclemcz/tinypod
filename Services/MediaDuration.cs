using System.Diagnostics;
using System.Globalization;

namespace tinypod.Services;

/// <summary>
/// Measures the length of an audio file that is on disk.
///
/// The length a feed advertises is not always the length of the audio the host serves:
/// an ad server in front of the publisher can splice an ad into the file, while the
/// feed keeps describing the episode without it. The file is the only reliable source,
/// so it is measured with ffprobe — the tool that comes with ffmpeg, the same program
/// family the app plays the audio with. When ffprobe is not installed the length from
/// the feed is used instead.
/// </summary>
public static class MediaDuration
{
    /// <summary>Upper bound for one measurement.</summary>
    private static readonly TimeSpan MeasureTimeout = TimeSpan.FromSeconds(30);

    /// <summary>One measurement at a time — the files are read from the disk.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static string? _ffprobePath;
    private static bool _searched;

    /// <summary>True when a program that can measure the length is installed.</summary>
    public static bool IsAvailable
    {
        get
        {
            FindFfprobe();
            return _ffprobePath is not null;
        }
    }

    /// <summary>
    /// The length of the file, or null when it cannot be measured — no measuring
    /// program is installed, the file is gone, or the program did not answer.
    /// </summary>
    public static async Task<TimeSpan?> MeasureAsync(string path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        var program = FindFfprobe();
        if (program is null)
        {
            return null;
        }

        try
        {
            await Gate.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        try
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(MeasureTimeout);

            var info = new ProcessStartInfo
            {
                FileName = program,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            // ffprobe only reads the header of the file, not the audio itself.
            info.ArgumentList.Add("-v");
            info.ArgumentList.Add("error");
            info.ArgumentList.Add("-show_entries");
            info.ArgumentList.Add("format=duration");
            info.ArgumentList.Add("-of");
            info.ArgumentList.Add("default=noprint_wrappers=1:nokey=1");
            info.ArgumentList.Add(path);

            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }

            var output = await process.StandardOutput.ReadToEndAsync(budget.Token);
            await process.WaitForExitAsync(budget.Token);

            if (process.ExitCode != 0 ||
                !double.TryParse(output.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
                seconds <= 0)
            {
                return null;
            }

            return TimeSpan.FromSeconds(seconds);
        }
        catch (Exception ex) when (ex is OperationCanceledException or SystemException or IOException)
        {
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>The path of ffprobe, or null when it is not installed.</summary>
    private static string? FindFfprobe()
    {
        if (!_searched)
        {
            _searched = true;
            _ffprobePath = InstalledProgram.Find("ffprobe");
        }

        return _ffprobePath;
    }
}

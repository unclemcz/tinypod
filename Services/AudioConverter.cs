using System.Diagnostics;

namespace tinypod.Services;

/// <summary>
/// Turns the audio of an episode into the 16 kHz mono WAV that Whisper.net reads.
///
/// Whisper.net cannot read an mp3 — whisper.cpp reads WAV and FLAC — so the file is
/// converted first. The conversion is done by ffmpeg, the same way the playback is
/// left to a program that is installed on the machine.
/// </summary>
public sealed class AudioConverter
{
    private readonly string? _ffmpeg;

    public AudioConverter()
    {
        _ffmpeg = InstalledProgram.Find("ffmpeg");
    }

    /// <summary>True when ffmpeg is installed on this machine.</summary>
    public bool IsAvailable => _ffmpeg is not null;

    /// <summary>
    /// Converts the audio into a 16 kHz mono WAV at the given path.
    /// </summary>
    public async Task ConvertAsync(string audioPath, string wavePath, CancellationToken ct = default)
    {
        if (_ffmpeg is null)
        {
            throw new AudioConversionException(
                "ffmpeg is not installed on this machine, so the audio cannot be converted.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = _ffmpeg,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };

        startInfo.ArgumentList.Add("-hide_banner");
        startInfo.ArgumentList.Add("-loglevel");
        startInfo.ArgumentList.Add("error");
        startInfo.ArgumentList.Add("-y");
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(audioPath);
        startInfo.ArgumentList.Add("-ar");
        startInfo.ArgumentList.Add("16000");
        startInfo.ArgumentList.Add("-ac");
        startInfo.ArgumentList.Add("1");
        startInfo.ArgumentList.Add("-c:a");
        startInfo.ArgumentList.Add("pcm_s16le");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add("wav");
        startInfo.ArgumentList.Add(wavePath);

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        // The error is read while the process runs: a full pipe would stop it.
        var error = await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        if (process.ExitCode != 0)
        {
            throw new AudioConversionException(
                string.IsNullOrWhiteSpace(error) ? "ffmpeg could not convert the audio." : error.Trim());
        }
    }
}

/// <summary>Raised when the audio of an episode cannot be converted.</summary>
public sealed class AudioConversionException : Exception
{
    public AudioConversionException(string message) : base(message)
    {
    }

    public AudioConversionException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

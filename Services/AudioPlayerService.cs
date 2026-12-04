using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace tinypod.Services;

/// <summary>What the player is currently doing.</summary>
public enum PlaybackState
{
    Stopped,
    Playing,
    Paused,
}

/// <summary>
/// Plays a local audio file.
///
/// .NET has no audio API of its own and the cross-platform libraries that do exist only
/// cover one platform each, so the file is handed to a player program that is already
/// installed on the machine: ffplay, mpv, vlc or afplay. ffplay and mpv also report the
/// position they are at, which is used to drive the seek bar; for the others the elapsed
/// time is measured instead.
///
/// Pausing stops the player and keeps the position, so resuming starts the file again
/// from where it was left. The players used here have no pause of their own.
/// </summary>
public sealed class AudioPlayerService : IDisposable
{
    /// <summary>One of the players we know how to drive.</summary>
    private sealed class Backend
    {
        private readonly Func<string, TimeSpan, string[]> _buildArguments;

        public Backend(
            string name,
            string executable,
            bool reportsPosition,
            Func<string, TimeSpan, string[]> buildArguments)
        {
            Name = name;
            Executable = executable;
            ReportsPosition = reportsPosition;
            _buildArguments = buildArguments;
        }

        public string Name { get; }

        public string Executable { get; }

        /// <summary>True when the player prints the position it is at.</summary>
        public bool ReportsPosition { get; }

        public string[] BuildArguments(string file, TimeSpan startAt) => _buildArguments(file, startAt);
    }

    /// <summary>The players we try, in order of preference.</summary>
    private static readonly Backend[] Backends =
    {
        // ffplay prints the position within the file — after a seek it starts at the
        // point it was sent to, not at zero.
        new("ffplay", "ffplay", true, (file, startAt) => new[]
        {
            "-nodisp", "-autoexit", "-loglevel", "error", "-stats",
            "-ss", Seconds(startAt), file,
        }),
        // mpv reports the position within the file as well.
        new("mpv", "mpv", true, (file, startAt) => new[]
        {
            "--no-video", "--really-quiet",
            "--term-playing-msg=${time-pos}",
            $"--start={Seconds(startAt)}",
            file,
        }),
        new("vlc", "vlc", false, (file, startAt) => new[]
        {
            "--intf", "dummy", "--play-and-exit",
            "--start-time", Seconds(startAt),
            file,
        }),
        new("afplay", "afplay", false, (file, _) => new[] { file }),
    };

    /// <summary>ffplay prints the playback position at the start of every status line.</summary>
    private static readonly Regex FfplayPosition = new(
        @"^\s*(\d+(?:\.\d+)?)\s+M-[AS]:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>ffplay also reports the length of the file it opened.</summary>
    private static readonly Regex FfplayDuration = new(
        @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly object _gate = new();
    private readonly Stopwatch _clock = new();

    private Process? _process;
    private Backend? _backend;
    private string _file = string.Empty;
    private TimeSpan _position;
    private TimeSpan _duration;
    private TimeSpan _startOffset;
    private TimeSpan? _reported;

    public AudioPlayerService()
    {
        _backend = FindBackend();
    }

    /// <summary>The player program that will be used, or null when none was found.</summary>
    public string? BackendName => _backend?.Name;

    /// <summary>True when a player program is available on this machine.</summary>
    public bool IsAvailable => _backend is not null;

    /// <summary>The file that is loaded, empty when nothing is playing.</summary>
    public string CurrentFile
    {
        get
        {
            lock (_gate)
            {
                return _file;
            }
        }
    }

    /// <summary>How far into the file the player is.</summary>
    public TimeSpan Position
    {
        get
        {
            lock (_gate)
            {
                return CurrentPosition();
            }
        }
    }

    /// <summary>The length of the file, when it is known.</summary>
    public TimeSpan Duration
    {
        get
        {
            lock (_gate)
            {
                return _duration;
            }
        }
    }

    public PlaybackState State { get; private set; } = PlaybackState.Stopped;

    /// <summary>Raised when the player starts, pauses or stops.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised whenever the playback position moved.</summary>
    public event EventHandler<TimeSpan>? PositionChanged;

    /// <summary>Raised when the player reports the length of the file it opened.</summary>
    public event EventHandler<TimeSpan>? DurationChanged;

    /// <summary>Raised when the file played to its end.</summary>
    public event EventHandler? Finished;

    /// <summary>
    /// Starts playing a file. Returns false when no player program is available or the
    /// file cannot be read.
    /// </summary>
    public bool Play(string file, TimeSpan? duration = null, TimeSpan? startAt = null)
    {
        if (_backend is null)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            return false;
        }

        Stop();

        var offset = startAt ?? TimeSpan.Zero;
        if (offset < TimeSpan.Zero)
        {
            offset = TimeSpan.Zero;
        }

        var backend = _backend;
        Process process;

        try
        {
            var info = new ProcessStartInfo
            {
                FileName = backend.Executable,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };

            foreach (var argument in backend.BuildArguments(file, offset))
            {
                info.ArgumentList.Add(argument);
            }

            process = Process.Start(info) ?? throw new InvalidOperationException("The player did not start.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }

        process.ErrorDataReceived += (_, e) => OnLine(process, backend, e.Data);
        process.OutputDataReceived += (_, e) => OnLine(process, backend, e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        lock (_gate)
        {
            _process = process;
            _file = file;
            _position = offset;
            _startOffset = offset;
            _reported = null;
            _duration = duration ?? TimeSpan.Zero;
            _clock.Restart();
        }

        State = PlaybackState.Playing;
        StateChanged?.Invoke(this, EventArgs.Empty);
        PositionChanged?.Invoke(this, offset);

        _ = WatchAsync(process);
        return true;
    }

    /// <summary>Pauses playback. The position is kept so it can be resumed.</summary>
    public void Pause()
    {
        if (State != PlaybackState.Playing)
        {
            return;
        }

        var position = Position;

        KillProcess();

        lock (_gate)
        {
            _position = position;

            // The clock stops with the playback: the time the file is paused is not
            // part of it. Without this the clock keeps running, and the position
            // that is read when the playback continues is the one it would have
            // without the pause — the time bar jumps over it.
            _clock.Stop();
        }

        State = PlaybackState.Paused;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Continues where the playback was paused.</summary>
    public void Resume()
    {
        if (State != PlaybackState.Paused)
        {
            return;
        }

        var file = CurrentFile;
        if (file.Length == 0)
        {
            return;
        }

        Play(file, Duration, Position);
    }

    /// <summary>
    /// Sets the length of the file that is loaded. The player reports the real
    /// length when it starts, but the one that is already known can be shown
    /// before that.
    /// </summary>
    public void SetDuration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return;
        }

        lock (_gate)
        {
            _duration = duration;
        }

        DurationChanged?.Invoke(this, duration);
    }

    /// <summary>Stops the playback and forgets the file.</summary>
    public void Stop()
    {
        var hadFile = CurrentFile.Length > 0;

        KillProcess();

        lock (_gate)
        {
            _file = string.Empty;
            _position = TimeSpan.Zero;
            _startOffset = TimeSpan.Zero;
            _duration = TimeSpan.Zero;

            // The clock stops with the playback, so the position that is measured
            // when nothing plays is the one that was kept.
            _clock.Stop();
        }

        if (State != PlaybackState.Stopped)
        {
            State = PlaybackState.Stopped;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        if (hadFile)
        {
            PositionChanged?.Invoke(this, TimeSpan.Zero);
        }
    }

    /// <summary>Moves the playback to another position in the file.</summary>
    public void Seek(TimeSpan position)
    {
        if (position < TimeSpan.Zero)
        {
            position = TimeSpan.Zero;
        }

        var duration = Duration;
        if (duration > TimeSpan.Zero && position > duration)
        {
            position = duration;
        }

        if (State == PlaybackState.Playing)
        {
            var file = CurrentFile;
            if (file.Length > 0)
            {
                Play(file, duration, position);
                return;
            }
        }

        lock (_gate)
        {
            _position = position;
        }

        PositionChanged?.Invoke(this, position);
    }

    public void Dispose()
    {
        KillProcess();
    }

    /// <summary>The position, taken from the player when it reports one.</summary>
    private TimeSpan CurrentPosition()
    {
        if (_reported is { } reported)
        {
            return reported;
        }

        if (!_clock.IsRunning)
        {
            return _position;
        }

        var elapsed = _clock.Elapsed + _startOffset;
        return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
    }

    /// <summary>Reads one line the player printed.</summary>
    private void OnLine(Process process, Backend backend, string? line)
    {
        if (line is null || line.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            if (!ReferenceEquals(_process, process))
            {
                // A newer playback took over; this line is about the old one.
                return;
            }
        }

        if (!backend.ReportsPosition)
        {
            return;
        }

        var trimmed = line.Trim();

        var duration = FfplayDuration.Match(trimmed);
        if (duration.Success)
        {
            var value = TimeSpan.FromHours(int.Parse(duration.Groups[1].Value, CultureInfo.InvariantCulture)) +
                        TimeSpan.FromMinutes(int.Parse(duration.Groups[2].Value, CultureInfo.InvariantCulture)) +
                        TimeSpan.FromSeconds(double.Parse(duration.Groups[3].Value, CultureInfo.InvariantCulture));

            lock (_gate)
            {
                // The player read the file, so it knows better than the feed did.
                _duration = value;
            }

            DurationChanged?.Invoke(this, value);
        }

        var position = FfplayPosition.Match(trimmed);
        if (position.Success)
        {
            var seconds = double.Parse(position.Groups[1].Value, CultureInfo.InvariantCulture);
            Report(seconds);
            return;
        }

        // mpv prints the position on a line of its own.
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain) &&
            plain >= 0)
        {
            Report(plain);
        }
    }

    /// <summary>Records a position the player reported.</summary>
    private void Report(double seconds)
    {
        // The players report the position within the file: after a seek they start at
        // the point they were sent to. Adding the offset again would double it.
        var absolute = TimeSpan.FromSeconds(seconds);

        lock (_gate)
        {
            // ffplay starts a seek a hair before the point it was sent to (29.98
            // after a seek to 30 s), and the position would be read as having gone
            // backwards for a moment: the transcript page marks the segment before
            // the one that was picked and scrolls its panes there, then back — a
            // visible flash on every click on a time. The player has not gone back:
            // the point it was sent to is the floor.
            if (absolute < _startOffset)
            {
                absolute = _startOffset;
            }

            _reported = absolute;
        }

        PositionChanged?.Invoke(this, absolute);
    }

    /// <summary>Waits for the player to exit and reports the end of the file.</summary>
    private async Task WatchAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or SystemException)
        {
            return;
        }

        lock (_gate)
        {
            if (!ReferenceEquals(_process, process))
            {
                // The player was replaced or stopped on purpose.
                return;
            }

            _process = null;
            _file = string.Empty;
            _position = TimeSpan.Zero;
            _startOffset = TimeSpan.Zero;
            _clock.Stop();
        }

        State = PlaybackState.Stopped;
        StateChanged?.Invoke(this, EventArgs.Empty);
        PositionChanged?.Invoke(this, TimeSpan.Zero);
        Finished?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Ends the process, without treating it as the end of the file.</summary>
    private void KillProcess()
    {
        Process? process;

        lock (_gate)
        {
            process = _process;
            _process = null;
            _reported = null;
        }

        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            // The player is already gone.
        }
        finally
        {
            process.Dispose();
        }
    }

    /// <summary>Finds the first player program that is installed.</summary>
    private static Backend? FindBackend()
    {
        foreach (var backend in Backends)
        {
            if (FindOnPath(backend.Executable) is not null)
            {
                return backend;
            }
        }

        return null;
    }

    /// <summary>Looks for an executable in the directories on the PATH.</summary>
    private static string? FindOnPath(string executable)
    {
        var paths = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';')
            : new[] { string.Empty };

        foreach (var directory in paths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                string candidate;

                try
                {
                    candidate = Path.Combine(directory.Trim(), executable + extension);
                }
                catch (ArgumentException)
                {
                    continue;
                }

                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>Formats a position as the number of seconds a player expects.</summary>
    private static string Seconds(TimeSpan value) =>
        value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
}

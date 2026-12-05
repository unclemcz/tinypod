using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>
/// Drives the player bar at the bottom of the window: what is playing, where the
/// playback is, and the transport buttons.
/// </summary>
public sealed partial class PlayerViewModel : ObservableObject
{
    private readonly AudioPlayerService _player;
    private readonly HistoryService _history;
    private readonly PlaybackPositionService _positions;

    /// <summary>True while the seek bar is being dragged.</summary>
    private bool _isScrubbing;

    /// <summary>The length of the episode that is loaded.</summary>
    private TimeSpan? _duration;

    /// <summary>The position the seek bar is dragged to.</summary>
    private TimeSpan _scrubPosition;

    /// <summary>The episode that is heard now.</summary>
    private PodcastEpisode? _heardEpisode;

    /// <summary>The podcast of the episode that is heard now.</summary>
    private string _heardPodcastTitle = string.Empty;

    /// <summary>The id of the podcast of the episode that is heard now.</summary>
    private string _heardPodcastId = string.Empty;

    /// <summary>How much of the episode that is heard now was heard.</summary>
    private TimeSpan _heard;

    /// <summary>When the playback started, for the time that is heard now.</summary>
    private DateTimeOffset? _playingSince;

    /// <summary>
    /// Guards the time that was heard: the player reports from its own thread,
    /// while the timer and the exit of the app commit from the UI thread.
    /// </summary>
    private readonly object _heardGate = new();

    /// <summary>Writes the time that was heard into the history from time to time.</summary>
    private readonly DispatcherTimer _timer;

    public PlayerViewModel(
        AudioPlayerService player,
        HistoryService history,
        PlaybackPositionService positions)
    {
        _player = player;
        _history = history;
        _positions = positions;

        _player.StateChanged += (_, _) =>
        {
            CountListening();
            OnPlayerChanged();
        };

        _player.PositionChanged += (_, _) => OnPlayerChanged();
        _player.Finished += (_, _) =>
        {
            // The episode played to its end, so there is nothing left to resume: it
            // starts from the beginning when it is played again.
            ForgetPlaybackPosition();
            OnPlayerChanged();
        };

        // The player reads the length from the file, which can be more accurate than
        // the length the feed published.
        _player.DurationChanged += (_, _) => OnPlayerChanged();

        // The time that was heard and the position of the playback are written every
        // minute, so a crash does not lose more than that.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _timer.Tick += (_, _) =>
        {
            CommitListening();
            SavePlaybackPosition();
        };
        _timer.Start();
    }

    /// <summary>Title of the episode that is loaded.</summary>
    [ObservableProperty]
    private string _nowPlayingTitle = string.Empty;

    /// <summary>
    /// The episode that is loaded in the player. The transcript page shows the
    /// transcript of this one when the 转写与译文 button is pressed.
    /// </summary>
    [ObservableProperty]
    private PodcastEpisode? _currentEpisode;

    /// <summary>
    /// The id of the podcast the loaded episode belongs to. It tells two
    /// podcasts apart when they carry the same file.
    /// </summary>
    public string CurrentPodcastId { get; private set; } = string.Empty;

    /// <summary>Podcast the loaded episode belongs to.</summary>
    [ObservableProperty]
    private string _nowPlayingPodcast = string.Empty;

    /// <summary>Message shown when the playback could not be started.</summary>
    [ObservableProperty]
    private string? _statusMessage;

    /// <summary>Width of the seek track in pixels, set by the view.</summary>
    [ObservableProperty]
    private double _trackWidth;

    /// <summary>True when an episode is loaded.</summary>
    public bool HasEpisode => NowPlayingTitle.Length > 0;

    /// <summary>The file that is loaded in the player, empty when nothing is loaded.</summary>
    public string CurrentFile => _player.CurrentFile;

    /// <summary>First character of the podcast, shown in the player bar.</summary>
    public string NowPlayingInitial =>
        NowPlayingPodcast.Length == 0 ? "·" : NowPlayingPodcast[..1];

    /// <summary>True while the file is playing.</summary>
    public bool IsPlaying => _player.State == PlaybackState.Playing;

    /// <summary>True when the playback is paused.</summary>
    public bool IsPaused => _player.State == PlaybackState.Paused;

    /// <summary>True when a player program is installed on this machine.</summary>
    public bool IsAvailable => _player.IsAvailable;

    /// <summary>
    /// The timeline of the episode that is loaded: the lines the publisher wrote
    /// into the notes of the episode.
    /// </summary>
    public ObservableCollection<ChapterItemViewModel> Chapters { get; } = new();

    /// <summary>True when the episode that is loaded has a timeline.</summary>
    public bool HasChapters => Chapters.Count > 0;

    /// <summary>The line of the timeline the playback is at.</summary>
    private ChapterItemViewModel? _currentChapter;

    /// <summary>The player program that is used, e.g. "ffplay".</summary>
    public string BackendName => _player.BackendName ?? string.Empty;

    /// <summary>The position in the file, e.g. "12:04".</summary>
    public string PositionText => Format(DisplayPosition);

    /// <summary>
    /// True while the time at the right of the seek bar shows what is left of the
    /// episode instead of its length.
    /// </summary>
    private bool _showRemaining;

    /// <summary>
    /// The time at the right of the seek bar: the length of the episode, or what
    /// is left of it when the time was clicked. The remaining time carries a minus
    /// in front of it, as the players that show one do.
    /// </summary>
    public string DurationText
    {
        get
        {
            if (!_showRemaining)
            {
                return Format(_player.Duration);
            }

            var remaining = _player.Duration - DisplayPosition;

            // An episode that is over has nothing left to count down.
            return remaining > TimeSpan.Zero
                ? "-" + Format(remaining)
                : Format(TimeSpan.Zero);
        }
    }

    /// <summary>
    /// Switches the time at the right of the seek bar between the length of the
    /// episode and what is left of it.
    /// </summary>
    [RelayCommand]
    private void ToggleRemaining()
    {
        _showRemaining = !_showRemaining;
        OnPropertyChanged(nameof(DurationText));
    }

    /// <summary>The length of the file.</summary>
    public TimeSpan Duration => _player.Duration;

    /// <summary>
    /// The position that is shown: the one the seek bar is dragged to while it is
    /// dragged, and the real one otherwise.
    /// </summary>
    public TimeSpan DisplayPosition => _isScrubbing ? _scrubPosition : _player.Position;

    /// <summary>
    /// The position of the playback itself, which is not the one the seek bar is
    /// dragged to. The repeat of a line is told about the end of the line by it,
    /// so a drag of the seek bar does not restart the line on its way past it.
    /// </summary>
    public TimeSpan Position => _player.Position;

    /// <summary>True while the seek bar is being dragged.</summary>
    public bool IsScrubbing => _isScrubbing;

    /// <summary>How far the playback has come, between 0 and 1.</summary>
    public double Progress
    {
        get
        {
            var duration = _player.Duration;
            if (duration <= TimeSpan.Zero)
            {
                return 0;
            }

            var ratio = DisplayPosition.TotalSeconds / duration.TotalSeconds;
            return ratio < 0 ? 0 : ratio > 1 ? 1 : ratio;
        }
    }

    /// <summary>How wide the filled part of the seek bar is, in pixels.</summary>
    public double ProgressWidth => TrackWidth * Progress;

    partial void OnTrackWidthChanged(double value) => OnPropertyChanged(nameof(ProgressWidth));

    /// <summary>Starts a drag on the seek bar: the bar follows the pointer from now on.</summary>
    public void BeginScrub(TimeSpan position)
    {
        _isScrubbing = true;
        _scrubPosition = position;
        OnPlayerChanged();
    }

    /// <summary>Follows the pointer while the seek bar is dragged.</summary>
    public void UpdateScrub(TimeSpan position)
    {
        if (!_isScrubbing)
        {
            return;
        }

        _scrubPosition = position;
        OnPlayerChanged();
    }

    /// <summary>Ends the drag and jumps to the position the bar was dragged to.</summary>
    public void EndScrub(TimeSpan position)
    {
        _isScrubbing = false;
        _scrubPosition = position;

        _player.Seek(position);
        OnPlayerChanged();
    }

    /// <summary>Raised when the previous button in the player bar is pressed.</summary>
    public event EventHandler? PreviousRequested;

    /// <summary>Raised when the next button in the player bar is pressed.</summary>
    public event EventHandler? NextRequested;

    /// <summary>Raised when a line of the timeline is picked.</summary>
    public event EventHandler? ChapterPicked;

    /// <summary>
    /// Loads an episode and starts playing it. Returns false when the file could not be
    /// handed to a player.
    /// </summary>
    public bool PlayEpisode(PodcastEpisode episode, string podcastTitle, string podcastId, TimeSpan? duration)
    {
        // The position of the episode that is loaded belongs to that one: the
        // player is about to take another file, and the position would be lost.
        SavePlaybackPosition();

        CurrentEpisode = episode;
        CurrentPodcastId = podcastId;
        NowPlayingTitle = episode.Title;
        NowPlayingPodcast = podcastTitle;
        StatusMessage = null;
        OnPropertyChanged(nameof(HasEpisode));

        _duration = duration ?? episode.MeasuredDuration ?? episode.Duration;

        // The timeline of the episode is read now, so the player bar knows what it
        // can show while the audio starts.
        SetChapters(episode);

        // An episode that was left unfinished is continued where it was left.
        var played = _player.Play(
            episode.LocalPath,
            _duration,
            ResumePosition(episode));

        // The time that was heard of the episode before belongs to that one.
        CommitListening();
        BeginListening(episode, podcastTitle, podcastId);

        if (!played)
        {
            StatusMessage = LocalizationService.Translate(
                _player.IsAvailable ? "L.Player.PlayFailed" : "L.Player.NoPlayer");
            return false;
        }

        OnPlayerChanged();
        return true;
    }

    /// <summary>
    /// Loads an episode into the player without starting it. The play button of the
    /// bar then plays this episode.
    ///
    /// The playback of another episode is stopped, so the bar and the sound belong
    /// to the same episode. The episode that is loaded already keeps playing.
    /// </summary>
    public void LoadEpisode(PodcastEpisode episode, string podcastTitle, string podcastId, TimeSpan? duration)
    {
        if (CurrentEpisode is { } current &&
            string.Equals(current.LocalPath, episode.LocalPath, StringComparison.Ordinal))
        {
            // The episode that is loaded is the one that was picked: it keeps
            // playing, and the bar already shows it.
            return;
        }

        // The position of the episode that is loaded belongs to that one.
        SavePlaybackPosition();

        _player.Stop();

        CurrentEpisode = episode;
        CurrentPodcastId = podcastId;
        NowPlayingTitle = episode.Title;
        NowPlayingPodcast = podcastTitle;
        StatusMessage = null;

        _duration = duration ?? episode.MeasuredDuration ?? episode.Duration;
        _player.SetDuration(_duration ?? TimeSpan.Zero);

        // The timeline of the episode is read now, so the player bar knows what it
        // can show.
        SetChapters(episode);

        // The time that was heard of the episode before belongs to that one.
        CommitListening();
        BeginListening(episode, podcastTitle, podcastId);

        OnPropertyChanged(nameof(HasEpisode));
        OnPlayerChanged();
    }

    /// <summary>
    /// Reads the timeline out of the notes of the episode and shows it.
    ///
    /// The notes are read once, when the episode is loaded: they are the same every
    /// time the episode is played, and the reading is quick.
    /// </summary>
    private void SetChapters(PodcastEpisode episode)
    {
        Chapters.Clear();
        _currentChapter = null;

        foreach (var chapter in ChapterParser.Parse(episode.Shownote))
        {
            Chapters.Add(new ChapterItemViewModel(chapter, PickChapter));
        }

        OnPropertyChanged(nameof(HasChapters));
        UpdateCurrentChapter();
    }

    /// <summary>Plays the audio from the line of the timeline that was picked.</summary>
    private void PickChapter(ChapterItemViewModel chapter)
    {
        PlayAt(chapter.Start);
        ChapterPicked?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Plays the episode that is loaded from the given position.
    ///
    /// Returns false when there is no episode to play.
    /// </summary>
    public bool PlayAt(TimeSpan position)
    {
        if (CurrentEpisode is not { } episode)
        {
            return false;
        }

        // The audio is playing: the player is moved to the new position.
        if (_player.State == PlaybackState.Playing)
        {
            _player.Seek(position);
            OnPlayerChanged();
            return true;
        }

        // Nothing plays: the file is started at the position. The position has to be
        // given to the player — starting it the usual way would start it at the
        // beginning and the position would be lost.
        var played = _player.Play(
            episode.LocalPath,
            _duration ?? episode.MeasuredDuration ?? episode.Duration,
            position);

        if (!played)
        {
            StatusMessage = LocalizationService.Translate(
                _player.IsAvailable ? "L.Player.PlayFailed" : "L.Player.NoPlayer");
            return false;
        }

        OnPlayerChanged();
        return true;
    }

    /// <summary>
    /// Counts the time that was heard. The player is stopped when it is paused, so
    /// the time between the start and the stop of the playback is what was heard.
    /// </summary>
    private void CountListening()
    {
        lock (_heardGate)
        {
            if (_player.State == PlaybackState.Playing)
            {
                _playingSince ??= DateTimeOffset.Now;
            }
            else if (_playingSince is { } since)
            {
                _heard += DateTimeOffset.Now - since;
                _playingSince = null;
            }
        }
    }

    /// <summary>Starts the count of the time that is heard of an episode.</summary>
    private void BeginListening(PodcastEpisode episode, string podcastTitle, string podcastId)
    {
        _heardEpisode = episode;
        _heardPodcastTitle = podcastTitle;
        _heardPodcastId = podcastId;
        _heard = TimeSpan.Zero;
    }

    /// <summary>Writes the time that was heard into the history.</summary>
    public void CommitListening()
    {
        PodcastEpisode episode;
        string podcastTitle;
        string podcastId;
        TimeSpan heard;

        lock (_heardGate)
        {
            // The playback that is running is part of the time that was heard.
            // The player is only stopped when it is paused, so without this a
            // session that is listened to in one go would be written only when
            // it ends — and the minute the timer runs would write nothing.
            if (_playingSince is { } since && _player.State == PlaybackState.Playing)
            {
                var now = DateTimeOffset.Now;
                _heard += now - since;
                _playingSince = now;
            }

            if (_heard <= TimeSpan.Zero || _heardEpisode is null)
            {
                return;
            }

            episode = _heardEpisode;
            podcastTitle = _heardPodcastTitle;
            podcastId = _heardPodcastId;
            heard = _heard;
            _heard = TimeSpan.Zero;
        }

        // The file is written outside the gate: a slow disk must not hold up the
        // thread of the player.
        _history.Record(episode, podcastTitle, podcastId, heard);
    }

    /// <summary>
    /// Remembers where the episode that is loaded was left.
    ///
    /// The position is stored in a file of its own, and it is written when the
    /// playback is paused, when another episode is loaded and when the app goes.
    /// Nothing is remembered for a playback that is stopped or finished: there is
    /// no position to continue from then.
    /// </summary>
    public void SavePlaybackPosition()
    {
        if (CurrentEpisode is not { } episode)
        {
            return;
        }

        if (_player.State is not (PlaybackState.Playing or PlaybackState.Paused))
        {
            return;
        }

        if (!string.Equals(_player.CurrentFile, episode.LocalPath, StringComparison.Ordinal))
        {
            // The player holds another file than the episode that is loaded; the
            // position is not this episode's.
            return;
        }

        var position = _player.Position;
        if (position <= TimeSpan.Zero)
        {
            return;
        }

        _positions.Set(episode.LocalPath, position);
        _positions.Save();
    }

    /// <summary>Forgets the position of the episode that is loaded; it was played to its end.</summary>
    private void ForgetPlaybackPosition()
    {
        if (CurrentEpisode is not { } episode)
        {
            return;
        }

        _positions.Clear(episode.LocalPath);
        _positions.Save();
    }

    /// <summary>Where the episode should start: where it was left, if it was.</summary>
    private TimeSpan ResumePosition(PodcastEpisode episode)
    {
        var position = _positions.Get(episode.LocalPath) ?? TimeSpan.Zero;
        return position > TimeSpan.Zero ? position : TimeSpan.Zero;
    }

    /// <summary>Starts, pauses or continues the playback.</summary>
    [RelayCommand]
    public void TogglePlayPause()
    {
        switch (_player.State)
        {
            case PlaybackState.Playing:
                _player.Pause();

                // The episode was left at this position: it is remembered even when
                // the app does not get the chance to say goodbye.
                SavePlaybackPosition();
                break;
            case PlaybackState.Paused:
                _player.Resume();
                break;
            case PlaybackState.Stopped:
                // The episode is loaded but nothing is playing: it starts where it
                // was left — or from the beginning when it was never played.
                StartCurrent();
                break;
        }

        OnPlayerChanged();
    }

    /// <summary>Starts the episode that is loaded, when there is one.</summary>
    private void StartCurrent()
    {
        if (CurrentEpisode is not { } episode)
        {
            return;
        }

        // The episode continues where it was left — or starts at the beginning
        // when it was never played.
        if (!_player.Play(
                episode.LocalPath,
                _duration ?? episode.MeasuredDuration ?? episode.Duration,
                ResumePosition(episode)))
        {
            StatusMessage = LocalizationService.Translate(
                _player.IsAvailable ? "L.Player.PlayFailed" : "L.Player.NoPlayer");
        }
    }

    /// <summary>Stops the playback.</summary>
    [RelayCommand]
    public void Stop()
    {
        // The episode that is loaded is not finished: stopping only puts it down,
        // and it is continued from here when it is started again.
        SavePlaybackPosition();
        _player.Stop();
        OnPlayerChanged();
    }

    /// <summary>Moves the playback to another position in the file.</summary>
    public void Seek(TimeSpan position)
    {
        _player.Seek(position);
        OnPlayerChanged();
    }

    /// <summary>Plays the episode before the current one.</summary>
    [RelayCommand]
    public void Previous() => PreviousRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Plays the episode after the current one.</summary>
    [RelayCommand]
    public void Next() => NextRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>How far the buttons next to the play button move the playback.</summary>
    private static readonly TimeSpan SkipAmount = TimeSpan.FromSeconds(30);

    /// <summary>The number of seconds the buttons move the playback, e.g. "30".</summary>
    public string SkipSecondsText =>
        ((int)SkipAmount.TotalSeconds).ToString(CultureInfo.InvariantCulture);

    /// <summary>Moves the playback back, to hear the last words again.</summary>
    [RelayCommand]
    public void Back() => Skip(-SkipAmount);

    /// <summary>Moves the playback on, to hear what comes next.</summary>
    [RelayCommand]
    public void Forward() => Skip(SkipAmount);

    /// <summary>Moves the playback by the given amount.</summary>
    private void Skip(TimeSpan amount)
    {
        if (!HasEpisode)
        {
            return;
        }

        var position = _player.Position + amount;

        if (position < TimeSpan.Zero)
        {
            position = TimeSpan.Zero;
        }

        _player.Seek(position);
        OnPlayerChanged();
    }

    /// <summary>Re-reads everything the player bar shows.</summary>
    private void OnPlayerChanged()
    {
        // The player reports from a background thread, but the bindings it drives live
        // on the UI thread.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnPlayerChanged);
            return;
        }

        OnPropertyChanged(nameof(IsPlaying));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(CurrentFile));
        OnPropertyChanged(nameof(NowPlayingInitial));
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(DisplayPosition));
        OnPropertyChanged(nameof(IsScrubbing));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(ProgressWidth));

        UpdateCurrentChapter();
    }

    /// <summary>
    /// Marks the line of the timeline that the playback is at.
    ///
    /// The line is the last one that has begun, so a pause between two lines keeps
    /// the line that was being spoken marked.
    /// </summary>
    private void UpdateCurrentChapter()
    {
        if (Chapters.Count == 0)
        {
            return;
        }

        var position = DisplayPosition;
        var current = Chapters.LastOrDefault(c => c.Start <= position);

        if (ReferenceEquals(current, _currentChapter))
        {
            return;
        }

        if (_currentChapter is not null)
        {
            _currentChapter.IsCurrent = false;
        }

        _currentChapter = current;

        if (current is not null)
        {
            current.IsCurrent = true;
        }
    }

    /// <summary>Formats a duration as mm:ss, or h:mm:ss when it is longer than an hour.</summary>
    public static string Format(TimeSpan value)
    {
        if (value <= TimeSpan.Zero)
        {
            return "0:00";
        }

        return value.TotalHours >= 1
            ? value.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : value.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }
}

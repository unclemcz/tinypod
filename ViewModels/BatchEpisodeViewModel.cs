using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>One episode of the batch page.</summary>
public sealed partial class BatchEpisodeViewModel : ObservableObject
{
    /// <summary>The width of the progress bar, in pixels.</summary>
    private const double TrackWidth = 120;

    private readonly BatchViewModel _parent;
    private readonly TranscriptService _transcripts;

    /// <summary>What the transcript of the episode holds on the disk.</summary>
    private TranscriptState _state = new(false, false);

    public BatchEpisodeViewModel(
        PodcastEpisode episode,
        string podcastTitle,
        BatchViewModel parent,
        TranscriptService transcripts)
    {
        Episode = episode;
        PodcastTitle = podcastTitle;
        _parent = parent;
        _transcripts = transcripts;

        ReadFiles();
    }

    /// <summary>The episode the row shows.</summary>
    public PodcastEpisode Episode { get; }

    /// <summary>The podcast the episode belongs to.</summary>
    public string PodcastTitle { get; }

    /// <summary>The title of the episode.</summary>
    public string Title => Episode.Title;

    /// <summary>The length of the episode, e.g. "36:06".</summary>
    public string DurationText
    {
        get
        {
            var duration = Episode.MeasuredDuration ?? Episode.LocalDuration ?? Episode.Duration;

            return duration is { } value ? PlayerViewModel.Format(value) : string.Empty;
        }
    }

    /// <summary>The size of the audio file, e.g. "31.6 MB".</summary>
    public string SizeText => EpisodeDownloadService.FormatSize(Episode.SizeBytes);

    /// <summary>True when the row is picked for the batch.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>What is happening to the episode.</summary>
    [ObservableProperty]
    private BatchStage _stage = BatchStage.Waiting;

    /// <summary>How far the work has come, between 0 and 1.</summary>
    [ObservableProperty]
    private double _progress;

    /// <summary>Why the work failed, when it did.</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>True while the work on the episode is running.</summary>
    public bool IsBusy => Stage is BatchStage.Downloading
        or BatchStage.Transcribing
        or BatchStage.Translating;

    /// <summary>True when the audio of the episode is on the disk.</summary>
    public bool IsDownloaded => Episode.IsDownloaded && EpisodeDownloadService.IsOnDisk(Episode);

    /// <summary>
    /// True when the episode has a transcript. The file on the disk is the truth: a
    /// transcript that was removed by hand is gone, even when the subscriptions
    /// still say that it is there.
    /// </summary>
    public bool IsTranscribed => _state.HasTranscript;

    /// <summary>True when the transcript of the episode is translated.</summary>
    public bool IsTranslated => _state.IsTranslated;

    /// <summary>
    /// True when the episode can be translated. An episode that is not transcribed
    /// cannot be translated.
    /// </summary>
    public bool CanTranslate => IsTranscribed && !IsBusy;

    /// <summary>The width of the filled part of the progress bar.</summary>
    public double ProgressWidth => TrackWidth * Math.Clamp(Progress, 0, 1);

    /// <summary>
    /// The text of the button in the row: the episode is transcribed when it has no
    /// transcript, and translated when it has one.
    /// </summary>
    public string ActionText => IsTranscribed
        ? LocalizationService.Translate("L.Batch.TranslateOne")
        : LocalizationService.Translate("L.Batch.TranscribeOne");

    /// <summary>
    /// True when the button in the row can be pressed. An episode that is
    /// translated has nothing left to do, and an episode that is not transcribed
    /// cannot be translated.
    /// </summary>
    public bool CanAct => !IsBusy && !IsTranslated && !_parent.IsBusy;

    /// <summary>Does the work of this episode alone.</summary>
    [RelayCommand]
    private async Task ActAsync()
    {
        await _parent.RunOneAsync(this);
    }

    /// <summary>The text of the status pill.</summary>
    public string StatusText
    {
        get
        {
            if (Error is not null)
            {
                return Error;
            }

            return Stage switch
            {
                BatchStage.Downloading => Percentage("L.Batch.Downloading"),
                BatchStage.Transcribing => Percentage("L.Batch.Transcribing"),
                BatchStage.Translating => Percentage("L.Batch.Translating"),
                BatchStage.Done => IsTranslated
                    ? LocalizationService.Translate("L.Status.Translated")
                    : IsTranscribed
                        ? LocalizationService.Translate("L.Common.Transcribed")
                        : LocalizationService.Translate("L.Status.Done"),
                _ => IsTranslated
                    ? LocalizationService.Translate("L.Status.Translated")
                    : IsTranscribed
                        ? LocalizationService.Translate("L.Common.Transcribed")
                        : IsDownloaded
                            ? LocalizationService.Translate("L.Common.Downloaded")
                            : LocalizationService.Translate("L.Status.NotDownloaded"),
            };
        }
    }

    /// <summary>True when the status pill uses the "success" tone.</summary>
    public bool IsStatusSuccess => !IsBusy && Error is null && IsTranscribed;

    /// <summary>True when the status pill uses the "warning" tone.</summary>
    public bool IsStatusWarning => IsBusy;

    /// <summary>True when the status pill uses the "error" tone.</summary>
    public bool IsStatusDanger => Error is not null;

    /// <summary>The status with the share of the work that is done.</summary>
    private string Percentage(string key) => LocalizationService.Format(
        key, (int)(Math.Clamp(Progress, 0, 1) * 100));

    partial void OnIsSelectedChanged(bool value) => SelectionChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised when the row is picked or unpicked.</summary>
    public event EventHandler? SelectionChanged;

    partial void OnStageChanged(BatchStage value)
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(CanTranslate));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsStatusSuccess));
        OnPropertyChanged(nameof(IsStatusWarning));
        OnPropertyChanged(nameof(IsStatusDanger));
    }

    partial void OnProgressChanged(double value)
    {
        OnPropertyChanged(nameof(ProgressWidth));
        OnPropertyChanged(nameof(StatusText));
    }

    partial void OnErrorChanged(string? value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsStatusSuccess));
        OnPropertyChanged(nameof(IsStatusDanger));
    }

    /// <summary>
    /// Puts the length that was measured from the file into the row. The files whose
    /// episode left the feed have no length from the feed, and the feed's length is
    /// an estimate anyway.
    /// </summary>
    public void SetDuration(TimeSpan duration)
    {
        Episode.MeasuredDuration = duration;
        OnPropertyChanged(nameof(DurationText));
    }

    /// <summary>Reads the state of the episode from the model again.</summary>
    public void Reload()
    {
        // The files are read again: a transcript that was removed by hand is gone.
        ReadFiles();

        OnPropertyChanged(nameof(IsDownloaded));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(IsTranscribed));
        OnPropertyChanged(nameof(IsTranslated));
        OnPropertyChanged(nameof(CanTranslate));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsStatusSuccess));
    }

    /// <summary>
    /// Reads the transcript of the episode from the disk. The file is the truth: the
    /// flags of the subscriptions are what the app remembers, and they are wrong
    /// when the file was removed by hand.
    /// </summary>
    private void ReadFiles() => _state = _transcripts.Read(Episode);
}

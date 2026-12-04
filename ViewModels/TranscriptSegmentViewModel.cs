using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>One piece of a transcript: a sentence with its place in the audio.</summary>
public sealed partial class TranscriptSegmentViewModel : ObservableObject
{
    private readonly Action<TranscriptSegmentViewModel>? _play;

    public TranscriptSegmentViewModel(
        TranscriptSegment model,
        Action<TranscriptSegmentViewModel>? play = null)
    {
        Model = model;
        _play = play;
    }

    /// <summary>The segment this row shows.</summary>
    public TranscriptSegment Model { get; }

    /// <summary>Where the segment starts, e.g. "01:23".</summary>
    public string StartText => PlayerViewModel.Format(Model.Start);

    /// <summary>
    /// Plays the audio from the start of this piece. The time in front of it is
    /// the button that calls this: a click there moves the playback to the line
    /// it stands next to.
    /// </summary>
    [RelayCommand]
    private void Play() => _play?.Invoke(this);

    /// <summary>The text as it was spoken.</summary>
    public string Text => Model.Text;

    /// <summary>The text in the target language; empty when it was not translated yet.</summary>
    public string Translation
    {
        get => Model.Translation;
        set
        {
            if (Model.Translation == value)
            {
                return;
            }

            Model.Translation = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsTranslated));
        }
    }

    /// <summary>True when the segment was translated.</summary>
    public bool IsTranslated => Model.Translation.Length > 0;

    /// <summary>
    /// Reads the text and the translation out of the model again.
    ///
    /// The translator puts the translation into the model itself, so the row does
    /// not hear about it from its own setter — without this the pane keeps showing
    /// the empty translation until the page is shown again.
    /// </summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Translation));
        OnPropertyChanged(nameof(IsTranslated));
    }

    /// <summary>
    /// True when the playback is in this segment. The row is marked, so the eye finds
    /// the place the playback is at.
    /// </summary>
    [ObservableProperty]
    private bool _isCurrent;

    /// <summary>The size of the text of the row; the page sets it.</summary>
    public double FontSize
    {
        get => _fontSize;
        private set => SetProperty(ref _fontSize, value);
    }

    private double _fontSize = SettingsService.DefaultTranscriptFontSize;

    /// <summary>The height of a line of the row; it grows with the size of the text.</summary>
    public double LineHeight => Math.Round(FontSize * 1.6);

    /// <summary>The size of the time in front of the text.</summary>
    public double MetaFontSize => Math.Max(11.5, FontSize * 0.85);

    /// <summary>Sets the size of the text of the row.</summary>
    public void SetFontSize(double size)
    {
        if (Math.Abs(size - FontSize) < 0.01)
        {
            return;
        }

        FontSize = size;

        OnPropertyChanged(nameof(LineHeight));
        OnPropertyChanged(nameof(MetaFontSize));
    }
}

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using tinypod.Models;

namespace tinypod.ViewModels;

/// <summary>
/// One line of the timeline of the episode that is loaded: a time and what is said
/// there.
/// </summary>
public sealed partial class ChapterItemViewModel : ObservableObject
{
    private readonly Action<ChapterItemViewModel> _pick;

    public ChapterItemViewModel(PodcastChapter chapter, Action<ChapterItemViewModel> pick)
    {
        _pick = pick;
        Start = chapter.Start;
        Title = chapter.Title;
    }

    /// <summary>Where the line starts in the audio.</summary>
    public TimeSpan Start { get; }

    /// <summary>The time of the line, e.g. "01:02:14".</summary>
    public string StartText =>
        Start.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);

    /// <summary>What is said there.</summary>
    public string Title { get; }

    /// <summary>True while the playback is at this line.</summary>
    [ObservableProperty]
    private bool _isCurrent;

    /// <summary>Plays the audio from this line.</summary>
    [RelayCommand]
    private void Pick() => _pick(this);
}

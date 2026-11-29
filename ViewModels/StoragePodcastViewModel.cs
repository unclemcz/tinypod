using CommunityToolkit.Mvvm.ComponentModel;
using tinypod.Services;

namespace tinypod.ViewModels;

/// <summary>
/// One podcast in the clean-up dialog of the settings page: what its downloaded
/// audio takes up, and whether it is picked for the clean-up.
/// </summary>
public sealed partial class StoragePodcastViewModel : ObservableObject
{
    public StoragePodcastViewModel(StoragePodcast podcast)
    {
        Source = podcast;
        Title = podcast.Title;
    }

    /// <summary>The podcast of the library, with the episodes to clean.</summary>
    public StoragePodcast Source { get; }

    /// <summary>The title of the podcast, or the name of its folder.</summary>
    public string Title { get; }

    /// <summary>False when the podcast was unsubscribed and only its files remain.</summary>
    public bool IsSubscribed => Source.IsSubscribed;

    /// <summary>True when the podcast is gone from the store and the disk kept its files.</summary>
    public bool IsUnsubscribed => !Source.IsSubscribed;

    /// <summary>How many audio files of the podcast are on the disk.</summary>
    public int AudioFiles => Source.AudioFiles;

    /// <summary>How much room they take.</summary>
    public long AudioBytes => Source.AudioBytes;

    /// <summary>True when the podcast is ticked for the clean-up.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>"12 个文件 · 1.2 GB" — what the podcast takes up.</summary>
    [ObservableProperty]
    private string _detail = string.Empty;
}

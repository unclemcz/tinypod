using tinypod.Models;

namespace tinypod.Services;

/// <summary>One podcast and the episodes of it that are on the disk.</summary>
public sealed class DownloadedPodcast
{
    public DownloadedPodcast(
        PodcastSubscription podcast,
        IReadOnlyList<PodcastEpisode> episodes,
        bool isSubscribed = true,
        bool hasAudio = false)
    {
        Podcast = podcast;
        Episodes = episodes;
        IsSubscribed = isSubscribed;
        HasAudio = hasAudio;
    }

    /// <summary>
    /// The podcast as the app knows it — or a stand-in for a podcast that was
    /// unsubscribed, made from the folder its files live in.
    /// </summary>
    public PodcastSubscription Podcast { get; }

    /// <summary>The episodes of it whose audio — or transcript — is on the disk.</summary>
    public IReadOnlyList<PodcastEpisode> Episodes { get; }

    /// <summary>
    /// False when the podcast is no longer subscribed and the folder of its files
    /// stands for it.
    /// </summary>
    public bool IsSubscribed { get; }

    /// <summary>
    /// True when at least one audio file of the podcast is on the disk. A podcast
    /// whose audio was cleaned away has only its transcripts left.
    /// </summary>
    public bool HasAudio { get; }
}

/// <summary>
/// Finds what the app has on the disk, grouped by podcast.
///
/// The files are the source, not the feeds. An episode the subscriptions still
/// know brings its title, its date and its podcast with it. A file whose episode
/// the app has forgotten — a refresh dropped it from the feed, or the podcast was
/// unsubscribed — is taken from the download folder, with the title that was
/// written into its name and the folder it lives in. The episode that is no
/// longer in the feed is still one to transcribe and translate, and the podcast
/// that is gone is still one to list.
///
/// The batch page and the picker of the transcript page both read their lists
/// from here, so the two cannot drift apart.
/// </summary>
public sealed class DownloadedLibrary
{
    private readonly SubscriptionService _service;
    private readonly EpisodeDownloadService _downloads;
    private readonly TranscriptService _transcripts;

    public DownloadedLibrary(
        SubscriptionService service,
        EpisodeDownloadService downloads,
        TranscriptService transcripts)
    {
        _service = service;
        _downloads = downloads;
        _transcripts = transcripts;
    }

    /// <summary>
    /// The podcasts that have something on the disk, with their episodes. The
    /// podcasts the subscriptions know come first, in their own order; the folders
    /// of the podcasts that are gone follow, by name.
    /// </summary>
    public IReadOnlyList<DownloadedPodcast> Discover()
    {
        var paths = new HashSet<string>(PathComparer);
        var groups = new List<Group>();

        // One group for every subscription, so a podcast whose known episodes are
        // all gone from the feed still gets the files it has — and the files whose
        // episode the feed dropped are put under the podcast they belong to.
        var bySubscription = new Dictionary<PodcastSubscription, Group>();
        var byFolder = new Dictionary<string, Group>(PathComparer);
        var byFolderName = new Dictionary<string, PodcastSubscription>(StringComparer.OrdinalIgnoreCase);

        foreach (var subscription in _service.Subscriptions)
        {
            var group = new Group(subscription);

            groups.Add(group);
            bySubscription[subscription] = group;

            // The folder of a podcast is named after its title when the file is
            // downloaded. The title can be shortened in the name of the folder,
            // so the folder is only a fallback — the folder of a file the app
            // still knows is read from the path of that file.
            var folderName = EpisodeDownloadService.SafeName(subscription.Title);
            if (folderName.Length > 0)
            {
                byFolderName.TryAdd(folderName, subscription);
            }
        }

        // The episodes the subscriptions know.
        foreach (var subscription in _service.Subscriptions)
        {
            if (!bySubscription.TryGetValue(subscription, out var group))
            {
                continue;
            }

            foreach (var episode in subscription.Episodes)
            {
                if (string.IsNullOrWhiteSpace(episode.LocalPath))
                {
                    continue;
                }

                var path = Path.GetFullPath(episode.LocalPath.Trim());
                var audio = File.Exists(path);

                // The audio can be cleaned away while the transcript stays: the
                // text is found through the path of the audio, and the episode is
                // still one to read, even when it cannot be transcribed again.
                if (!audio && !_transcripts.Exists(episode))
                {
                    continue;
                }

                if (!paths.Add(path))
                {
                    // Two episodes of the store that point at one file are one episode.
                    continue;
                }

                if (audio)
                {
                    // The file is there, so the episode is downloaded, whatever the
                    // stored flag says.
                    episode.IsDownloaded = true;
                    group.HasAudio = true;
                }

                group.Episodes.Add(episode);

                var folder = Path.GetDirectoryName(path);
                if (folder is not null)
                {
                    byFolder.TryAdd(folder, group);
                }
            }
        }

        // The files the subscriptions have forgotten.
        var extra = new List<Group>();

        foreach (var (folderName, file) in _downloads.EnumerateAudioFiles())
        {
            var path = Path.GetFullPath(file);
            if (!paths.Add(path))
            {
                // The file belongs to an episode the subscriptions know.
                continue;
            }

            var folder = Path.GetDirectoryName(path) ?? string.Empty;

            if (!byFolder.TryGetValue(folder, out var group))
            {
                if (byFolderName.TryGetValue(folderName, out var subscription) &&
                    bySubscription.TryGetValue(subscription, out var known))
                {
                    // The podcast is still subscribed: the episode is one the feed
                    // has dropped, and it belongs under the podcast all the same.
                    group = known;
                }
                else
                {
                    // The podcast is gone as well: the folder stands for it, and
                    // the picker lists it like any other.
                    group = new Group(new PodcastSubscription
                    {
                        Id = "file:" + folder,
                        Title = folderName,
                    })
                    {
                        IsSubscribed = false,
                    };

                    extra.Add(group);
                }

                byFolder[folder] = group;
            }

            // Every file EnumerateAudioFiles hands out is on the disk.
            group.HasAudio = true;
            group.Episodes.Add(EpisodeOf(path));
        }

        var result = groups
            .Where(group => group.Episodes.Count > 0)
            .Select(group => new DownloadedPodcast(
                group.Podcast, group.Episodes, group.IsSubscribed, group.HasAudio))
            .ToList();

        result.AddRange(extra
            .Where(group => group.Episodes.Count > 0)
            .OrderBy(group => group.Podcast.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => new DownloadedPodcast(
                group.Podcast, group.Episodes, group.IsSubscribed, group.HasAudio)));

        return result;
    }

    /// <summary>
    /// The episode of an audio file the app has no metadata for: the title is the
    /// one written into the file name, and the date is the one of the file.
    /// </summary>
    private static PodcastEpisode EpisodeOf(string path)
    {
        long size = 0;
        var written = DateTimeOffset.Now;

        try
        {
            var info = new FileInfo(path);
            size = info.Length;
            written = new DateTimeOffset(info.LastWriteTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file went away between the walk and the read. The row shows
            // what is left of it.
        }

        var title = EpisodeDownloadService.TitleFromFileName(path).Trim();
        if (title.Length == 0)
        {
            title = Path.GetFileNameWithoutExtension(path);
        }

        return new PodcastEpisode
        {
            Id = "file:" + path,
            Title = title,
            LocalPath = path,
            IsDownloaded = true,
            SizeBytes = size,
            PublishedAt = written,
        };
    }

    /// <summary>Windows paths are not case-sensitive; the paths of the other platforms are.</summary>
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The episodes of one podcast, as the walk finds them.</summary>
    private sealed class Group
    {
        public Group(PodcastSubscription podcast)
        {
            Podcast = podcast;
        }

        public PodcastSubscription Podcast { get; }

        public List<PodcastEpisode> Episodes { get; } = new();

        /// <summary>False when the group is a folder of a podcast that is gone.</summary>
        public bool IsSubscribed { get; init; } = true;

        /// <summary>True once an episode with its audio on the disk was put in.</summary>
        public bool HasAudio { get; set; }
    }
}

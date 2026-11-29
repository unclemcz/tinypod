using tinypod.Models;

namespace tinypod.Services;

/// <summary>What is happening to one episode of a batch.</summary>
public enum BatchStage
{
    /// <summary>The episode waits for its turn.</summary>
    Waiting,

    /// <summary>The audio of the episode is downloaded.</summary>
    Downloading,

    /// <summary>The audio of the episode is transcribed.</summary>
    Transcribing,

    /// <summary>The transcript of the episode is translated.</summary>
    Translating,

    /// <summary>The work for the episode is done.</summary>
    Done,

    /// <summary>The work for the episode failed.</summary>
    Failed,
}

/// <summary>One episode of a batch, with the podcast it belongs to.</summary>
public sealed class BatchItem
{
    public BatchItem(PodcastEpisode episode, string podcastTitle)
    {
        Episode = episode;
        PodcastTitle = podcastTitle;
    }

    /// <summary>The episode the work is done on.</summary>
    public PodcastEpisode Episode { get; }

    /// <summary>The name of the podcast the episode belongs to.</summary>
    public string PodcastTitle { get; }
}

/// <summary>How far the work on one episode has come.</summary>
public sealed record BatchProgress(BatchItem Item, BatchStage Stage, double Progress, string? Error);

/// <summary>
/// Does the work of a batch: the audio of an episode is downloaded when it is
/// not on the disk, the transcript is written, and the transcript is translated.
///
/// The episodes are worked through one after the other — the transcription takes
/// the whole processor, so two of them at once would only make both slower.
/// </summary>
public sealed class BatchService
{
    private readonly SubscriptionService _service;
    private readonly EpisodeDownloadService _downloads;
    private readonly DownloadedLibrary _library;
    private readonly AudioConverter _converter;
    private readonly WhisperModelService _models;
    private readonly WhisperTranscriber _transcriber;
    private readonly TranscriptService _transcripts;
    private readonly TranscriptTranslator _translator;

    public BatchService(
        SubscriptionService service,
        EpisodeDownloadService downloads,
        DownloadedLibrary library,
        AudioConverter converter,
        WhisperModelService models,
        WhisperTranscriber transcriber,
        TranscriptService transcripts,
        TranscriptTranslator translator)
    {
        _service = service;
        _downloads = downloads;
        _library = library;
        _converter = converter;
        _models = models;
        _transcriber = transcriber;
        _transcripts = transcripts;
        _translator = translator;
    }

    /// <summary>
    /// The episodes a batch can work on: every episode whose audio is on the disk.
    ///
    /// The list is the one of <see cref="DownloadedLibrary"/> with the episodes
    /// that have only a transcript left taken out: the audio is what the work
    /// needs, and a transcript whose audio was cleaned away is not an episode the
    /// batch can transcribe.
    /// </summary>
    public IReadOnlyList<BatchItem> DiscoverDownloaded()
    {
        var items = new List<BatchItem>();

        foreach (var podcast in _library.Discover())
        {
            foreach (var episode in podcast.Episodes)
            {
                if (!EpisodeDownloadService.IsOnDisk(episode))
                {
                    continue;
                }

                items.Add(new BatchItem(episode, podcast.Podcast.Title));
            }
        }

        return items;
    }

    /// <summary>
    /// Works through the episodes. An episode that fails does not stop the ones
    /// after it: the failure is reported for that episode alone.
    /// </summary>
    /// <param name="items">The episodes the work is done on.</param>
    /// <param name="transcribe">True when the episodes are transcribed.</param>
    /// <param name="translate">True when the transcripts are translated.</param>
    /// <param name="progress">The progress of every episode.</param>
    /// <param name="ct">Cancels the work.</param>
    public async Task RunAsync(
        IReadOnlyList<BatchItem> items,
        bool transcribe,
        bool translate,
        IProgress<BatchProgress>? progress,
        CancellationToken ct)
    {
        // The progress is reported from the thread of the work, so it has to be
        // put back onto the thread of the interface. The thread is taken here,
        // while the work still runs on it — the work itself runs on the pool.
        var context = SynchronizationContext.Current;

        if (transcribe)
        {
            await TranscribeAllAsync(items, translate, progress, context, ct);
        }

        if (translate)
        {
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();

                try
                {
                    await TranslateAsync(item, progress, context, ct);
                    progress?.Report(new BatchProgress(item, BatchStage.Done, 1, null));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    progress?.Report(new BatchProgress(item, BatchStage.Failed, 0, ex.Message));
                }
            }
        }
    }

    /// <summary>
    /// Transcribes the episodes. Several of them run at the same time: one
    /// transcription of the CPU build uses only a part of the machine — the
    /// decoder of whisper.cpp works on one token at a time — and the parts of
    /// it that stand idle are used by the next one.
    ///
    /// The translation is not part of this: the transcripts are translated one
    /// after the other, so the number of requests on their way to the API
    /// stays the one of the settings.
    /// </summary>
    private async Task TranscribeAllAsync(
        IReadOnlyList<BatchItem> items,
        bool translate,
        IProgress<BatchProgress>? progress,
        SynchronizationContext? context,
        CancellationToken ct)
    {
        var model = WhisperModelService.Find(SettingsService.WhisperModel);

        // The model is loaded before the work starts: the runtime is known then,
        // and it decides how many transcriptions run at the same time. The
        // model stays in memory afterwards, so the episodes that follow do not
        // read it from the disk again.
        if (model is not null)
        {
            try
            {
                await _transcriber.PrepareAsync(model, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // The failure belongs to every episode, and it is reported by
                // the work on the episode itself.
            }
        }

        var workers = Math.Max(1, _transcriber.Parallelism);
        using var limit = new SemaphoreSlim(workers);
        var tasks = new List<Task>(items.Count);

        foreach (var item in items)
        {
            tasks.Add(Task.Run(async () =>
            {
                await limit.WaitAsync(ct);

                try
                {
                    ct.ThrowIfCancellationRequested();

                    await TranscribeAsync(item, progress, context, ct, reportDone: !translate);
                }
                finally
                {
                    limit.Release();
                }
            }));
        }

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (Exception)
        {
            // Every episode reports its own failure, so there is nothing left
            // to report here.
        }
    }

    /// <summary>
    /// Downloads the episode when it is not on the disk and transcribes it. An
    /// episode that fails does not stop the ones that run beside it: the
    /// failure is reported for that episode alone.
    /// </summary>
    private async Task TranscribeAsync(
        BatchItem item,
        IProgress<BatchProgress>? progress,
        SynchronizationContext? context,
        CancellationToken ct,
        bool reportDone)
    {
        try
        {
            await TranscribeEpisodeAsync(item, progress, context, ct);

            if (reportDone)
            {
                progress?.Report(new BatchProgress(item, BatchStage.Done, 1, null));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            progress?.Report(new BatchProgress(item, BatchStage.Failed, 0, ex.Message));
        }
    }

    /// <summary>Downloads the episode when it is not on the disk and transcribes it.</summary>
    private async Task TranscribeEpisodeAsync(
        BatchItem item,
        IProgress<BatchProgress>? progress,
        SynchronizationContext? context,
        CancellationToken ct)
    {
        if (!IsOnDisk(item.Episode))
        {
            // The audio has to be on the disk before it can be transcribed.
            progress?.Report(new BatchProgress(item, BatchStage.Downloading, 0, null));

            var download = OnInterface(context, value =>
                progress?.Report(new BatchProgress(item, BatchStage.Downloading, value, null)));

            var path = await _downloads.DownloadAsync(
                item.Episode, item.PodcastTitle, download, ct);

            item.Episode.LocalPath = path;
            item.Episode.IsDownloaded = true;

            // The feed's duration is an estimate; the file knows better.
            item.Episode.MeasuredDuration = await Task.Run(() => AudioDurationReader.ReadDuration(path));

            await _service.SaveAsync(ct);
        }

        var model = WhisperModelService.Find(SettingsService.WhisperModel);

        if (model is null)
        {
            throw new ModelException($"There is no model called {SettingsService.WhisperModel}.");
        }

        if (!_models.IsDownloaded(model))
        {
            throw new ModelException($"The model {model.Name} is not on disk.");
        }

        if (!_converter.IsAvailable)
        {
            throw new AudioConversionException("ffmpeg is not installed on this machine.");
        }

        progress?.Report(new BatchProgress(item, BatchStage.Transcribing, 0, null));

        // The converted file is big, so it goes to the temporary folder.
        var wave = Path.Combine(Path.GetTempPath(), $"tinypod-batch-{Guid.NewGuid():N}.wav");

        try
        {
            await _converter.ConvertAsync(item.Episode.LocalPath, wave, ct);

            var transcription = OnInterface(context, value =>
                progress?.Report(new BatchProgress(item, BatchStage.Transcribing, value, null)));

            var segments = await Task.Run(() => _transcriber.TranscribeAsync(
                model, wave, AudioLanguage(), transcription, ct));

            _transcripts.Save(item.Episode, segments);
            item.Episode.IsTranscribed = true;

            await _service.SaveAsync(ct);
        }
        finally
        {
            TryDelete(wave);
        }
    }

    /// <summary>
    /// The progress of one episode, put back onto the thread of the interface.
    /// The work runs on the pool, and the interface is not there.
    /// </summary>
    private static IProgress<double> OnInterface(SynchronizationContext? context, Action<double> handler) =>
        new InterfaceProgress(context, handler);

    /// <summary>
    /// Reports the progress of the work on the thread of the interface. The
    /// work itself runs on the pool, and the interface is not there.
    /// </summary>
    private sealed class InterfaceProgress(SynchronizationContext? context, Action<double> handler)
        : IProgress<double>
    {
        public void Report(double value)
        {
            if (context is null)
            {
                handler(value);
                return;
            }

            context.Post(_ => handler(value), null);
        }
    }

    /// <summary>Translates the transcript of the episode.</summary>
    private async Task TranslateAsync(
        BatchItem item,
        IProgress<BatchProgress>? progress,
        SynchronizationContext? context,
        CancellationToken ct)
    {
        // The transcript on the disk is what is translated: an episode that is not
        // transcribed has no lines and is left alone. The file is the truth — the
        // flags of the subscriptions can be out of step with it, and a file whose
        // episode left the feed has no flags at all.
        var segments = _transcripts.Load(item.Episode);

        if (segments.Count == 0)
        {
            return;
        }

        progress?.Report(new BatchProgress(item, BatchStage.Translating, 0, null));

        var translation = OnInterface(context, value =>
            progress?.Report(new BatchProgress(item, BatchStage.Translating, value, null)));

        await _translator.TranslateAsync(
            segments,
            TranslationLanguages.NameOf(SettingsService.TranslationTargetLanguage),
            translation,
            ct);

        _transcripts.Save(item.Episode, segments);
        item.Episode.IsTranslated = true;

        await _service.SaveAsync(ct);
    }

    /// <summary>True when the audio of the episode is on the disk.</summary>
    private static bool IsOnDisk(PodcastEpisode episode) =>
        episode.IsDownloaded &&
        episode.LocalPath.Length > 0 &&
        EpisodeDownloadService.IsOnDisk(episode);

    /// <summary>The language Whisper.net is told about, or null when it detects it.</summary>
    private static string? AudioLanguage()
    {
        var language = SettingsService.AudioLanguage;

        return language == "auto" ? null : language;
    }

    /// <summary>Removes the temporary file, if it is still there.</summary>
    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporary file that stays behind is not worth a complaint.
        }
    }
}

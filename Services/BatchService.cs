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
    private readonly AudioConverter _converter;
    private readonly WhisperModelService _models;
    private readonly WhisperTranscriber _transcriber;
    private readonly TranscriptService _transcripts;
    private readonly TranscriptTranslator _translator;

    public BatchService(
        SubscriptionService service,
        EpisodeDownloadService downloads,
        AudioConverter converter,
        WhisperModelService models,
        WhisperTranscriber transcriber,
        TranscriptService transcripts,
        TranscriptTranslator translator)
    {
        _service = service;
        _downloads = downloads;
        _converter = converter;
        _models = models;
        _transcriber = transcriber;
        _transcripts = transcripts;
        _translator = translator;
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
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                if (transcribe)
                {
                    await TranscribeAsync(item, progress, ct);
                }

                if (translate && item.Episode.IsTranscribed)
                {
                    await TranslateAsync(item, progress, ct);
                }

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

    /// <summary>Downloads the episode when it is not on the disk and transcribes it.</summary>
    private async Task TranscribeAsync(
        BatchItem item, IProgress<BatchProgress>? progress, CancellationToken ct)
    {
        if (!IsOnDisk(item.Episode))
        {
            // The audio has to be on the disk before it can be transcribed.
            progress?.Report(new BatchProgress(item, BatchStage.Downloading, 0, null));

            var download = new Progress<double>(value =>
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

            var transcription = new Progress<double>(value =>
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

    /// <summary>Translates the transcript of the episode.</summary>
    private async Task TranslateAsync(
        BatchItem item, IProgress<BatchProgress>? progress, CancellationToken ct)
    {
        // An episode that is not transcribed cannot be translated.
        if (!item.Episode.IsTranscribed)
        {
            return;
        }

        var segments = _transcripts.Load(item.Episode);

        if (segments.Count == 0)
        {
            return;
        }

        progress?.Report(new BatchProgress(item, BatchStage.Translating, 0, null));

        var translation = new Progress<double>(value =>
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

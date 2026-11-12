using Whisper.net;
using Whisper.net.LibraryLoader;
using tinypod.Models;

namespace tinypod.Services;

/// <summary>
/// Transcribes audio with Whisper.net.
///
/// The model is one of the ggml files that <see cref="WhisperModelService"/> keeps on
/// disk, and the audio is a 16 kHz mono WAV — the format Whisper.net reads. The
/// episode pipeline is what hands the audio over; it is not called by the app yet.
/// </summary>
public sealed class WhisperTranscriber
{
    private readonly WhisperModelService _models;

    public WhisperTranscriber(WhisperModelService models)
    {
        _models = models;
    }

    /// <summary>
    /// Transcribes an audio file with the given model. The progress callback reports the
    /// share of the audio that has been processed.
    /// </summary>
    /// <param name="model">The model to use.</param>
    /// <param name="audioPath">The WAV file to transcribe.</param>
    /// <param name="language">
    /// The two letters of the language of the audio, or null to let Whisper.net detect
    /// it.
    /// </param>
    /// <param name="progress">The progress of the transcription.</param>
    /// <param name="ct">Cancels the transcription.</param>
    public async Task<IReadOnlyList<TranscriptSegment>> TranscribeAsync(
        WhisperModelInfo model,
        string audioPath,
        string? language = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var modelPath = _models.PathFor(model);
        if (!File.Exists(modelPath))
        {
            throw new ModelException($"The model {model.Name} is not on disk.");
        }

        if (!File.Exists(audioPath))
        {
            throw new FileNotFoundException("The audio file was not found.", audioPath);
        }

        // The runtime is picked when the first model is loaded, so the CUDA
        // runtime of the machine has to be findable before that.
        WhisperRuntime.Prepare();

        var factory = WhisperFactory.FromPath(modelPath);

        WhisperRuntime.NoteLoadedLibrary(RuntimeOptions.LoadedLibrary?.ToString() ?? string.Empty);

        var builder = factory.CreateBuilder();
        builder.WithThreads(Math.Max(1, Environment.ProcessorCount - 1));

        if (string.IsNullOrWhiteSpace(language))
        {
            builder.WithLanguageDetection();
        }
        else
        {
            builder.WithLanguage(language);
        }

        if (progress is not null)
        {
            builder.WithProgressHandler(percentage =>
                progress.Report(Math.Clamp(percentage / 100.0, 0, 1)));
        }

        using var processor = builder.Build();

        await using var stream = File.OpenRead(audioPath);
        var segments = new List<TranscriptSegment>();

        await foreach (var segment in processor.ProcessAsync(stream, ct))
        {
            var text = segment.Text?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            segments.Add(new TranscriptSegment
            {
                Start = segment.Start,
                End = segment.End,
                Text = text,
            });
        }

        return segments;
    }
}

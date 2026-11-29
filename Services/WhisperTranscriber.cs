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
public sealed class WhisperTranscriber : IDisposable
{
    private readonly WhisperModelService _models;

    // The model is kept in memory: loading it reads the whole file from the
    // disk — 1.6 GB for the turbo model — and a batch of episodes would read
    // it again and again. The factory holds the model; a processor is made
    // for every transcription and thrown away afterwards.
    private readonly Dictionary<string, Cached> _factories = new(StringComparer.Ordinal);

    // Only one thread builds a factory at a time: the loader of Whisper.net
    // is not thread safe.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WhisperTranscriber(WhisperModelService models)
    {
        _models = models;
    }

    /// <summary>
    /// How many transcriptions may run at the same time.
    ///
    /// One transcription of the CPU build uses only a part of the machine: the
    /// decoder of whisper.cpp works on one token at a time and cannot be
    /// spread over the processors. Eight threads of a machine with 24 of them
    /// leave the rest idle — five minutes of audio took 13.9 s with eight
    /// threads and the processor was busy for 94 s of the 13.9, which is seven
    /// of the 24 processors.
    ///
    /// Several transcriptions at the same time use the machine as it should be
    /// used: four of them together took 29.5 s for eight episodes, where one
    /// after the other took 42.6 s, and the processors were busy for 22 of
    /// the 24.
    ///
    /// The GPU builds are left alone: they all end up on the same card, and
    /// they would only fight over it.
    /// </summary>
    public int Parallelism =>
        WhisperRuntime.IsCpu
            ? Math.Max(1, Environment.ProcessorCount / WhisperRuntime.ThreadCount)
            : 1;

    /// <summary>
    /// Loads the model and picks the runtime, so that the caller knows what
    /// the transcription will run on before the work starts. The model stays in
    /// memory afterwards, so the episodes that follow do not read it again.
    /// </summary>
    public async Task PrepareAsync(WhisperModelInfo model, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        await FactoryForAsync(model, ct);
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
        if (!File.Exists(audioPath))
        {
            throw new FileNotFoundException("The audio file was not found.", audioPath);
        }

        var factory = await FactoryForAsync(model, ct);

        var builder = factory.CreateBuilder();
        builder.WithThreads(WhisperRuntime.ThreadCount);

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

        // Every transcription gets a processor of its own: they share the
        // model, and several of them may run at the same time.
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

    /// <summary>
    /// The factory of a model — the part that holds the model in memory. It is
    /// built once and kept: the model is read from the disk in full, and a
    /// batch of episodes would read it again and again.
    /// </summary>
    private async Task<WhisperFactory> FactoryForAsync(WhisperModelInfo model, CancellationToken ct)
    {
        var modelPath = _models.PathFor(model);
        if (!File.Exists(modelPath))
        {
            throw new ModelException($"The model {model.Name} is not on disk.");
        }

        await _gate.WaitAsync(ct);
        try
        {
            var info = new FileInfo(modelPath);

            if (_factories.TryGetValue(modelPath, out var cached) && !cached.IsStale(info))
            {
                return cached.Factory;
            }

            // A model that was read again — it was downloaded anew — replaces
            // the old one, and the old one gives its memory back.
            if (cached is not null)
            {
                cached.Factory.Dispose();
                _factories.Remove(modelPath);
            }

            // Loading the model reads the whole file from the disk — 1.6 GB for
            // the turbo one — and takes seconds. It runs on the pool, so a caller
            // on the thread of the interface — the batch page — does not freeze
            // while it waits: the window stays alive and the work shows as running.
            var factory = await Task.Run(() =>
            {
                // The runtime is picked when the first model is loaded, so the
                // CUDA runtime of the machine has to be findable before that.
                WhisperRuntime.Prepare();

                return WhisperFactory.FromPath(modelPath);
            }, ct);

            _factories[modelPath] = new Cached(factory, info.LastWriteTimeUtc, info.Length);

            // The runtime is known now: the loader of Whisper.net has picked one.
            WhisperRuntime.NoteLoadedLibrary(RuntimeOptions.LoadedLibrary?.ToString() ?? string.Empty);

            return factory;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Releases the models that are in memory.</summary>
    public void Dispose()
    {
        foreach (var cached in _factories.Values)
        {
            cached.Factory.Dispose();
        }

        _factories.Clear();
        _gate.Dispose();
    }

    /// <summary>A factory and the state of the file it was built from.</summary>
    private sealed class Cached(WhisperFactory factory, DateTime written, long length)
    {
        public WhisperFactory Factory { get; } = factory;

        /// <summary>True when the file on the disk is not the one that was read.</summary>
        public bool IsStale(FileInfo info) =>
            info.LastWriteTimeUtc != written || info.Length != length;
    }
}

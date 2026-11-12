namespace tinypod.Services;

/// <summary>The engine the transcription runs on.</summary>
public enum WhisperEngine
{
    /// <summary>Whisper.net on this machine, with a model that is downloaded.</summary>
    Local,

    /// <summary>The Whisper API of OpenAI.</summary>
    OpenAi,
}

namespace tinypod.Services;

/// <summary>One translation service the settings can be made for.</summary>
/// <param name="Name">The name of the service, as it is stored in the settings.</param>
/// <param name="Endpoint">The address of the API of the service.</param>
/// <param name="Model">The model the service is asked for when the user leaves it empty.</param>
/// <param name="ApiKey">The key the service is given when the user leaves it empty.</param>
public sealed record TranslationPreset(
    string Name,
    string Endpoint,
    string Model,
    string ApiKey = "");

/// <summary>The translation services the settings offer.</summary>
public static class TranslationPresets
{
    /// <summary>DeepSeek's own API.</summary>
    public static readonly TranslationPreset DeepSeek = new(
        "DeepSeek",
        "https://api.deepseek.com/chat/completions",
        "deepseek-flash");

    /// <summary>
    /// Ollama on this machine: it speaks the OpenAI chat completion protocol on
    /// <c>/v1</c>. The key is not checked by Ollama, but the client sends one like it
    /// does to every other service. The model is left empty on purpose — it is the
    /// name of a model that was pulled on the machine ("qwen3.5:4b"), and only the
    /// user knows which one is there.
    /// </summary>
    public static readonly TranslationPreset Ollama = new(
        "Ollama",
        "http://localhost:11434/v1/chat/completions",
        string.Empty,
        "ollama");

    /// <summary>Any other API that speaks the OpenAI chat completion protocol.</summary>
    public static readonly TranslationPreset Custom = new(
        "Custom",
        "https://api.openai.com/v1/chat/completions",
        "gpt-4o-mini");

    /// <summary>The services, in the order the picker shows them.</summary>
    public static readonly IReadOnlyList<TranslationPreset> All = new[] { DeepSeek, Ollama, Custom };

    /// <summary>True when the service is a local Ollama.</summary>
    public static bool IsOllama(string? name) =>
        string.Equals(Ollama.Name, name, StringComparison.Ordinal);

    /// <summary>Finds a service by its name, or null when there is none.</summary>
    public static TranslationPreset? Find(string? name)
    {
        foreach (var preset in All)
        {
            if (string.Equals(preset.Name, name, StringComparison.Ordinal))
            {
                return preset;
            }
        }

        return null;
    }
}

namespace tinypod.Services;

/// <summary>One translation service the settings can be made for.</summary>
/// <param name="Name">The name of the service, as it is stored in the settings.</param>
/// <param name="Endpoint">The address of the API of the service.</param>
/// <param name="Model">The model the service is asked for.</param>
public sealed record TranslationPreset(string Name, string Endpoint, string Model);

/// <summary>The translation services the settings offer.</summary>
public static class TranslationPresets
{
    /// <summary>DeepSeek's own API.</summary>
    public static readonly TranslationPreset DeepSeek = new(
        "DeepSeek",
        "https://api.deepseek.com/chat/completions",
        "deepseek-flash");

    /// <summary>Any other API that speaks the OpenAI chat completion protocol.</summary>
    public static readonly TranslationPreset Custom = new(
        "Custom",
        "https://api.openai.com/v1/chat/completions",
        "gpt-4o-mini");

    /// <summary>The services, in the order the picker shows them.</summary>
    public static readonly IReadOnlyList<TranslationPreset> All = new[] { DeepSeek, Custom };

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

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;

namespace tinypod.Services;

/// <summary>
/// Swaps the active locale resource dictionary and notifies Avalonia so that every
/// <c>{DynamicResource L.*}</c> reference in the UI re-resolves.
///
/// Avalonia 12 has no built-in localisation support, so the whole app binds its text
/// through <c>DynamicResource</c> against the dictionary this service installs into
/// <see cref="Application.Resources"/>.
/// </summary>
public static class LocalizationService
{
    private const string LocalePrefix = "avares://tinypod/Locales/";

    private static int _sequence;

    /// <summary>The language currently displayed.</summary>
    public static AppLanguage Language { get; private set; } = AppLanguage.SimplifiedChinese;

    /// <summary>Raised after the locale dictionary has been swapped.</summary>
    public static event EventHandler? LanguageChanged;

    /// <summary>Applies a language. Does nothing when it is already active.</summary>
    public static void SetLanguage(AppLanguage language)
    {
        if (language == Language)
        {
            return;
        }

        Apply(language);
    }

    /// <summary>Forces a language to be applied, even if it is already active.</summary>
    public static void Apply(AppLanguage language)
    {
        Language = language;

        var app = Application.Current;
        if (app is not null)
        {
            var resources = app.Resources;
            RemoveLocaleDictionaries(resources);

            var uri = new Uri(LocalePrefix + FileName(language) + ".axaml");
            resources.MergedDictionaries.Add(new ResourceInclude(uri) { Source = uri });

            // Tell Avalonia the hosted resources changed so DynamicResource bindings
            // re-resolve against the newly installed dictionary.
            ((IResourceHost)app).NotifyHostedResourcesChanged(new ResourcesChangedEventArgs(++_sequence));
        }

        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    private static void RemoveLocaleDictionaries(IResourceDictionary resources)
    {
        for (var i = resources.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (resources.MergedDictionaries[i] is ResourceInclude include &&
                include.Source?.OriginalString.StartsWith(LocalePrefix, StringComparison.Ordinal) == true)
            {
                resources.MergedDictionaries.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Resolves a locale key against the active dictionary. Used by view models, which
    /// cannot use <c>DynamicResource</c> for values that depend on the row's state.
    /// </summary>
    public static string Translate(string key)
    {
        if (Application.Current is { } app &&
            app.TryGetResource(key, null, out var value) &&
            value is string text)
        {
            return text;
        }

        return key;
    }

    /// <summary>Resolves a locale key and substitutes its placeholders.</summary>
    public static string Format(string key, params object[] args)
    {
        var format = Translate(key);
        try
        {
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, format, args);
        }
        catch (FormatException)
        {
            return format;
        }
    }

    private static string FileName(AppLanguage language) => language switch
    {
        AppLanguage.English => "en-US",
        _ => "zh-CN",
    };
}

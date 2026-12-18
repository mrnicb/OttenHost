using System.Globalization;
using System.Windows;
using OttenHost.Core.Localization;

namespace OttenHost.Localization;

/// <summary>
/// Runtime localization service supporting instant DE/EN switching via MergedDictionaries.
/// </summary>
public static class Loc
{
    private const string GermanDictMarker = "Localization/Strings.de.xaml";

    public static string CurrentLanguageCode { get; private set; } = LanguageResolver.English;

    public static event Action? LanguageChanged;

    public static void ApplyLanguage(string? uiLanguageSetting)
    {
        var resolved = LanguageResolver.ResolveLanguageCode(uiLanguageSetting);
        var app = Application.Current;

        if (app is not null)
        {
            var merged = app.Resources.MergedDictionaries;
            // Remove any previously loaded German override while keeping English base dictionary as fallback.
            for (var i = merged.Count - 1; i >= 0; i--)
            {
                var source = merged[i].Source?.OriginalString;
                if (source is not null && source.EndsWith(GermanDictMarker, StringComparison.OrdinalIgnoreCase))
                    merged.RemoveAt(i);
            }

            if (string.Equals(resolved, LanguageResolver.German, StringComparison.Ordinal))
            {
                var deDict = new ResourceDictionary
                {
                    Source = new Uri(GermanDictMarker, UriKind.Relative)
                };
                merged.Add(deDict);
            }
        }

        CurrentLanguageCode = resolved;
        LanguageChanged?.Invoke();
    }

    public static string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
            return string.Empty;

        var app = Application.Current;
        if (app?.TryFindResource(key) is string str && !string.IsNullOrWhiteSpace(str))
            return str;

        return key;
    }

    public static string Format(string key, params object[] args)
        => string.Format(CultureInfo.CurrentCulture, Get(key), args);
}

using System.Globalization;

namespace OttenHost.Core.Localization;

/// <summary>
/// Resolves OttenHost UI language settings ("Auto", "de", "en") with safe English fallback.
/// </summary>
public static class LanguageResolver
{
    public const string Auto = "Auto";
    public const string German = "de";
    public const string English = "en";

    public static string NormalizeSetting(string? uiLanguage)
    {
        if (string.IsNullOrWhiteSpace(uiLanguage))
            return Auto;

        var trimmed = uiLanguage.Trim();
        if (trimmed.Equals(German, StringComparison.OrdinalIgnoreCase))
            return German;
        if (trimmed.Equals(English, StringComparison.OrdinalIgnoreCase))
            return English;

        return Auto;
    }

    public static string ResolveLanguageCode(string? uiLanguage, CultureInfo? uiCulture = null)
    {
        if (string.IsNullOrWhiteSpace(uiLanguage) || uiLanguage.Trim().Equals(Auto, StringComparison.OrdinalIgnoreCase))
        {
            var effectiveCulture = uiCulture ?? CultureInfo.CurrentUICulture;
            return effectiveCulture.TwoLetterISOLanguageName.Equals(German, StringComparison.OrdinalIgnoreCase)
                ? German
                : English;
        }

        var trimmed = uiLanguage.Trim();
        if (trimmed.Equals(German, StringComparison.OrdinalIgnoreCase))
            return German;
        if (trimmed.Equals(English, StringComparison.OrdinalIgnoreCase))
            return English;

        return English;
    }

    public static string LookupWithFallback(
        string key,
        IReadOnlyDictionary<string, string>? active,
        IReadOnlyDictionary<string, string>? englishFallback)
    {
        if (string.IsNullOrEmpty(key))
            return string.Empty;

        if (active is not null && active.TryGetValue(key, out var localized) && !string.IsNullOrWhiteSpace(localized))
            return localized;

        if (englishFallback is not null && englishFallback.TryGetValue(key, out var fallback) && !string.IsNullOrWhiteSpace(fallback))
            return fallback;

        return key;
    }
}

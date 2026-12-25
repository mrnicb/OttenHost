using System.Text.RegularExpressions;

namespace OttenHost.Services.Updates;

/// <summary>
/// Extracts the matching language section from bilingual GitHub release notes.
/// Supports HTML comment markers (<c>&lt;!-- lang:en --&gt;</c> / <c>&lt;!-- lang:de --&gt;</c>)
/// and Markdown headings (<c>### English</c> / <c>### Deutsch</c> / <c>### German</c>).
/// Falls back cleanly for single-language legacy releases.
/// </summary>
public static partial class ReleaseNotesLocalizer
{
    public static string ExtractForLanguage(string? releaseNotes, string? languageCode)
    {
        if (string.IsNullOrWhiteSpace(releaseNotes))
            return string.Empty;

        var normalized = releaseNotes.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var wantGerman = string.Equals(NormalizeLanguageCode(languageCode), "de", StringComparison.Ordinal);

        var sections = ParseCommentSections(normalized);
        if (sections.Count == 0)
            sections = ParseHeadingSections(normalized);

        if (sections.Count == 0)
            return normalized.Trim();

        var preferredKey = wantGerman ? "de" : "en";
        var fallbackKey = wantGerman ? "en" : "de";

        if (sections.TryGetValue(preferredKey, out var preferred) && !string.IsNullOrWhiteSpace(preferred))
            return preferred.Trim();

        if (sections.TryGetValue(fallbackKey, out var fallback) && !string.IsNullOrWhiteSpace(fallback))
            return fallback.Trim();

        return normalized.Trim();
    }

    private static string NormalizeLanguageCode(string? languageCode)
    {
        if (string.IsNullOrWhiteSpace(languageCode))
            return "en";

        var trimmed = languageCode.Trim().ToLowerInvariant();
        return trimmed.StartsWith("de", StringComparison.Ordinal) ? "de" : "en";
    }

    private static Dictionary<string, string> ParseCommentSections(string markdown)
    {
        var matches = CommentLangMarkerRegex().Matches(markdown);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (matches.Count == 0)
            return result;

        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            var lang = match.Groups[1].Value.Trim().ToLowerInvariant();
            var start = match.Index + match.Length;
            var end = i + 1 < matches.Count ? matches[i + 1].Index : markdown.Length;
            var content = markdown[start..end];
            // Strip any closing HTML comment marker like <!-- /lang:en --> or <!-- end -->
            content = ClosingCommentMarkerRegex().Replace(content, string.Empty).Trim();

            if (!string.IsNullOrWhiteSpace(content))
                result[lang] = content;
        }

        return result;
    }

    private static Dictionary<string, string> ParseHeadingSections(string markdown)
    {
        var matches = HeadingLangMarkerRegex().Matches(markdown);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (matches.Count == 0)
            return result;

        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            var rawLabel = match.Groups[2].Value.Trim().ToLowerInvariant();
            var lang = rawLabel is "deutsch" or "german" or "de" ? "de" : "en";
            var headingLevel = match.Groups[1].Value.Length;
            var start = match.Index + match.Length;
            var end = i + 1 < matches.Count ? matches[i + 1].Index : markdown.Length;

            // Stop early if a same- or higher-level non-language heading appears (e.g. "## [0.5.3]").
            var segment = markdown[start..end];
            var nextPeer = FindPeerOrHigherHeading(segment, headingLevel);
            if (nextPeer >= 0)
                segment = segment[..nextPeer];

            var trimmed = segment.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed))
                result[lang] = trimmed;
        }

        return result;
    }

    private static int FindPeerOrHigherHeading(string segment, int headingLevel)
    {
        var lines = segment.Split('\n');
        var offset = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var match = AnyMarkdownHeadingRegex().Match(line);
            if (match.Success && match.Groups[1].Value.Length <= headingLevel)
                return offset;

            offset += line.Length + 1;
        }

        return -1;
    }

    [GeneratedRegex(@"<!--\s*lang\s*:\s*(en|de)\s*-->", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CommentLangMarkerRegex();

    [GeneratedRegex(@"<!--\s*/\s*lang(?:\s*:\s*(?:en|de))?\s*-->", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClosingCommentMarkerRegex();

    [GeneratedRegex(@"^(#{2,4})\s+(English|Deutsch|German|EN|DE)\s*(?:\r?\n|$)", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingLangMarkerRegex();

    [GeneratedRegex(@"^(#{1,6})\s+\S", RegexOptions.CultureInvariant)]
    private static partial Regex AnyMarkdownHeadingRegex();
}

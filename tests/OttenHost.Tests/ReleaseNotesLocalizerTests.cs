using OttenHost.Services.Updates;
using Xunit;

namespace OttenHost.Tests;

public sealed class ReleaseNotesLocalizerTests
{
    [Fact]
    public void ExtractForLanguage_HtmlCommentMarkers_SelectsMatchingLanguage()
    {
        const string markdown = """
            <!-- lang:en -->
            ### Added
            - Background archiving
            <!-- lang:de -->
            ### Hinzugefügt
            - Hintergrund-Archivierung
            """;

        var en = ReleaseNotesLocalizer.ExtractForLanguage(markdown, "en");
        var de = ReleaseNotesLocalizer.ExtractForLanguage(markdown, "de");

        Assert.Contains("Background archiving", en);
        Assert.DoesNotContain("Hintergrund-Archivierung", en);

        Assert.Contains("Hintergrund-Archivierung", de);
        Assert.DoesNotContain("Background archiving", de);
    }

    [Fact]
    public void ExtractForLanguage_MarkdownHeadings_SelectsMatchingLanguage()
    {
        const string markdown = """
            ### English
            - Fixed ghost profiles after archiving.
            - Added dark titlebar.

            ### Deutsch
            - Geister-Profile nach dem Archivieren behoben.
            - Dunkle Titelleiste ergänzt.
            """;

        var en = ReleaseNotesLocalizer.ExtractForLanguage(markdown, "en-US");
        var de = ReleaseNotesLocalizer.ExtractForLanguage(markdown, "de-DE");

        Assert.Contains("Fixed ghost profiles", en);
        Assert.DoesNotContain("Geister-Profile", en);

        Assert.Contains("Geister-Profile", de);
        Assert.DoesNotContain("Fixed ghost profiles", de);
    }

    [Fact]
    public void ExtractForLanguage_GermanHeadingAlias_IsRecognized()
    {
        const string markdown = """
            ### English
            - English line

            ### German
            - Deutsche Zeile
            """;

        var de = ReleaseNotesLocalizer.ExtractForLanguage(markdown, "de");
        Assert.Contains("Deutsche Zeile", de);
        Assert.DoesNotContain("English line", de);
    }

    [Fact]
    public void ExtractForLanguage_OnlyOneTaggedSection_FallsBackToAvailableSection()
    {
        const string markdown = """
            <!-- lang:en -->
            - Only English release notes available.
            """;

        var de = ReleaseNotesLocalizer.ExtractForLanguage(markdown, "de");
        Assert.Contains("Only English release notes available.", de);
    }

    [Fact]
    public void ExtractForLanguage_LegacySingleLanguageNotes_ReturnsUnchanged()
    {
        const string legacy = """
            ### Hinzugefügt / Added
            - Server-Archivierung (`ServerArchiveService`)
            - DPAPI-sicheres Manifest
            """;

        Assert.Equal(legacy.Replace("\r\n", "\n").Trim(), ReleaseNotesLocalizer.ExtractForLanguage(legacy, "en"));
        Assert.Equal(legacy.Replace("\r\n", "\n").Trim(), ReleaseNotesLocalizer.ExtractForLanguage(legacy, "de"));
    }

    [Fact]
    public void ExtractForLanguage_EmptyOrNull_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, ReleaseNotesLocalizer.ExtractForLanguage(null, "en"));
        Assert.Equal(string.Empty, ReleaseNotesLocalizer.ExtractForLanguage("   ", "de"));
    }
}

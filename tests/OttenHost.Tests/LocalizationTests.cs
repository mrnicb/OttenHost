using System.Globalization;
using System.Xml.Linq;
using OttenHost.Core.Localization;
using Xunit;

namespace OttenHost.Tests;

public sealed class LocalizationTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace SysNs = "clr-namespace:System;assembly=mscorlib";

    [Theory]
    [InlineData("de-DE", "de")]
    [InlineData("de-AT", "de")]
    [InlineData("de-CH", "de")]
    [InlineData("en-US", "en")]
    [InlineData("en-GB", "en")]
    [InlineData("fr-FR", "en")]
    [InlineData("ja-JP", "en")]
    public void ResolveLanguageCode_AutoDetectsGermanAndFallsBackToEnglish(string cultureName, string expected)
    {
        var result = LanguageResolver.ResolveLanguageCode("Auto", CultureInfo.GetCultureInfo(cultureName));
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(null, "en")]
    [InlineData("", "en")]
    [InlineData("   ", "en")]
    [InlineData("de", "de")]
    [InlineData("DE", "de")]
    [InlineData("en", "en")]
    [InlineData("EN", "en")]
    [InlineData("fr", "en")]
    [InlineData("invalid", "en")]
    public void ResolveLanguageCode_ExplicitAndUnknownCodes_FallBackToEnglish(string? setting, string expected)
    {
        var result = LanguageResolver.ResolveLanguageCode(setting, CultureInfo.GetCultureInfo("en-US"));
        Assert.Equal(expected, result);
    }

    [Fact]
    public void NormalizeSetting_ReturnsCanonicalValues()
    {
        Assert.Equal(LanguageResolver.Auto, LanguageResolver.NormalizeSetting(null));
        Assert.Equal(LanguageResolver.Auto, LanguageResolver.NormalizeSetting("unknown"));
        Assert.Equal(LanguageResolver.German, LanguageResolver.NormalizeSetting(" de "));
        Assert.Equal(LanguageResolver.English, LanguageResolver.NormalizeSetting("EN"));
    }

    [Fact]
    public void LookupWithFallback_FallsBackToEnglishOnMissingKey_AndToKeyIfAbsentInBoth()
    {
        var de = new Dictionary<string, string>
        {
            ["Common_Start"] = "Starten",
            ["Empty_Value"] = "   "
        };
        var en = new Dictionary<string, string>
        {
            ["Common_Start"] = "Start",
            ["Only_En"] = "Fallback English",
            ["Empty_Value"] = "Non-empty English"
        };

        Assert.Equal("Starten", LanguageResolver.LookupWithFallback("Common_Start", de, en));
        Assert.Equal("Fallback English", LanguageResolver.LookupWithFallback("Only_En", de, en));
        Assert.Equal("Non-empty English", LanguageResolver.LookupWithFallback("Empty_Value", de, en));
        Assert.Equal("Missing_Key", LanguageResolver.LookupWithFallback("Missing_Key", de, en));
    }

    [Fact]
    public void ResourceDictionaries_EnAndDe_HaveExactKeyParityAndNoEmptyValues()
    {
        var repoRoot = FindRepoRoot();
        var enPath = Path.Combine(repoRoot, "src", "OttenHost.App", "Localization", "Strings.en.xaml");
        var dePath = Path.Combine(repoRoot, "src", "OttenHost.App", "Localization", "Strings.de.xaml");

        Assert.True(File.Exists(enPath), $"Missing English resource dictionary: {enPath}");
        Assert.True(File.Exists(dePath), $"Missing German resource dictionary: {dePath}");

        var enEntries = LoadStringDictionary(enPath);
        var deEntries = LoadStringDictionary(dePath);

        Assert.NotEmpty(enEntries);

        var missingInDe = enEntries.Keys.Except(deEntries.Keys, StringComparer.Ordinal).OrderBy(k => k).ToList();
        var missingInEn = deEntries.Keys.Except(enEntries.Keys, StringComparer.Ordinal).OrderBy(k => k).ToList();

        Assert.True(missingInDe.Count == 0, $"Keys present in Strings.en.xaml but missing in Strings.de.xaml: {string.Join(", ", missingInDe)}");
        Assert.True(missingInEn.Count == 0, $"Keys present in Strings.de.xaml but missing in Strings.en.xaml: {string.Join(", ", missingInEn)}");
    }

    private static Dictionary<string, string> LoadStringDictionary(string path)
    {
        var doc = XDocument.Load(path);
        var root = doc.Root ?? throw new InvalidOperationException($"Empty XAML file: {path}");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var element in root.Elements(SysNs + "String"))
        {
            var key = element.Attribute(XamlNs + "Key")?.Value;
            Assert.False(string.IsNullOrWhiteSpace(key), $"Found empty x:Key in {path}");
            Assert.False(result.ContainsKey(key!), $"Duplicate key '{key}' in {path}");

            var value = element.Value;
            Assert.False(string.IsNullOrWhiteSpace(value), $"Empty or whitespace value for key '{key}' in {path}");

            result[key!] = value;
        }

        return result;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OttenHost.sln")))
                return dir.FullName;

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate OttenHost.sln starting from AppContext.BaseDirectory.");
    }
}

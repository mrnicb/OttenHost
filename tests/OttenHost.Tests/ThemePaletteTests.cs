using System.Text.Json;
using OttenHost.Core.Models;
using Xunit;

namespace OttenHost.Tests;

public sealed class ThemePaletteTests
{
    [Theory]
    [InlineData("#3b82f6", true, "#3B82F6")]
    [InlineData("10B981", true, "#10B981")]
    [InlineData("  #abc123  ", true, "#ABC123")]
    [InlineData("#12345", false, "")]
    [InlineData("#GGGGGG", false, "")]
    [InlineData("", false, "")]
    [InlineData(null, false, "")]
    public void TryNormalizeHex_ValidatesAndNormalizes(string? input, bool expectedValid, string expectedNormalized)
    {
        var ok = ThemePaletteEngine.TryNormalizeHex(input, out var normalized);
        Assert.Equal(expectedValid, ok);
        Assert.Equal(expectedNormalized, normalized);
    }

    [Theory]
    [InlineData(AppThemePreset.Midnight)]
    [InlineData(AppThemePreset.ObsidianCarbon)]
    [InlineData(AppThemePreset.EmeraldModpack)]
    [InlineData(AppThemePreset.CrimsonForge)]
    [InlineData(AppThemePreset.AmethystDusk)]
    [InlineData(AppThemePreset.NordicFrost)]
    public void Resolve_BuiltInPresets_MaintainReadableContrast(AppThemePreset preset)
    {
        var p = ThemePaletteEngine.Resolve(preset);

        Assert.True(ThemePaletteEngine.ComputeContrastRatio(p.TextPrimary, p.BgCard) >= 7.0);
        Assert.True(ThemePaletteEngine.ComputeContrastRatio(p.TextBody, p.BgCard) >= 5.0);
        Assert.True(ThemePaletteEngine.ComputeContrastRatio(p.AccentForeground, p.Accent) >= 4.5);
        Assert.NotEqual(p.Accent, p.AccentHover);
    }

    [Fact]
    public void Resolve_CustomLightAndDarkColors_AutoAdjustsTextAndHoverForContrast()
    {
        var darkCustom = ThemePaletteEngine.Resolve(AppThemePreset.Custom, new CustomThemeColors
        {
            AccentHex = "#F59E0B",
            CanvasHex = "#09090B",
            SurfaceHex = "#18181B",
            SidebarHex = "#111113"
        });

        Assert.Equal("#F59E0B", darkCustom.Accent);
        Assert.NotEqual(darkCustom.Accent, darkCustom.AccentHover);
        Assert.True(ThemePaletteEngine.ComputeContrastRatio(darkCustom.TextPrimary, darkCustom.BgCard) >= 7.0);
        Assert.True(ThemePaletteEngine.ComputeContrastRatio(darkCustom.AccentForeground, darkCustom.Accent) >= 4.5);

        // Even if someone enters an extreme bright surface, WCAG guard picks dark readable text.
        var brightCustom = ThemePaletteEngine.Resolve(AppThemePreset.Custom, new CustomThemeColors
        {
            AccentHex = "#EAB308",
            CanvasHex = "#F8FAFC",
            SurfaceHex = "#FFFFFF",
            SidebarHex = "#F1F5F9"
        });

        Assert.True(ThemePaletteEngine.ComputeContrastRatio(brightCustom.TextPrimary, brightCustom.BgCard) >= 7.0);
        Assert.True(ThemePaletteEngine.ComputeContrastRatio(brightCustom.TextSecondary, brightCustom.BgCard) >= 4.5);
        Assert.Equal("#0B0F19", brightCustom.AccentForeground);
    }

    [Fact]
    public void Resolve_CustomInvalidHex_FallsBackToMidnightDefaults()
    {
        var palette = ThemePaletteEngine.Resolve(AppThemePreset.Custom, new CustomThemeColors
        {
            AccentHex = "not-a-color",
            CanvasHex = "#12",
            SurfaceHex = "",
            SidebarHex = "#ZZZZZZ"
        });

        var midnight = ThemePaletteEngine.Resolve(AppThemePreset.Midnight);
        Assert.Equal(midnight.Accent, palette.Accent);
        Assert.Equal(midnight.BgWindow, palette.BgWindow);
        Assert.Equal(midnight.BgCard, palette.BgCard);
        Assert.Equal(midnight.BgSidebar, palette.BgSidebar);
    }

    [Fact]
    public void AppSettings_ThemePresetAndCustomColors_RoundTripJson()
    {
        var settings = new AppSettings
        {
            ThemePreset = AppThemePreset.Custom,
            CustomTheme = new CustomThemeColors
            {
                AccentHex = "#A855F7",
                CanvasHex = "#100B18",
                SurfaceHex = "#1F162E",
                SidebarHex = "#161021"
            }
        };

        var json = JsonSerializer.Serialize(settings);
        var loaded = JsonSerializer.Deserialize<AppSettings>(json);

        Assert.NotNull(loaded);
        Assert.Equal(AppThemePreset.Custom, loaded!.ThemePreset);
        Assert.Equal("#A855F7", loaded.CustomTheme.AccentHex);
        Assert.Equal("#100B18", loaded.CustomTheme.CanvasHex);
        Assert.Equal("#1F162E", loaded.CustomTheme.SurfaceHex);
        Assert.Equal("#161021", loaded.CustomTheme.SidebarHex);
    }
}

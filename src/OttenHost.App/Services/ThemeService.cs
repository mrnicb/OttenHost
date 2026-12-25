using System.Windows;
using System.Windows.Media;
using OttenHost.Core.Models;

namespace OttenHost.Services;

/// <summary>
/// Applies theme presets or validated custom colors live into Application.Current.Resources
/// using frozen SolidColorBrushes so DynamicResource bindings update immediately without restart.
/// </summary>
public static class ThemeService
{
    public static AppThemePreset CurrentPreset { get; private set; } = AppThemePreset.Midnight;
    public static ResolvedThemePalette CurrentPalette { get; private set; } = ThemePaletteEngine.Resolve(AppThemePreset.Midnight);

    public static event Action<ResolvedThemePalette>? ThemeChanged;

    public static void ApplyTheme(AppThemePreset preset, CustomThemeColors? custom = null)
    {
        var palette = ThemePaletteEngine.Resolve(preset, custom);
        CurrentPreset = preset;
        CurrentPalette = palette;

        var resources = Application.Current?.Resources;
        if (resources is not null)
        {
            SetColorAndBrush(resources, "BgWindowColor", "BgWindowBrush", palette.BgWindow);
            SetColorAndBrush(resources, "BgSidebarColor", "BgSidebarBrush", palette.BgSidebar);
            SetColorAndBrush(resources, "BgCardColor", "BgCardBrush", palette.BgCard);
            SetColorAndBrush(resources, "BgElevatedColor", "BgElevatedBrush", palette.BgElevated);
            SetColorAndBrush(resources, "BgInputColor", "BgInputBrush", palette.BgInput);
            SetColorAndBrush(resources, "BorderSubtleColor", "BorderSubtleBrush", palette.BorderSubtle);
            SetColorAndBrush(resources, "BorderOutlineColor", "BorderOutlineBrush", palette.BorderOutline);
            SetColorAndBrush(resources, "BorderFocusColor", "BorderFocusBrush", palette.BorderFocus);
            SetColorAndBrush(resources, "TextPrimaryColor", "TextPrimaryBrush", palette.TextPrimary);
            SetColorAndBrush(resources, "TextBodyColor", "TextBodyBrush", palette.TextBody);
            SetColorAndBrush(resources, "TextSecondaryColor", "TextSecondaryBrush", palette.TextSecondary);
            SetColorAndBrush(resources, "TextMutedColor", "TextMutedBrush", palette.TextMuted);
            SetColorAndBrush(resources, "AccentBlueColor", "AccentBlueBrush", palette.Accent);
            SetColorAndBrush(resources, "AccentBlueHoverColor", "AccentBlueHoverBrush", palette.AccentHover);
            SetColorAndBrush(resources, "AccentForegroundColor", "AccentForegroundBrush", palette.AccentForeground);
        }

        ThemeChanged?.Invoke(palette);
    }

    private static void SetColorAndBrush(ResourceDictionary resources, string colorKey, string brushKey, string hex)
    {
        if (ColorConverter.ConvertFromString(hex) is not Color color)
            return;

        resources[colorKey] = color;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[brushKey] = brush;
    }
}

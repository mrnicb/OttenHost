using System.Globalization;

namespace OttenHost.Core.Models;

public enum AppThemePreset
{
    Midnight,
    ObsidianCarbon,
    EmeraldModpack,
    CrimsonForge,
    AmethystDusk,
    NordicFrost,
    Custom
}

public sealed class CustomThemeColors
{
    public string AccentHex { get; set; } = "#3B82F6";
    public string CanvasHex { get; set; } = "#0B0F19";
    public string SurfaceHex { get; set; } = "#161F33";
    public string SidebarHex { get; set; } = "#111827";

    public CustomThemeColors Clone() => new()
    {
        AccentHex = AccentHex,
        CanvasHex = CanvasHex,
        SurfaceHex = SurfaceHex,
        SidebarHex = SidebarHex
    };
}

public sealed record ResolvedThemePalette(
    string BgWindow,
    string BgSidebar,
    string BgCard,
    string BgElevated,
    string BgInput,
    string BorderSubtle,
    string BorderOutline,
    string BorderFocus,
    string TextPrimary,
    string TextBody,
    string TextSecondary,
    string TextMuted,
    string Accent,
    string AccentHover,
    string AccentForeground);

public static class ThemePaletteEngine
{
    public static readonly IReadOnlyList<string> AccentSwatches =
    [
        "#3B82F6", "#06B6D4", "#10B981", "#22C55E", "#F59E0B", "#F97316", "#EF4444", "#8B5CF6", "#EC4899"
    ];

    public static readonly IReadOnlyList<string> CanvasSwatches =
    [
        "#0B0F19", "#0F1115", "#0B1410", "#140D0E", "#120D1A", "#0D151C", "#000000", "#18181B"
    ];

    public static readonly IReadOnlyList<string> SurfaceSwatches =
    [
        "#161F33", "#181B22", "#13221C", "#211618", "#1E162B", "#16222C", "#121212", "#22242A"
    ];

    public static readonly IReadOnlyList<string> SidebarSwatches =
    [
        "#111827", "#14161B", "#0F1B16", "#1A1113", "#171122", "#111B24", "#0A0A0A", "#1C1E24"
    ];

    private static readonly ResolvedThemePalette MidnightPalette = new(
        BgWindow: "#0B0F19",
        BgSidebar: "#101624",
        BgCard: "#161F33",
        BgElevated: "#1E293B",
        BgInput: "#0E1525",
        BorderSubtle: "#243047",
        BorderOutline: "#334155",
        BorderFocus: "#3B82F6",
        TextPrimary: "#F8FAFC",
        TextBody: "#CBD5E1",
        TextSecondary: "#94A3B8",
        TextMuted: "#64748B",
        Accent: "#2563EB",
        AccentHover: "#1D4ED8",
        AccentForeground: "#FFFFFF");

    private static readonly ResolvedThemePalette ObsidianCarbonPalette = new(
        BgWindow: "#0F1115",
        BgSidebar: "#14171D",
        BgCard: "#1A1E26",
        BgElevated: "#242A35",
        BgInput: "#12151B",
        BorderSubtle: "#2A303B",
        BorderOutline: "#3A4250",
        BorderFocus: "#38BDF8",
        TextPrimary: "#F4F6F8",
        TextBody: "#D1D5DB",
        TextSecondary: "#9CA3AF",
        TextMuted: "#6B7280",
        Accent: "#38BDF8",
        AccentHover: "#0EA5E9",
        AccentForeground: "#08121B");

    private static readonly ResolvedThemePalette EmeraldModpackPalette = new(
        BgWindow: "#0B1411",
        BgSidebar: "#0F1C17",
        BgCard: "#14251F",
        BgElevated: "#1D332B",
        BgInput: "#0D1814",
        BorderSubtle: "#233E34",
        BorderOutline: "#305246",
        BorderFocus: "#10B981",
        TextPrimary: "#F2FBF7",
        TextBody: "#C9DFD6",
        TextSecondary: "#8EB0A2",
        TextMuted: "#618073",
        Accent: "#10B981",
        AccentHover: "#059669",
        AccentForeground: "#041A12");

    private static readonly ResolvedThemePalette CrimsonForgePalette = new(
        BgWindow: "#130D0F",
        BgSidebar: "#1A1215",
        BgCard: "#23171B",
        BgElevated: "#302026",
        BgInput: "#171012",
        BorderSubtle: "#3D272F",
        BorderOutline: "#523540",
        BorderFocus: "#E11D48",
        TextPrimary: "#FDF2F4",
        TextBody: "#E2CDD2",
        TextSecondary: "#B3929A",
        TextMuted: "#84656D",
        Accent: "#E11D48",
        AccentHover: "#BE123C",
        AccentForeground: "#FFFFFF");

    private static readonly ResolvedThemePalette AmethystDuskPalette = new(
        BgWindow: "#100B18",
        BgSidebar: "#161021",
        BgCard: "#1F162E",
        BgElevated: "#2B1F3F",
        BgInput: "#140E1E",
        BorderSubtle: "#362750",
        BorderOutline: "#49366B",
        BorderFocus: "#A855F7",
        TextPrimary: "#F7F3FF",
        TextBody: "#D6CBE8",
        TextSecondary: "#A594BF",
        TextMuted: "#766591",
        Accent: "#9333EA",
        AccentHover: "#7E22CE",
        AccentForeground: "#FFFFFF");

    private static readonly ResolvedThemePalette NordicFrostPalette = new(
        BgWindow: "#0D151C",
        BgSidebar: "#121D26",
        BgCard: "#182632",
        BgElevated: "#223444",
        BgInput: "#101922",
        BorderSubtle: "#2A3E4F",
        BorderOutline: "#395267",
        BorderFocus: "#22D3EE",
        TextPrimary: "#F1FAFD",
        TextBody: "#CBDDE6",
        TextSecondary: "#90AAB9",
        TextMuted: "#607B8A",
        Accent: "#22D3EE",
        AccentHover: "#06B6D4",
        AccentForeground: "#06191F");

    public static bool TryNormalizeHex(string? input, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var raw = input.Trim();
        if (raw.StartsWith('#'))
            raw = raw[1..];

        if (raw.Length != 6)
            return false;

        for (var i = 0; i < 6; i++)
        {
            var c = raw[i];
            var isHex = (c >= '0' && c <= '9') ||
                        (c >= 'a' && c <= 'f') ||
                        (c >= 'A' && c <= 'F');
            if (!isHex)
                return false;
        }

        normalized = "#" + raw.ToUpperInvariant();
        return true;
    }

    public static double ComputeContrastRatio(string hexA, string hexB)
    {
        var (r1, g1, b1) = ParseRgb(hexA);
        var (r2, g2, b2) = ParseRgb(hexB);
        var l1 = RelativeLuminance(r1, g1, b1);
        var l2 = RelativeLuminance(r2, g2, b2);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static ResolvedThemePalette Resolve(AppThemePreset preset, CustomThemeColors? custom = null)
        => preset switch
        {
            AppThemePreset.Midnight => MidnightPalette,
            AppThemePreset.ObsidianCarbon => ObsidianCarbonPalette,
            AppThemePreset.EmeraldModpack => EmeraldModpackPalette,
            AppThemePreset.CrimsonForge => CrimsonForgePalette,
            AppThemePreset.AmethystDusk => AmethystDuskPalette,
            AppThemePreset.NordicFrost => NordicFrostPalette,
            AppThemePreset.Custom => ResolveCustom(custom),
            _ => MidnightPalette
        };

    private static ResolvedThemePalette ResolveCustom(CustomThemeColors? custom)
    {
        var accent = TryNormalizeHex(custom?.AccentHex, out var normAccent) ? normAccent : MidnightPalette.Accent;
        var canvas = TryNormalizeHex(custom?.CanvasHex, out var normCanvas) ? normCanvas : MidnightPalette.BgWindow;
        var surface = TryNormalizeHex(custom?.SurfaceHex, out var normSurface) ? normSurface : MidnightPalette.BgCard;
        var sidebar = TryNormalizeHex(custom?.SidebarHex, out var normSidebar) ? normSidebar : MidnightPalette.BgSidebar;

        var isDarkSurface = RelativeLuminance(surface) < 0.35;
        var elevated = isDarkSurface ? Mix(surface, "#FFFFFF", 0.09) : Mix(surface, "#000000", 0.07);
        var input = isDarkSurface ? Mix(canvas, surface, 0.35) : Mix(canvas, "#FFFFFF", 0.50);
        var borderSubtle = isDarkSurface ? Mix(surface, "#FFFFFF", 0.14) : Mix(surface, "#000000", 0.14);
        var borderOutline = isDarkSurface ? Mix(surface, "#FFFFFF", 0.24) : Mix(surface, "#000000", 0.24);
        var accentHover = RelativeLuminance(accent) > 0.45 ? Mix(accent, "#000000", 0.16) : Mix(accent, "#FFFFFF", 0.15);

        var textPrimary = EnsureContrast(isDarkSurface ? "#F8FAFC" : "#0F172A", surface, 7.0);
        var textBody = EnsureContrast(isDarkSurface ? "#CBD5E1" : "#1E293B", surface, 5.2);
        var textSecondary = EnsureContrast(isDarkSurface ? "#94A3B8" : "#334155", surface, 4.5);
        var textMuted = EnsureContrast(isDarkSurface ? "#7C8BA1" : "#475569", surface, 3.6);
        var accentFg = ComputeContrastRatio("#FFFFFF", accent) >= ComputeContrastRatio("#0B0F19", accent)
            ? "#FFFFFF"
            : "#0B0F19";

        return new ResolvedThemePalette(
            BgWindow: canvas,
            BgSidebar: sidebar,
            BgCard: surface,
            BgElevated: elevated,
            BgInput: input,
            BorderSubtle: borderSubtle,
            BorderOutline: borderOutline,
            BorderFocus: accent,
            TextPrimary: textPrimary,
            TextBody: textBody,
            TextSecondary: textSecondary,
            TextMuted: textMuted,
            Accent: accent,
            AccentHover: accentHover,
            AccentForeground: accentFg);
    }

    private static string EnsureContrast(string preferredHex, string backgroundHex, double minRatio)
    {
        if (ComputeContrastRatio(preferredHex, backgroundHex) >= minRatio)
            return preferredHex;

        var whiteContrast = ComputeContrastRatio("#FFFFFF", backgroundHex);
        var blackContrast = ComputeContrastRatio("#05070B", backgroundHex);
        var target = whiteContrast >= blackContrast ? "#FFFFFF" : "#05070B";

        for (var step = 1; step <= 10; step++)
        {
            var candidate = Mix(preferredHex, target, step / 10.0);
            if (ComputeContrastRatio(candidate, backgroundHex) >= minRatio)
                return candidate;
        }

        return target;
    }

    private static string Mix(string hexA, string hexB, double ratioB)
    {
        var t = Math.Clamp(ratioB, 0, 1);
        var (r1, g1, b1) = ParseRgb(hexA);
        var (r2, g2, b2) = ParseRgb(hexB);
        var r = (int)Math.Round(r1 + (r2 - r1) * t);
        var g = (int)Math.Round(g1 + (g2 - g1) * t);
        var b = (int)Math.Round(b1 + (b2 - b1) * t);
        return $"#{Math.Clamp(r, 0, 255):X2}{Math.Clamp(g, 0, 255):X2}{Math.Clamp(b, 0, 255):X2}";
    }

    private static (byte R, byte G, byte B) ParseRgb(string hex)
    {
        if (!TryNormalizeHex(hex, out var norm))
            return (0, 0, 0);

        var r = byte.Parse(norm.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var g = byte.Parse(norm.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var b = byte.Parse(norm.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return (r, g, b);
    }

    private static double RelativeLuminance(string hex)
    {
        var (r, g, b) = ParseRgb(hex);
        return RelativeLuminance(r, g, b);
    }

    private static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double ToLinear(byte c)
        {
            var s = c / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * ToLinear(r) + 0.7152 * ToLinear(g) + 0.0722 * ToLinear(b);
    }
}

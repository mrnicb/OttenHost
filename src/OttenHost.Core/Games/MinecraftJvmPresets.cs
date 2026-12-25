using System.Text.RegularExpressions;

namespace OttenHost.Core.Games;

public sealed record MinecraftJvmPresetOption(string Key, string Label, string Description);

/// <summary>
/// Canonical JVM garbage-collector and performance presets for Minecraft servers.
/// </summary>
public static partial class MinecraftJvmPresets
{
    public const string Default = "Default";
    public const string AikarsFlags = "AikarsFlags";
    public const string GenerationalZgc = "GenerationalZgc";
    public const string Java25Compact = "Java25Compact";

    public static IReadOnlyList<MinecraftJvmPresetOption> All { get; } =
    [
        new(Default, "Standard", "Keine zusätzlichen GC-Flags (Standard-JVM oder eigene user_jvm_args.txt)."),
        new(AikarsFlags, "Aikar's Flags (G1GC)", "Bewährtes G1GC-Tuning für Forge, NeoForge, Fabric und Paper (automatisch angepasst für <12 GB / ≥12 GB RAM)."),
        new(GenerationalZgc, "Generational ZGC", "Sehr niedrige Pausezeiten mit Generational ZGC (ab Java 21; ab Java 24 automatisch ohne veraltetes -XX:+ZGenerational)."),
        new(Java25Compact, "Java 25 Compact Headers", "ZGC kombiniert mit -XX:+UseCompactObjectHeaders für geringeren RAM-Verbrauch (erzwingt Java 25).")
    ];

    public static string Normalize(string? preset)
    {
        if (string.IsNullOrWhiteSpace(preset))
            return Default;

        return preset.Trim().ToLowerInvariant() switch
        {
            "aikarsflags" or "aikar" or "g1gc" => AikarsFlags,
            "generationalzgc" or "zgc" => GenerationalZgc,
            "java25compact" or "compact" or "compactobjectheaders" => Java25Compact,
            _ => Default
        };
    }

    public static bool RequiresJava25(string? preset)
        => string.Equals(Normalize(preset), Java25Compact, StringComparison.Ordinal);

    public static IReadOnlyList<string> GetFlags(string? preset, int maxRamMb, int effectiveJavaMajor)
    {
        switch (Normalize(preset))
        {
            case AikarsFlags:
                {
                    var isHighRam = maxRamMb >= 12288;
                    return
                    [
                        "-XX:+UseG1GC",
                    "-XX:+ParallelRefProcEnabled",
                    "-XX:MaxGCPauseMillis=200",
                    "-XX:+UnlockExperimentalVMOptions",
                    "-XX:+DisableExplicitGC",
                    "-XX:+AlwaysPreTouch",
                    isHighRam ? "-XX:G1NewSizePercent=40" : "-XX:G1NewSizePercent=30",
                    isHighRam ? "-XX:G1MaxNewSizePercent=50" : "-XX:G1MaxNewSizePercent=40",
                    isHighRam ? "-XX:G1HeapRegionSize=16M" : "-XX:G1HeapRegionSize=8M",
                    isHighRam ? "-XX:G1ReservePercent=15" : "-XX:G1ReservePercent=20",
                    "-XX:G1HeapWastePercent=5",
                    "-XX:G1MixedGCCountTarget=4",
                    isHighRam ? "-XX:InitiatingHeapOccupancyPercent=20" : "-XX:InitiatingHeapOccupancyPercent=15",
                    "-XX:G1MixedGCLiveThresholdPercent=90",
                    "-XX:G1RSetUpdatingPauseTimePercent=5",
                    "-XX:SurvivorRatio=32",
                    "-XX:+PerfDisableSharedMem",
                    "-XX:MaxTenuringThreshold=1",
                    "-Dusing.aikars.flags=https://mcflags.emc.gs",
                    "-Daikars.new.flags=true"
                    ];
                }

            case GenerationalZgc:
                return effectiveJavaMajor >= 24
                    ? ["-XX:+UseZGC"]
                    : ["-XX:+UseZGC", "-XX:+ZGenerational"];

            case Java25Compact:
                return effectiveJavaMajor >= 25
                    ? ["-XX:+UseZGC", "-XX:+UseCompactObjectHeaders"]
                    : ["-XX:+UseZGC"];

            default:
                return [];
        }
    }

    /// <summary>
    /// Filters preset flags against already present user_jvm_args.txt entries so duplicates and
    /// conflicting garbage-collector selectors are never emitted simultaneously.
    /// </summary>
    public static List<string> FilterNonConflictingFlags(
        IEnumerable<string> presetFlags,
        IEnumerable<string>? existingUserArgs)
    {
        if (existingUserArgs is null)
            return presetFlags.ToList();

        var userList = existingUserArgs.Where(a => !string.IsNullOrWhiteSpace(a)).ToList();
        if (userList.Count == 0)
            return presetFlags.ToList();

        var existingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? existingGc = null;

        foreach (var arg in userList)
        {
            if (GetFlagKey(arg) is { } key)
                existingKeys.Add(key);

            if (existingGc is null && TryGetGcSelector(arg) is { } gc)
                existingGc = gc;
        }

        var result = new List<string>();
        foreach (var flag in presetFlags)
        {
            var flagGc = TryGetGcSelector(flag);
            if (existingGc is not null && flagGc is not null)
                continue;

            if (existingGc is not null && IsIncompatibleWithGc(flag, existingGc))
                continue;

            var key = GetFlagKey(flag);
            if (key is not null && existingKeys.Contains(key))
                continue;

            result.Add(flag);
        }

        return result;
    }

    public static bool HasExplicitGcFlag(IEnumerable<string>? jvmArgs)
        => jvmArgs is not null && jvmArgs.Any(a => TryGetGcSelector(a) is not null);

    public static string? GetFlagKey(string? flag)
    {
        if (string.IsNullOrWhiteSpace(flag))
            return null;

        var trimmed = flag.Trim();
        var xxBool = XxBooleanFlagRegex().Match(trimmed);
        if (xxBool.Success)
            return $"-XX:{xxBool.Groups[1].Value}";

        var xxVal = XxValueFlagRegex().Match(trimmed);
        if (xxVal.Success)
            return $"-XX:{xxVal.Groups[1].Value}";

        var sysProp = SystemPropertyRegex().Match(trimmed);
        if (sysProp.Success)
            return $"-D{sysProp.Groups[1].Value}";

        return trimmed;
    }

    public static string? TryGetGcSelector(string? flag)
    {
        if (string.IsNullOrWhiteSpace(flag))
            return null;

        var match = GcSelectorRegex().Match(flag.Trim());
        return match.Success ? match.Groups[1].Value : null;
    }

    private static bool IsIncompatibleWithGc(string flag, string existingGc)
    {
        var isG1 = existingGc.Equals("UseG1GC", StringComparison.OrdinalIgnoreCase);
        var isZgc = existingGc.Equals("UseZGC", StringComparison.OrdinalIgnoreCase);

        if (!isG1 && IsG1OrAikarSpecificFlag(flag))
            return true;

        if (!isZgc && IsZgcSpecificFlag(flag))
            return true;

        return false;
    }

    private static bool IsG1OrAikarSpecificFlag(string flag)
        => flag.StartsWith("-XX:G1", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-XX:InitiatingHeapOccupancyPercent", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-XX:MaxGCPauseMillis", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-XX:SurvivorRatio", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-XX:MaxTenuringThreshold", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-XX:+ParallelRefProcEnabled", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-XX:-ParallelRefProcEnabled", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-XX:+DisableExplicitGC", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-XX:+AlwaysPreTouch", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-XX:+PerfDisableSharedMem", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-XX:+UnlockExperimentalVMOptions", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-Dusing.aikars.flags=", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-Daikars.new.flags=", StringComparison.OrdinalIgnoreCase);

    private static bool IsZgcSpecificFlag(string flag)
        => flag.StartsWith("-XX:+Z", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-XX:-Z", StringComparison.OrdinalIgnoreCase) ||
           flag.StartsWith("-XX:Z", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^-XX:[+-]([A-Za-z0-9_]+)$", RegexOptions.IgnoreCase)]
    private static partial Regex XxBooleanFlagRegex();

    [GeneratedRegex(@"^-XX:([A-Za-z0-9_]+)=", RegexOptions.IgnoreCase)]
    private static partial Regex XxValueFlagRegex();

    [GeneratedRegex(@"^-D([^=\s]+)=", RegexOptions.IgnoreCase)]
    private static partial Regex SystemPropertyRegex();

    [GeneratedRegex(@"^-XX:\+(Use(?:G1|Z|Shenandoah|Parallel|ParallelOld|Serial|ConcMarkSweep)GC)$", RegexOptions.IgnoreCase)]
    private static partial Regex GcSelectorRegex();
}

using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using OttenHost.Core.Games;

namespace OttenHost.Core.Config;

public sealed record LocalizedConfigFieldText(
    string DisplayName,
    string Description,
    string DirectionHint,
    string CategoryDisplayName);

/// <summary>
/// Resolves localized category names, field labels, descriptions, direction hints,
/// and default labels for game configuration schemas, with an invalidatable cache.
/// </summary>
public static partial class ConfigSchemaLocalizer
{
    public const string AllCategoryKey = "__ALL__";
    public const string UnknownCategoryKey = "Mod / Unbekannte Keys";

    private static readonly ConcurrentDictionary<(string Lang, string Kind, string Key), string> Cache = new();

    private static readonly Dictionary<string, string> CategoryEn = new(StringComparer.OrdinalIgnoreCase)
    {
        [AllCategoryKey] = "All",
        ["Alle"] = "All",
        ["Allgemein"] = "General",
        ["Cluster / Cross-ARK"] = "Cluster / Cross-ARK",
        ["Netzwerk & Performance"] = "Network & Performance",
        ["Netzwerk & Ports"] = "Network & Ports",
        ["Netzwerk & RCON"] = "Network & RCON",
        ["Performance"] = "Performance",
        ["PvP / PvE"] = "PvP / PvE",
        ["Raten & Multiplikatoren"] = "Rates & Multipliers",
        ["Schwierigkeit & Zombies"] = "Difficulty & Zombies",
        ["Server-Identität"] = "Server Identity",
        ["Serververhalten"] = "Server Behavior",
        ["Sicherheit & RCON"] = "Security & RCON",
        ["Sicherheit"] = "Security",
        ["Telnet & Web-Admin"] = "Telnet & Web Admin",
        ["Welt & Regeln"] = "World & Rules",
        ["Welt & Spielmodus"] = "World & Game Mode",
        ["Zucht / Spieler / Welt"] = "Breeding / Players / World",
        [UnknownCategoryKey] = "Mod / Unknown Keys"
    };

    private static readonly Dictionary<string, (string Name, string Desc, string Hint)> FieldEn = new(StringComparer.OrdinalIgnoreCase)
    {
        // Minecraft (server.properties)
        ["motd"] = ("Server MOTD / Name", "Description shown in the Minecraft multiplayer server list.", ""),
        ["level-name"] = ("World Folder (level-name)", "Folder name of the world save on disk.", ""),
        ["max-players"] = ("Max Players", "Maximum number of concurrent players.", ""),
        ["gamemode"] = ("Game Mode", "Default game mode assigned to new players.", ""),
        ["difficulty"] = ("Difficulty", "World difficulty level.", ""),
        ["hardcore"] = ("Hardcore", "Enables hardcore mode (permanent ban/spectator on death).", ""),
        ["pvp"] = ("Enable PvP", "Allows players to damage each other.", ""),
        ["allow-flight"] = ("Allow Flight (Modpacks)", "Prevents kicking players who fly with mod items or jetpacks.", ""),
        ["level-seed"] = ("World Seed", "Optional seed used when generating a new world.", ""),
        ["view-distance"] = ("View Distance (Chunks)", "Maximum chunk radius sent to clients.", "higher = more RAM & bandwidth"),
        ["simulation-distance"] = ("Simulation Distance (Chunks)", "Chunk radius actively ticked around each player.", "higher = more CPU"),
        ["spawn-protection"] = ("Spawn Protection (Blocks)", "Radius around world spawn protected from non-operators.", ""),
        ["max-tick-time"] = ("Watchdog Max Tick Time (ms)", "Maximum tick duration before the watchdog stops the server (-1 to disable).", ""),
        ["server-port"] = ("Server Port (TCP)", "Primary TCP port for Minecraft client connections.", ""),
        ["enable-query"] = ("Enable GameSpy Query", "Enables UDP query protocol for external server status checks.", ""),
        ["query.port"] = ("Query Port (UDP)", "UDP port used by the GameSpy query protocol.", ""),
        ["enable-rcon"] = ("Enable RCON", "Enables Source RCON for remote console commands.", ""),
        ["rcon.port"] = ("RCON Port", "TCP port for remote console connections.", ""),
        ["rcon.password"] = ("RCON Password", "Password required to authenticate RCON connections.", ""),
        ["online-mode"] = ("Mojang Auth (online-mode)", "Verifies player accounts against Mojang/Microsoft authentication servers.", ""),
        ["white-list"] = ("Enable Whitelist", "Only allows players listed in whitelist.json to join.", ""),
        ["enforce-whitelist"] = ("Enforce Whitelist Immediately", "Kicks online players if they are removed from the whitelist.", ""),

        // ARK: Survival Ascended
        ["SessionSettings/SessionName"] = ("Session Name", "Display name shown in the ARK server browser.", ""),
        ["/Script/Engine.GameSession/MaxPlayers"] = ("Max Players", "Maximum number of concurrent players allowed.", ""),
        ["ServerSettings/MessageOfTheDay"] = ("Message of the Day", "Welcome message shown to players on join.", ""),
        ["ServerSettings/ServerAdminPassword"] = ("Admin Password", "Password required for admin/cheat and RCON authentication.", ""),
        ["ServerSettings/ServerPassword"] = ("Server Password", "Optional join password for private servers.", ""),
        ["ServerSettings/RCONEnabled"] = ("Enable RCON", "Enables remote console administration via Source RCON.", ""),
        ["ServerSettings/RCONPort"] = ("RCON Port", "TCP port used for Source RCON connections.", ""),
        ["ServerSettings/ActiveMods"] = ("Active Mods", "Comma-separated CurseForge mod IDs loaded on startup.", ""),
        ["ServerSettings/DifficultyOffset"] = ("Difficulty Offset", "Base wild creature difficulty scaling (0.0–1.0).", ""),
        ["ServerSettings/OverrideOfficialDifficulty"] = ("Override Official Difficulty", "Sets max wild creature level (e.g. 5.0 = level 150).", ""),
        ["ServerSettings/XPMultiplier"] = ("XP Multiplier", "Global experience gain multiplier.", "higher = faster leveling"),
        ["ServerSettings/TamingSpeedMultiplier"] = ("Taming Speed Multiplier", "Multiplier for creature taming speed.", "higher = faster taming"),
        ["ServerSettings/HarvestAmountMultiplier"] = ("Harvest Amount Multiplier", "Multiplier for gathered resource quantities.", "higher = more resources"),
        ["ServerSettings/DayTimeSpeedScale"] = ("Day Time Speed Scale", "Speed at which daylight time passes.", "lower = longer days"),
        ["ServerSettings/NightTimeSpeedScale"] = ("Night Time Speed Scale", "Speed at which nighttime passes.", "higher = shorter nights"),
        ["ServerSettings/ServerPVE"] = ("PvE Mode", "Disables player-versus-player combat.", ""),
        ["ServerSettings/PreventOfflinePvP"] = ("Prevent Offline PvP", "Protects offline tribes and structures from raids.", ""),
        ["ServerSettings/AllowCaveBuildingPvE"] = ("Allow Cave Building (PvE)", "Allows building structures inside caves in PvE mode.", ""),
        ["ServerSettings/AllowThirdPersonPlayer"] = ("Allow Third-Person View", "Allows players to switch to third-person camera.", ""),
        ["ServerSettings/ShowMapPlayerLocation"] = ("Show Player Location on Map", "Displays the player's own marker on the in-game map.", ""),
        ["ServerSettings/ServerCrosshair"] = ("Enable Crosshair", "Displays a targeting crosshair for all players.", ""),
        ["ServerSettings/NoTributeDownloads"] = ("Disable Tribute Downloads", "Blocks all uploads/downloads from obelisks and drops.", ""),
        ["ServerSettings/PreventDownloadSurvivors"] = ("Prevent Survivor Downloads", "Blocks downloading survivors into this server.", ""),
        ["ServerSettings/PreventDownloadItems"] = ("Prevent Item Downloads", "Blocks downloading items into this server.", ""),
        ["ServerSettings/PreventDownloadDinos"] = ("Prevent Dino Downloads", "Blocks downloading creatures into this server.", ""),
        ["/Script/ShooterGame.ShooterGameMode/MatingIntervalMultiplier"] = ("Mating Interval Multiplier", "Cooldown time between creature matings.", "lower = breed sooner"),
        ["/Script/ShooterGame.ShooterGameMode/EggHatchSpeedMultiplier"] = ("Egg Hatch Speed Multiplier", "Speed multiplier for incubating eggs.", "higher = faster hatching"),
        ["/Script/ShooterGame.ShooterGameMode/BabyMatureSpeedMultiplier"] = ("Baby Mature Speed Multiplier", "Growth speed multiplier for baby creatures.", "higher = faster maturing"),
        ["/Script/ShooterGame.ShooterGameMode/BabyImprintAmountMultiplier"] = ("Imprint Amount Multiplier", "Multiplier applied to each imprint care action.", "higher = fewer imprints"),
        ["/Script/ShooterGame.ShooterGameMode/BabyCuddleIntervalMultiplier"] = ("Cuddle Interval Multiplier", "Time interval between imprint care prompts.", "lower = more frequent"),
        ["/Script/ShooterGame.ShooterGameMode/SupplyCrateLootQualityMultiplier"] = ("Supply Crate Loot Quality", "Quality multiplier for beacon and cave supply drops.", "higher = better loot"),
        ["/Script/ShooterGame.ShooterGameMode/FishingLootQualityMultiplier"] = ("Fishing Loot Quality", "Quality multiplier for loot obtained by fishing.", "higher = better loot"),
        ["/Script/ShooterGame.ShooterGameMode/ResourceNoReplenishRadiusPlayers"] = ("No-Replenish Radius (Players)", "Distance around players where resources do not respawn.", "lower = closer respawn"),
        ["/Script/ShooterGame.ShooterGameMode/ResourceNoReplenishRadiusStructures"] = ("No-Replenish Radius (Structures)", "Distance around structures where resources do not respawn.", "lower = closer respawn"),
        ["/Script/ShooterGame.ShooterGameMode/KillXPMultiplier"] = ("Kill XP Multiplier", "XP multiplier awarded for defeating creatures.", "higher = more XP"),
        ["/Script/ShooterGame.ShooterGameMode/HarvestXPMultiplier"] = ("Harvest XP Multiplier", "XP multiplier awarded for harvesting resources.", "higher = more XP"),
        ["/Script/ShooterGame.ShooterGameMode/CraftXPMultiplier"] = ("Craft XP Multiplier", "XP multiplier awarded for crafting items.", "higher = more XP"),
        ["/Script/ShooterGame.ShooterGameMode/bAutoUnlockAllEngrams"] = ("Auto-Unlock All Engrams", "Automatically unlocks all engrams upon leveling up.", ""),

        // Palworld
        ["ServerName"] = ("Server Name", "Display name shown in the server browser.", ""),
        ["ServerDescription"] = ("Server Description", "Description shown in the server browser.", ""),
        ["ServerPlayerMaxNum"] = ("Max Players", "Maximum number of concurrent players.", ""),
        ["PublicPort"] = ("Public Port", "Public UDP game port for player connections.", ""),
        ["ServerPassword"] = ("Server Password", "Optional join password for private servers.", ""),
        ["AdminPassword"] = ("Admin Password", "Password for admin commands, RCON, and REST API.", ""),
        ["RCONEnabled"] = ("Enable RCON", "Enables Source RCON remote console access.", ""),
        ["RCONPort"] = ("RCON Port", "TCP port for Source RCON connections.", ""),
        ["RESTAPIEnabled"] = ("Enable REST API", "Enables the built-in Palworld HTTP REST API.", ""),
        ["RESTAPIPort"] = ("REST API Port", "TCP port for the Palworld REST API.", ""),
        ["Difficulty"] = ("Difficulty", "Overall gameplay difficulty preset.", ""),
        ["DayTimeSpeedRate"] = ("Day Time Speed Rate", "Speed multiplier for daytime progression.", "lower = longer days"),
        ["NightTimeSpeedRate"] = ("Night Time Speed Rate", "Speed multiplier for nighttime progression.", "higher = shorter nights"),
        ["ExpRate"] = ("XP Rate", "Experience gain multiplier.", "higher = faster leveling"),
        ["CollectionDropRate"] = ("Resource Drop Rate", "Multiplier for harvested item drops.", "higher = more loot"),
        ["PalCaptureRate"] = ("Pal Capture Rate", "Multiplier for catching Pals.", "higher = easier capture"),

        // 7 Days to Die
        ["BloodMoonEnemyCount"] = ("Blood Moon Zombies / Player", "Maximum simultaneous zombies spawned per player on Blood Moon.", ""),
        ["LootAbundance"] = ("Loot Abundance (%)", "Percentage multiplier for loot drops.", ""),
        ["XPMultiplier"] = ("XP Multiplier (%)", "Percentage multiplier for experience points.", ""),

        // Satisfactory
        ["/Script/FactoryGame.FGServerSubsystem/mAutoPause"] = ("Auto-Pause at 0 Players", "Automatically pauses simulation when no players are connected.", ""),
        ["/Script/FactoryGame.FGServerSubsystem/mAutoSaveOnDisconnect"] = ("Auto-Save on Disconnect", "Automatically saves when the last player disconnects.", ""),
        ["/Script/FactoryGame.FGServerSubsystem/mAutoSaveInterval"] = ("Auto-Save Interval (sec)", "Time interval between automatic saves in seconds.", ""),
        ["/Script/FactoryGame.FGServerSubsystem/mDisableSeasonalEvents"] = ("Disable Seasonal Events", "Disables FICSMAS and other seasonal events.", ""),
        ["/Script/OnlineSubsystemUtils.IpNetDriver/NetServerMaxTickRate"] = ("Server Tick Rate (Hz)", "Maximum dedicated server network tick rate.", "higher = smoother, more CPU"),
        ["/Script/Engine.Player/ConfiguredInternetSpeed"] = ("Internet Speed Cap (Bytes/s)", "Maximum network bandwidth per internet client.", ""),
        ["/Script/Engine.Player/ConfiguredLanSpeed"] = ("LAN Speed Cap (Bytes/s)", "Maximum network bandwidth per LAN client.", "")
    };

    public static void InvalidateCache() => Cache.Clear();

    public static string NormalizeLanguageCode(string? languageCode)
    {
        if (string.IsNullOrWhiteSpace(languageCode))
            return "en";

        return languageCode.Trim().StartsWith("de", StringComparison.OrdinalIgnoreCase) ? "de" : "en";
    }

    public static string LocalizeCategory(string? canonicalCategory, string? languageCode)
    {
        var key = string.IsNullOrWhiteSpace(canonicalCategory) ? AllCategoryKey : canonicalCategory.Trim();
        var lang = NormalizeLanguageCode(languageCode);

        return Cache.GetOrAdd((lang, "cat", key), _ =>
        {
            if (lang == "de")
                return string.Equals(key, AllCategoryKey, StringComparison.Ordinal) ? "Alle" : key;

            return CategoryEn.TryGetValue(key, out var en) ? en : key;
        });
    }

    public static LocalizedConfigFieldText LocalizeField(ConfigFieldSchema schema, string? languageCode)
    {
        var lang = NormalizeLanguageCode(languageCode);
        var categoryDisplay = LocalizeCategory(schema.Category, lang);

        if (lang == "de")
        {
            return new LocalizedConfigFieldText(
                schema.DisplayName,
                schema.Description,
                schema.DirectionHint ?? string.Empty,
                categoryDisplay);
        }

        var name = Cache.GetOrAdd((lang, "name", schema.Key), _ =>
            FieldEn.TryGetValue(schema.Key, out var entry) ? entry.Name : HumanizeKey(schema.Key));

        var desc = Cache.GetOrAdd((lang, "desc", schema.Key), _ =>
            FieldEn.TryGetValue(schema.Key, out var entry) ? entry.Desc : $"Configuration parameter '{schema.Key}'.");

        var hint = Cache.GetOrAdd((lang, "hint", schema.Key), _ =>
            FieldEn.TryGetValue(schema.Key, out var entry) ? entry.Hint : string.Empty);

        return new LocalizedConfigFieldText(name, desc, hint, categoryDisplay);
    }

    public static string FormatDefaultLabel(string? defaultValue, string? languageCode)
    {
        if (!string.IsNullOrEmpty(defaultValue))
            return defaultValue;

        return NormalizeLanguageCode(languageCode) == "de" ? "(leer)" : "(empty)";
    }

    private static string HumanizeKey(string rawKey)
    {
        var leaf = rawKey.Contains('/') ? rawKey[(rawKey.LastIndexOf('/') + 1)..] : rawKey;
        leaf = leaf.Replace('_', ' ').Replace('-', ' ').Replace('.', ' ');
        leaf = CamelCaseSplitRegex().Replace(leaf, "$1 $2").Trim();
        return string.IsNullOrWhiteSpace(leaf) ? rawKey : leaf;
    }

    [GeneratedRegex("([a-z0-9])([A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex CamelCaseSplitRegex();
}

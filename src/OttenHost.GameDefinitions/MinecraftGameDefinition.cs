using System.Text.RegularExpressions;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.GameDefinitions;

public sealed partial class MinecraftGameDefinition : IGameDefinition
{
    public string Id => "minecraft";
    public string DisplayName => "Minecraft (CurseForge / Java)";
    public string ShortName => "Minecraft";
    public int SteamAppId => 0;
    public bool UsesSteamCmd => false;
    public string AccentHex => "#22C55E";
    public string IconGlyph => "MC";
    public string Description => "CurseForge Modpacks (Forge, NeoForge, Fabric), Paper/Purpur & Vanilla mit Auto-Java (17/21/25), RCON und server.properties-Editor.";

    public string ServerExecutableRelativePath => "server.jar";
    public string? FallbackExecutableRelativePath => "fabric-server-launch.jar";
    public string ProcessName => "java";

    public string DefaultMap => "world";
    public IReadOnlyList<string> AvailableMaps => ["world", "world_nether", "world_the_end"];

    public int DefaultGamePort => 25565;
    public int DefaultQueryPort => 25565;
    public int DefaultRconPort => 25575;
    public int DefaultWebAdminPort => 0;
    public int DefaultRestApiPort => 0;
    public int DefaultMaxPlayers => 20;
    public int PortStep => 1;
    public bool ReservesPeerPort => false;

    public RemoteAdminProtocol PrimaryRemoteAdmin => RemoteAdminProtocol.SourceRcon;
    public RemoteAdminProtocol SecondaryRemoteAdmin => RemoteAdminProtocol.None;

    public bool SupportsMods => true;
    public bool SupportsCluster => false;
    public bool SupportsWebAdmin => false;
    public bool SupportsRestApi => false;
    public bool SupportsJavaRuntime => true;

    public GameCapabilities Capabilities { get; } = new()
    {
        SupportsSteamCmd = false,
        SupportsSteamStaging = false,
        SupportsRcon = true,
        SupportsHttpStatusApi = false,
        SupportsModLoaders = true,
        SupportsClusters = false,
        SupportsWorldSelection = true,
        RequiresExternalDatabaseOptional = false,
        DefaultConfigFileName = "server.properties",
        SupportedConfigFormat = ConfigFormatKind.Properties
    };

    public IReadOnlyList<ConfigFileDefinition> ConfigFiles =>
    [
        new ConfigFileDefinition
        {
            Key = "server.properties",
            DisplayName = "server.properties",
            RelativePath = "server.properties",
            Format = ConfigFormat.JavaProperties,
            SyntaxName = "INI"
        }
    ];

    public IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey)
    {
        if (!string.Equals(configKey, "server.properties", StringComparison.OrdinalIgnoreCase))
            return [];

        return
        [
            new() { Key = "motd", DisplayName = "Server-MOTD / Name", Category = "Allgemein", FieldType = ConfigFieldType.String, DefaultValue = "A Minecraft Server", Description = "Beschreibung in der Minecraft-Serverliste." },
            new() { Key = "level-name", DisplayName = "Welt-Ordner (level-name)", Category = "Allgemein", FieldType = ConfigFieldType.String, DefaultValue = "world", Description = "Ordnername der Welt auf der Festplatte." },
            new() { Key = "max-players", DisplayName = "Max. Spieler", Category = "Allgemein", FieldType = ConfigFieldType.Int, DefaultValue = "20", Min = 1, Max = 1000, Step = 1, Description = "Maximale gleichzeitige Spieleranzahl." },
            new() { Key = "gamemode", DisplayName = "Spielmodus", Category = "Welt & Regeln", FieldType = ConfigFieldType.Enum, DefaultValue = "survival", Options = ["survival", "creative", "adventure", "spectator"], Description = "Standard-Spielmodus für neue Spieler." },
            new() { Key = "difficulty", DisplayName = "Schwierigkeit", Category = "Welt & Regeln", FieldType = ConfigFieldType.Enum, DefaultValue = "normal", Options = ["peaceful", "easy", "normal", "hard"], Description = "Schwierigkeitsgrad der Welt." },
            new() { Key = "hardcore", DisplayName = "Hardcore", Category = "Welt & Regeln", FieldType = ConfigFieldType.Bool, DefaultValue = "false", Description = "Bei Tod wird man in den Zuschauer-Modus gesetzt." },
            new() { Key = "pvp", DisplayName = "PvP aktiv", Category = "Welt & Regeln", FieldType = ConfigFieldType.Bool, DefaultValue = "true", Description = "Erlaubt Schaden zwischen Spielern." },
            new() { Key = "allow-flight", DisplayName = "Fliegen erlauben (wichtig für Modpacks)", Category = "Welt & Regeln", FieldType = ConfigFieldType.Bool, DefaultValue = "true", Description = "Verhindert Anti-Flight-Kicks bei Modpack-Jetpacks/Mounts." },
            new() { Key = "level-seed", DisplayName = "Welt-Seed", Category = "Welt & Regeln", FieldType = ConfigFieldType.String, DefaultValue = "", Description = "Optionaler Seed für neue Welten." },
            new() { Key = "view-distance", DisplayName = "Sichtweite (Chunks)", Category = "Performance", FieldType = ConfigFieldType.Int, DefaultValue = "10", Min = 3, Max = 32, Step = 1, DirectionHint = "höher = mehr RAM/CPU", Description = "Maximale Sichtweite pro Spieler in Chunks." },
            new() { Key = "simulation-distance", DisplayName = "Simulations-Distanz (Chunks)", Category = "Performance", FieldType = ConfigFieldType.Int, DefaultValue = "8", Min = 3, Max = 32, Step = 1, DirectionHint = "höher = mehr Tick-Last", Description = "Umkreis aktiver Entities & Redstone." },
            new() { Key = "spawn-protection", DisplayName = "Spawn-Schutz (Blöcke)", Category = "Welt & Regeln", FieldType = ConfigFieldType.Int, DefaultValue = "0", Min = 0, Max = 256, Step = 1, Description = "Schutzradius am Spawn für Nicht-OPs (0 = aus)." },
            new() { Key = "max-tick-time", DisplayName = "Watchdog Max Tick Time (ms)", Category = "Performance", FieldType = ConfigFieldType.Int, DefaultValue = "60000", Min = -1, Max = 600000, Step = 1000, Description = "-1 deaktiviert Watchdog-Crashes bei schweren Modpacks." },
            new() { Key = "server-port", DisplayName = "Server-Port (TCP)", Category = "Netzwerk & RCON", FieldType = ConfigFieldType.Int, DefaultValue = "25565", Min = 1024, Max = 65535, Step = 1, Description = "Primärer Minecraft-TCP-Port." },
            new() { Key = "enable-query", DisplayName = "GameSpy Query aktivieren", Category = "Netzwerk & RCON", FieldType = ConfigFieldType.Bool, DefaultValue = "false", Description = "Aktiviert UDP-Status-Query." },
            new() { Key = "query.port", DisplayName = "Query-Port (UDP)", Category = "Netzwerk & RCON", FieldType = ConfigFieldType.Int, DefaultValue = "25565", Min = 1024, Max = 65535, Step = 1, Description = "UDP-Port für Server-Query." },
            new() { Key = "enable-rcon", DisplayName = "RCON aktivieren", Category = "Netzwerk & RCON", FieldType = ConfigFieldType.Bool, DefaultValue = "true", Description = "Ermöglicht Live-Befehle & sauberen Shutdown aus OttenHost." },
            new() { Key = "rcon.port", DisplayName = "RCON-Port", Category = "Netzwerk & RCON", FieldType = ConfigFieldType.Int, DefaultValue = "25575", Min = 1024, Max = 65535, Step = 1, Description = "TCP-Port für RCON." },
            new() { Key = "rcon.password", DisplayName = "RCON-Passwort", Category = "Netzwerk & RCON", FieldType = ConfigFieldType.Password, DefaultValue = "", Description = "Passwort für RCON-Zugriff." },
            new() { Key = "online-mode", DisplayName = "Mojang Auth (online-mode)", Category = "Sicherheit", FieldType = ConfigFieldType.Bool, DefaultValue = "true", Description = "Prüft echte Minecraft-Accounts (Standard: true)." },
            new() { Key = "white-list", DisplayName = "Whitelist aktivieren", Category = "Sicherheit", FieldType = ConfigFieldType.Bool, DefaultValue = "false", Description = "Nur gewhitelistete Spieler dürfen beitreten." },
            new() { Key = "enforce-whitelist", DisplayName = "Whitelist sofort erzwingen", Category = "Sicherheit", FieldType = ConfigFieldType.Bool, DefaultValue = "false", Description = "Kickt entfernte Spieler sofort beim Reload." }
        ];
    }

    public IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings() =>
    [
        new("server.properties", "motd", ProfileMirroredField.Name),
        new("server.properties", "level-name", ProfileMirroredField.MapName, IsCriticalOnRunning: true),
        new("server.properties", "max-players", ProfileMirroredField.MaxPlayers, IsCriticalOnRunning: true),
        new("server.properties", "server-port", ProfileMirroredField.GamePort, IsCriticalOnRunning: true),
        new("server.properties", "query.port", ProfileMirroredField.QueryPort, IsCriticalOnRunning: true),
        new("server.properties", "enable-rcon", ProfileMirroredField.RconEnabled, IsCriticalOnRunning: true),
        new("server.properties", "rcon.port", ProfileMirroredField.RconPort, IsCriticalOnRunning: true),
        new("server.properties", "rcon.password", ProfileMirroredField.AdminPassword, OmitWhenEmpty: true, IsCriticalOnRunning: true)
    ];

    public IReadOnlyList<string> GetSaveDirectories(ServerProfile profile)
    {
        var worldName = string.IsNullOrWhiteSpace(profile.MapName) ? DefaultMap : profile.MapName.Trim();
        var worldDir = Path.Combine(profile.InstallDirectory, worldName);
        if (Directory.Exists(worldDir))
            return [worldDir];

        var fallbackWorld = Path.Combine(profile.InstallDirectory, "world");
        return Directory.Exists(fallbackWorld) ? [fallbackWorld] : [worldDir];
    }

    public IReadOnlyList<string> GetLogFilePaths(ServerProfile profile)
        => [Path.Combine(profile.InstallDirectory, "logs", "latest.log")];

    public string BuildLaunchArguments(ServerProfile profile)
        => BuildLaunchArguments(profile, effectiveJavaMajorOverride: null);

    public string BuildLaunchArguments(ServerProfile profile, int? effectiveJavaMajorOverride)
    {
        var minRam = Math.Clamp(profile.MinRamMb > 0 ? profile.MinRamMb : 2048, 512, 131072);
        var maxRam = Math.Max(minRam, Math.Clamp(profile.MaxRamMb > 0 ? profile.MaxRamMb : 6144, 512, 131072));

        var args = new List<string>
        {
            $"-Xms{minRam}M",
            $"-Xmx{maxRam}M"
        };

        var userJvmArgsPath = Path.Combine(profile.InstallDirectory, "user_jvm_args.txt");
        var userJvmArgs = MinecraftLoaderInspector.ReadExtraJvmArgs(userJvmArgsPath);

        var effectiveJavaMajor = effectiveJavaMajorOverride is > 0
            ? effectiveJavaMajorOverride.Value
            : profile.JavaMajorVersion > 0
                ? profile.JavaMajorVersion
                : MinecraftJvmPresets.RequiresJava25(profile.JvmPreset)
                    ? 25
                    : MinecraftLoaderInspector.RecommendJavaMajorVersion(
                        profile.MinecraftVersion,
                        profile.MinecraftLoader,
                        string.Join(' ', userJvmArgs),
                        profile.Name);

        var presetFlags = MinecraftJvmPresets.GetFlags(profile.JvmPreset, maxRam, effectiveJavaMajor);
        if (presetFlags.Count > 0)
            args.AddRange(MinecraftJvmPresets.FilterNonConflictingFlags(presetFlags, userJvmArgs));

        args.AddRange(userJvmArgs);

        var inspection = MinecraftLoaderInspector.InspectDirectory(profile.InstallDirectory);
        if (string.Equals(inspection.LaunchMode, "ArgsFile", StringComparison.OrdinalIgnoreCase))
        {
            var target = inspection.LaunchTarget.Contains(' ')
                ? $"\"@{inspection.LaunchTarget}\""
                : $"@{inspection.LaunchTarget}";
            args.Add(target);
        }
        else
        {
            var jar = string.IsNullOrWhiteSpace(inspection.LaunchTarget) ? "server.jar" : inspection.LaunchTarget;
            args.Add($"-jar \"{jar}\"");
        }

        args.Add("nogui");

        if (!string.IsNullOrWhiteSpace(profile.ExtraLaunchArgs))
            args.Add(profile.ExtraLaunchArgs.Trim());

        return string.Join(" ", args);
    }

    public IReadOnlyList<FirewallPortRule> GetFirewallPortRules(ServerProfile profile)
    {
        var rules = new List<FirewallPortRule>();
        if (profile.GamePort > 0)
            rules.Add(new FirewallPortRule(profile.GamePort, "TCP", "Minecraft Server (TCP)"));
        if (profile.QueryPort > 0)
            rules.Add(new FirewallPortRule(profile.QueryPort, "UDP", "Minecraft Query (UDP)"));
        if (profile.RconEnabled && profile.RconPort > 0)
            rules.Add(new FirewallPortRule(profile.RconPort, "TCP", "Minecraft RCON (TCP)"));
        return rules;
    }

    public IReadOnlyList<QuickCommandDefinition> GetQuickCommands() =>
    [
        new QuickCommandDefinition { Label = "save-all", CommandTemplate = "save-all", Description = "Speichert alle Chunks und Spielerdaten." },
        new QuickCommandDefinition { Label = "say", CommandTemplate = "say {arg}", Description = "Sendet eine Server-Nachricht im Chat.", RequiresArgument = true, ArgumentPrompt = "Nachricht:" },
        new QuickCommandDefinition { Label = "list", CommandTemplate = "list", Description = "Zeigt aktuell verbundene Spieler an." },
        new QuickCommandDefinition { Label = "whitelist add", CommandTemplate = "whitelist add {arg}", Description = "Fügt Spieler zur Whitelist hinzu.", RequiresArgument = true, ArgumentPrompt = "Spielername:" },
        new QuickCommandDefinition { Label = "kick", CommandTemplate = "kick {arg}", Description = "Kickt einen Spieler.", RequiresArgument = true, ArgumentPrompt = "Spielername:", IsDestructive = true },
        new QuickCommandDefinition { Label = "ban", CommandTemplate = "ban {arg}", Description = "Bannt einen Spieler dauerhaft.", RequiresArgument = true, ArgumentPrompt = "Spielername:", IsDestructive = true },
        new QuickCommandDefinition { Label = "stop", CommandTemplate = "stop", Description = "Fährt den Minecraft-Server sauber herunter.", IsDestructive = true }
    ];

    public IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage) =>
    [
        $"say {warningMessage}",
        "save-all",
        "stop"
    ];

    public string? GetSaveWorldCommand() => "save-all";
    public string? GetPlayerListCommand() => "list";

    [GeneratedRegex(@"(?:\x1B\[[0-9;]*[A-Za-z]|§.)")]
    private static partial Regex FormattingCodesRegex();

    [GeneratedRegex(@"There are\s+(\d+)\s+of a max(?:\s+of)?\s+\d+(?:\s+players?\s+online)?", RegexOptions.IgnoreCase)]
    private static partial Regex MinecraftPlayerCountRegex();

    [GeneratedRegex(@"Online\s+players?\s*\(\s*(\d+)\s*/\s*\d+\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex OnlinePlayersParenRegex();

    [GeneratedRegex(@"Players?\s+online\s*:\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PlayersOnlineColonRegex();

    [GeneratedRegex(@"\b(\d+)\s*/\s*\d+\s+players?(?:\s+online)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex RatioPlayersOnlineRegex();

    [GeneratedRegex(@"\bOnline\s*:\s*(\d+)(?:\s*/\s*\d+)?", RegexOptions.IgnoreCase)]
    private static partial Regex OnlineColonRegex();

    public int? TryParsePlayerCount(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;

        var cleaned = FormattingCodesRegex().Replace(response, string.Empty);

        var m = MinecraftPlayerCountRegex().Match(cleaned);
        if (m.Success && int.TryParse(m.Groups[1].Value, out var count))
            return count;

        m = OnlinePlayersParenRegex().Match(cleaned);
        if (m.Success && int.TryParse(m.Groups[1].Value, out count))
            return count;

        m = PlayersOnlineColonRegex().Match(cleaned);
        if (m.Success && int.TryParse(m.Groups[1].Value, out count))
            return count;

        m = RatioPlayersOnlineRegex().Match(cleaned);
        if (m.Success && int.TryParse(m.Groups[1].Value, out count))
            return count;

        m = OnlineColonRegex().Match(cleaned);
        if (m.Success && int.TryParse(m.Groups[1].Value, out count))
            return count;

        return null;
    }
}

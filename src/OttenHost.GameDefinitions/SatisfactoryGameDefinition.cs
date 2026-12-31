using System.Text.RegularExpressions;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.GameDefinitions;

public sealed partial class SatisfactoryGameDefinition : IGameDefinition
{
    public string Id => "satisfactory";
    public string DisplayName => "Satisfactory Dedicated Server";
    public string ShortName => "Satisfactory";
    public int SteamAppId => 1690800;
    public int SteamClientAppId => 526870;
    public string AccentHex => "#F97316";
    public string IconGlyph => "SF";
    public string Description => "Satisfactory 1.0+ Dedicated Server (SteamCMD Release & Experimental) mit Game.ini/Engine.ini, Port 7777 UDP+TCP & 8888 TCP sowie HTTPS-API.";

    public string ServerExecutableRelativePath => "FactoryServer.exe";
    public string? FallbackExecutableRelativePath => Path.Combine("Engine", "Binaries", "Win64", "FactoryServer-Win64-Shipping-Cmd.exe");
    public string ProcessName => "FactoryServer-Win64-Shipping-Cmd";

    public string DefaultMap => "Persistent_Level";
    public IReadOnlyList<string> AvailableMaps => ["Persistent_Level"];

    public int DefaultGamePort => 7777;
    public int DefaultQueryPort => 0;
    public int DefaultRconPort => 0;
    public int DefaultWebAdminPort => 0;
    public int DefaultRestApiPort => 0;
    public int DefaultReliablePort => 8888;
    public int DefaultMaxPlayers => 4;
    public int PortStep => 2;
    public bool ReservesPeerPort => false;

    public RemoteAdminProtocol PrimaryRemoteAdmin => RemoteAdminProtocol.SatisfactoryHttpsApi;
    public RemoteAdminProtocol SecondaryRemoteAdmin => RemoteAdminProtocol.None;

    public bool SupportsMods => false;
    public bool SupportsCluster => false;
    public bool SupportsWebAdmin => false;
    public bool SupportsRestApi => false;
    public bool SupportsBetaBranch => true;
    public bool SupportsSatisfactoryApi => true;

    public GameCapabilities Capabilities { get; } = new()
    {
        SupportsSteamCmd = true,
        SupportsSteamStaging = true,
        SupportsRcon = false,
        SupportsHttpStatusApi = true,
        SupportsModLoaders = false,
        SupportsClusters = false,
        SupportsWorldSelection = false,
        RequiresExternalDatabaseOptional = false,
        DefaultConfigFileName = "Game.ini",
        SupportedConfigFormat = ConfigFormatKind.Ini
    };

    public IReadOnlyList<ConfigFileDefinition> ConfigFiles =>
    [
        new ConfigFileDefinition
        {
            Key = "Game.ini",
            DisplayName = "Game.ini",
            RelativePath = Path.Combine("FactoryGame", "Saved", "Config", "WindowsServer", "Game.ini"),
            Format = ConfigFormat.Ini,
            SyntaxName = "INI"
        },
        new ConfigFileDefinition
        {
            Key = "Engine.ini",
            DisplayName = "Engine.ini",
            RelativePath = Path.Combine("FactoryGame", "Saved", "Config", "WindowsServer", "Engine.ini"),
            Format = ConfigFormat.Ini,
            SyntaxName = "INI"
        }
    ];

    public IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey)
    {
        if (string.Equals(configKey, "Game.ini", StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                new() { Key = "/Script/Engine.GameSession/MaxPlayers", Section = "/Script/Engine.GameSession", DisplayName = "Max. Spieler", Category = "Allgemein", FieldType = ConfigFieldType.Int, DefaultValue = "4", Min = 1, Max = 64, Step = 1, Description = "Maximale gleichzeitige Spieler (Standard: 4; für größere Runden erhöhbar)." },
                new() { Key = "/Script/FactoryGame.FGServerSubsystem/mAutoPause", Section = "/Script/FactoryGame.FGServerSubsystem", DisplayName = "Auto-Pause bei 0 Spielern", Category = "Serververhalten", FieldType = ConfigFieldType.Bool, DefaultValue = "True", Description = "Pausiert die Simulation automatisch, wenn kein Spieler verbunden ist." },
                new() { Key = "/Script/FactoryGame.FGServerSubsystem/mAutoSaveOnDisconnect", Section = "/Script/FactoryGame.FGServerSubsystem", DisplayName = "Auto-Save beim Trennen", Category = "Serververhalten", FieldType = ConfigFieldType.Bool, DefaultValue = "True", Description = "Speichert beim Verlassen des letzten Spielers automatisch." },
                new() { Key = "/Script/FactoryGame.FGServerSubsystem/mAutoSaveInterval", Section = "/Script/FactoryGame.FGServerSubsystem", DisplayName = "Auto-Save-Intervall (Sekunden)", Category = "Serververhalten", FieldType = ConfigFieldType.Int, DefaultValue = "300", Min = 30, Max = 3600, Step = 30, Description = "Zeitspanne zwischen automatischen Spielständen in Sekunden." },
                new() { Key = "/Script/FactoryGame.FGServerSubsystem/mDisableSeasonalEvents", Section = "/Script/FactoryGame.FGServerSubsystem", DisplayName = "Saisonale Events deaktivieren", Category = "Serververhalten", FieldType = ConfigFieldType.Bool, DefaultValue = "False", Description = "Deaktiviert FICSMAS & andere saisonale Events." }
            ];
        }

        if (string.Equals(configKey, "Engine.ini", StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                new() { Key = "/Script/OnlineSubsystemUtils.IpNetDriver/NetServerMaxTickRate", Section = "/Script/OnlineSubsystemUtils.IpNetDriver", DisplayName = "Server Tick-Rate (Hz)", Category = "Netzwerk & Performance", FieldType = ConfigFieldType.Int, DefaultValue = "30", Min = 15, Max = 120, Step = 5, DirectionHint = "höher = flüssiger, mehr CPU", Description = "Maximale Netzwerk-Tick-Rate des Dedicated Servers." },
                new() { Key = "/Script/Engine.Player/ConfiguredInternetSpeed", Section = "/Script/Engine.Player", DisplayName = "ConfiguredInternetSpeed (Bytes/s)", Category = "Netzwerk & Performance", FieldType = ConfigFieldType.Int, DefaultValue = "104857600", Min = 100000, Max = 104857600, Step = 100000, Description = "Maximale Netzwerkbandbreite pro Spieler (für große Fabriken hoch ansetzen)." },
                new() { Key = "/Script/Engine.Player/ConfiguredLanSpeed", Section = "/Script/Engine.Player", DisplayName = "ConfiguredLanSpeed (Bytes/s)", Category = "Netzwerk & Performance", FieldType = ConfigFieldType.Int, DefaultValue = "104857600", Min = 100000, Max = 104857600, Step = 100000, Description = "Netzwerkbandbreite im LAN." }
            ];
        }

        return [];
    }

    public IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings() =>
    [
        new("Game.ini", "/Script/Engine.GameSession/MaxPlayers", ProfileMirroredField.MaxPlayers, IsCriticalOnRunning: true)
    ];

    public IReadOnlyList<string> GetSaveDirectories(ServerProfile profile)
    {
        var localSaves = Path.Combine(profile.InstallDirectory, "FactoryGame", "Saved", "SaveGames", "server");
        if (Directory.Exists(localSaves))
            return [localSaves];

        var appDataSaves = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FactoryGame", "Saved", "SaveGames", "server");
        return Directory.Exists(appDataSaves) ? [appDataSaves] : [localSaves];
    }

    public IReadOnlyList<string> GetLogFilePaths(ServerProfile profile)
        => [Path.Combine(profile.InstallDirectory, "FactoryGame", "Saved", "Logs", "FactoryGame.log")];

    public string BuildLaunchArguments(ServerProfile profile)
    {
        var gamePort = profile.GamePort > 0 ? profile.GamePort : DefaultGamePort;
        var reliablePort = profile.ReliablePort > 0 ? profile.ReliablePort : DefaultReliablePort;

        var args = new List<string>
        {
            "-log",
            "-unattended",
            $"-Port={gamePort}",
            $"-ReliablePort={reliablePort}"
        };

        if (profile.ExternalReliablePort > 0)
            args.Add($"-ExternalReliablePort={profile.ExternalReliablePort}");

        if (!string.IsNullOrWhiteSpace(profile.ExtraLaunchArgs))
            args.Add(profile.ExtraLaunchArgs.Trim());

        return string.Join(" ", args);
    }

    public IReadOnlyList<FirewallPortRule> GetFirewallPortRules(ServerProfile profile)
    {
        var rules = new List<FirewallPortRule>();
        var gamePort = profile.GamePort > 0 ? profile.GamePort : DefaultGamePort;
        var reliablePort = profile.ReliablePort > 0 ? profile.ReliablePort : DefaultReliablePort;

        rules.Add(new FirewallPortRule(gamePort, "UDP", "Game / Query (UDP)"));
        rules.Add(new FirewallPortRule(gamePort, "TCP", "HTTPS-API / Game (TCP)"));
        if (reliablePort > 0)
            rules.Add(new FirewallPortRule(reliablePort, "TCP", "Reliable Messaging (TCP)"));

        return rules;
    }

    public IReadOnlyList<QuickCommandDefinition> GetQuickCommands() =>
    [
        new QuickCommandDefinition { Label = "QueryServerState", CommandTemplate = "QueryServerState", Description = "Fragt Status & Spielerzahl über HTTPS-API ab." },
        new QuickCommandDefinition { Label = "SaveGame", CommandTemplate = "SaveGame OttenHostSave", Description = "Speichert das aktuelle Factory-Savegame über HTTPS-API." },
        new QuickCommandDefinition { Label = "HealthCheck", CommandTemplate = "HealthCheck", Description = "Prüft Erreichbarkeit der Satisfactory HTTPS-API." },
        new QuickCommandDefinition { Label = "Shutdown", CommandTemplate = "Shutdown", Description = "Fährt den Satisfactory-Server sauber herunter.", IsDestructive = true }
    ];

    public IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage) =>
    [
        "SaveGame OttenHostAutoSave",
        "Shutdown"
    ];

    public string? GetSaveWorldCommand() => "SaveGame OttenHostAutoSave";
    public string? GetPlayerListCommand() => "QueryServerState";

    [GeneratedRegex(@"numConnectedPlayers[""']?\s*[:=]\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex SatisfactoryPlayerCountRegex();

    public int? TryParsePlayerCount(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;

        var m = SatisfactoryPlayerCountRegex().Match(response);
        if (m.Success && int.TryParse(m.Groups[1].Value, out var count))
            return count;

        return null;
    }
}

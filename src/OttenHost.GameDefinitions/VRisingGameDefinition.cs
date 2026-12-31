using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.GameDefinitions;

public sealed class VRisingGameDefinition : IGameDefinition
{
    public string Id => "vrising";
    public string DisplayName => "V Rising Dedicated Server";
    public string ShortName => "V Rising";
    public int SteamAppId => 1829350;
    public int SteamClientAppId => 1604030;
    public string AccentHex => "#DC2626";
    public string IconGlyph => "VR";
    public string Description => "V Rising Dedicated Server (App-ID 1829350) mit ServerHostSettings.json, Source-RCON und PersistentData-Saves.";

    public string ServerExecutableRelativePath => "VRisingServer.exe";
    public string? FallbackExecutableRelativePath => null;
    public string ProcessName => "VRisingServer";

    public string DefaultMap => "world1";
    public IReadOnlyList<string> AvailableMaps { get; } = ["world1"];

    public int DefaultGamePort => 9876;
    public int DefaultQueryPort => 9877;
    public int DefaultRconPort => 25575;
    public int DefaultWebAdminPort => 0;
    public int DefaultRestApiPort => 0;
    public int DefaultMaxPlayers => 40;
    public int PortStep => 2;
    public bool ReservesPeerPort => false;

    public RemoteAdminProtocol PrimaryRemoteAdmin => RemoteAdminProtocol.SourceRcon;
    public RemoteAdminProtocol SecondaryRemoteAdmin => RemoteAdminProtocol.None;

    public bool SupportsMods => false;
    public bool SupportsCluster => false;
    public bool SupportsWebAdmin => false;
    public bool SupportsRestApi => false;

    public GameCapabilities Capabilities { get; } = new()
    {
        SupportsSteamCmd = true,
        SupportsSteamStaging = true,
        SupportsRcon = true,
        SupportsHttpStatusApi = false,
        SupportsModLoaders = false,
        SupportsClusters = false,
        SupportsWorldSelection = false,
        RequiresExternalDatabaseOptional = false,
        DefaultConfigFileName = "ServerHostSettings.json",
        SupportedConfigFormat = ConfigFormatKind.Json
    };

    public IReadOnlyList<ConfigFileDefinition> ConfigFiles { get; } =
    [
        new ConfigFileDefinition
        {
            Key = "ServerHostSettings",
            DisplayName = "ServerHostSettings.json",
            RelativePath = @"save-data\Settings\ServerHostSettings.json",
            Format = ConfigFormat.Json,
            SyntaxName = "JSON",
            FallbackTemplateRelativePath = @"VRisingServer_Data\StreamingAssets\Settings\ServerHostSettings.json"
        }
    ];

    public IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey)
    {
        if (!string.Equals(configKey, "ServerHostSettings", StringComparison.OrdinalIgnoreCase))
            return [];

        return HostSettingsSchema;
    }

    public IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings() =>
    [
        new("ServerHostSettings", "Name", ProfileMirroredField.Name),
        new("ServerHostSettings", "Port", ProfileMirroredField.GamePort, IsCriticalOnRunning: true),
        new("ServerHostSettings", "QueryPort", ProfileMirroredField.QueryPort, IsCriticalOnRunning: true),
        new("ServerHostSettings", "MaxConnectedUsers", ProfileMirroredField.MaxPlayers, IsCriticalOnRunning: true),
        new("ServerHostSettings", "SaveName", ProfileMirroredField.MapName, IsCriticalOnRunning: true),
        new("ServerHostSettings", "Password", ProfileMirroredField.ServerPassword, OmitWhenEmpty: true),
        new("ServerHostSettings", "Rcon.Enabled", ProfileMirroredField.RconEnabled, IsCriticalOnRunning: true),
        new("ServerHostSettings", "Rcon.Port", ProfileMirroredField.RconPort, IsCriticalOnRunning: true),
        new("ServerHostSettings", "Rcon.Password", ProfileMirroredField.AdminPassword, OmitWhenEmpty: true, IsCriticalOnRunning: true)
    ];

    public IReadOnlyList<string> GetSaveDirectories(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.CustomSaveDirectory))
            return [profile.CustomSaveDirectory];

        return [Path.Combine(profile.InstallDirectory, "save-data", "Saves")];
    }

    public IReadOnlyList<string> GetLogFilePaths(ServerProfile profile)
        => [Path.Combine(profile.InstallDirectory, "logs", "VRisingServer.log")];

    public string BuildLaunchArguments(ServerProfile profile)
    {
        var persistentData = Path.Combine(profile.InstallDirectory, "save-data");
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "OttenHost V Rising Server" : profile.Name.Trim();
        var saveName = string.IsNullOrWhiteSpace(profile.MapName) ? DefaultMap : profile.MapName.Trim();
        var logPath = GetLogFilePaths(profile)[0];

        var args = new List<string>
        {
            $"-persistentDataPath \"{persistentData}\"",
            $"-serverName \"{name}\"",
            $"-saveName \"{saveName}\"",
            $"-logFile \"{logPath}\""
        };

        if (!string.IsNullOrWhiteSpace(profile.ExtraLaunchArgs))
            args.Add(profile.ExtraLaunchArgs.Trim());

        return string.Join(" ", args);
    }

    public IReadOnlyList<QuickCommandDefinition> GetQuickCommands() =>
    [
        new QuickCommandDefinition { Label = "save", CommandTemplate = "save", Description = "Speichert die aktuelle Welt sofort." },
        new QuickCommandDefinition { Label = "announce", CommandTemplate = "announce {arg}", Description = "Sendet eine Server-Ankündigung.", RequiresArgument = true, ArgumentPrompt = "Nachricht:" },
        new QuickCommandDefinition { Label = "listusers", CommandTemplate = "listusers", Description = "Zeigt verbundene Spieler an." },
        new QuickCommandDefinition { Label = "kick", CommandTemplate = "kick {arg}", Description = "Kickt einen Spieler.", RequiresArgument = true, ArgumentPrompt = "Spielername / SteamID:", IsDestructive = true },
        new QuickCommandDefinition { Label = "shutdown", CommandTemplate = "shutdown", Description = "Fährt den Server sauber herunter.", IsDestructive = true }
    ];

    public IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage) =>
    [
        $"announce {warningMessage}",
        "save",
        "shutdown"
    ];

    public string? GetSaveWorldCommand() => "save";

    public string? GetPlayerListCommand() => "listusers";

    public int? TryParsePlayerCount(string response) => null;

    private static readonly IReadOnlyList<ConfigFieldSchema> HostSettingsSchema =
    [
        new() { Key = "Name", DisplayName = "Server-Name", Category = "Allgemein", Description = "Name des Servers in der Serverliste.", FieldType = ConfigFieldType.String, DefaultValue = "OttenHost V Rising Server" },
        new() { Key = "Description", DisplayName = "Beschreibung", Category = "Allgemein", Description = "Kurze Serverbeschreibung.", FieldType = ConfigFieldType.String, DefaultValue = "Hosted with OttenHost" },
        new() { Key = "SaveName", DisplayName = "Savegame-Name", Category = "Allgemein", Description = "Ordnername des Spielstands.", FieldType = ConfigFieldType.String, DefaultValue = "world1" },
        new() { Key = "MaxConnectedUsers", DisplayName = "Max. Spieler", Category = "Allgemein", Description = "Maximale gleichzeitige Spieler.", FieldType = ConfigFieldType.Int, DefaultValue = "40", Min = 1, Max = 100, Step = 1 },
        new() { Key = "MaxConnectedAdmins", DisplayName = "Max. Admins", Category = "Allgemein", Description = "Maximale gleichzeitige Admin-Verbindungen.", FieldType = ConfigFieldType.Int, DefaultValue = "4", Min = 1, Max = 20, Step = 1 },
        new() { Key = "Port", DisplayName = "Game-Port (UDP)", Category = "Netzwerk & RCON", Description = "UDP-Spielport.", FieldType = ConfigFieldType.Int, DefaultValue = "9876", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "QueryPort", DisplayName = "Query-Port (UDP)", Category = "Netzwerk & RCON", Description = "UDP-Query-Port.", FieldType = ConfigFieldType.Int, DefaultValue = "9877", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "ListOnSteam", DisplayName = "Auf Steam listen", Category = "Netzwerk & RCON", Description = "Zeigt den Server in der Steam-Serverliste.", FieldType = ConfigFieldType.Bool, DefaultValue = "true" },
        new() { Key = "ListOnEOS", DisplayName = "Auf EOS listen", Category = "Netzwerk & RCON", Description = "Zeigt den Server in der Epic Online Services Liste.", FieldType = ConfigFieldType.Bool, DefaultValue = "true" },
        new() { Key = "Password", DisplayName = "Server-Passwort", Category = "Sicherheit", Description = "Beitrittspasswort (leer = offen).", FieldType = ConfigFieldType.Password, DefaultValue = "" },
        new() { Key = "Rcon.Enabled", DisplayName = "RCON aktivieren", Category = "Netzwerk & RCON", Description = "Aktiviert Source RCON.", FieldType = ConfigFieldType.Bool, DefaultValue = "true" },
        new() { Key = "Rcon.Port", DisplayName = "RCON-Port (TCP)", Category = "Netzwerk & RCON", Description = "TCP-Port für RCON.", FieldType = ConfigFieldType.Int, DefaultValue = "25575", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "Rcon.Password", DisplayName = "RCON-Passwort", Category = "Sicherheit", Description = "Passwort für RCON-Zugriff.", FieldType = ConfigFieldType.Password, DefaultValue = "" }
    ];
}

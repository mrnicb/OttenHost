using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.GameDefinitions;

public sealed class EnshroudedGameDefinition : IGameDefinition
{
    public string Id => "enshrouded";
    public string DisplayName => "Enshrouded Dedicated Server";
    public string ShortName => "Enshrouded";
    public int SteamAppId => 2278520;
    public int SteamClientAppId => 1203620;
    public string AccentHex => "#EA580C";
    public string IconGlyph => "EN";
    public string Description => "Enshrouded Dedicated Server (App-ID 2278520) mit enshrouded_server.json und lokaler Savegame-Sicherung.";

    public string ServerExecutableRelativePath => "enshrouded_server.exe";
    public string? FallbackExecutableRelativePath => null;
    public string ProcessName => "enshrouded_server";

    public string DefaultMap => "Embervale";
    public IReadOnlyList<string> AvailableMaps { get; } = ["Embervale"];

    public int DefaultGamePort => 15636;
    public int DefaultQueryPort => 15637;
    public int DefaultRconPort => 0;
    public int DefaultWebAdminPort => 0;
    public int DefaultRestApiPort => 0;
    public int DefaultMaxPlayers => 16;
    public int PortStep => 2;
    public bool ReservesPeerPort => false;

    public RemoteAdminProtocol PrimaryRemoteAdmin => RemoteAdminProtocol.None;
    public RemoteAdminProtocol SecondaryRemoteAdmin => RemoteAdminProtocol.None;

    public bool SupportsMods => false;
    public bool SupportsCluster => false;
    public bool SupportsWebAdmin => false;
    public bool SupportsRestApi => false;

    public GameCapabilities Capabilities { get; } = new()
    {
        SupportsSteamCmd = true,
        SupportsSteamStaging = true,
        SupportsRcon = false,
        SupportsHttpStatusApi = false,
        SupportsModLoaders = false,
        SupportsClusters = false,
        SupportsWorldSelection = false,
        RequiresExternalDatabaseOptional = false,
        DefaultConfigFileName = "enshrouded_server.json",
        SupportedConfigFormat = ConfigFormatKind.Json
    };

    public IReadOnlyList<ConfigFileDefinition> ConfigFiles { get; } =
    [
        new ConfigFileDefinition
        {
            Key = "enshrouded_server.json",
            DisplayName = "enshrouded_server.json",
            RelativePath = "enshrouded_server.json",
            Format = ConfigFormat.Json,
            SyntaxName = "JSON"
        }
    ];

    public IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey)
    {
        if (!string.Equals(configKey, "enshrouded_server.json", StringComparison.OrdinalIgnoreCase))
            return [];

        return EnshroudedSchema;
    }

    public IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings() =>
    [
        new("enshrouded_server.json", "name", ProfileMirroredField.Name),
        new("enshrouded_server.json", "gamePort", ProfileMirroredField.GamePort, IsCriticalOnRunning: true),
        new("enshrouded_server.json", "queryPort", ProfileMirroredField.QueryPort, IsCriticalOnRunning: true),
        new("enshrouded_server.json", "slotCount", ProfileMirroredField.MaxPlayers, IsCriticalOnRunning: true)
    ];

    public IReadOnlyList<string> GetSaveDirectories(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.CustomSaveDirectory))
            return [profile.CustomSaveDirectory];

        return [Path.Combine(profile.InstallDirectory, "savegame")];
    }

    public IReadOnlyList<string> GetLogFilePaths(ServerProfile profile)
        => [Path.Combine(profile.InstallDirectory, "logs", "enshrouded_server.log")];

    public string BuildLaunchArguments(ServerProfile profile)
        => string.IsNullOrWhiteSpace(profile.ExtraLaunchArgs) ? string.Empty : profile.ExtraLaunchArgs.Trim();

    public IReadOnlyList<QuickCommandDefinition> GetQuickCommands() => [];

    public IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage) => [];

    public string? GetSaveWorldCommand() => null;

    public string? GetPlayerListCommand() => null;

    public int? TryParsePlayerCount(string response) => null;

    private static readonly IReadOnlyList<ConfigFieldSchema> EnshroudedSchema =
    [
        new() { Key = "name", DisplayName = "Server-Name", Category = "Allgemein", Description = "Name des Servers im Serverbrowser.", FieldType = ConfigFieldType.String, DefaultValue = "OttenHost Enshrouded Server" },
        new() { Key = "slotCount", DisplayName = "Max. Spieler", Category = "Allgemein", Description = "Maximale gleichzeitige Spieler (1-16).", FieldType = ConfigFieldType.Int, DefaultValue = "16", Min = 1, Max = 16, Step = 1 },
        new() { Key = "ip", DisplayName = "Bind-Adresse (IP)", Category = "Netzwerk", Description = "Netzwerk-Bind-Adresse (Standard: 0.0.0.0).", FieldType = ConfigFieldType.String, DefaultValue = "0.0.0.0" },
        new() { Key = "gamePort", DisplayName = "Game-Port (UDP)", Category = "Netzwerk", Description = "Primärer UDP-Spielport.", FieldType = ConfigFieldType.Int, DefaultValue = "15636", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "queryPort", DisplayName = "Query-Port (UDP)", Category = "Netzwerk", Description = "UDP-Query-Port.", FieldType = ConfigFieldType.Int, DefaultValue = "15637", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "saveDirectory", DisplayName = "Savegame-Ordner", Category = "Pfade", Description = "Pfad zum Savegame-Verzeichnis.", FieldType = ConfigFieldType.String, DefaultValue = "./savegame" },
        new() { Key = "logDirectory", DisplayName = "Log-Ordner", Category = "Pfade", Description = "Pfad zum Log-Verzeichnis.", FieldType = ConfigFieldType.String, DefaultValue = "./logs" },
        new() { Key = "enableVoiceChat", DisplayName = "Voice-Chat aktiv", Category = "Kommunikation", Description = "Aktiviert integrierten Sprachchat.", FieldType = ConfigFieldType.Bool, DefaultValue = "false" },
        new() { Key = "enableTextChat", DisplayName = "Text-Chat aktiv", Category = "Kommunikation", Description = "Aktiviert integrierten Textchat.", FieldType = ConfigFieldType.Bool, DefaultValue = "false" }
    ];
}

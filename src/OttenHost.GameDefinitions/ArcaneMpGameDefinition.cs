using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.GameDefinitions;

public sealed class ArcaneMpGameDefinition : IGameDefinition
{
    public string Id => "arcanemp";
    public string DisplayName => "ArcaneMP";
    public string ShortName => "ArcaneMP";
    public int SteamAppId => 0;
    public int SteamClientAppId => 0;
    public bool UsesSteamCmd => false;
    public string AccentHex => "#8B5CF6";
    public string IconGlyph => "AM";
    public string Description => "ArcaneMP Dedicated Server mit server.json, HTTP-Status-API, CurseForge-Mod-IDs und optionaler MySQL-Datenbank.";

    public string ServerExecutableRelativePath => "ArcaneMPServer.exe";
    public string? FallbackExecutableRelativePath => null;
    public string ProcessName => "ArcaneMPServer";

    public string DefaultMap => string.Empty;
    public IReadOnlyList<string> AvailableMaps { get; } = [];

    public int DefaultGamePort => 27015;
    public int DefaultQueryPort => 0;
    public int DefaultRconPort => 0;
    public int DefaultWebAdminPort => 0;
    public int DefaultRestApiPort => 0;
    public int DefaultHttpStatusPort => 27016;
    public int DefaultMaxPlayers => 128;
    public int PortStep => 2;
    public bool ReservesPeerPort => false;

    public RemoteAdminProtocol PrimaryRemoteAdmin => RemoteAdminProtocol.None;
    public RemoteAdminProtocol SecondaryRemoteAdmin => RemoteAdminProtocol.None;

    public bool SupportsMods => true;
    public bool SupportsCluster => false;
    public bool SupportsWebAdmin => false;
    public bool SupportsRestApi => false;

    public GameCapabilities Capabilities { get; } = new()
    {
        SupportsSteamCmd = false,
        SupportsSteamStaging = false,
        SupportsRcon = false,
        SupportsHttpStatusApi = true,
        SupportsModLoaders = false,
        SupportsClusters = false,
        SupportsWorldSelection = false,
        RequiresExternalDatabaseOptional = true,
        DefaultConfigFileName = "server.json",
        SupportedConfigFormat = ConfigFormatKind.Json
    };

    public IReadOnlyList<ConfigFileDefinition> ConfigFiles { get; } =
    [
        new ConfigFileDefinition
        {
            Key = "server.json",
            DisplayName = "server.json",
            RelativePath = "server.json",
            Format = ConfigFormat.Json,
            SyntaxName = "JSON"
        }
    ];

    public IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey)
    {
        if (!string.Equals(configKey, "server.json", StringComparison.OrdinalIgnoreCase))
            return [];

        return ServerJsonSchema;
    }

    public IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings() =>
    [
        new("server.json", "name", ProfileMirroredField.Name),
        new("server.json", "port", ProfileMirroredField.GamePort, IsCriticalOnRunning: true),
        new("server.json", "maxplayers", ProfileMirroredField.MaxPlayers, IsCriticalOnRunning: true),
        new("server.json", "password", ProfileMirroredField.ServerPassword, OmitWhenEmpty: true),
        new("server.json", "server-token", ProfileMirroredField.ServerToken, OmitWhenEmpty: true, IsCriticalOnRunning: true),
        new("server.json", "mod.curseforge.mods", ProfileMirroredField.Mods, OmitWhenEmpty: true, IsCriticalOnRunning: true)
    ];

    public IReadOnlyList<string> GetSaveDirectories(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.CustomSaveDirectory))
            return [profile.CustomSaveDirectory];

        return
        [
            Path.Combine(profile.InstallDirectory, "data"),
            Path.Combine(profile.InstallDirectory, "resources")
        ];
    }

    public IReadOnlyList<string> GetLogFilePaths(ServerProfile profile)
        => [Path.Combine(profile.InstallDirectory, "logs")];

    public string BuildLaunchArguments(ServerProfile profile)
        => string.IsNullOrWhiteSpace(profile.ExtraLaunchArgs) ? string.Empty : profile.ExtraLaunchArgs.Trim();

    public IReadOnlyList<FirewallPortRule> GetFirewallPortRules(ServerProfile profile)
    {
        var rules = new List<FirewallPortRule>();
        var gamePort = profile.GamePort > 0 ? profile.GamePort : DefaultGamePort;
        if (gamePort > 0)
        {
            rules.Add(new FirewallPortRule(gamePort, "UDP", "ArcaneMP Game (UDP)"));
            rules.Add(new FirewallPortRule(gamePort, "TCP", "ArcaneMP Game (TCP)"));
        }

        var httpStatusPort = profile.HttpStatusPort > 0 ? profile.HttpStatusPort : DefaultHttpStatusPort;
        if (httpStatusPort > 0)
            rules.Add(new FirewallPortRule(httpStatusPort, "TCP", "ArcaneMP HTTP Status API (TCP)"));

        return rules;
    }

    public IReadOnlyList<QuickCommandDefinition> GetQuickCommands() => [];

    public IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage) => [];

    public string? GetSaveWorldCommand() => null;

    public string? GetPlayerListCommand() => null;

    public int? TryParsePlayerCount(string response) => null;

    private static readonly IReadOnlyList<ConfigFieldSchema> ServerJsonSchema =
    [
        new() { Key = "name", DisplayName = "Server-Name", Category = "Allgemein", Description = "Öffentlicher Name des ArcaneMP-Servers.", FieldType = ConfigFieldType.String, DefaultValue = "OttenHost ArcaneMP Server" },
        new() { Key = "maxplayers", DisplayName = "Max. Spieler", Category = "Allgemein", Description = "Maximale gleichzeitige Spieleranzahl.", FieldType = ConfigFieldType.Int, DefaultValue = "128", Min = 1, Max = 1024, Step = 1 },
        new() { Key = "host", DisplayName = "Bind-Adresse (Host)", Category = "Netzwerk", Description = "IP-Adresse, auf der der Server lauscht (Standard: 0.0.0.0).", FieldType = ConfigFieldType.String, DefaultValue = "0.0.0.0" },
        new() { Key = "port", DisplayName = "Server-Port", Category = "Netzwerk", Description = "Primärer Game-Port (UDP/TCP).", FieldType = ConfigFieldType.Int, DefaultValue = "27015", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "password", DisplayName = "Server-Passwort", Category = "Sicherheit", Description = "Optionales Beitrittspasswort (leer = offen).", FieldType = ConfigFieldType.Password, DefaultValue = "" },
        new() { Key = "server-token", DisplayName = "Server-Token", Category = "Sicherheit", Description = "Geheimer ArcaneMP Server-Token (wird geschützt gespeichert).", FieldType = ConfigFieldType.Password, DefaultValue = "" },
        new() { Key = "mod.curseforge.mods", DisplayName = "CurseForge Mod-IDs", Category = "Mods", Description = "Kommagetrennte numerische CurseForge-Projekt-IDs.", FieldType = ConfigFieldType.String, DefaultValue = "" }
    ];
}

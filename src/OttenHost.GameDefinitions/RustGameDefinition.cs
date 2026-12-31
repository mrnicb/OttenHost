using System.Text.RegularExpressions;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.GameDefinitions;

public sealed partial class RustGameDefinition : IGameDefinition
{
    public string Id => "rust";
    public string DisplayName => "Rust Dedicated Server";
    public string ShortName => "Rust";
    public int SteamAppId => 258550;
    public int SteamClientAppId => 252490;
    public string AccentHex => "#B91C1C";
    public string IconGlyph => "RU";
    public string Description => "Rust Dedicated Server (App-ID 258550) mit server.cfg, RCON und prozeduraler Weltgenerierung.";

    public string ServerExecutableRelativePath => "RustDedicated.exe";
    public string? FallbackExecutableRelativePath => null;
    public string ProcessName => "RustDedicated";

    public string DefaultMap => "Procedural Map";
    public IReadOnlyList<string> AvailableMaps { get; } =
    [
        "Procedural Map",
        "Barren",
        "HapisIsland",
        "SavasIsland"
    ];

    public int DefaultGamePort => 28015;
    public int DefaultQueryPort => 28016;
    public int DefaultRconPort => 28017;
    public int DefaultWebAdminPort => 0;
    public int DefaultRestApiPort => 0;
    public int DefaultMaxPlayers => 100;
    public int PortStep => 3;
    public bool ReservesPeerPort => false;

    public RemoteAdminProtocol PrimaryRemoteAdmin => RemoteAdminProtocol.SourceRcon;
    public RemoteAdminProtocol SecondaryRemoteAdmin => RemoteAdminProtocol.None;

    public bool SupportsMods => true;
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
        SupportsWorldSelection = true,
        RequiresExternalDatabaseOptional = false,
        DefaultConfigFileName = "server.cfg",
        SupportedConfigFormat = ConfigFormatKind.Ini
    };

    public IReadOnlyList<ConfigFileDefinition> ConfigFiles { get; } =
    [
        new ConfigFileDefinition
        {
            Key = "server.cfg",
            DisplayName = "server.cfg",
            RelativePath = @"server\ottenhost\cfg\server.cfg",
            Format = ConfigFormat.Ini,
            SyntaxName = "INI"
        }
    ];

    public IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey)
    {
        if (!string.Equals(configKey, "server.cfg", StringComparison.OrdinalIgnoreCase))
            return [];

        return ServerCfgSchema;
    }

    public IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings() =>
    [
        new("server.cfg", "server.hostname", ProfileMirroredField.Name),
        new("server.cfg", "server.maxplayers", ProfileMirroredField.MaxPlayers, IsCriticalOnRunning: true),
        new("server.cfg", "rcon.port", ProfileMirroredField.RconPort, IsCriticalOnRunning: true),
        new("server.cfg", "rcon.password", ProfileMirroredField.AdminPassword, OmitWhenEmpty: true, IsCriticalOnRunning: true)
    ];

    public IReadOnlyList<string> GetSaveDirectories(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.CustomSaveDirectory))
            return [profile.CustomSaveDirectory];

        return [Path.Combine(profile.InstallDirectory, "server", "ottenhost")];
    }

    public IReadOnlyList<string> GetLogFilePaths(ServerProfile profile)
        => [Path.Combine(profile.InstallDirectory, "server", "ottenhost", "output_log.txt")];

    public string BuildLaunchArguments(ServerProfile profile)
    {
        var gamePort = profile.GamePort > 0 ? profile.GamePort : DefaultGamePort;
        var queryPort = profile.QueryPort > 0 ? profile.QueryPort : DefaultQueryPort;
        var maxPlayers = Math.Max(1, profile.MaxPlayers > 0 ? profile.MaxPlayers : DefaultMaxPlayers);
        var map = string.IsNullOrWhiteSpace(profile.MapName) ? DefaultMap : profile.MapName.Trim();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "OttenHost Rust Server" : profile.Name.Trim();

        var args = new List<string>
        {
            "-batchmode",
            "-nographics",
            "+server.identity \"ottenhost\"",
            $"+server.port {gamePort}",
            $"+server.queryport {queryPort}",
            $"+server.level \"{map}\"",
            $"+server.maxplayers {maxPlayers}",
            $"+server.hostname \"{name}\""
        };

        if (profile.RconEnabled && profile.RconPort > 0)
        {
            args.Add($"+rcon.port {profile.RconPort}");
            args.Add("+rcon.web 1");
            if (!string.IsNullOrWhiteSpace(profile.AdminPassword))
                args.Add($"+rcon.password \"{profile.AdminPassword}\"");
        }

        if (!string.IsNullOrWhiteSpace(profile.ExtraLaunchArgs))
            args.Add(profile.ExtraLaunchArgs.Trim());

        return string.Join(" ", args);
    }

    public IReadOnlyList<QuickCommandDefinition> GetQuickCommands() =>
    [
        new QuickCommandDefinition { Label = "server.save", CommandTemplate = "server.save", Description = "Speichert die aktuelle Welt sofort." },
        new QuickCommandDefinition { Label = "say", CommandTemplate = "say \"{arg}\"", Description = "Sendet eine Server-Nachricht im Chat.", RequiresArgument = true, ArgumentPrompt = "Nachricht:" },
        new QuickCommandDefinition { Label = "status", CommandTemplate = "status", Description = "Zeigt Status und verbundene Spieler an." },
        new QuickCommandDefinition { Label = "kick", CommandTemplate = "kick \"{arg}\"", Description = "Kickt einen Spieler per Name oder SteamID.", RequiresArgument = true, ArgumentPrompt = "Spielername / SteamID:", IsDestructive = true },
        new QuickCommandDefinition { Label = "quit", CommandTemplate = "quit", Description = "Speichert und beendet den Server sauber.", IsDestructive = true }
    ];

    public IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage) =>
    [
        $"say \"{warningMessage}\"",
        "server.save",
        "quit"
    ];

    public string? GetSaveWorldCommand() => "server.save";

    public string? GetPlayerListCommand() => "status";

    [GeneratedRegex(@"players\s*:\s*(\d+)\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex RustPlayerCountRegex();

    public int? TryParsePlayerCount(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;

        var m = RustPlayerCountRegex().Match(response);
        return m.Success && int.TryParse(m.Groups[1].Value, out var count) ? count : null;
    }

    private static readonly IReadOnlyList<ConfigFieldSchema> ServerCfgSchema =
    [
        new() { Key = "server.hostname", DisplayName = "Server-Name", Category = "Allgemein", Description = "Öffentlicher Name im Rust-Serverbrowser.", FieldType = ConfigFieldType.String, DefaultValue = "OttenHost Rust Server" },
        new() { Key = "server.description", DisplayName = "Beschreibung", Category = "Allgemein", Description = "Beschreibung des Servers.", FieldType = ConfigFieldType.String, DefaultValue = "Hosted with OttenHost" },
        new() { Key = "server.maxplayers", DisplayName = "Max. Spieler", Category = "Allgemein", Description = "Maximale gleichzeitige Spielerzahl.", FieldType = ConfigFieldType.Int, DefaultValue = "100", Min = 1, Max = 500, Step = 1 },
        new() { Key = "server.worldsize", DisplayName = "Weltgröße", Category = "Welt & Regeln", Description = "Kartengröße für prozedurale Karten (1000-6000).", FieldType = ConfigFieldType.Int, DefaultValue = "3500", Min = 1000, Max = 6000, Step = 250 },
        new() { Key = "server.seed", DisplayName = "Welt-Seed", Category = "Welt & Regeln", Description = "Numerischer Seed für die Weltgenerierung.", FieldType = ConfigFieldType.Int, DefaultValue = "1337", Min = 1, Max = 2147483647, Step = 1 },
        new() { Key = "server.saveinterval", DisplayName = "Auto-Save-Intervall (Sek.)", Category = "Welt & Regeln", Description = "Abstand zwischen automatischen Spielständen in Sekunden.", FieldType = ConfigFieldType.Int, DefaultValue = "600", Min = 60, Max = 3600, Step = 60 },
        new() { Key = "server.pve", DisplayName = "PvE-Modus", Category = "Welt & Regeln", Description = "Aktiviert PvE-Regeln.", FieldType = ConfigFieldType.Bool, DefaultValue = "false" },
        new() { Key = "rcon.port", DisplayName = "RCON-Port (TCP)", Category = "Netzwerk & RCON", Description = "TCP-Port für RCON.", FieldType = ConfigFieldType.Int, DefaultValue = "28017", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "rcon.password", DisplayName = "RCON-Passwort", Category = "Sicherheit", Description = "Passwort für RCON-Zugriff.", FieldType = ConfigFieldType.Password, DefaultValue = "" },
        new() { Key = "rcon.web", DisplayName = "WebRCON (1=An, 0=Aus)", Category = "Netzwerk & RCON", Description = "Aktiviert WebRCON-Protokoll.", FieldType = ConfigFieldType.Int, DefaultValue = "1", Min = 0, Max = 1, Step = 1 }
    ];
}

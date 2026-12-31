using System.Text.RegularExpressions;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.GameDefinitions;

public sealed partial class ProjectZomboidGameDefinition : IGameDefinition
{
    public string Id => "projectzomboid";
    public string DisplayName => "Project Zomboid Dedicated Server";
    public string ShortName => "Zomboid";
    public int SteamAppId => 380870;
    public int SteamClientAppId => 108600;
    public string AccentHex => "#84CC16";
    public string IconGlyph => "PZ";
    public string Description => "Project Zomboid Dedicated Server (App-ID 380870) mit servertest.ini, Source-RCON und Steam-Workshop-Mods.";

    public string ServerExecutableRelativePath => "StartServer64.bat";
    public string? FallbackExecutableRelativePath => "ProjectZomboid64.exe";
    public string ProcessName => "ProjectZomboid64";

    public string DefaultMap => "Muldraugh, KY";
    public IReadOnlyList<string> AvailableMaps { get; } = ["Muldraugh, KY"];

    public int DefaultGamePort => 16261;
    public int DefaultQueryPort => 16262;
    public int DefaultRconPort => 27015;
    public int DefaultWebAdminPort => 0;
    public int DefaultRestApiPort => 0;
    public int DefaultMaxPlayers => 32;
    public int PortStep => 2;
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
        SupportsWorldSelection = false,
        RequiresExternalDatabaseOptional = false,
        DefaultConfigFileName = "servertest.ini",
        SupportedConfigFormat = ConfigFormatKind.Ini
    };

    public IReadOnlyList<ConfigFileDefinition> ConfigFiles { get; } =
    [
        new ConfigFileDefinition
        {
            Key = "servertest",
            DisplayName = "servertest.ini",
            RelativePath = @"Server\servertest.ini",
            Format = ConfigFormat.Ini,
            SyntaxName = "INI"
        }
    ];

    public IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey)
    {
        if (!string.Equals(configKey, "servertest", StringComparison.OrdinalIgnoreCase))
            return [];

        return ServerIniSchema;
    }

    public IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings() =>
    [
        new("servertest", "PublicName", ProfileMirroredField.Name),
        new("servertest", "MaxPlayers", ProfileMirroredField.MaxPlayers, IsCriticalOnRunning: true),
        new("servertest", "DefaultPort", ProfileMirroredField.GamePort, IsCriticalOnRunning: true),
        new("servertest", "UDPPort", ProfileMirroredField.QueryPort, IsCriticalOnRunning: true),
        new("servertest", "Password", ProfileMirroredField.ServerPassword, OmitWhenEmpty: true),
        new("servertest", "RCONPort", ProfileMirroredField.RconPort, IsCriticalOnRunning: true),
        new("servertest", "RCONPassword", ProfileMirroredField.AdminPassword, OmitWhenEmpty: true, IsCriticalOnRunning: true),
        new("servertest", "Mods", ProfileMirroredField.Mods, OmitWhenEmpty: true, IsCriticalOnRunning: true)
    ];

    public IReadOnlyList<string> GetSaveDirectories(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.CustomSaveDirectory))
            return [profile.CustomSaveDirectory];

        return [Path.Combine(profile.InstallDirectory, "Saves")];
    }

    public IReadOnlyList<string> GetLogFilePaths(ServerProfile profile)
        => [Path.Combine(profile.InstallDirectory, "Logs", "server-console.txt")];

    public string BuildLaunchArguments(ServerProfile profile)
    {
        var args = new List<string>
        {
            "-servername servertest"
        };

        if (!string.IsNullOrWhiteSpace(profile.AdminPassword))
            args.Add($"-adminpassword \"{profile.AdminPassword}\"");

        if (!string.IsNullOrWhiteSpace(profile.ExtraLaunchArgs))
            args.Add(profile.ExtraLaunchArgs.Trim());

        return string.Join(" ", args);
    }

    public IReadOnlyList<QuickCommandDefinition> GetQuickCommands() =>
    [
        new QuickCommandDefinition { Label = "save", CommandTemplate = "save", Description = "Speichert die Welt sofort." },
        new QuickCommandDefinition { Label = "servermsg", CommandTemplate = "servermsg \"{arg}\"", Description = "Sendet eine Servernachricht an alle Spieler.", RequiresArgument = true, ArgumentPrompt = "Nachricht:" },
        new QuickCommandDefinition { Label = "players", CommandTemplate = "players", Description = "Zeigt aktuell verbundene Spieler an." },
        new QuickCommandDefinition { Label = "kickuser", CommandTemplate = "kickuser \"{arg}\"", Description = "Kickt einen Spieler.", RequiresArgument = true, ArgumentPrompt = "Spielername:", IsDestructive = true },
        new QuickCommandDefinition { Label = "quit", CommandTemplate = "quit", Description = "Speichert und beendet den Server sauber.", IsDestructive = true }
    ];

    public IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage) =>
    [
        $"servermsg \"{warningMessage}\"",
        "save",
        "quit"
    ];

    public string? GetSaveWorldCommand() => "save";

    public string? GetPlayerListCommand() => "players";

    [GeneratedRegex(@"Players connected\s*\((\d+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex ZomboidPlayerCountRegex();

    public int? TryParsePlayerCount(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;

        var m = ZomboidPlayerCountRegex().Match(response);
        return m.Success && int.TryParse(m.Groups[1].Value, out var count) ? count : null;
    }

    private static readonly IReadOnlyList<ConfigFieldSchema> ServerIniSchema =
    [
        new() { Key = "PublicName", DisplayName = "Server-Name", Category = "Allgemein", Description = "Öffentlicher Name im Serverbrowser.", FieldType = ConfigFieldType.String, DefaultValue = "OttenHost Zomboid Server" },
        new() { Key = "PublicDescription", DisplayName = "Beschreibung", Category = "Allgemein", Description = "Beschreibung im Serverbrowser.", FieldType = ConfigFieldType.String, DefaultValue = "Hosted with OttenHost" },
        new() { Key = "Public", DisplayName = "Öffentlich listen", Category = "Allgemein", Description = "Zeigt den Server in der öffentlichen Serverliste.", FieldType = ConfigFieldType.Bool, DefaultValue = "true" },
        new() { Key = "MaxPlayers", DisplayName = "Max. Spieler", Category = "Allgemein", Description = "Maximale gleichzeitige Spielerzahl.", FieldType = ConfigFieldType.Int, DefaultValue = "32", Min = 1, Max = 100, Step = 1 },
        new() { Key = "DefaultPort", DisplayName = "Game-Port (UDP)", Category = "Netzwerk & RCON", Description = "Primärer UDP-Spielport.", FieldType = ConfigFieldType.Int, DefaultValue = "16261", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "UDPPort", DisplayName = "Direct-Connect-Port (UDP)", Category = "Netzwerk & RCON", Description = "Sekundärer UDP-Port.", FieldType = ConfigFieldType.Int, DefaultValue = "16262", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "RCONPort", DisplayName = "RCON-Port (TCP)", Category = "Netzwerk & RCON", Description = "TCP-Port für RCON.", FieldType = ConfigFieldType.Int, DefaultValue = "27015", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "RCONPassword", DisplayName = "RCON-Passwort", Category = "Sicherheit", Description = "Passwort für RCON-Zugriff.", FieldType = ConfigFieldType.Password, DefaultValue = "" },
        new() { Key = "Password", DisplayName = "Server-Passwort", Category = "Sicherheit", Description = "Optionales Beitrittspasswort.", FieldType = ConfigFieldType.Password, DefaultValue = "" },
        new() { Key = "PVP", DisplayName = "PvP aktiv", Category = "Welt & Regeln", Description = "Erlaubt PvP-Schaden zwischen Spielern.", FieldType = ConfigFieldType.Bool, DefaultValue = "true" },
        new() { Key = "PauseEmpty", DisplayName = "Bei 0 Spielern pausieren", Category = "Welt & Regeln", Description = "Pausiert die Spielzeit, wenn niemand verbunden ist.", FieldType = ConfigFieldType.Bool, DefaultValue = "true" },
        new() { Key = "Mods", DisplayName = "Mod-IDs", Category = "Mods", Description = "Semikolon-getrennte Mod-IDs.", FieldType = ConfigFieldType.String, DefaultValue = "" },
        new() { Key = "WorkshopItems", DisplayName = "Steam Workshop-IDs", Category = "Mods", Description = "Semikolon-getrennte Workshop-Objekt-IDs.", FieldType = ConfigFieldType.String, DefaultValue = "" }
    ];
}

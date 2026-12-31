using System.Text.RegularExpressions;
using OttenHost.Core.Config;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.GameDefinitions;

public sealed partial class SevenDaysToDieGameDefinition : IGameDefinition
{
    public string Id => "7dtd";
    public string DisplayName => "7 Days to Die";
    public string ShortName => "7DTD";
    public int SteamAppId => 294420;
    public int SteamClientAppId => 251570;
    public string AccentHex => "#F97316";
    public string IconGlyph => "7";
    public string Description => "7 Days to Die Dedicated Server (App-ID 294420) mit XML-Konfigurationseditor, Telnet & Web-Admin.";

    public string ServerExecutableRelativePath => "7DaysToDieServer.exe";
    public string? FallbackExecutableRelativePath => null;
    public string ProcessName => "7DaysToDieServer";

    public string DefaultMap => "Navezgane";
    public IReadOnlyList<string> AvailableMaps { get; } =
    [
        "Navezgane",
        "RWG",
        "Pregen04k1",
        "Pregen06k1",
        "Pregen08k1",
        "Pregen10k1"
    ];

    public int DefaultGamePort => 26900;
    public int DefaultQueryPort => 26901;
    public int DefaultRconPort => 8081;
    public int DefaultWebAdminPort => 8080;
    public int DefaultRestApiPort => 0;
    public int DefaultMaxPlayers => 8;
    public int PortStep => 2;
    public bool ReservesPeerPort => false;

    public RemoteAdminProtocol PrimaryRemoteAdmin => RemoteAdminProtocol.Telnet;
    public RemoteAdminProtocol SecondaryRemoteAdmin => RemoteAdminProtocol.None;

    public bool SupportsMods => true;
    public bool SupportsCluster => false;
    public bool SupportsWebAdmin => true;
    public bool SupportsRestApi => false;

    public GameCapabilities Capabilities { get; } = new()
    {
        SupportsSteamCmd = true,
        SupportsSteamStaging = true,
        SupportsRcon = false,
        SupportsHttpStatusApi = false,
        SupportsModLoaders = false,
        SupportsClusters = false,
        SupportsWorldSelection = true,
        RequiresExternalDatabaseOptional = false,
        DefaultConfigFileName = "serverconfig.xml",
        SupportedConfigFormat = ConfigFormatKind.Xml
    };

    public IReadOnlyList<ConfigFileDefinition> ConfigFiles { get; } =
    [
        new ConfigFileDefinition
        {
            Key = "ServerConfig",
            DisplayName = "serverconfig.xml",
            RelativePath = "serverconfig.xml",
            Format = ConfigFormat.XmlServerConfig,
            SyntaxName = "XML"
        }
    ];

    public IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey) => ServerConfigSchema;

    public IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings() =>
    [
        new("ServerConfig", "ServerName", ProfileMirroredField.Name),
        new("ServerConfig", "ServerMaxPlayerCount", ProfileMirroredField.MaxPlayers, IsCriticalOnRunning: true),
        new("ServerConfig", "ServerPort", ProfileMirroredField.GamePort, IsCriticalOnRunning: true),
        new("ServerConfig", "TelnetEnabled", ProfileMirroredField.TelnetEnabled),
        new("ServerConfig", "TelnetPort", ProfileMirroredField.RconPort, IsCriticalOnRunning: true),
        new("ServerConfig", "TelnetPassword", ProfileMirroredField.AdminPassword, OmitWhenEmpty: true),
        new("ServerConfig", "ServerPassword", ProfileMirroredField.ServerPassword, OmitWhenEmpty: true),
        new("ServerConfig", "WebDashboardPort", ProfileMirroredField.WebAdminPort, IsCriticalOnRunning: true),
        new("ServerConfig", "GameWorld", ProfileMirroredField.MapName, IsCriticalOnRunning: true)
    ];

    public IReadOnlyList<string> GetSaveDirectories(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.CustomSaveDirectory))
            return [profile.CustomSaveDirectory];

        var configPath = Path.Combine(profile.InstallDirectory, "serverconfig.xml");
        if (File.Exists(configPath))
        {
            try
            {
                var values = new XmlServerConfigAdapter().Parse(File.ReadAllText(configPath));
                if (values.TryGetValue("SaveGameFolder", out var saveFolder) && !string.IsNullOrWhiteSpace(saveFolder))
                    return [saveFolder];
                if (values.TryGetValue("UserDataFolder", out var userData) && !string.IsNullOrWhiteSpace(userData))
                    return [Path.Combine(userData, "Saves")];
            }
            catch
            {
                // Fallback below
            }
        }

        var localSaves = Path.Combine(profile.InstallDirectory, "Saves");
        if (Directory.Exists(localSaves))
            return [localSaves];

        var appDataSaves = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "7DaysToDie", "Saves");
        return Directory.Exists(appDataSaves) ? [appDataSaves] : [localSaves];
    }

    public IReadOnlyList<string> GetLogFilePaths(ServerProfile profile)
        => [Path.Combine(profile.InstallDirectory, "7DaysToDieServer_Data", "output_log_ottenhost.txt")];

    public string BuildLaunchArguments(ServerProfile profile)
    {
        var logPath = GetLogFilePaths(profile)[0];
        var configPath = Path.Combine(profile.InstallDirectory, "serverconfig.xml");
        var args = new List<string>
        {
            $"-logfile \"{logPath}\"",
            "-quit",
            "-batchmode",
            "-nographics",
            $"-configfile=\"{configPath}\"",
            "-dedicated"
        };

        if (!string.IsNullOrWhiteSpace(profile.ExtraLaunchArgs))
            args.Add(profile.ExtraLaunchArgs.Trim());

        return string.Join(" ", args);
    }

    public IReadOnlyList<QuickCommandDefinition> GetQuickCommands() =>
    [
        new QuickCommandDefinition { Label = "saveworld", CommandTemplate = "saveworld", Description = "Speichert Welt- und Spielerdaten." },
        new QuickCommandDefinition { Label = "say", CommandTemplate = "say \"{arg}\"", Description = "Sendet eine Servernachricht an alle Spieler.", RequiresArgument = true, ArgumentPrompt = "Nachricht:" },
        new QuickCommandDefinition { Label = "lp (ListPlayers)", CommandTemplate = "lp", Description = "Listet aktive Spieler im Spiel auf." },
        new QuickCommandDefinition { Label = "kick", CommandTemplate = "kick {arg}", Description = "Kickt Spieler per Name/ID.", RequiresArgument = true, ArgumentPrompt = "Spielername / ID:", IsDestructive = true },
        new QuickCommandDefinition { Label = "ban add", CommandTemplate = "ban add {arg} 10 years", Description = "Bannt einen Spieler.", RequiresArgument = true, ArgumentPrompt = "Spielername / ID:", IsDestructive = true },
        new QuickCommandDefinition { Label = "shutdown", CommandTemplate = "shutdown", Description = "Fährt den Server sauber herunter.", IsDestructive = true }
    ];

    public IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage) =>
    [
        $"say \"{warningMessage}\"",
        "saveworld",
        "shutdown"
    ];

    public string? GetSaveWorldCommand() => "saveworld";

    public string? GetPlayerListCommand() => "lp";

    public IReadOnlyList<FirewallPortRule> GetFirewallPortRules(ServerProfile profile)
    {
        var rules = new List<FirewallPortRule>();
        if (profile.GamePort > 0)
        {
            rules.Add(new FirewallPortRule(profile.GamePort, "TCP", "Game-Port (TCP)"));
            rules.Add(new FirewallPortRule(profile.GamePort, "UDP", "Game-Port (UDP)"));
            if (profile.GamePort < 65535)
                rules.Add(new FirewallPortRule(profile.GamePort + 1, "UDP", "Game-Port +1"));
            if (profile.GamePort < 65534)
                rules.Add(new FirewallPortRule(profile.GamePort + 2, "UDP", "LiteNetLib / Query (+2)"));
        }

        if (profile.TelnetEnabled && profile.RconPort > 0)
            rules.Add(new FirewallPortRule(profile.RconPort, "TCP", "Telnet"));

        if (profile.WebAdminPort > 0)
            rules.Add(new FirewallPortRule(profile.WebAdminPort, "TCP", "Web-Admin"));

        return rules;
    }

    [GeneratedRegex(@"Total of\s+(\d+)\s+in the game", RegexOptions.IgnoreCase)]
    private static partial Regex SevenDaysPlayerCountRegex();

    public int? TryParsePlayerCount(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;

        var match = SevenDaysPlayerCountRegex().Match(response);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var count))
            return count;

        return null;
    }

    private static readonly IReadOnlyList<ConfigFieldSchema> ServerConfigSchema =
    [
        // Server-Identität
        new() { Key = "ServerName", DisplayName = "Server-Name", Category = "Server-Identität", Description = "Name im Serverbrowser.", FieldType = ConfigFieldType.String, DefaultValue = "OttenHost 7DTD Server" },
        new() { Key = "ServerDescription", DisplayName = "Beschreibung", Category = "Server-Identität", Description = "Kurze Serverbeschreibung.", FieldType = ConfigFieldType.String, DefaultValue = "Hosted with OttenHost" },
        new() { Key = "ServerPassword", DisplayName = "Server-Passwort", Category = "Server-Identität", Description = "Passwort zum Beitreten (leer = offen).", FieldType = ConfigFieldType.Password, DefaultValue = "" },
        new() { Key = "ServerVisibility", DisplayName = "Sichtbarkeit (0=Aus,1=Freunde,2=Öffentlich)", Category = "Server-Identität", Description = "0 = Privat, 1 = Freunde, 2 = Öffentlich.", FieldType = ConfigFieldType.Enum, DefaultValue = "2", Options = ["0", "1", "2"] },
        new() { Key = "ServerMaxPlayerCount", DisplayName = "Max. Spieler", Category = "Server-Identität", Description = "Maximale gleichzeitige Spieler.", FieldType = ConfigFieldType.Int, DefaultValue = "8", Min = 1, Max = 64 },

        // Netzwerk & Ports
        new() { Key = "ServerPort", DisplayName = "Game-Port", Category = "Netzwerk & Ports", Description = "Standard-Spielport (UDP/TCP).", FieldType = ConfigFieldType.Int, DefaultValue = "26900", Min = 1, Max = 65535 },
        new() { Key = "ServerDisabledNetworkProtocols", DisplayName = "Deaktivierte Protokolle", Category = "Netzwerk & Ports", Description = "z.B. SteamNetworking oder LiteNetLib.", FieldType = ConfigFieldType.String, DefaultValue = "SteamNetworking" },
        new() { Key = "EACEnabled", DisplayName = "Easy Anti-Cheat", Category = "Netzwerk & Ports", Description = "Aktiviert EAC.", FieldType = ConfigFieldType.Bool, DefaultValue = "true" },

        // Telnet & Web-Admin
        new() { Key = "TelnetEnabled", DisplayName = "Telnet aktivieren", Category = "Telnet & Web-Admin", Description = "Ermöglicht Fernsteuerung durch OttenHost.", FieldType = ConfigFieldType.Bool, DefaultValue = "true" },
        new() { Key = "TelnetPort", DisplayName = "Telnet-Port", Category = "Telnet & Web-Admin", Description = "TCP-Port für Telnet.", FieldType = ConfigFieldType.Int, DefaultValue = "8081", Min = 1, Max = 65535 },
        new() { Key = "TelnetPassword", DisplayName = "Telnet-Passwort", Category = "Telnet & Web-Admin", Description = "Passwort für Telnet-Zugriff.", FieldType = ConfigFieldType.Password, DefaultValue = "" },
        new() { Key = "WebDashboardEnabled", DisplayName = "Web-Admin Dashboard", Category = "Telnet & Web-Admin", Description = "Aktiviert das integrierte 7DTD Web-Dashboard.", FieldType = ConfigFieldType.Bool, DefaultValue = "true" },
        new() { Key = "WebDashboardPort", DisplayName = "Web-Admin Port", Category = "Telnet & Web-Admin", Description = "HTTP-Port für das Web-Dashboard.", FieldType = ConfigFieldType.Int, DefaultValue = "8080", Min = 1, Max = 65535 },

        // Welt & Spielmodus
        new() { Key = "GameWorld", DisplayName = "Spielwelt", Category = "Welt & Spielmodus", Description = "Navezgane, RWG oder Pregen-Welt.", FieldType = ConfigFieldType.Enum, DefaultValue = "Navezgane", Options = ["Navezgane", "RWG", "Pregen04k1", "Pregen06k1", "Pregen08k1", "Pregen10k1"] },
        new() { Key = "WorldGenSeed", DisplayName = "RWG Seed", Category = "Welt & Spielmodus", Description = "Seed für zufällige Weltgenerierung (RWG).", FieldType = ConfigFieldType.String, DefaultValue = "OttenHostSeed" },
        new() { Key = "WorldGenSize", DisplayName = "RWG Weltgröße", Category = "Welt & Spielmodus", Description = "Kartengröße in Metern (z.B. 6144, 8192, 10240).", FieldType = ConfigFieldType.Enum, DefaultValue = "6144", Options = ["4096", "6144", "8192", "10240"] },
        new() { Key = "GameName", DisplayName = "Savegame-Name", Category = "Welt & Spielmodus", Description = "Name des Spielstands.", FieldType = ConfigFieldType.String, DefaultValue = "MyGame" },
        new() { Key = "SaveGameFolder", DisplayName = "Savegame-Ordner (absolut)", Category = "Welt & Spielmodus", Description = "Optionaler benutzerdefinierter Speicherpfad.", FieldType = ConfigFieldType.String, DefaultValue = "" },

        // Schwierigkeit & Zombies
        new() { Key = "GameDifficulty", DisplayName = "Schwierigkeit (0-5)", Category = "Schwierigkeit & Zombies", Description = "0=Scavenger bis 5=Insane.", FieldType = ConfigFieldType.Enum, DefaultValue = "2", Options = ["0", "1", "2", "3", "4", "5"] },
        new() { Key = "DayNightLength", DisplayName = "Tageslänge (Minuten)", Category = "Schwierigkeit & Zombies", Description = "Echtzeitminuten pro In-Game-Tag.", FieldType = ConfigFieldType.Int, DefaultValue = "60", Min = 10, Max = 240 },
        new() { Key = "DayLightLength", DisplayName = "Tageslicht-Stunden", Category = "Schwierigkeit & Zombies", Description = "Stunden Tageslicht pro 24h In-Game.", FieldType = ConfigFieldType.Int, DefaultValue = "18", Min = 4, Max = 22 },
        new() { Key = "BloodMoonFrequency", DisplayName = "Blutmond-Intervall (Tage)", Category = "Schwierigkeit & Zombies", Description = "Alle wie viele Tage ein Blutmond erscheint (0=Aus).", FieldType = ConfigFieldType.Int, DefaultValue = "7", Min = 0, Max = 30 },
        new() { Key = "BloodMoonEnemyCount", DisplayName = "Blutmond-Zombies/Spieler", Category = "Schwierigkeit & Zombies", Description = "Gleichzeitige Zombies pro Spieler beim Blutmond.", FieldType = ConfigFieldType.Int, DefaultValue = "8", Min = 1, Max = 64 },
        new() { Key = "LootAbundance", DisplayName = "Loot-Menge (%)", Category = "Schwierigkeit & Zombies", Description = "Prozentuale Beutemenge.", FieldType = ConfigFieldType.Int, DefaultValue = "100", Min = 25, Max = 500 },
        new() { Key = "XPMultiplier", DisplayName = "XP-Multiplikator (%)", Category = "Schwierigkeit & Zombies", Description = "Prozentuale Erfahrungspunkte.", FieldType = ConfigFieldType.Int, DefaultValue = "100", Min = 25, Max = 500 }
    ];
}

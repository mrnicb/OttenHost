using System.Text.RegularExpressions;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.GameDefinitions;

public sealed partial class PalworldGameDefinition : IGameDefinition
{
    public string Id => "palworld";
    public string DisplayName => "Palworld Dedicated Server";
    public string ShortName => "Palworld";
    public int SteamAppId => 2394010;
    public int SteamClientAppId => 1623730;
    public string AccentHex => "#38BDF8";
    public string IconGlyph => "P";
    public string Description => "Palworld Dedicated Server (App-ID 2394010) mit OptionSettings-Formular, RCON & REST-API.";

    public string ServerExecutableRelativePath => @"Pal\Binaries\Win64\PalServer-Win64-Shipping-Cmd.exe";
    public string? FallbackExecutableRelativePath => "PalServer.exe";
    public string ProcessName => "PalServer-Win64-Shipping-Cmd";

    public string DefaultMap => "Pal";
    public IReadOnlyList<string> AvailableMaps { get; } = ["Pal"];

    public int DefaultGamePort => 8211;
    public int DefaultQueryPort => 27015;
    public int DefaultRconPort => 25575;
    public int DefaultWebAdminPort => 0;
    public int DefaultRestApiPort => 8212;
    public int DefaultMaxPlayers => 32;
    public int PortStep => 1;
    public bool ReservesPeerPort => false;

    public RemoteAdminProtocol PrimaryRemoteAdmin => RemoteAdminProtocol.PalworldRestApi;
    public RemoteAdminProtocol SecondaryRemoteAdmin => RemoteAdminProtocol.SourceRcon;

    public bool SupportsMods => false;
    public bool SupportsCluster => false;
    public bool SupportsWebAdmin => false;
    public bool SupportsRestApi => true;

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
        DefaultConfigFileName = "PalWorldSettings.ini",
        SupportedConfigFormat = ConfigFormatKind.Ini
    };

    public IReadOnlyList<ConfigFileDefinition> ConfigFiles { get; } =
    [
        new ConfigFileDefinition
        {
            Key = "PalWorldSettings",
            DisplayName = "PalWorldSettings.ini",
            RelativePath = @"Pal\Saved\Config\WindowsServer\PalWorldSettings.ini",
            Format = ConfigFormat.PalworldIni,
            SyntaxName = "INI",
            FallbackTemplateRelativePath = "DefaultPalWorldSettings.ini"
        }
    ];

    public IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey) => PalworldSchema;

    public IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings() =>
    [
        new("PalWorldSettings", "ServerName", ProfileMirroredField.Name),
        new("PalWorldSettings", "ServerPlayerMaxNum", ProfileMirroredField.MaxPlayers, IsCriticalOnRunning: true),
        new("PalWorldSettings", "PublicPort", ProfileMirroredField.GamePort, IsCriticalOnRunning: true),
        new("PalWorldSettings", "RCONEnabled", ProfileMirroredField.RconEnabled),
        new("PalWorldSettings", "RCONPort", ProfileMirroredField.RconPort, IsCriticalOnRunning: true),
        new("PalWorldSettings", "RESTAPIEnabled", ProfileMirroredField.RestApiEnabled),
        new("PalWorldSettings", "RESTAPIPort", ProfileMirroredField.RestApiPort, IsCriticalOnRunning: true),
        new("PalWorldSettings", "AdminPassword", ProfileMirroredField.AdminPassword, OmitWhenEmpty: true),
        new("PalWorldSettings", "ServerPassword", ProfileMirroredField.ServerPassword, OmitWhenEmpty: true)
    ];

    public IReadOnlyList<string> GetSaveDirectories(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.CustomSaveDirectory))
            return [profile.CustomSaveDirectory];

        return [Path.Combine(profile.InstallDirectory, "Pal", "Saved", "SaveGames")];
    }

    public IReadOnlyList<string> GetLogFilePaths(ServerProfile profile)
        => [Path.Combine(profile.InstallDirectory, "Pal", "Saved", "Logs", "Pal.log")];

    public string BuildLaunchArguments(ServerProfile profile)
    {
        var args = new List<string>
        {
            "Pal",
            $"-port={profile.GamePort}",
            $"-players={Math.Max(1, profile.MaxPlayers)}",
            "-useperfthreads",
            "-NoAsyncLoadingThread",
            "-UseMultithreadForDS"
        };

        if (!string.IsNullOrWhiteSpace(profile.ExtraLaunchArgs))
            args.Add(profile.ExtraLaunchArgs.Trim());

        return string.Join(" ", args);
    }

    public IReadOnlyList<QuickCommandDefinition> GetQuickCommands() =>
    [
        new QuickCommandDefinition { Label = "Save", CommandTemplate = "Save", Description = "Speichert die Welt sofort." },
        new QuickCommandDefinition { Label = "Broadcast", CommandTemplate = "Broadcast {arg}", Description = "Sendet eine Ankündigung an alle Spieler.", RequiresArgument = true, ArgumentPrompt = "Ankündigung:" },
        new QuickCommandDefinition { Label = "ShowPlayers", CommandTemplate = "ShowPlayers", Description = "Zeigt verbundene Spieler an." },
        new QuickCommandDefinition { Label = "KickPlayer", CommandTemplate = "KickPlayer {arg}", Description = "Kickt einen Spieler per SteamID/UID.", RequiresArgument = true, ArgumentPrompt = "SteamID / UID:", IsDestructive = true },
        new QuickCommandDefinition { Label = "BanPlayer", CommandTemplate = "BanPlayer {arg}", Description = "Bannt einen Spieler per SteamID/UID.", RequiresArgument = true, ArgumentPrompt = "SteamID / UID:", IsDestructive = true },
        new QuickCommandDefinition { Label = "Shutdown", CommandTemplate = "Shutdown 10 Server wird heruntergefahren", Description = "Fährt den Server in 10 Sekunden sauber herunter.", IsDestructive = true }
    ];

    public IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage) =>
    [
        $"Broadcast {warningMessage}",
        "Save",
        $"Shutdown 5 {warningMessage}"
    ];

    public string? GetSaveWorldCommand() => "Save";

    public string? GetPlayerListCommand() => "ShowPlayers";

    [GeneratedRegex(@"steam_\d+|^\w+,\s*\d+,", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex PalPlayerLineRegex();

    public int? TryParsePlayerCount(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;

        var lines = response
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => !l.StartsWith("name,", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (lines.Count == 0)
            return 0;

        var matched = lines.Count(l => l.Contains(',') || PalPlayerLineRegex().IsMatch(l));
        return matched;
    }

    private static readonly IReadOnlyList<ConfigFieldSchema> PalworldSchema =
    [
        // Allgemein
        new() { Key = "ServerName", DisplayName = "Server-Name", Category = "Allgemein", Description = "Öffentlicher Name des Palworld-Servers.", FieldType = ConfigFieldType.String, DefaultValue = "OttenHost Palworld Server" },
        new() { Key = "ServerDescription", DisplayName = "Server-Beschreibung", Category = "Allgemein", Description = "Beschreibung im Serverbrowser.", FieldType = ConfigFieldType.String, DefaultValue = "Hosted with OttenHost" },
        new() { Key = "ServerPlayerMaxNum", DisplayName = "Max. Spieler", Category = "Allgemein", Description = "Maximale Spieleranzahl auf dem Server.", FieldType = ConfigFieldType.Int, DefaultValue = "32", Min = 1, Max = 128, Step = 1, DirectionHint = "höher = mehr Plätze" },
        new() { Key = "PublicPort", DisplayName = "Public Port", Category = "Allgemein", Description = "UDP-Port des Servers.", FieldType = ConfigFieldType.Int, DefaultValue = "8211", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "ServerPassword", DisplayName = "Server-Passwort", Category = "Sicherheit & RCON", Description = "Passwort für Spieler (leer = offen).", FieldType = ConfigFieldType.Password, DefaultValue = "" },
        new() { Key = "AdminPassword", DisplayName = "Admin-Passwort", Category = "Sicherheit & RCON", Description = "Passwort für RCON, REST-API und Admin-Rechte.", FieldType = ConfigFieldType.Password, DefaultValue = "" },

        // Sicherheit & RCON
        new() { Key = "RCONEnabled", DisplayName = "RCON aktivieren", Category = "Sicherheit & RCON", Description = "Aktiviert Source RCON.", FieldType = ConfigFieldType.Bool, DefaultValue = "True" },
        new() { Key = "RCONPort", DisplayName = "RCON-Port", Category = "Sicherheit & RCON", Description = "TCP-Port für RCON.", FieldType = ConfigFieldType.Int, DefaultValue = "25575", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "RESTAPIEnabled", DisplayName = "REST-API aktivieren", Category = "Sicherheit & RCON", Description = "Aktiviert offizielle Palworld HTTP REST-API.", FieldType = ConfigFieldType.Bool, DefaultValue = "True" },
        new() { Key = "RESTAPIPort", DisplayName = "REST-API-Port", Category = "Sicherheit & RCON", Description = "HTTP-Port für REST-API.", FieldType = ConfigFieldType.Int, DefaultValue = "8212", Min = 1, Max = 65535, Step = 1 },

        // Raten & Multiplikatoren
        new() { Key = "Difficulty", DisplayName = "Schwierigkeitsgrad", Category = "Raten & Multiplikatoren", Description = "Basis-Schwierigkeitsvoreinstellung.", FieldType = ConfigFieldType.Enum, DefaultValue = "None", Options = ["None", "Casual", "Normal", "Hard"] },
        new() { Key = "DayTimeSpeedRate", DisplayName = "Tages-Geschwindigkeit", Category = "Raten & Multiplikatoren", Description = "Geschwindigkeit des Tagesablaufs.", FieldType = ConfigFieldType.Float, DefaultValue = "1.000000", Min = 0.1, Max = 5.0, Step = 0.1, DirectionHint = "höher = schneller" },
        new() { Key = "NightTimeSpeedRate", DisplayName = "Nacht-Geschwindigkeit", Category = "Raten & Multiplikatoren", Description = "Geschwindigkeit des Nachtablaufs.", FieldType = ConfigFieldType.Float, DefaultValue = "1.000000", Min = 0.1, Max = 5.0, Step = 0.1, DirectionHint = "höher = schneller" },
        new() { Key = "ExpRate", DisplayName = "XP-Multiplikator", Category = "Raten & Multiplikatoren", Description = "Multiplikator für erhaltene Erfahrungspunkte.", FieldType = ConfigFieldType.Float, DefaultValue = "1.000000", Min = 0.1, Max = 20.0, Step = 0.25, DirectionHint = "höher = schnelleres Leveln" },
        new() { Key = "CollectionDropRate", DisplayName = "Ressourcen-Drop-Rate", Category = "Raten & Multiplikatoren", Description = "Multiplikator für abgebaute Ressourcen.", FieldType = ConfigFieldType.Float, DefaultValue = "1.000000", Min = 0.1, Max = 10.0, Step = 0.25, DirectionHint = "höher = mehr Ertrag" },

        // Zucht / Spieler / Welt
        new() { Key = "PalCaptureRate", DisplayName = "Pal-Fangrate", Category = "Zucht / Spieler / Welt", Description = "Multiplikator für die Fangchance von Pals.", FieldType = ConfigFieldType.Float, DefaultValue = "1.000000", Min = 0.1, Max = 10.0, Step = 0.1, DirectionHint = "höher = leichter fangen" },
        new() { Key = "PalSpawnNumRate", DisplayName = "Pal-Spawn-Rate", Category = "Zucht / Spieler / Welt", Description = "Anzahl der in der Welt spawnenden Pals.", FieldType = ConfigFieldType.Float, DefaultValue = "1.000000", Min = 0.1, Max = 5.0, Step = 0.1, DirectionHint = "höher = mehr Pals" },
        new() { Key = "PalEggDefaultHatchingTime", DisplayName = "Ei-Brutzeit (Std)", Category = "Zucht / Spieler / Welt", Description = "Standard-Brutzeit für große Eier in Stunden.", FieldType = ConfigFieldType.Float, DefaultValue = "72.000000", Min = 0.0, Max = 120.0, Step = 1.0, DirectionHint = "niedriger = schneller" },
        new() { Key = "WorkSpeedRate", DisplayName = "Arbeitsgeschwindigkeit", Category = "Zucht / Spieler / Welt", Description = "Arbeitsgeschwindigkeit der Pals in der Basis.", FieldType = ConfigFieldType.Float, DefaultValue = "1.000000", Min = 0.1, Max = 10.0, Step = 0.25, DirectionHint = "höher = schneller" },
        new() { Key = "BaseCampMaxNum", DisplayName = "Max. Basislager", Category = "Zucht / Spieler / Welt", Description = "Maximale Basen insgesamt pro Welt.", FieldType = ConfigFieldType.Int, DefaultValue = "128", Min = 1, Max = 512, Step = 8 },
        new() { Key = "BaseCampWorkerMaxNum", DisplayName = "Max. Arbeits-Pals pro Basis", Category = "Zucht / Spieler / Welt", Description = "Anzahl Arbeiter pro Palbox.", FieldType = ConfigFieldType.Int, DefaultValue = "15", Min = 1, Max = 50, Step = 1 },
        new() { Key = "GuildPlayerMaxNum", DisplayName = "Max. Gildenmitglieder", Category = "Zucht / Spieler / Welt", Description = "Maximale Spieler je Gilde.", FieldType = ConfigFieldType.Int, DefaultValue = "20", Min = 1, Max = 100, Step = 1 },

        // PvP / PvE
        new() { Key = "bEnableInvaderEnemy", DisplayName = "Basis-Raids aktiv", Category = "PvP / PvE", Description = "Aktiviert Angriffe auf die Spielerbasis.", FieldType = ConfigFieldType.Bool, DefaultValue = "True" },
        new() { Key = "bEnablePlayerToPlayerDamage", DisplayName = "PvP-Schaden erlauben", Category = "PvP / PvE", Description = "Erlaubt Schaden zwischen Spielern.", FieldType = ConfigFieldType.Bool, DefaultValue = "False" },
        new() { Key = "DeathPenalty", DisplayName = "Todesstrafe", Category = "PvP / PvE", Description = "Legt fest, was beim Tod verloren geht.", FieldType = ConfigFieldType.Enum, DefaultValue = "All", Options = ["None", "Item", "ItemAndEquipment", "All"] }
    ];
}

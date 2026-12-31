using System.Text.RegularExpressions;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.GameDefinitions;

public sealed partial class ArkAscendedGameDefinition : IGameDefinition
{
    public string Id => "asa";
    public string DisplayName => "ARK: Survival Ascended";
    public string ShortName => "ASA";
    public int SteamAppId => 2430930;
    public int SteamClientAppId => 2399830;
    public string AccentHex => "#22C55E";
    public string IconGlyph => "A";
    public string Description => "ARK: Survival Ascended Dedicated Server (App-ID 2430930) mit Cluster-, Mod- und Source-RCON-Support.";

    public string ServerExecutableRelativePath => @"ShooterGame\Binaries\Win64\ArkAscendedServer.exe";
    public string? FallbackExecutableRelativePath => null;
    public string ProcessName => "ArkAscendedServer";

    public string DefaultMap => "TheIsland_WP";
    public IReadOnlyList<string> AvailableMaps { get; } =
    [
        "TheIsland_WP",
        "ScorchedEarth_WP",
        "TheCenter_WP",
        "Aberration_WP",
        "Extinction_WP",
        "Astraeos_WP",
        "Ragnarok_WP",
        "Valguero_WP",
        "LostColony_WP",
        "Genesis_WP",
        "Dragontopia_WP",
        "BobsMissions_WP"
    ];

    public int DefaultGamePort => 7777;
    public int DefaultQueryPort => 27015;
    public int DefaultRconPort => 27020;
    public int DefaultWebAdminPort => 0;
    public int DefaultRestApiPort => 0;
    public int DefaultMaxPlayers => 70;
    public int PortStep => 2;
    public bool ReservesPeerPort => true;

    public RemoteAdminProtocol PrimaryRemoteAdmin => RemoteAdminProtocol.SourceRcon;
    public RemoteAdminProtocol SecondaryRemoteAdmin => RemoteAdminProtocol.None;

    public bool SupportsMods => true;
    public bool SupportsCluster => true;
    public bool SupportsWebAdmin => false;
    public bool SupportsRestApi => false;

    public GameCapabilities Capabilities { get; } = new()
    {
        SupportsSteamCmd = true,
        SupportsSteamStaging = true,
        SupportsRcon = true,
        SupportsHttpStatusApi = false,
        SupportsModLoaders = false,
        SupportsClusters = true,
        SupportsWorldSelection = true,
        RequiresExternalDatabaseOptional = false,
        DefaultConfigFileName = "GameUserSettings.ini",
        SupportedConfigFormat = ConfigFormatKind.Ini
    };

    public IReadOnlyList<ConfigFileDefinition> ConfigFiles { get; } =
    [
        new ConfigFileDefinition
        {
            Key = "GameUserSettings",
            DisplayName = "GameUserSettings.ini",
            RelativePath = @"ShooterGame\Saved\Config\WindowsServer\GameUserSettings.ini",
            Format = ConfigFormat.Ini,
            SyntaxName = "INI"
        },
        new ConfigFileDefinition
        {
            Key = "GameIni",
            DisplayName = "Game.ini",
            RelativePath = @"ShooterGame\Saved\Config\WindowsServer\Game.ini",
            Format = ConfigFormat.Ini,
            SyntaxName = "INI"
        }
    ];

    public IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey)
    {
        if (string.Equals(configKey, "GameIni", StringComparison.OrdinalIgnoreCase))
            return GameIniSchema;

        return GameUserSettingsSchema;
    }

    public IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings() =>
    [
        new("GameUserSettings", "SessionSettings/SessionName", ProfileMirroredField.Name),
        new("GameUserSettings", "/Script/Engine.GameSession/MaxPlayers", ProfileMirroredField.MaxPlayers, IsCriticalOnRunning: true),
        new("GameUserSettings", "ServerSettings/Port", ProfileMirroredField.GamePort, IsCriticalOnRunning: true),
        new("GameUserSettings", "ServerSettings/QueryPort", ProfileMirroredField.QueryPort, IsCriticalOnRunning: true),
        new("GameUserSettings", "ServerSettings/RCONEnabled", ProfileMirroredField.RconEnabled),
        new("GameUserSettings", "ServerSettings/RCONPort", ProfileMirroredField.RconPort, IsCriticalOnRunning: true),
        new("GameUserSettings", "ServerSettings/ServerAdminPassword", ProfileMirroredField.AdminPassword, OmitWhenEmpty: true),
        new("GameUserSettings", "ServerSettings/ServerPassword", ProfileMirroredField.ServerPassword, OmitWhenEmpty: true),
        new("GameUserSettings", "ServerSettings/ActiveMods", ProfileMirroredField.Mods, OmitWhenEmpty: true, IsCriticalOnRunning: true),
        new("GameUserSettings", "ServerSettings/ClusterId", ProfileMirroredField.ClusterId, OmitWhenEmpty: true, IsCriticalOnRunning: true)
    ];

    public IReadOnlyList<string> GetSaveDirectories(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.CustomSaveDirectory))
            return [profile.CustomSaveDirectory];

        var savedRoot = Path.Combine(profile.InstallDirectory, "ShooterGame", "Saved");
        var saveFolderName = string.IsNullOrWhiteSpace(profile.AltSaveDirectoryName)
            ? "SavedArks"
            : profile.AltSaveDirectoryName.Trim();

        return [Path.Combine(savedRoot, saveFolderName)];
    }

    public IReadOnlyList<string> GetLogFilePaths(ServerProfile profile)
        => [Path.Combine(profile.InstallDirectory, "ShooterGame", "Saved", "Logs", "ShooterGame.log")];

    public string BuildLaunchArguments(ServerProfile profile)
    {
        var map = string.IsNullOrWhiteSpace(profile.MapName) ? DefaultMap : profile.MapName.Trim();
        var options = new List<string>
        {
            map,
            "listen",
            $"SessionName={QuoteIfNeeded(profile.Name)}",
            $"MaxPlayers={Math.Max(1, profile.MaxPlayers)}",
            $"Port={profile.GamePort}",
            $"QueryPort={profile.QueryPort}",
            $"RCONEnabled={(profile.RconEnabled ? "True" : "False")}",
            $"RCONPort={profile.RconPort}"
        };

        if (!string.IsNullOrWhiteSpace(profile.AdminPassword))
            options.Add($"ServerAdminPassword={profile.AdminPassword}");

        if (!string.IsNullOrWhiteSpace(profile.ServerPassword))
            options.Add($"ServerPassword={profile.ServerPassword}");

        if (!string.IsNullOrWhiteSpace(profile.AltSaveDirectoryName))
            options.Add($"AltSaveDirectoryName={profile.AltSaveDirectoryName.Trim()}");

        var args = new List<string>
        {
            string.Join("?", options),
            $"-WinLiveMaxPlayers={Math.Max(1, profile.MaxPlayers)}",
            "-log",
            "-servergamelog"
        };

        if (!string.IsNullOrWhiteSpace(profile.Mods))
            args.Add($"-mods={profile.Mods.Trim()}");

        if (!string.IsNullOrWhiteSpace(profile.ClusterId))
        {
            args.Add($"-clusterid={profile.ClusterId.Trim()}");
            if (!string.IsNullOrWhiteSpace(profile.ClusterDirectory))
                args.Add($"-ClusterDirOverride=\"{profile.ClusterDirectory.Trim()}\"");
        }

        if (!string.IsNullOrWhiteSpace(profile.ExtraLaunchArgs))
            args.Add(profile.ExtraLaunchArgs.Trim());

        return string.Join(" ", args);
    }

    public IReadOnlyList<QuickCommandDefinition> GetQuickCommands() =>
    [
        new QuickCommandDefinition { Label = "SaveWorld", CommandTemplate = "SaveWorld", Description = "Speichert die aktuelle Welt sofort." },
        new QuickCommandDefinition { Label = "Broadcast", CommandTemplate = "Broadcast {arg}", Description = "Sendet eine Server-Nachricht an alle Spieler.", RequiresArgument = true, ArgumentPrompt = "Nachricht an alle Spieler:" },
        new QuickCommandDefinition { Label = "ListPlayers", CommandTemplate = "ListPlayers", Description = "Zeigt aktuell verbundene Spieler an." },
        new QuickCommandDefinition { Label = "KickPlayer", CommandTemplate = "KickPlayer {arg}", Description = "Trennt einen Spieler anhand der EOS-ID.", RequiresArgument = true, ArgumentPrompt = "EOS Player-ID:", IsDestructive = true },
        new QuickCommandDefinition { Label = "BanPlayer", CommandTemplate = "BanPlayer {arg}", Description = "Bannt einen Spieler anhand der EOS-ID.", RequiresArgument = true, ArgumentPrompt = "EOS Player-ID:", IsDestructive = true },
        new QuickCommandDefinition { Label = "DoExit", CommandTemplate = "DoExit", Description = "Speichert und beendet den Server sauber.", IsDestructive = true }
    ];

    public IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage) =>
    [
        $"Broadcast {warningMessage}",
        "SaveWorld",
        "DoExit"
    ];

    public string? GetSaveWorldCommand() => "SaveWorld";

    public string? GetPlayerListCommand() => "ListPlayers";

    [GeneratedRegex(@"^\s*\d+\.\s+.+,", RegexOptions.Multiline)]
    private static partial Regex AsaPlayerLineRegex();

    public int? TryParsePlayerCount(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;

        if (response.Contains("No Players Connected", StringComparison.OrdinalIgnoreCase))
            return 0;

        var matches = AsaPlayerLineRegex().Matches(response);
        return matches.Count > 0 ? matches.Count : 0;
    }

    private static string QuoteIfNeeded(string value)
        => value.Contains(' ') ? $"\"{value}\"" : value;

    private static readonly IReadOnlyList<ConfigFieldSchema> GameUserSettingsSchema =
    [
        // Allgemein
        new() { Key = "SessionSettings/SessionName", Section = "SessionSettings", DisplayName = "Server-Name", Category = "Allgemein", Description = "Öffentlich sichtbarer Servername in der Serverliste.", FieldType = ConfigFieldType.String, DefaultValue = "OttenHost ASA Server" },
        new() { Key = "/Script/Engine.GameSession/MaxPlayers", Section = "/Script/Engine.GameSession", DisplayName = "Max. Spieler", Category = "Allgemein", Description = "Maximale gleichzeitige Spielerzahl.", FieldType = ConfigFieldType.Int, DefaultValue = "70", Min = 1, Max = 200, Step = 1, DirectionHint = "höher = mehr Plätze" },
        new() { Key = "ServerSettings/MessageOfTheDay", Section = "ServerSettings", DisplayName = "Message of the Day (MOTD)", Category = "Allgemein", Description = "Begrüßungstext beim Joinen.", FieldType = ConfigFieldType.String, DefaultValue = "" },

        // Sicherheit & RCON
        new() { Key = "ServerSettings/ServerAdminPassword", Section = "ServerSettings", DisplayName = "Admin-Passwort", Category = "Sicherheit & RCON", Description = "Passwort für RCON & In-Game-Admin.", FieldType = ConfigFieldType.Password, DefaultValue = "" },
        new() { Key = "ServerSettings/ServerPassword", Section = "ServerSettings", DisplayName = "Server-Passwort", Category = "Sicherheit & RCON", Description = "Optionales Beitrittspasswort (leer = öffentlich).", FieldType = ConfigFieldType.Password, DefaultValue = "" },
        new() { Key = "ServerSettings/RCONEnabled", Section = "ServerSettings", DisplayName = "RCON aktivieren", Category = "Sicherheit & RCON", Description = "Aktiviert Remote Console Zugriff.", FieldType = ConfigFieldType.Bool, DefaultValue = "True" },
        new() { Key = "ServerSettings/RCONPort", Section = "ServerSettings", DisplayName = "RCON Port", Category = "Sicherheit & RCON", Description = "TCP-Port für RCON.", FieldType = ConfigFieldType.Int, DefaultValue = "27020", Min = 1, Max = 65535, Step = 1 },
        new() { Key = "ServerSettings/ActiveMods", Section = "ServerSettings", DisplayName = "Aktive Mods (IDs)", Category = "Sicherheit & RCON", Description = "Kommagetrennte CurseForge Mod-IDs.", FieldType = ConfigFieldType.String, DefaultValue = "" },

        // Raten & Multiplikatoren
        new() { Key = "ServerSettings/DifficultyOffset", Section = "ServerSettings", DisplayName = "Schwierigkeits-Offset", Category = "Raten & Multiplikatoren", Description = "Wert zwischen 0.0 und 1.0 (1.0 = volle Schwierigkeit).", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.01, Max = 1.0, Step = 0.05, DirectionHint = "höher = schwerer" },
        new() { Key = "ServerSettings/OverrideOfficialDifficulty", Section = "ServerSettings", DisplayName = "Official Difficulty Override", Category = "Raten & Multiplikatoren", Description = "Multiplikator × 30 ergibt das Max-Dino-Level (5.0 = Level 150).", FieldType = ConfigFieldType.Float, DefaultValue = "5.0", Min = 1.0, Max = 30.0, Step = 0.5, DirectionHint = "höher = höheres Dino-Level" },
        new() { Key = "ServerSettings/XPMultiplier", Section = "Raten & Multiplikatoren", DisplayName = "XP-Multiplikator", Category = "Raten & Multiplikatoren", Description = "Multiplikator für erhaltene Erfahrungspunkte.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 50.0, Step = 0.5, DirectionHint = "höher = schnelleres Leveln" },
        new() { Key = "ServerSettings/TamingSpeedMultiplier", Section = "Raten & Multiplikatoren", DisplayName = "Zähm-Geschwindigkeit", Category = "Raten & Multiplikatoren", Description = "Multiplikator für die Zähmgeschwindigkeit wilder Dinos.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 50.0, Step = 0.5, DirectionHint = "höher = schneller" },
        new() { Key = "ServerSettings/HarvestAmountMultiplier", Section = "Raten & Multiplikatoren", DisplayName = "Ernte-Multiplikator", Category = "Raten & Multiplikatoren", Description = "Multiplikator für abgebaute Ressourcen.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 50.0, Step = 0.5, DirectionHint = "höher = mehr Ertrag" },
        new() { Key = "ServerSettings/DayTimeSpeedScale", Section = "Raten & Multiplikatoren", DisplayName = "Tages-Geschwindigkeit", Category = "Raten & Multiplikatoren", Description = "Wie schnell der In-Game-Tag vergeht.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.05, Max = 10.0, Step = 0.1, DirectionHint = "höher = kürzerer Tag" },
        new() { Key = "ServerSettings/NightTimeSpeedScale", Section = "Raten & Multiplikatoren", DisplayName = "Nacht-Geschwindigkeit", Category = "Raten & Multiplikatoren", Description = "Wie schnell die In-Game-Nacht vergeht.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.05, Max = 10.0, Step = 0.1, DirectionHint = "höher = kürzere Nacht" },

        // PvP / PvE & Spieler / Welt
        new() { Key = "ServerSettings/ServerPVE", Section = "ServerSettings", DisplayName = "PvE-Modus aktiv", Category = "PvP / PvE", Description = "Aktiviert PvE; deaktiviert = PvP.", FieldType = ConfigFieldType.Bool, DefaultValue = "True" },
        new() { Key = "ServerSettings/PreventOfflinePvP", Section = "ServerSettings", DisplayName = "Offline-Raid-Schutz", Category = "PvP / PvE", Description = "Schützt ausgeloggte Spieler/Basen im PvP.", FieldType = ConfigFieldType.Bool, DefaultValue = "False" },
        new() { Key = "ServerSettings/AllowCaveBuildingPvE", Section = "ServerSettings", DisplayName = "Höhlenbau im PvE", Category = "PvP / PvE", Description = "Erlaubt das Bauen in Höhlen im PvE-Modus.", FieldType = ConfigFieldType.Bool, DefaultValue = "False" },
        new() { Key = "ServerSettings/AllowThirdPersonPlayer", Section = "ServerSettings", DisplayName = "Third-Person erlauben", Category = "Zucht / Spieler / Welt", Description = "Erlaubt die 3rd-Person-Kamera.", FieldType = ConfigFieldType.Bool, DefaultValue = "True" },
        new() { Key = "ServerSettings/ShowMapPlayerLocation", Section = "ServerSettings", DisplayName = "Spielerposition auf Karte", Category = "Zucht / Spieler / Welt", Description = "Zeigt die eigene Position auf der Karte.", FieldType = ConfigFieldType.Bool, DefaultValue = "True" },
        new() { Key = "ServerSettings/ServerCrosshair", Section = "ServerSettings", DisplayName = "Fadenkreuz anzeigen", Category = "Zucht / Spieler / Welt", Description = "Aktiviert das In-Game-Fadenkreuz.", FieldType = ConfigFieldType.Bool, DefaultValue = "True" },

        // Cluster / Cross-ARK
        new() { Key = "ServerSettings/NoTributeDownloads", Section = "ServerSettings", DisplayName = "Tribute-Downloads verbieten", Category = "Cluster / Cross-ARK", Description = "Aus = Transfers im Cluster erlaubt.", FieldType = ConfigFieldType.Bool, DefaultValue = "False" },
        new() { Key = "ServerSettings/PreventDownloadSurvivors", Section = "ServerSettings", DisplayName = "Überlebende-Download verbieten", Category = "Cluster / Cross-ARK", Description = "Verhindert Charakter-Transfer auf diesen Server.", FieldType = ConfigFieldType.Bool, DefaultValue = "False" },
        new() { Key = "ServerSettings/PreventDownloadItems", Section = "ServerSettings", DisplayName = "Item-Download verbieten", Category = "Cluster / Cross-ARK", Description = "Verhindert Item-Transfer auf diesen Server.", FieldType = ConfigFieldType.Bool, DefaultValue = "False" },
        new() { Key = "ServerSettings/PreventDownloadDinos", Section = "ServerSettings", DisplayName = "Dino-Download verbieten", Category = "Cluster / Cross-ARK", Description = "Verhindert Dino-Transfer auf diesen Server.", FieldType = ConfigFieldType.Bool, DefaultValue = "False" }
    ];

    private static readonly IReadOnlyList<ConfigFieldSchema> GameIniSchema =
    [
        // Zucht / Spieler / Welt
        new() { Key = "/Script/ShooterGame.ShooterGameMode/MatingIntervalMultiplier", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Paarungs-Intervall", Category = "Zucht / Spieler / Welt", Description = "Pause zwischen zwei Paarungen eines Dinos.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.01, Max = 5.0, Step = 0.05, DirectionHint = "niedriger = schneller" },
        new() { Key = "/Script/ShooterGame.ShooterGameMode/EggHatchSpeedMultiplier", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Schlüpfgeschwindigkeit", Category = "Zucht / Spieler / Welt", Description = "Multiplikator für die Brutzeit befruchteter Eier.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 100.0, Step = 0.5, DirectionHint = "höher = schneller" },
        new() { Key = "/Script/ShooterGame.ShooterGameMode/BabyMatureSpeedMultiplier", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Baby-Wachstum", Category = "Zucht / Spieler / Welt", Description = "Multiplikator für das Heranwachsen von Dino-Babys.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 100.0, Step = 0.5, DirectionHint = "höher = schneller" },
        new() { Key = "/Script/ShooterGame.ShooterGameMode/BabyImprintAmountMultiplier", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Imprint-Stärke", Category = "Zucht / Spieler / Welt", Description = "Prozentualer Imprint-Fortschritt pro Pflege-Aktion.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 20.0, Step = 0.25, DirectionHint = "höher = schneller 100%" },
        new() { Key = "/Script/ShooterGame.ShooterGameMode/BabyCuddleIntervalMultiplier", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Imprint-Intervall", Category = "Zucht / Spieler / Welt", Description = "Zeitabstand zwischen Imprint-Pflegeaktionen.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.01, Max = 5.0, Step = 0.05, DirectionHint = "niedriger = kürzer" },

        // Raten & Multiplikatoren
        new() { Key = "/Script/ShooterGame.ShooterGameMode/SupplyCrateLootQualityMultiplier", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Supply-Crate Loot Qualität", Category = "Raten & Multiplikatoren", Description = "Qualität von Items in Supply Drops.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 10.0, Step = 0.25, DirectionHint = "höher = besserer Loot" },
        new() { Key = "/Script/ShooterGame.ShooterGameMode/FishingLootQualityMultiplier", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Angel-Loot Qualität", Category = "Raten & Multiplikatoren", Description = "Qualität von Loot beim Angeln.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 10.0, Step = 0.25, DirectionHint = "höher = besserer Loot" },
        new() { Key = "/Script/ShooterGame.ShooterGameMode/ResourceNoReplenishRadiusPlayers", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Ressourcen-Sperrradius (Spieler)", Category = "Zucht / Spieler / Welt", Description = "Mindestabstand zu Spielern für Ressourcen-Respawn.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 5.0, Step = 0.1, DirectionHint = "niedriger = näherer Respawn" },
        new() { Key = "/Script/ShooterGame.ShooterGameMode/ResourceNoReplenishRadiusStructures", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Ressourcen-Sperrradius (Strukturen)", Category = "Zucht / Spieler / Welt", Description = "Mindestabstand zu Gebäuden für Ressourcen-Respawn.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 5.0, Step = 0.1, DirectionHint = "niedriger = näherer Respawn" },
        new() { Key = "/Script/ShooterGame.ShooterGameMode/KillXPMultiplier", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Kill-XP Multiplikator", Category = "Raten & Multiplikatoren", Description = "XP-Faktor für besiegte Kreaturen.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 50.0, Step = 0.5, DirectionHint = "höher = mehr XP" },
        new() { Key = "/Script/ShooterGame.ShooterGameMode/HarvestXPMultiplier", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Ernte-XP Multiplikator", Category = "Raten & Multiplikatoren", Description = "XP-Faktor für Ressourcensammeln.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 50.0, Step = 0.5, DirectionHint = "höher = mehr XP" },
        new() { Key = "/Script/ShooterGame.ShooterGameMode/CraftXPMultiplier", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Crafting-XP Multiplikator", Category = "Raten & Multiplikatoren", Description = "XP-Faktor beim Herstellen von Gegenständen.", FieldType = ConfigFieldType.Float, DefaultValue = "1.0", Min = 0.1, Max = 50.0, Step = 0.5, DirectionHint = "höher = mehr XP" },
        new() { Key = "/Script/ShooterGame.ShooterGameMode/bAutoUnlockAllEngrams", Section = "/Script/ShooterGame.ShooterGameMode", DisplayName = "Alle Engramme automatisch freischalten", Category = "Zucht / Spieler / Welt", Description = "Schaltet beim Levelaufstieg automatisch alle Engramme frei.", FieldType = ConfigFieldType.Bool, DefaultValue = "False" }
    ];
}

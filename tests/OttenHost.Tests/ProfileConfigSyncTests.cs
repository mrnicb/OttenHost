using OttenHost.Core.Config;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Config;
using Xunit;

namespace OttenHost.Tests;

public sealed class ProfileConfigSyncTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "OttenHost_SyncTest_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void AsaBidirectionalSync_SyncsMaxPlayersPortsModsCluster_AndUpdatesLaunchArgs()
    {
        var serverDir = Path.Combine(_tempRoot, "ASA");
        var cfgDir = Path.Combine(serverDir, "ShooterGame", "Saved", "Config", "WindowsServer");
        Directory.CreateDirectory(cfgDir);

        var gusPath = Path.Combine(cfgDir, "GameUserSettings.ini");
        File.WriteAllText(gusPath,
            "[SessionSettings]\r\nSessionName=OldASA\r\n[/Script/Engine.GameSession]\r\nMaxPlayers=30\r\n[ServerSettings]\r\nPort=7777\r\nQueryPort=27015\r\nRCONEnabled=True\r\nRCONPort=27020\r\nActiveMods=111\r\n");

        var cfgService = new ConfigFileService();
        var syncService = new ProfileConfigSyncService(cfgService);
        var asa = new ArkAscendedGameDefinition();
        var profile = new ServerProfile
        {
            Name = "Synced ASA",
            GameId = "asa",
            MapName = "TheCenter_WP",
            InstallDirectory = serverDir,
            MaxPlayers = 50,
            GamePort = 7785,
            QueryPort = 27025,
            RconPort = 27035,
            RconEnabled = true,
            Mods = "928597,940975",
            ClusterId = "OttenCluster"
        };

        // 1) Profile -> Config
        var updatedFiles = syncService.SyncProfileToConfigs(profile, asa, createIfMissing: false);
        Assert.Contains("GameUserSettings.ini", updatedFiles);
        Assert.True(File.Exists(gusPath + ".bak"));

        var parsed = new IniConfigAdapter().Parse(File.ReadAllText(gusPath));
        Assert.Equal("Synced ASA", parsed["SessionSettings/SessionName"]);
        Assert.Equal("50", parsed["/Script/Engine.GameSession/MaxPlayers"]);
        Assert.Equal("7785", parsed["ServerSettings/Port"]);
        Assert.Equal("27025", parsed["ServerSettings/QueryPort"]);
        Assert.Equal("27035", parsed["ServerSettings/RCONPort"]);
        Assert.Equal("928597,940975", parsed["ServerSettings/ActiveMods"]);
        Assert.Equal("OttenCluster", parsed["ServerSettings/ClusterId"]);

        // Launch arguments must reflect exact synced profile values
        var launchArgs = asa.BuildLaunchArguments(profile);
        Assert.Contains("MaxPlayers=50", launchArgs);
        Assert.Contains("-WinLiveMaxPlayers=50", launchArgs);
        Assert.Contains("Port=7785", launchArgs);
        Assert.Contains("-mods=928597,940975", launchArgs);
        Assert.Contains("-clusterid=OttenCluster", launchArgs);

        // 2) Config -> Profile
        parsed["/Script/Engine.GameSession/MaxPlayers"] = "80";
        parsed["SessionSettings/SessionName"] = "Edited In Config";
        parsed["ServerSettings/ActiveMods"] = "555,666";

        var changed = syncService.SyncConfigToProfile(profile, asa, "GameUserSettings", parsed);
        Assert.Contains("MaxPlayers", changed);
        Assert.Contains("Name", changed);
        Assert.Contains("Mods", changed);
        Assert.Equal(80, profile.MaxPlayers);
        Assert.Equal("Edited In Config", profile.Name);
        Assert.Equal("555,666", profile.Mods);

        var argsAfterConfigEdit = asa.BuildLaunchArguments(profile);
        Assert.Contains("MaxPlayers=80", argsAfterConfigEdit);
        Assert.Contains("-WinLiveMaxPlayers=80", argsAfterConfigEdit);
        Assert.Contains("-mods=555,666", argsAfterConfigEdit);
    }

    [Fact]
    public void PalworldAnd7Dtd_SyncBidirectionally()
    {
        var cfgService = new ConfigFileService();
        var syncService = new ProfileConfigSyncService(cfgService);

        // Palworld
        var palDir = Path.Combine(_tempRoot, "Palworld");
        var palCfgDir = Path.Combine(palDir, "Pal", "Saved", "Config", "WindowsServer");
        Directory.CreateDirectory(palCfgDir);
        File.WriteAllText(Path.Combine(palCfgDir, "PalWorldSettings.ini"),
            "[/Script/Pal.PalGameWorldSettings]\r\nOptionSettings=(ServerName=\"Old\",ServerPlayerMaxNum=16,PublicPort=8211,RCONEnabled=False,RCONPort=25575,RESTAPIEnabled=True,RESTAPIPort=8212)\r\n");

        var palGame = new PalworldGameDefinition();
        var palProfile = new ServerProfile
        {
            Name = "OttenPal",
            GameId = "palworld",
            InstallDirectory = palDir,
            MaxPlayers = 32,
            GamePort = 8219,
            RconEnabled = true,
            RconPort = 25580,
            RestApiEnabled = true,
            RestApiPort = 8214
        };
        syncService.SyncProfileToConfigs(palProfile, palGame);
        var palParsed = new PalWorldIniConfigAdapter().Parse(File.ReadAllText(Path.Combine(palCfgDir, "PalWorldSettings.ini")));
        Assert.Equal("OttenPal", palParsed["ServerName"]);
        Assert.Equal("32", palParsed["ServerPlayerMaxNum"]);
        Assert.Equal("8219", palParsed["PublicPort"]);
        Assert.Equal("True", palParsed["RCONEnabled"]);

        // 7 Days to Die
        var dtdDir = Path.Combine(_tempRoot, "7DTD");
        Directory.CreateDirectory(dtdDir);
        File.WriteAllText(Path.Combine(dtdDir, "serverconfig.xml"),
            "<ServerSettings><property name=\"ServerName\" value=\"Old7\"/><property name=\"ServerMaxPlayerCount\" value=\"8\"/><property name=\"ServerPort\" value=\"26900\"/><property name=\"GameWorld\" value=\"Navezgane\"/></ServerSettings>");

        var dtdGame = new SevenDaysToDieGameDefinition();
        var dtdProfile = new ServerProfile
        {
            Name = "Otten7DTD",
            GameId = "7dtd",
            MapName = "Pregen08k1",
            InstallDirectory = dtdDir,
            MaxPlayers = 16,
            GamePort = 26910,
            RconPort = 8089,
            WebAdminPort = 8088,
            TelnetEnabled = true
        };
        syncService.SyncProfileToConfigs(dtdProfile, dtdGame);
        var dtdParsed = new XmlServerConfigAdapter().Parse(File.ReadAllText(Path.Combine(dtdDir, "serverconfig.xml")));
        Assert.Equal("Otten7DTD", dtdParsed["ServerName"]);
        Assert.Equal("16", dtdParsed["ServerMaxPlayerCount"]);
        Assert.Equal("26910", dtdParsed["ServerPort"]);
        Assert.Equal("Pregen08k1", dtdParsed["GameWorld"]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }
}

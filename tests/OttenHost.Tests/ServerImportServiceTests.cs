using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Import;
using Xunit;

namespace OttenHost.Tests;

public sealed class ServerImportServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "OttenHost_ImportTest_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task InspectAndInPlaceImport_AsamServer_IsStrictlyNonDestructive()
    {
        var serverDir = Path.Combine(_tempRoot, "ASAM_Servers", "Island01");
        var binDir = Path.Combine(serverDir, "ShooterGame", "Binaries", "Win64");
        var cfgDir = Path.Combine(serverDir, "ShooterGame", "Saved", "Config", "WindowsServer");
        var saveDir = Path.Combine(serverDir, "ShooterGame", "Saved", "SavedArks");
        var backupDir = Path.Combine(serverDir, "Backups");

        Directory.CreateDirectory(binDir);
        Directory.CreateDirectory(cfgDir);
        Directory.CreateDirectory(saveDir);
        Directory.CreateDirectory(backupDir);

        var exeFile = Path.Combine(binDir, "ArkAscendedServer.exe");
        var gusFile = Path.Combine(cfgDir, "GameUserSettings.ini");
        var gameIniFile = Path.Combine(cfgDir, "Game.ini");
        var saveFile = Path.Combine(saveDir, "TheCenter_WP.ark");
        var batFile = Path.Combine(serverDir, "start_server.bat");

        await File.WriteAllTextAsync(exeFile, "dummy-binary");
        await File.WriteAllTextAsync(gusFile, "[SessionSettings]\r\nSessionName=My ASAM Cluster\r\n[/Script/Engine.GameSession]\r\nMaxPlayers=50\r\n[ServerSettings]\r\nServerAdminPassword=secret123\r\nRCONEnabled=True\r\nRCONPort=27030\r\n");
        await File.WriteAllTextAsync(gameIniFile, "[/Script/ShooterGame.ShooterGameMode]\r\n");
        await File.WriteAllTextAsync(saveFile, "save-bytes");
        await File.WriteAllTextAsync(batFile, "ArkAscendedServer.exe TheCenter_WP?listen?Port=7781?QueryPort=27019 -mods=928597,940975 -clusterid=OttenCluster -ClusterDirOverride=\"C:\\Cluster\"");

        var originalTimes = new Dictionary<string, DateTime>
        {
            [exeFile] = File.GetLastWriteTimeUtc(exeFile),
            [gusFile] = File.GetLastWriteTimeUtc(gusFile),
            [saveFile] = File.GetLastWriteTimeUtc(saveFile),
            [batFile] = File.GetLastWriteTimeUtc(batFile)
        };
        var initialFileCount = Directory.EnumerateFiles(serverDir, "*", SearchOption.AllDirectories).Count();

        var service = new ServerImportService();
        var candidates = await service.InspectFolderAsync(Path.Combine(_tempRoot, "ASAM_Servers"));

        var c = Assert.Single(candidates);
        Assert.Equal("asa", c.GameId);
        Assert.Equal("ASAM", c.OriginType);
        Assert.True(c.HasExecutable);
        Assert.Equal("My ASAM Cluster", c.SessionName);
        Assert.Equal("TheCenter_WP", c.MapName);
        Assert.Equal(7781, c.GamePort);
        Assert.Equal(27019, c.QueryPort);
        Assert.Equal(27030, c.RconPort);
        Assert.True(c.RconEnabled);
        Assert.Equal(50, c.MaxPlayers);
        Assert.Equal("secret123", c.AdminPassword);
        Assert.Equal("928597,940975", c.Mods);
        Assert.Equal("OttenCluster", c.ClusterId);
        Assert.Equal(@"C:\Cluster", c.ClusterDirectory);
        Assert.Equal(backupDir, c.DetectedBackupDirectory);

        var profile = service.ImportInPlace(c);
        Assert.True(profile.ImportedFromAsam);
        Assert.True(profile.AllowSteamCmdUpdates);
        Assert.Equal(serverDir, profile.InstallDirectory);

        // Verify strictly non-destructive guarantee
        Assert.Equal(initialFileCount, Directory.EnumerateFiles(serverDir, "*", SearchOption.AllDirectories).Count());
        foreach (var pair in originalTimes)
            Assert.Equal(pair.Value, File.GetLastWriteTimeUtc(pair.Key));
    }

    [Fact]
    public async Task InspectAndCopy_PalworldWithDefaultTemplate_AndSavegamesOnlyCopy()
    {
        var palDir = Path.Combine(_tempRoot, "PalServerFolder");
        var saveWorldDir = Path.Combine(palDir, "Pal", "Saved", "SaveGames", "0", "WORLD123");
        Directory.CreateDirectory(saveWorldDir);

        await File.WriteAllTextAsync(Path.Combine(palDir, "PalServer.exe"), "pal-exe");
        await File.WriteAllTextAsync(Path.Combine(palDir, "DefaultPalWorldSettings.ini"),
            "[/Script/Pal.PalGameWorldSettings]\r\nOptionSettings=(ServerName=\"Pal Default\",PublicPort=8215,RCONEnabled=True,RCONPort=25580,RESTAPIEnabled=True,RESTAPIPort=8214,AdminPassword=\"pw123\",ServerPlayerMaxNum=24)\r\n");
        await File.WriteAllTextAsync(Path.Combine(saveWorldDir, "Level.sav"), "level-data");

        var service = new ServerImportService();
        var candidates = await service.InspectFolderAsync(palDir);

        var c = Assert.Single(candidates);
        Assert.Equal("palworld", c.GameId);
        Assert.True(c.UsedDefaultConfigTemplate);
        Assert.Equal(8215, c.GamePort);
        Assert.Equal(25580, c.RconPort);
        Assert.Equal(8214, c.RestApiPort);
        Assert.Equal(24, c.MaxPlayers);
        Assert.Equal("pw123", c.AdminPassword);
        Assert.Contains("WORLD123", c.DetectedSaveMaps);

        // Copy only Savegames & Configs (skipping PalServer.exe)
        var copyTarget = Path.Combine(_tempRoot, "ClonedSavesOnly");
        var copied = await service.ImportAsCopyAsync(c, new PalworldGameDefinition(), copyTarget, ServerImportCopyScope.SavegamesAndConfigsOnly);

        Assert.Equal(copyTarget, copied.InstallDirectory);
        Assert.True(File.Exists(Path.Combine(copyTarget, "Pal", "Saved", "SaveGames", "0", "WORLD123", "Level.sav")));
        Assert.False(File.Exists(Path.Combine(copyTarget, "PalServer.exe")));
        Assert.True(File.Exists(Path.Combine(palDir, "PalServer.exe")));
    }

    [Fact]
    public async Task DiscoverSteamServers_ParsesLibraryFoldersVdf_AndFlagsSteamClientInstall()
    {
        var steamRoot = Path.Combine(_tempRoot, "Steam");
        var libTwo = Path.Combine(_tempRoot, "SteamLib2");
        var dtdDir = Path.Combine(libTwo, "steamapps", "common", "7 Days to Die Dedicated Server");
        var dtdSaves = Path.Combine(dtdDir, "Saves");

        Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
        Directory.CreateDirectory(dtdSaves);

        var escapedLib = libTwo.Replace(@"\", @"\\");
        await File.WriteAllTextAsync(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"),
            $"\"libraryfolders\"\n{{\n  \"0\"\n  {{\n    \"path\" \"{escapedLib}\"\n  }}\n}}");

        await File.WriteAllTextAsync(Path.Combine(dtdDir, "7DaysToDieServer.exe"), "7dtd-exe");
        await File.WriteAllTextAsync(Path.Combine(dtdDir, "serverconfig.xml"),
            "<ServerSettings><property name=\"ServerName\" value=\"Steam 7DTD\"/><property name=\"ServerPort\" value=\"26905\"/><property name=\"TelnetPort\" value=\"8085\"/><property name=\"GameWorld\" value=\"Pregen06k1\"/></ServerSettings>");

        var parsedLibs = ServerImportService.ParseSteamLibraryFoldersVdf(
            await File.ReadAllTextAsync(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf")));
        Assert.Single(parsedLibs);
        Assert.Equal(libTwo, parsedLibs[0]);

        var service = new ServerImportService();
        var discovered = await service.DiscoverSteamServersAsync([steamRoot]);
        var hit = Assert.Single(discovered, d => d.SourceDirectory.Equals(dtdDir, StringComparison.OrdinalIgnoreCase));

        Assert.Equal("7dtd", hit.GameId);
        Assert.Equal("Steam-Client", hit.OriginType);
        Assert.True(hit.IsSteamClientInstall);
        Assert.Equal("Steam 7DTD", hit.SessionName);
        Assert.Equal(26905, hit.GamePort);
        Assert.Equal(8085, hit.RconPort);
        Assert.Equal("Pregen06k1", hit.MapName);

        var linked = service.ImportInPlace(hit);
        Assert.False(linked.AllowSteamCmdUpdates);
        Assert.Equal("Steam-Client", linked.ImportSource);
    }

    [Theory]
    [InlineData("Dragontopia_WP")]
    [InlineData("Genesis_WP")]
    [InlineData("Valguero_WP")]
    [InlineData("MyFutureDlc_WP")]
    public async Task InspectFolder_AsaRecognizesNewAndCustomWpMaps_FromSaveAndLaunchScript(string mapName)
    {
        var srvSave = Path.Combine(_tempRoot, $"AsaSave_{mapName}");
        var binSave = Path.Combine(srvSave, "ShooterGame", "Binaries", "Win64");
        var arksDir = Path.Combine(srvSave, "ShooterGame", "Saved", "SavedArks");
        Directory.CreateDirectory(binSave);
        Directory.CreateDirectory(arksDir);
        await File.WriteAllTextAsync(Path.Combine(binSave, "ArkAscendedServer.exe"), "exe");
        await File.WriteAllTextAsync(Path.Combine(arksDir, $"{mapName}.ark"), "save");

        var srvBat = Path.Combine(_tempRoot, $"AsaBat_{mapName}");
        var binBat = Path.Combine(srvBat, "ShooterGame", "Binaries", "Win64");
        Directory.CreateDirectory(binBat);
        await File.WriteAllTextAsync(Path.Combine(binBat, "ArkAscendedServer.exe"), "exe");
        await File.WriteAllTextAsync(Path.Combine(srvBat, "start.bat"), $"ArkAscendedServer.exe {mapName}?listen?Port=7777?QueryPort=27015");

        var service = new ServerImportService();
        var fromSave = Assert.Single(await service.InspectFolderAsync(srvSave));
        var fromBat = Assert.Single(await service.InspectFolderAsync(srvBat));

        Assert.Equal("asa", fromSave.GameId);
        Assert.Equal(mapName, fromSave.MapName);
        Assert.Contains(mapName, fromSave.DetectedSaveMaps);

        Assert.Equal("asa", fromBat.GameId);
        Assert.Equal(mapName, fromBat.MapName);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }
}

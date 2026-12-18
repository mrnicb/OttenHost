using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Backup;
using Xunit;

namespace OttenHost.Tests;

public sealed class BackupServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "OttenHost_BackupTest_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task CreateWithConfigsNotesRetentionAndRestore_WorksEndToEnd()
    {
        var dataRoot = Path.Combine(_tempRoot, "data");
        var globalCustomBackups = Path.Combine(_tempRoot, "NAS_Backups");
        var serverRoot = Path.Combine(_tempRoot, "server");
        var saveDir = Path.Combine(serverRoot, "ShooterGame", "Saved", "SavedArks");
        var cfgDir = Path.Combine(serverRoot, "ShooterGame", "Saved", "Config", "WindowsServer");
        Directory.CreateDirectory(saveDir);
        Directory.CreateDirectory(cfgDir);

        var saveFile = Path.Combine(saveDir, "TheIsland_WP.ark");
        var gusFile = Path.Combine(cfgDir, "GameUserSettings.ini");
        await File.WriteAllTextAsync(saveFile, "save-v1");
        await File.WriteAllTextAsync(gusFile, "[SessionSettings]\r\nSessionName=V1\r\n");

        var settings = new AppSettings { DefaultBackupsDirectory = globalCustomBackups };
        var paths = new AppPaths(explicitDataRoot: dataRoot);
        var backupService = new BackupService(paths, () => settings);
        var game = new ArkAscendedGameDefinition();
        var profile = new ServerProfile
        {
            Id = "srv01",
            Name = "TestASA",
            GameId = "asa",
            MapName = "TheIsland_WP",
            InstallDirectory = serverRoot,
            BackupSchedule = new BackupScheduleSettings { Enabled = true, MaxBackups = 2, MaxAgeDays = 30 }
        };

        var b1 = await backupService.CreateBackupAsync(profile, game, trigger: "Manuell", note: "Erster Stand");
        Assert.StartsWith(globalCustomBackups, b1.FullPath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("ASA_TheIsland_WP_", b1.FileName);
        Assert.Equal("Manuell", b1.Trigger);
        Assert.Equal("Erster Stand", b1.Note);

        // Age b1 beyond MaxAgeDays to test age retention as well
        File.SetLastWriteTimeUtc(b1.FullPath, DateTime.UtcNow.AddDays(-45));

        await File.WriteAllTextAsync(saveFile, "save-v2");
        await File.WriteAllTextAsync(gusFile, "[SessionSettings]\r\nSessionName=V2\r\n");
        var b2 = await backupService.CreateBackupAsync(profile, game, trigger: "Auto", note: "Vor Boss");
        backupService.UpdateBackupNote(profile, b2, "Aktualisierte Notiz");

        await Task.Delay(1100);
        await File.WriteAllTextAsync(saveFile, "save-v3");
        await File.WriteAllTextAsync(gusFile, "[SessionSettings]\r\nSessionName=V3\r\n");
        var b3 = await backupService.CreateBackupAsync(profile, game, trigger: "Vor Update");

        var listed = backupService.ListBackups(profile);
        Assert.Equal(2, listed.Count);
        Assert.DoesNotContain(listed, x => x.Note == "Erster Stand");
        Assert.Contains(listed, x => x.FileName == b2.FileName && x.Note == "Aktualisierte Notiz" && x.Trigger == "Auto");
        Assert.Contains(listed, x => x.FileName == b3.FileName && x.Trigger == "Vor Update");

        // Restore b2 (restores both save AND config, and creates a "Vor Restore" safety backup)
        await backupService.RestoreBackupAsync(profile, game, b2, isServerRunning: false);

        Assert.Equal("save-v2", await File.ReadAllTextAsync(saveFile));
        Assert.Contains("SessionName=V2", await File.ReadAllTextAsync(gusFile));
        Assert.Contains(backupService.ListBackups(profile), x => x.Trigger == "Vor Restore");
    }

    [Fact]
    public void GameDefinitions_ExposeExpectedSaveCommands()
    {
        Assert.Equal("SaveWorld", new ArkAscendedGameDefinition().GetSaveWorldCommand());
        Assert.Equal("Save", new PalworldGameDefinition().GetSaveWorldCommand());
        Assert.Equal("saveworld", new SevenDaysToDieGameDefinition().GetSaveWorldCommand());
    }

    [Fact]
    public async Task BulkUpdateBackups_SeparateMultipleAsaServersByServerIdAndName_AndDetectRestoreMismatch()
    {
        var dataRoot = Path.Combine(_tempRoot, "bulk_data");
        var paths = new AppPaths(explicitDataRoot: dataRoot);
        var backupService = new BackupService(paths, () => new AppSettings());
        var game = new ArkAscendedGameDefinition();

        ServerProfile CreateAsaServer(string id, string name, string map)
        {
            var root = Path.Combine(_tempRoot, "servers", id);
            var saveDir = Path.Combine(root, "ShooterGame", "Saved", "SavedArks");
            Directory.CreateDirectory(saveDir);
            File.WriteAllText(Path.Combine(saveDir, $"{map}.ark"), $"save-{map}");
            return new ServerProfile
            {
                Id = id,
                Name = name,
                GameId = "asa",
                MapName = map,
                InstallDirectory = root
            };
        }

        var island = CreateAsaServer("11111111aaaa", "Ark Ottenarmy TheIsland", "TheIsland_WP");
        var scorched = CreateAsaServer("22222222bbbb", "Ark Ottenarmy ScorchedEarth", "ScorchedEarth_WP");
        var center = CreateAsaServer("33333333cccc", "Ark Ottenarmy TheCenter", "TheCenter_WP");
        var allProfiles = new[] { island, scorched, center };

        // Part A: Default isolated folders per ServerId
        Assert.NotEqual(backupService.GetBackupDirectory(island), backupService.GetBackupDirectory(center));
        Assert.Contains("11111111", backupService.GetBackupDirectory(island));
        Assert.Contains("33333333", backupService.GetBackupDirectory(center));

        var bIsland = await backupService.CreateBackupAsync(island, game, trigger: "Vor Update");
        var bScorched = await backupService.CreateBackupAsync(scorched, game, trigger: "Vor Update");
        var bCenter = await backupService.CreateBackupAsync(center, game, trigger: "Vor Update");

        Assert.Equal(island.Id, bIsland.ServerId);
        Assert.Equal("Ark Ottenarmy TheIsland", bIsland.ServerName);
        Assert.Equal("TheIsland_WP", bIsland.MapName);
        Assert.Equal("TheCenter_WP", bCenter.MapName);

        // Part B: Even when servers share a custom directory, ownership strictly separates backups per ServerId
        var sharedDir = Path.Combine(_tempRoot, "SharedCustomBackups");
        island.CustomBackupDirectory = sharedDir;
        scorched.CustomBackupDirectory = sharedDir;
        center.CustomBackupDirectory = sharedDir;

        await backupService.CreateBackupAsync(island, game, trigger: "Vor Update", note: "Island");
        await backupService.CreateBackupAsync(scorched, game, trigger: "Vor Update", note: "Scorched");
        await backupService.CreateBackupAsync(center, game, trigger: "Vor Update", note: "Center");

        var centerListed = backupService.ListBackups(center, allProfiles);
        var onlyCenter = Assert.Single(centerListed);
        Assert.Equal(center.Id, onlyCenter.ServerId);
        Assert.Equal("Ark Ottenarmy TheCenter", onlyCenter.ServerName);
        Assert.Equal("TheCenter_WP", onlyCenter.MapName);

        var scorchedListed = backupService.ListBackups(scorched, allProfiles);
        var onlyScorched = Assert.Single(scorchedListed);
        Assert.Equal(scorched.Id, onlyScorched.ServerId);
        Assert.Equal("ScorchedEarth_WP", onlyScorched.MapName);

        // Part C: Restoring ScorchedEarth backup onto TheCenter must trigger mismatch protection
        var mismatch = backupService.ValidateBackupForTarget(onlyScorched, center, game);
        Assert.True(mismatch.IsMismatch);
        Assert.Equal(scorched.Id, mismatch.DetectedServerId);
        Assert.Equal("ScorchedEarth_WP", mismatch.DetectedMapName);

        var validMatch = backupService.ValidateBackupForTarget(onlyCenter, center, game);
        Assert.False(validMatch.IsMismatch);
    }

    [Fact]
    public async Task ImportFromSharedParentFolder_DoesNotAssignParentBackupsFolderAcrossServers()
    {
        var asamParent = Path.Combine(_tempRoot, "ASAM_Root");
        var sharedBackups = Path.Combine(asamParent, "Backups");
        Directory.CreateDirectory(sharedBackups);

        foreach (var map in new[] { "TheIsland_WP", "TheCenter_WP" })
        {
            var srv = Path.Combine(asamParent, map);
            Directory.CreateDirectory(Path.Combine(srv, "ShooterGame", "Binaries", "Win64"));
            Directory.CreateDirectory(Path.Combine(srv, "ShooterGame", "Saved", "SavedArks"));
            await File.WriteAllTextAsync(Path.Combine(srv, "ShooterGame", "Binaries", "Win64", "ArkAscendedServer.exe"), "exe");
        }

        var importer = new OttenHost.Services.Import.ServerImportService();
        var candidates = await importer.InspectFolderAsync(asamParent);

        Assert.Equal(2, candidates.Count);
        foreach (var c in candidates)
        {
            Assert.Null(c.DetectedBackupDirectory);
            var imported = importer.ImportInPlace(c);
            Assert.Equal(string.Empty, imported.CustomBackupDirectory);
        }
    }

    [Theory]
    [InlineData("Dragontopia_WP")]
    [InlineData("Genesis_WP")]
    [InlineData("Valguero_WP")]
    public async Task CreateListAndValidateBackup_HandlesNewAsaMaps(string mapName)
    {
        var dataRoot = Path.Combine(_tempRoot, $"map_data_{mapName}");
        var paths = new AppPaths(explicitDataRoot: dataRoot);
        var backupService = new BackupService(paths, () => new AppSettings());
        var game = new ArkAscendedGameDefinition();

        var srvRoot = Path.Combine(_tempRoot, $"srv_{mapName}");
        var saveDir = Path.Combine(srvRoot, "ShooterGame", "Saved", "SavedArks");
        Directory.CreateDirectory(saveDir);
        await File.WriteAllTextAsync(Path.Combine(saveDir, $"{mapName}.ark"), $"world-{mapName}");

        var profile = new ServerProfile
        {
            Id = $"asa_{mapName.ToLowerInvariant()}",
            Name = $"ASA {mapName}",
            GameId = "asa",
            MapName = mapName,
            InstallDirectory = srvRoot
        };

        var created = await backupService.CreateBackupAsync(profile, game, trigger: "Manuell");
        Assert.StartsWith($"ASA_{mapName}_", created.FileName, StringComparison.Ordinal);
        Assert.Equal(mapName, created.MapName);

        var listed = Assert.Single(backupService.ListBackups(profile, [profile]));
        Assert.Equal(mapName, listed.MapName);
        Assert.Equal(profile.Id, listed.ServerId);

        var match = backupService.ValidateBackupForTarget(listed, profile, game);
        Assert.False(match.IsMismatch);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }
}

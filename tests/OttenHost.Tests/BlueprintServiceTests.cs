using OttenHost.Core;
using OttenHost.Core.Config;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Blueprints;
using OttenHost.Services.Config;
using Xunit;

namespace OttenHost.Tests;

public sealed class BlueprintServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "OttenHost_BlueprintTest_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void CreatePreviewApplyAndExportImport_ServerBlueprint_PreservesTargetIdentityAndPasswords()
    {
        var dataRoot = Path.Combine(_tempRoot, "data");
        var srcServerDir = Path.Combine(_tempRoot, "SourceASA");
        var srcCfgDir = Path.Combine(srcServerDir, "ShooterGame", "Saved", "Config", "WindowsServer");
        var dstServerDir = Path.Combine(_tempRoot, "TargetASA");
        var dstCfgDir = Path.Combine(dstServerDir, "ShooterGame", "Saved", "Config", "WindowsServer");
        Directory.CreateDirectory(srcCfgDir);
        Directory.CreateDirectory(dstCfgDir);

        File.WriteAllText(Path.Combine(srcCfgDir, "GameUserSettings.ini"),
            "[SessionSettings]\r\nSessionName=SourceServer\r\n[/Script/Engine.GameSession]\r\nMaxPlayers=40\r\n[ServerSettings]\r\nPort=7777\r\nRCONPort=27020\r\nServerAdminPassword=TopSecret\r\nActiveMods=928597,940975\r\nTamingSpeedMultiplier=5.0\r\nHarvestAmountMultiplier=3.0\r\nClusterId=SourceCluster\r\n");
        File.WriteAllText(Path.Combine(srcCfgDir, "Game.ini"),
            "[/Script/ShooterGame.ShooterGameMode]\r\nBabyMatureSpeedMultiplier=10.0\r\n");

        File.WriteAllText(Path.Combine(dstCfgDir, "GameUserSettings.ini"),
            "[SessionSettings]\r\nSessionName=TargetServer\r\n[/Script/Engine.GameSession]\r\nMaxPlayers=20\r\n[ServerSettings]\r\nPort=7781\r\nRCONPort=27024\r\nServerAdminPassword=TargetSecret\r\nTamingSpeedMultiplier=1.0\r\nClusterId=TargetCluster\r\n");
        File.WriteAllText(Path.Combine(dstCfgDir, "Game.ini"),
            "[/Script/ShooterGame.ShooterGameMode]\r\nBabyMatureSpeedMultiplier=1.0\r\n");

        var paths = new AppPaths(explicitDataRoot: dataRoot);
        var cfgService = new ConfigFileService();
        var syncService = new ProfileConfigSyncService(cfgService);
        var bpService = new BlueprintService(paths, cfgService, syncService);
        var asa = new ArkAscendedGameDefinition();

        var srcProfile = new ServerProfile
        {
            Name = "SourceServer",
            GameId = "asa",
            InstallDirectory = srcServerDir,
            MaxPlayers = 40,
            GamePort = 7777,
            RconPort = 27020,
            AdminPassword = "TopSecret",
            Mods = "928597,940975",
            ClusterId = "SourceCluster",
            BackupSchedule = new BackupScheduleSettings { Enabled = true, IntervalMinutes = 30, MaxBackups = 15 }
        };

        // 1) Create Blueprint (passwords excluded by default, identity/ports/cluster excluded)
        var bp = bpService.CreateBlueprintFromServer(srcProfile, asa, new BlueprintCaptureOptions
        {
            Name = "ASA QoL PvE",
            Description = "Meine Lieblings-Mods und Raten",
            Tags = ["QoL", "PvE"],
            IncludeMods = true,
            IncludeConfigDiffsFromDefault = true,
            IncludeAutomationAndBackups = true,
            IncludePasswords = false
        });

        Assert.Equal("928597,940975", bp.ModIds);
        Assert.Equal(40, bp.ProfileOverrides.MaxPlayers);
        Assert.Equal(30, bp.ProfileOverrides.BackupIntervalMinutes);
        Assert.Equal("5.0", bp.ConfigOverrides["GameUserSettings"]["ServerSettings/TamingSpeedMultiplier"]);
        Assert.Equal("10.0", bp.ConfigOverrides["GameIni"]["/Script/ShooterGame.ShooterGameMode/BabyMatureSpeedMultiplier"]);
        Assert.False(bp.ConfigOverrides["GameUserSettings"].ContainsKey("ServerSettings/ServerAdminPassword"));
        Assert.False(bp.ConfigOverrides["GameUserSettings"].ContainsKey("ServerSettings/Port"));
        Assert.False(bp.ConfigOverrides["GameUserSettings"].ContainsKey("ServerSettings/ClusterId"));

        // Save, duplicate, export, import (testing "ark-ascended" alias normalization)
        bpService.SaveBlueprint(bp);
        var dup = bpService.DuplicateBlueprint(bp);
        var exportFile = Path.Combine(_tempRoot, "exported.json");
        bp.GameId = "ark-ascended";
        bpService.ExportBlueprint(bp, exportFile);
        var imported = bpService.ImportBlueprint(exportFile);
        Assert.Equal("asa", imported.GameId);
        Assert.True(bpService.ListBlueprints("asa").Count >= 3);
        Assert.Contains("(Kopie)", dup.Name);

        // 2) Preview & Apply to Target Server
        var dstProfile = new ServerProfile
        {
            Name = "TargetServer",
            GameId = "asa",
            MapName = "TheCenter_WP",
            InstallDirectory = dstServerDir,
            MaxPlayers = 20,
            GamePort = 7781,
            QueryPort = 27019,
            RconPort = 27024,
            AdminPassword = "TargetSecret",
            ClusterId = "TargetCluster"
        };

        var diffs = bpService.PreviewApply(imported, dstProfile, asa);
        Assert.Contains(diffs, d => d.Key == "Mods" && d.NewValue == "928597,940975");
        Assert.Contains(diffs, d => d.Key == "ServerSettings/TamingSpeedMultiplier" && d.OldValue == "1.0" && d.NewValue == "5.0");

        bpService.ApplyBlueprintToServer(imported, dstProfile, asa);

        // Target identity, ports, passwords, map, and cluster ID MUST be preserved
        Assert.Equal("TargetServer", dstProfile.Name);
        Assert.Equal("TheCenter_WP", dstProfile.MapName);
        Assert.Equal(7781, dstProfile.GamePort);
        Assert.Equal(27024, dstProfile.RconPort);
        Assert.Equal("TargetSecret", dstProfile.AdminPassword);
        Assert.Equal("TargetCluster", dstProfile.ClusterId);
        // Blueprint mods, max players, backup interval, and config rates MUST be applied + .bak created
        Assert.Equal("928597,940975", dstProfile.Mods);
        Assert.Equal(40, dstProfile.MaxPlayers);
        Assert.Equal(30, dstProfile.BackupSchedule.IntervalMinutes);
        Assert.True(File.Exists(Path.Combine(dstCfgDir, "GameUserSettings.ini.bak")));
        Assert.True(File.Exists(Path.Combine(dstCfgDir, "Game.ini.bak")));

        var dstGus = new IniConfigAdapter().Parse(File.ReadAllText(Path.Combine(dstCfgDir, "GameUserSettings.ini")));
        Assert.Equal("5.0", dstGus["ServerSettings/TamingSpeedMultiplier"]);
        Assert.Equal("TargetSecret", dstGus["ServerSettings/ServerAdminPassword"]);
        Assert.Equal("7781", dstGus["ServerSettings/Port"]);
        Assert.Equal("TargetCluster", dstGus["ServerSettings/ClusterId"]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }
}

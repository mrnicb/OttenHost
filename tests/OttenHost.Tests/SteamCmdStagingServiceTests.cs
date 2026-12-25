using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.SteamCmd;
using Xunit;

namespace OttenHost.Tests;

public sealed class SteamCmdStagingServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly AppPaths _paths;
    private readonly GameDefinitionRegistry _registry = new();

    public SteamCmdStagingServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"OttenHost_StagingTests_{Guid.NewGuid():N}");
        _paths = new AppPaths(explicitDataRoot: _tempRoot, forcePortable: false);
        _paths.EnsureDirectoriesExist();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup locks
        }
    }

    [Fact]
    public async Task StageAndSync_MultipleAsaServers_DownloadsOnce_ProtectsUserData_AndDetectsDelta()
    {
        var callCount = 0;
        var currentBuild = "19000100";
        var asaGame = _registry.GetById("asa")!;

        var steamCmd = new SteamCmdService(_paths);
        var staging = new SteamCmdStagingService(_paths, steamCmd, (profile, game, validate, prog, log, ct) =>
        {
            callCount++;
            var binDir = Path.Combine(profile.InstallDirectory, "ShooterGame", "Binaries", "Win64");
            var contentDir = Path.Combine(profile.InstallDirectory, "ShooterGame", "Content");
            var savedDir = Path.Combine(profile.InstallDirectory, "ShooterGame", "Saved", "SavedArks");
            var cfgDir = Path.Combine(profile.InstallDirectory, "ShooterGame", "Saved", "Config", "WindowsServer");
            var manifestDir = Path.Combine(profile.InstallDirectory, "steamapps");

            Directory.CreateDirectory(binDir);
            Directory.CreateDirectory(contentDir);
            Directory.CreateDirectory(savedDir);
            Directory.CreateDirectory(cfgDir);
            Directory.CreateDirectory(manifestDir);

            File.WriteAllText(Path.Combine(binDir, "ArkAscendedServer.exe"), $"exe-build-{currentBuild}");
            File.WriteAllText(Path.Combine(contentDir, "pak1.pak"), "unchanged-pak-data");
            File.WriteAllText(Path.Combine(savedDir, "TheIsland_WP.ark"), "BAD-STAGING-SAVE");
            File.WriteAllText(Path.Combine(cfgDir, "GameUserSettings.ini"), "BAD-STAGING-INI");
            File.WriteAllText(Path.Combine(manifestDir, $"appmanifest_{game.SteamAppId}.acf"), $"\"AppState\"\n{{\n\"buildid\" \"{currentBuild}\"\n}}\n");
            return Task.FromResult(true);
        });

        var servers = new[]
        {
            CreateAsaServer("s1", "ASA Island"),
            CreateAsaServer("s2", "ASA Center"),
            CreateAsaServer("s3", "ASA Extinction")
        };

        // Pre-seed real user saves & configs on each target server
        foreach (var s in servers)
        {
            var savePath = Path.Combine(s.InstallDirectory, "ShooterGame", "Saved", "SavedArks", "TheIsland_WP.ark");
            var iniPath = Path.Combine(s.InstallDirectory, "ShooterGame", "Saved", "Config", "WindowsServer", "GameUserSettings.ini");
            Directory.CreateDirectory(Path.GetDirectoryName(savePath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(iniPath)!);
            File.WriteAllText(savePath, $"REAL-SAVE-{s.Id}");
            File.WriteAllText(iniPath, $"SessionName={s.Name}");
        }

        // 1. Stage ONCE
        var (ok, state) = await staging.StageAppAsync(asaGame, betaBranch: null, validate: false);
        Assert.True(ok);
        Assert.NotNull(state);
        Assert.Equal(1, callCount);
        Assert.Equal("19000100", state!.BuildId);

        var persisted = staging.ReadStagingState(asaGame.SteamAppId);
        Assert.NotNull(persisted);
        Assert.Equal("19000100", persisted!.BuildId);

        // 2. Sync to all 3 servers without re-running SteamCMD
        var clearedIds = new List<string>();
        foreach (var s in servers)
        {
            var summary = await staging.SyncToServerAsync(state.SourcePath, s, asaGame, SteamStagingSyncMode.DeltaCopy, state.BuildId);
            Assert.Equal(3, summary.SyncedFiles); // exe + pak1 + appmanifest
            Assert.Equal(2, summary.SkippedProtectedFiles); // .ark + .ini

            Assert.Equal($"REAL-SAVE-{s.Id}", File.ReadAllText(Path.Combine(s.InstallDirectory, "ShooterGame", "Saved", "SavedArks", "TheIsland_WP.ark")));
            Assert.Equal($"SessionName={s.Name}", File.ReadAllText(Path.Combine(s.InstallDirectory, "ShooterGame", "Saved", "Config", "WindowsServer", "GameUserSettings.ini")));
            Assert.Equal("exe-build-19000100", File.ReadAllText(Path.Combine(s.InstallDirectory, "ShooterGame", "Binaries", "Win64", "ArkAscendedServer.exe")));
        }

        SteamCmdStagingService.InvalidateUpdateFlags(servers, state.BuildId, (id, build) =>
        {
            Assert.Equal("19000100", build);
            clearedIds.Add(id);
        });
        Assert.Equal(3, clearedIds.Count);
        Assert.All(servers, s => Assert.Equal("19000100", s.InstalledBuildId));
        Assert.Equal(1, callCount);

        // 3. Re-sync unchanged staging dir -> 0 files copied (full delta skip!)
        var noop = await staging.SyncToServerAsync(state.SourcePath, servers[0], asaGame, SteamStagingSyncMode.DeltaCopy, state.BuildId);
        Assert.Equal(0, noop.SyncedFiles);
        Assert.Equal(3, noop.SkippedUnchangedFiles);

        // 4. Modify only the exe in staging -> only that 1 file syncs!
        var stagedExe = Path.Combine(state.SourcePath, "ShooterGame", "Binaries", "Win64", "ArkAscendedServer.exe");
        File.WriteAllText(stagedExe, "exe-build-19000200-newer-payload");
        File.SetLastWriteTimeUtc(stagedExe, DateTime.UtcNow.AddMinutes(5));

        var delta = await staging.SyncToServerAsync(state.SourcePath, servers[0], asaGame, SteamStagingSyncMode.DeltaCopy, "19000200");
        Assert.Equal(1, delta.SyncedFiles);
        Assert.Equal(2, delta.SkippedUnchangedFiles);
        Assert.Equal("19000200", servers[0].InstalledBuildId);
    }

    [Fact]
    public async Task SyncToServerAsync_HardlinkMode_SucceedsOrFallsBackCleanly()
    {
        var asaGame = _registry.GetById("asa")!;
        var stagingDir = Path.Combine(_paths.SteamStagingDir, "2430930");
        var binDir = Path.Combine(stagingDir, "ShooterGame", "Binaries", "Win64");
        Directory.CreateDirectory(binDir);
        File.WriteAllText(Path.Combine(binDir, "ArkAscendedServer.exe"), "hardlink-test-content");

        var target = CreateAsaServer("hl-1", "ASA Hardlink");
        var service = new SteamCmdStagingService(_paths, new SteamCmdService(_paths));

        var summary = await service.SyncToServerAsync(stagingDir, target, asaGame, SteamStagingSyncMode.Hardlink, "999");
        Assert.Equal(1, summary.SyncedFiles);
        Assert.Equal("hardlink-test-content", File.ReadAllText(Path.Combine(target.InstallDirectory, "ShooterGame", "Binaries", "Win64", "ArkAscendedServer.exe")));
    }

    [Theory]
    [InlineData("ShooterGame/Saved/SavedArks/TheIsland_WP.ark", true)]
    [InlineData("ShooterGame/Saved/Config/WindowsServer/GameUserSettings.ini", true)]
    [InlineData("Pal/Saved/Config/WindowsServer/PalWorldSettings.ini", true)]
    [InlineData("serverconfig.xml", true)]
    [InlineData("server.properties", true)]
    [InlineData("ShooterGame/Binaries/Win64/ArkAscendedServer.exe", false)]
    [InlineData("steamapps/appmanifest_2430930.acf", false)]
    public void IsProtectedUserRelativePath_ProtectsConfigsAndSaves_AllowsBinariesAndAppManifest(string path, bool expected)
    {
        Assert.Equal(expected, SteamCmdStagingService.IsProtectedUserRelativePath(path));
    }

    private ServerProfile CreateAsaServer(string id, string name)
    {
        var dir = Path.Combine(_paths.DefaultServersDir, id);
        Directory.CreateDirectory(dir);
        return new ServerProfile
        {
            Id = id,
            Name = name,
            GameId = "asa",
            InstallDirectory = dir,
            InstalledBuildId = "18000000"
        };
    }
}

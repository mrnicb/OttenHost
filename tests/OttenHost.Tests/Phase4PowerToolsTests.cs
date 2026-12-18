using OttenHost.Core;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Config;
using OttenHost.Services.Import;
using OttenHost.Services.Updates;
using OttenHost.Services.Validation;
using Xunit;

namespace OttenHost.Tests;

public sealed class Phase4PowerToolsTests : IDisposable
{
    private readonly string _rootDir = Path.Combine(Path.GetTempPath(), "OttenHostPhase4_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_rootDir))
                Directory.Delete(_rootDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void AppUpdateService_ComparesVersionsAndVerifiesSha256Checksums()
    {
        Assert.True(AppUpdateService.IsNewerVersion("v2.0.0", "v2.1.0"));
        Assert.True(AppUpdateService.IsNewerVersion("0.2.0", "v0.2.1-rc.1"));
        Assert.False(AppUpdateService.IsNewerVersion("v0.2.0", "v0.2.0"));
        Assert.False(AppUpdateService.IsNewerVersion("v2.1.0", "v2.0.9"));

        Assert.Equal("mrnicb/OttenHost", AppUpdateService.ResolveRepository(null));
        Assert.Equal("mrnicb/OttenHost", AppUpdateService.ResolveRepository(""));
        Assert.Equal("custom/Repo", AppUpdateService.ResolveRepository("custom/Repo/"));
        Assert.Equal("OttenHost/0.2.0", AppUpdateService.BuildUserAgent("v0.2.0"));

        var now = DateTimeOffset.UtcNow;
        Assert.True(AppUpdateService.ShouldRunAutoUpdateCheck(null, now));
        Assert.False(AppUpdateService.ShouldRunAutoUpdateCheck(now.AddHours(-2), now));
        Assert.True(AppUpdateService.ShouldRunAutoUpdateCheck(now.AddHours(-6).AddSeconds(-1), now));

        Directory.CreateDirectory(_rootDir);
        var payloadPath = Path.Combine(_rootDir, "OttenHost.exe");
        File.WriteAllText(payloadPath, "ottenhost-binary-payload-v2.1.0");
        var actualHash = AppUpdateService.ComputeFileSha256Hex(payloadPath);

        var checksumsContent =
            "# Release Checksums\n" +
            $"{actualHash}  OttenHost.exe\n" +
            "0000000000000000000000000000000000000000000000000000000000000000 *Other.zip\n";

        var parsedHash = AppUpdateService.ParseExpectedSha256(checksumsContent, "OttenHost.exe");
        Assert.Equal(actualHash, parsedHash);
        Assert.True(AppUpdateService.VerifyFileSha256(payloadPath, parsedHash!, out _));

        // Tamper file -> verification must fail
        File.WriteAllText(payloadPath, "tampered-binary");
        Assert.False(AppUpdateService.VerifyFileSha256(payloadPath, parsedHash!, out _));
    }

    [Fact]
    public async Task ServerDuplicateService_ClonesConfigWithFreePorts_AndExcludesSavegamesByDefault()
    {
        var paths = new AppPaths(explicitDataRoot: Path.Combine(_rootDir, "data"));
        paths.EnsureDirectoriesExist();

        var sourceDir = Path.Combine(paths.DefaultServersDir, "ASA_Island");
        var cfgDir = Path.Combine(sourceDir, "ShooterGame", "Saved", "Config", "WindowsServer");
        var saveDir = Path.Combine(sourceDir, "ShooterGame", "Saved", "SavedArks");
        Directory.CreateDirectory(cfgDir);
        Directory.CreateDirectory(saveDir);

        await File.WriteAllTextAsync(Path.Combine(cfgDir, "GameUserSettings.ini"),
            "[SessionSettings]\r\nSessionName=Original Island\r\n[/Script/Engine.GameSession]\r\nMaxPlayers=40\r\n[ServerSettings]\r\nActiveMods=928597,928793\r\nRCONEnabled=True\r\nRCONPort=27020\r\n");
        await File.WriteAllTextAsync(Path.Combine(saveDir, "TheIsland_WP.ark"), "big-world-save-data");

        var sourceProfile = new ServerProfile
        {
            Id = "source01",
            Name = "Original Island",
            GameId = "asa",
            MapName = "TheIsland_WP",
            InstallDirectory = sourceDir,
            GamePort = 7777,
            QueryPort = 27015,
            RconPort = 27020,
            RconEnabled = true,
            MaxPlayers = 40,
            Mods = "928597,928793",
            CustomBackupDirectory = @"D:\CustomBackups\Island"
        };

        var game = new ArkAscendedGameDefinition();
        var configService = new ConfigFileService();
        var syncService = new ProfileConfigSyncService(configService);
        var dupService = new ServerDuplicateService(paths, new PortConflictService(), syncService);

        // 1) Default duplicate: excludes savegames, copies configs, allocates free ASA ports (+2), clears CustomBackupDirectory
        var cloneNoSaves = await dupService.DuplicateServerAsync(
            sourceProfile,
            game,
            [sourceProfile],
            id => string.Equals(id, "asa", StringComparison.OrdinalIgnoreCase) ? game : null,
            new ServerDuplicateOptions { NewName = "Cloned Scorched", NewMapName = "ScorchedEarth_WP", IncludeSavegames = false },
            checkSystemLocalPorts: false);

        Assert.NotEqual(sourceProfile.Id, cloneNoSaves.Id);
        Assert.Equal("Cloned Scorched", cloneNoSaves.Name);
        Assert.Equal("ScorchedEarth_WP", cloneNoSaves.MapName);
        Assert.Equal(string.Empty, cloneNoSaves.CustomBackupDirectory);
        Assert.Equal(7779, cloneNoSaves.GamePort);
        Assert.Equal(27017, cloneNoSaves.QueryPort);
        Assert.Equal(27022, cloneNoSaves.RconPort);
        Assert.Equal("928597,928793", cloneNoSaves.Mods);

        var clonedGus = Path.Combine(cloneNoSaves.InstallDirectory, "ShooterGame", "Saved", "Config", "WindowsServer", "GameUserSettings.ini");
        Assert.True(File.Exists(clonedGus));
        Assert.Contains("SessionName=Cloned Scorched", await File.ReadAllTextAsync(clonedGus));
        Assert.False(File.Exists(Path.Combine(cloneNoSaves.InstallDirectory, "ShooterGame", "Saved", "SavedArks", "TheIsland_WP.ark")));

        // 2) Opt-in Savegames: copies savegames when IncludeSavegames = true
        var cloneWithSaves = await dupService.DuplicateServerAsync(
            sourceProfile,
            game,
            [sourceProfile, cloneNoSaves],
            id => string.Equals(id, "asa", StringComparison.OrdinalIgnoreCase) ? game : null,
            new ServerDuplicateOptions { NewName = "Cloned WithSaves", IncludeSavegames = true },
            checkSystemLocalPorts: false);

        Assert.Equal(7781, cloneWithSaves.GamePort);
        Assert.True(File.Exists(Path.Combine(cloneWithSaves.InstallDirectory, "ShooterGame", "Saved", "SavedArks", "TheIsland_WP.ark")));
    }

    [Fact]
    public void ConsoleCommandHistory_NavigatesUpDownPreservesDraftAndDeduplicates()
    {
        var history = new ConsoleCommandHistory(maxEntries: 50);

        Assert.Null(history.NavigateUp("draft"));
        history.Record("ListPlayers");
        history.Record("ListPlayers"); // consecutive duplicate skipped
        history.Record("SaveWorld");

        Assert.Equal(2, history.Count);
        Assert.Equal("SaveWorld", history.NavigateUp("Broadc"));
        Assert.Equal("ListPlayers", history.NavigateUp("SaveWorld"));
        Assert.Equal("ListPlayers", history.NavigateUp("ListPlayers")); // clamped at top
        Assert.Equal("SaveWorld", history.NavigateDown());
        Assert.Equal("Broadc", history.NavigateDown()); // draft restored at bottom
        Assert.Null(history.NavigateDown());
    }
}

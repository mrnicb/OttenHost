using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.Services.Storage;
using Xunit;

namespace OttenHost.Tests;

public sealed class TrashServiceTests : IDisposable
{
    private readonly string _rootDir;
    private readonly AppPaths _paths;
    private readonly JsonDataStore _dataStore;
    private readonly TrashService _trashService;

    public TrashServiceTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "OttenHostTrashTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(explicitDataRoot: _rootDir);
        _paths.EnsureDirectoriesExist();
        _dataStore = new JsonDataStore(_paths);
        _trashService = new TrashService(_paths, _dataStore);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_rootDir))
                Directory.Delete(_rootDir, recursive: true);
        }
        catch
        {
            // Ignore cleanup lock in temp
        }
    }

    [Fact]
    public void MoveToTrash_PersistsEntryAndLeavesDiskFilesUntouched()
    {
        var serverDir = Path.Combine(_paths.DefaultServersDir, "ASA_Island");
        Directory.CreateDirectory(serverDir);
        var saveFile = Path.Combine(serverDir, "TheIsland_WP.ark");
        File.WriteAllText(saveFile, "save-payload");

        var backupDir = Path.Combine(_paths.DefaultBackupsDir, "ASA_Island");
        Directory.CreateDirectory(backupDir);
        var backupZip = Path.Combine(backupDir, "backup1.zip");
        File.WriteAllText(backupZip, "zip-payload");

        var profile = new ServerProfile
        {
            Id = "srv-1",
            Name = "ASA Island",
            GameId = "asa",
            InstallDirectory = serverDir,
            ClusterId = "cluster-alpha"
        };

        var entry = _trashService.MoveToTrash(profile, new AppSettings(), backupDir);

        Assert.False(entry.IsInPlaceLinked);
        Assert.Equal("cluster-alpha", entry.PreviousClusterId);
        Assert.Single(_trashService.GetAll());
        Assert.True(File.Exists(saveFile));
        Assert.True(File.Exists(backupZip));
    }

    [Fact]
    public void Restore_RemovesFromTrashAndReturnsProfile()
    {
        var profile = new ServerProfile
        {
            Id = "srv-restore",
            Name = "Palworld Dedicated",
            GameId = "palworld",
            InstallDirectory = Path.Combine(_paths.DefaultServersDir, "Pal1")
        };

        var entry = _trashService.MoveToTrash(profile, new AppSettings(), Path.Combine(_paths.DefaultBackupsDir, "Pal1"));
        Assert.Single(_trashService.GetAll());

        var restored = _trashService.Restore(entry.Id);

        Assert.NotNull(restored);
        Assert.Equal("srv-restore", restored!.Id);
        Assert.Equal("Palworld Dedicated", restored.Name);
        Assert.Empty(_trashService.GetAll());
    }

    [Fact]
    public void DetermineIsInPlaceLinked_DistinguishesManagedFromInPlaceAndSteamApps()
    {
        var settings = new AppSettings { DefaultServersDirectory = _paths.DefaultServersDir };

        var managed = new ServerProfile { InstallDirectory = Path.Combine(_paths.DefaultServersDir, "MyServer") };
        var steamClient = new ServerProfile { InstallDirectory = @"D:\SteamLibrary\steamapps\common\PalServer" };
        var externalFolder = new ServerProfile { InstallDirectory = Path.Combine(_rootDir, "ExternalAsam", "ASA") };
        var steamInsideManaged = new ServerProfile { InstallDirectory = Path.Combine(_paths.DefaultServersDir, "steamapps", "common", "ASA") };

        Assert.False(_trashService.DetermineIsInPlaceLinked(managed, settings));
        Assert.True(_trashService.DetermineIsInPlaceLinked(steamClient, settings));
        Assert.True(_trashService.DetermineIsInPlaceLinked(externalFolder, settings));
        Assert.True(_trashService.DetermineIsInPlaceLinked(steamInsideManaged, settings));
    }

    [Fact]
    public async Task DeletePermanentlyAsync_DeletesInstallAndBackupFoldersWhenRequested()
    {
        var installDir = Path.Combine(_rootDir, "deletable_server");
        var subDir = Path.Combine(installDir, "Saved");
        Directory.CreateDirectory(subDir);
        File.WriteAllText(Path.Combine(subDir, "world.sav"), "12345");

        var backupDir = Path.Combine(_rootDir, "deletable_backups");
        Directory.CreateDirectory(backupDir);
        File.WriteAllText(Path.Combine(backupDir, "b1.zip"), "zip");

        var profile = new ServerProfile
        {
            Id = "srv-del",
            Name = "Delete Me",
            InstallDirectory = installDir
        };

        var entry = _trashService.MoveToTrash(profile, new AppSettings(), backupDir);
        var result = await _trashService.DeletePermanentlyAsync(entry.Id, deleteInstallFolder: true, deleteBackups: true);

        Assert.True(result.ProfileRemoved);
        Assert.True(result.InstallFolderDeleted);
        Assert.True(result.BackupFolderDeleted);
        Assert.False(Directory.Exists(installDir));
        Assert.False(Directory.Exists(backupDir));
        Assert.Empty(_trashService.GetAll());
    }

    [Fact]
    public async Task DeletePermanentlyAsync_KeepsFilesWhenOnlyProfileRemoved()
    {
        var installDir = Path.Combine(_rootDir, "keep_server");
        Directory.CreateDirectory(installDir);
        var markerFile = Path.Combine(installDir, "keep.txt");
        File.WriteAllText(markerFile, "important");

        var profile = new ServerProfile
        {
            Id = "srv-keep",
            Name = "Keep Files",
            InstallDirectory = installDir
        };

        var entry = _trashService.MoveToTrash(profile, new AppSettings(), Path.Combine(_rootDir, "keep_backups"));
        var result = await _trashService.DeletePermanentlyAsync(entry.Id, deleteInstallFolder: false, deleteBackups: false);

        Assert.True(result.ProfileRemoved);
        Assert.False(result.InstallFolderDeleted);
        Assert.True(File.Exists(markerFile));
        Assert.Empty(_trashService.GetAll());
    }

    [Fact]
    public void IsPathSafeToDelete_BlocksDriveRootSystemAndSteamAppsCommonPaths()
    {
        var unsafePaths = new[]
        {
            "",
            @"C:\",
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            @"D:\SteamLibrary\steamapps\common",
            @"D:\SteamLibrary\steamapps",
            _paths.DataRoot,
            _paths.DefaultServersDir,
            _paths.DefaultBackupsDir
        };

        foreach (var unsafePath in unsafePaths)
        {
            var safe = _trashService.IsPathSafeToDelete(unsafePath, out var reason);
            Assert.False(safe, $"Expected path to be blocked: '{unsafePath}'");
            Assert.False(string.IsNullOrWhiteSpace(reason));
        }

        var allowedServerDir = Path.Combine(_paths.DefaultServersDir, "ASA_Center");
        Assert.True(_trashService.IsPathSafeToDelete(allowedServerDir, out var allowedReason), allowedReason);
    }

    [Fact]
    public async Task CalculateDirectorySizeAsync_ReturnsExactByteSize()
    {
        var dir = Path.Combine(_rootDir, "size_check");
        Directory.CreateDirectory(Path.Combine(dir, "nested"));
        await File.WriteAllBytesAsync(Path.Combine(dir, "a.bin"), new byte[1200]);
        await File.WriteAllBytesAsync(Path.Combine(dir, "nested", "b.bin"), new byte[848]);

        var size = await _trashService.CalculateDirectorySizeAsync(dir);
        var missing = await _trashService.CalculateDirectorySizeAsync(Path.Combine(_rootDir, "does_not_exist"));

        Assert.Equal(2048L, size);
        Assert.Null(missing);
    }
}

using OttenHost.Services.Storage;
using Xunit;

namespace OttenHost.Tests;

public sealed class DiskSpacePreflightServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly DiskSpacePreflightService _service = new();

    public DiskSpacePreflightServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"OttenHost_DiskPreflight_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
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
            // Ignore transient cleanup locks
        }
    }

    [Fact]
    public void CheckFreeSpace_ExistingLocalDirectory_ReportsDriveAndAvailableBytes()
    {
        var result = _service.CheckFreeSpace(_tempRoot, requiredBytes: 1);

        Assert.True(result.IsSufficient);
        Assert.False(string.IsNullOrWhiteSpace(result.DriveName));
        Assert.True(result.AvailableBytes > 0);
        Assert.Equal(1, result.RequiredBytes);
    }

    [Fact]
    public void CheckFreeSpace_RequirementExceedingAvailableSpace_ReturnsInsufficient()
    {
        var result = _service.CheckFreeSpace(_tempRoot, requiredBytes: long.MaxValue);

        Assert.False(result.IsSufficient);
        Assert.False(string.IsNullOrWhiteSpace(result.DriveName));
        Assert.Equal(long.MaxValue, result.RequiredBytes);
        Assert.True(result.AvailableBytes < result.RequiredBytes);
    }

    [Fact]
    public void CheckFreeSpace_NonExistentSubdirectoryOnValidDrive_ResolvesDriveRoot()
    {
        var missingPath = Path.Combine(_tempRoot, "not-created-yet", "nested", "server");

        var result = _service.CheckFreeSpace(missingPath, requiredBytes: 1024);

        Assert.True(result.IsSufficient);
        Assert.False(string.IsNullOrWhiteSpace(result.DriveName));
        Assert.True(result.AvailableBytes >= 1024);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"\\nonexistent-host\share\staging")]
    [InlineData("//nonexistent-host/share/staging")]
    [InlineData("invalid|path*with?chars")]
    public void CheckFreeSpace_UncEmptyOrInvalidPath_ReturnsSufficientWithoutThrowing(string path)
    {
        var result = _service.CheckFreeSpace(path, requiredBytes: 1024 * 1024);

        Assert.True(result.IsSufficient);
        Assert.Equal(1024 * 1024, result.RequiredBytes);
    }

    [Fact]
    public void CheckFreeSpace_NegativeRequirement_ClampsRequiredBytesToZero()
    {
        var result = _service.CheckFreeSpace(_tempRoot, requiredBytes: -500);

        Assert.True(result.IsSufficient);
        Assert.Equal(0, result.RequiredBytes);
    }

    [Fact]
    public async Task CalculateDirectorySizeAsync_SumsNestedFilesAndCountsAccurately()
    {
        var stagingDir = Path.Combine(_tempRoot, "cache", "steam-staging");
        var subDirA = Path.Combine(stagingDir, "2430930");
        var subDirB = Path.Combine(subDirA, "ShooterGame", "Binaries");
        Directory.CreateDirectory(subDirB);

        await File.WriteAllBytesAsync(Path.Combine(stagingDir, "state.json"), new byte[120]);
        await File.WriteAllBytesAsync(Path.Combine(subDirA, "pak0.bin"), new byte[4096]);
        await File.WriteAllBytesAsync(Path.Combine(subDirB, "server.exe"), new byte[2500]);

        var (totalBytes, fileCount) = await _service.CalculateDirectorySizeAsync(stagingDir);

        Assert.Equal(120 + 4096 + 2500, totalBytes);
        Assert.Equal(3, fileCount);
    }

    [Fact]
    public async Task CalculateDirectorySizeAsync_MissingOrEmptyDirectory_ReturnsZero()
    {
        var missing = await _service.CalculateDirectorySizeAsync(Path.Combine(_tempRoot, "does-not-exist"));
        Assert.Equal((0L, 0), missing);

        var emptyDir = Path.Combine(_tempRoot, "empty");
        Directory.CreateDirectory(emptyDir);
        var empty = await _service.CalculateDirectorySizeAsync(emptyDir);
        Assert.Equal((0L, 0), empty);
    }

    [Fact]
    public async Task ClearDirectoryContentsAsync_DeletesNestedAndReadOnlyFiles_KeepsRootIntact_AndReturnsFreedBytes()
    {
        var stagingDir = Path.Combine(_tempRoot, "cache", "steam-staging");
        var nestedDir = Path.Combine(stagingDir, "app_123", "sub");
        Directory.CreateDirectory(nestedDir);

        var rootFile = Path.Combine(stagingDir, "index.json");
        var nestedFile = Path.Combine(nestedDir, "chunk.dat");
        var readOnlyFile = Path.Combine(nestedDir, "readonly.pak");

        await File.WriteAllBytesAsync(rootFile, new byte[512]);
        await File.WriteAllBytesAsync(nestedFile, new byte[2048]);
        await File.WriteAllBytesAsync(readOnlyFile, new byte[1024]);
        File.SetAttributes(readOnlyFile, FileAttributes.ReadOnly);

        var freed = await _service.ClearDirectoryContentsAsync(stagingDir);

        Assert.Equal(512 + 2048 + 1024, freed);
        Assert.True(Directory.Exists(stagingDir));
        Assert.Empty(Directory.GetFileSystemEntries(stagingDir));

        var (remainingBytes, remainingFiles) = await _service.CalculateDirectorySizeAsync(stagingDir);
        Assert.Equal(0L, remainingBytes);
        Assert.Equal(0, remainingFiles);
    }

    [Fact]
    public async Task ClearDirectoryContentsAsync_NonExistentSafeDirectory_ReturnsZero()
    {
        var nonExistent = Path.Combine(_tempRoot, "cache", "missing-staging");

        var freed = await _service.ClearDirectoryContentsAsync(nonExistent);

        Assert.Equal(0L, freed);
        Assert.False(Directory.Exists(nonExistent));
    }

    [Fact]
    public async Task ClearDirectoryContentsAsync_RefusesEmptyDriveRootAndSystemPaths()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.ClearDirectoryContentsAsync(string.Empty));
        await Assert.ThrowsAsync<ArgumentException>(() => _service.ClearDirectoryContentsAsync("   "));

        var driveRoot = Path.GetPathRoot(_tempRoot)!;
        await Assert.ThrowsAsync<ArgumentException>(() => _service.ClearDirectoryContentsAsync(driveRoot));

        var tempRoot = Path.GetTempPath();
        await Assert.ThrowsAsync<ArgumentException>(() => _service.ClearDirectoryContentsAsync(tempRoot));

        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windowsDir))
            await Assert.ThrowsAsync<ArgumentException>(() => _service.ClearDirectoryContentsAsync(windowsDir));
    }

    [Theory]
    [InlineData(-42, "0 B")]
    [InlineData(0, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(512 * 1024, "512 KB")]
    [InlineData(14_889_779, "14.2 MB")]
    [InlineData(3_704_409_293, "3.45 GB")]
    [InlineData(1_099_511_627_776, "1.00 TB")]
    public void FormatByteSize_FormatsExpectedUnits(long bytes, string expected)
    {
        Assert.Equal(expected, DiskSpacePreflightService.FormatByteSize(bytes));
    }

    [Theory]
    [InlineData("asa", 15L)]
    [InlineData("ASA", 15L)]
    [InlineData("7dtd", 15L)]
    [InlineData("satisfactory", 12L)]
    [InlineData("palworld", 6L)]
    [InlineData("custom-game", 5L)]
    [InlineData(null, 5L)]
    public void EstimateSteamCmdFreshInstallBytes_ReturnsPerGameMinimums(string? gameId, long expectedGb)
    {
        Assert.Equal(expectedGb * DiskSpacePreflightService.OneGigabyte,
            DiskSpacePreflightService.EstimateSteamCmdFreshInstallBytes(gameId));
    }

    [Fact]
    public void EstimateSteamCmdRequiredBytes_UsesHeadroomForExistingInstall_AndFreshMinimumForNew()
    {
        Assert.Equal(DiskSpacePreflightService.SteamCmdUpdateHeadroomBytes,
            DiskSpacePreflightService.EstimateSteamCmdRequiredBytes("asa", isExistingInstall: true));
        Assert.Equal(15L * DiskSpacePreflightService.OneGigabyte,
            DiskSpacePreflightService.EstimateSteamCmdRequiredBytes("asa", isExistingInstall: false));
    }

    [Fact]
    public async Task HasExistingDirectoryContent_DetectsEmptyVsNonEmptyDirectories()
    {
        var missing = Path.Combine(_tempRoot, "missing-install");
        Assert.False(DiskSpacePreflightService.HasExistingDirectoryContent(missing));

        var empty = Path.Combine(_tempRoot, "empty-install");
        Directory.CreateDirectory(empty);
        Assert.False(DiskSpacePreflightService.HasExistingDirectoryContent(empty));

        await File.WriteAllBytesAsync(Path.Combine(empty, "server.exe"), new byte[16]);
        Assert.True(DiskSpacePreflightService.HasExistingDirectoryContent(empty));
    }

    [Fact]
    public async Task EstimateBackupRequiredBytesAsync_SumsSavesAndConfigsAndHonorsFloor()
    {
        var savesDir = Path.Combine(_tempRoot, "saves");
        Directory.CreateDirectory(savesDir);
        await File.WriteAllBytesAsync(Path.Combine(savesDir, "world.sav"), new byte[4096]);

        var cfgFile = Path.Combine(_tempRoot, "server.properties");
        await File.WriteAllBytesAsync(cfgFile, new byte[512]);

        var withSmallFloor = await _service.EstimateBackupRequiredBytesAsync(
            [savesDir, savesDir],
            [cfgFile, cfgFile],
            minimumBytes: 1024);
        Assert.Equal(4096 + 512, withSmallFloor);

        var withDefaultFloor = await _service.EstimateBackupRequiredBytesAsync(
            [savesDir],
            [cfgFile]);
        Assert.Equal(DiskSpacePreflightService.DefaultMinimumHeadroomBytes, withDefaultFloor);
    }

    [Fact]
    public async Task EstimateArchiveRequiredBytesAsync_DistinguishesFullVsCompactMode()
    {
        var installDir = Path.Combine(_tempRoot, "server-root");
        var savesDir = Path.Combine(installDir, "Saved");
        Directory.CreateDirectory(savesDir);

        await File.WriteAllBytesAsync(Path.Combine(installDir, "game-binary.pak"), new byte[8192]);
        await File.WriteAllBytesAsync(Path.Combine(savesDir, "world.sav"), new byte[2048]);

        var fullEstimate = await _service.EstimateArchiveRequiredBytesAsync(
            installDir, [savesDir], isFullMode: true, minimumBytes: 1024);
        Assert.Equal(8192 + 2048, fullEstimate);

        var compactEstimate = await _service.EstimateArchiveRequiredBytesAsync(
            installDir, [savesDir], isFullMode: false, minimumBytes: 1024);
        Assert.Equal(2048, compactEstimate);

        var flooredCompact = await _service.EstimateArchiveRequiredBytesAsync(
            installDir, [savesDir], isFullMode: false);
        Assert.Equal(DiskSpacePreflightService.DefaultMinimumHeadroomBytes, flooredCompact);
    }

    [Fact]
    public void CheckGroupedFreeSpace_AggregatesAdditiveAndHeadroomRequirementsPerDrive()
    {
        var pathA = Path.Combine(_tempRoot, "a");
        var pathB = Path.Combine(_tempRoot, "b");
        var pathC = Path.Combine(_tempRoot, "c");

        var results = _service.CheckGroupedFreeSpace(
        [
            (pathA, 1_000_000L, true),
            (pathB, 2_000_000L, true),
            (pathC, 500_000L, false),
            (pathA, 900_000L, false),
            (@"\\unc\share\ignored", 999_999_999L, true)
        ]);

        var single = Assert.Single(results);
        Assert.Equal(1_000_000L + 2_000_000L + 900_000L, single.RequiredBytes);
        Assert.False(string.IsNullOrWhiteSpace(single.DriveName));
    }

    [Theory]
    [InlineData("SteamCMD", "SteamCMD prüfen / laden", true)]
    [InlineData("Bulk-Update", "Update ASA (3)", true)]
    [InlineData("Update", "Update: MyServer", true)]
    [InlineData("Installation", "Installiere ASA Server #1", true)]
    [InlineData("Cluster", "Cluster-Update: Main (2)", true)]
    [InlineData("Custom", "Staging sync for Palworld", true)]
    [InlineData("Backup", "Backup: MyServer", false)]
    [InlineData("Bulk-Backup", "Alle sichern: Alle (2)", false)]
    [InlineData("Cluster", "Cluster starten: Main (2)", false)]
    [InlineData("App-Update", "Lade OttenHost v0.7.0", false)]
    [InlineData("Minecraft", "Installiere Paper 1.21.4 (MC)", false)]
    public void IsSteamOrStagingJob_ClassifiesActiveJobsAccurately(string category, string title, bool expected)
    {
        Assert.Equal(expected, DiskSpacePreflightService.IsSteamOrStagingJob(category, title));
    }
}

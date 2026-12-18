using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.Services.Storage;
using Xunit;

namespace OttenHost.Tests;

public sealed class JsonDataStoreTests : IDisposable
{
    private readonly string _tempRoot;

    public JsonDataStoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ottenhost-store-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void SaveAndLoad_CreatesRollingBackupsAndRecoversFromCorruptedPrimaryJson()
    {
        var paths = new AppPaths(explicitDataRoot: _tempRoot);
        var store = new JsonDataStore(paths);

        store.SaveProfiles([new ServerProfile { Id = "s1", Name = "First" }]);
        store.SaveProfiles([new ServerProfile { Id = "s1", Name = "Second" }]);
        store.SaveProfiles([new ServerProfile { Id = "s1", Name = "Third" }]);
        store.SaveProfiles([new ServerProfile { Id = "s1", Name = "Fourth" }]);

        Assert.True(File.Exists(paths.ProfilesFile + ".bak1"));
        Assert.True(File.Exists(paths.ProfilesFile + ".bak2"));
        Assert.True(File.Exists(paths.ProfilesFile + ".bak3"));

        // Corrupt primary profiles.json
        File.WriteAllText(paths.ProfilesFile, "{ broken json !!!");

        var loaded = store.LoadProfiles(out var recoveredFromBackup);

        Assert.True(recoveredFromBackup);
        var restored = Assert.Single(loaded);
        Assert.Equal("Third", restored.Name);
    }

    [Fact]
    public void RuntimeState_SavesAndLoadsTrackedProcessesAtomically()
    {
        var paths = new AppPaths(explicitDataRoot: _tempRoot);
        var store = new JsonDataStore(paths);

        var entry = new TrackedProcessEntry
        {
            ServerId = "asa-1",
            Pid = 12345,
            ExecutablePath = @"C:\Servers\ASA\ArkAscendedServer.exe",
            InstallDirectory = @"C:\Servers\ASA",
            ProcessName = "ArkAscendedServer",
            StartTimeUtcTicks = 638000000000000000L
        };

        store.SaveRuntimeState([entry]);
        var loaded = store.LoadRuntimeState();

        var item = Assert.Single(loaded);
        Assert.Equal(12345, item.Pid);
        Assert.Equal("asa-1", item.ServerId);
        Assert.Equal(entry.StartTimeUtcTicks, item.StartTimeUtcTicks);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

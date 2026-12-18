using OttenHost.Core;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Blueprints;
using OttenHost.Services.Clusters;
using OttenHost.Services.Config;
using OttenHost.Services.Storage;
using Xunit;

namespace OttenHost.Tests;

public sealed class ClusterServiceTests : IDisposable
{
    private readonly string _rootDir;
    private readonly AppPaths _paths;
    private readonly JsonDataStore _dataStore;
    private readonly TrashService _trashService;
    private readonly ConfigFileService _configService;
    private readonly ProfileConfigSyncService _syncService;
    private readonly BlueprintService _blueprintService;
    private readonly ClusterService _clusterService;
    private readonly IGameDefinition _asaGame = new ArkAscendedGameDefinition();

    public ClusterServiceTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "OttenHostClusterTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(explicitDataRoot: _rootDir);
        _paths.EnsureDirectoriesExist();
        _dataStore = new JsonDataStore(_paths);
        _trashService = new TrashService(_paths, _dataStore);
        _configService = new ConfigFileService();
        _syncService = new ProfileConfigSyncService(_configService);
        _blueprintService = new BlueprintService(_paths, _configService, _syncService);
        _clusterService = new ClusterService(_dataStore, _syncService, _blueprintService, _trashService);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_rootDir))
                Directory.Delete(_rootDir, recursive: true);
        }
        catch { }
    }

    private ServerProfile CreateAsaProfileWithIni(string id, string name, string? initialMods = null)
    {
        var dir = Path.Combine(_paths.DefaultServersDir, id);
        var iniPath = Path.Combine(dir, "ShooterGame", "Saved", "Config", "WindowsServer", "GameUserSettings.ini");
        Directory.CreateDirectory(Path.GetDirectoryName(iniPath)!);
        File.WriteAllText(iniPath, $"[SessionSettings]\nSessionName={name}\n\n[ServerSettings]\nActiveMods={initialMods ?? ""}\nClusterId=\n");

        return new ServerProfile
        {
            Id = id,
            Name = name,
            GameId = "asa",
            InstallDirectory = dir,
            Mods = initialMods ?? string.Empty
        };
    }

    [Fact]
    public void AssignServer_SyncsClusterIdAndConfig_AndExcludesTrashedMembers()
    {
        var srv1 = CreateAsaProfileWithIni("asa-1", "Island");
        var srv2 = CreateAsaProfileWithIni("asa-2", "Scorched");

        var cluster = new ClusterDefinition
        {
            Name = "Main Cluster",
            ClusterId = "OttenCrossArk",
            ClusterDirectory = Path.Combine(_rootDir, "ClusterShared"),
            StartStaggerSeconds = 45
        };

        _clusterService.SaveCluster(cluster);
        _clusterService.AssignServer(cluster, srv1, _asaGame, syncConfigs: true);
        _clusterService.AssignServer(cluster, srv2, _asaGame, syncConfigs: true);

        Assert.Equal("OttenCrossArk", srv1.ClusterId);
        Assert.Equal(cluster.ClusterDirectory, srv1.ClusterDirectory);

        var ini1 = File.ReadAllText(Path.Combine(srv1.InstallDirectory, "ShooterGame", "Saved", "Config", "WindowsServer", "GameUserSettings.ini"));
        Assert.Contains("ClusterId=OttenCrossArk", ini1);

        // Move srv2 to trash -> must be ignored in GetActiveClusterServers
        _trashService.MoveToTrash(srv2, new AppSettings(), Path.Combine(_paths.DefaultBackupsDir, srv2.Name));
        var active = _clusterService.GetActiveClusterServers(cluster, [srv1, srv2]);

        var onlyActive = Assert.Single(active);
        Assert.Equal("asa-1", onlyActive.Id);
    }

    [Fact]
    public void ApplyModSync_AndBlueprintSync_UpdateAllActiveClusterMembersWithBak()
    {
        var srv1 = CreateAsaProfileWithIni("asa-a", "Center", "111");
        var srv2 = CreateAsaProfileWithIni("asa-b", "Rag", "222");

        var cluster = new ClusterDefinition
        {
            Name = "Sync Cluster",
            ClusterId = "SyncCluster01",
            ClusterDirectory = Path.Combine(_rootDir, "SyncClusterDir")
        };

        _clusterService.SaveCluster(cluster);
        _clusterService.AssignServer(cluster, srv1, _asaGame);
        _clusterService.AssignServer(cluster, srv2, _asaGame);

        var diffs = _clusterService.PreviewModSync(cluster, "928597, 928793", [srv1, srv2]);
        Assert.Equal(2, diffs.Count);

        var modSyncedCount = _clusterService.ApplyModSync(cluster, "928597, 928793", [srv1, srv2], _ => _asaGame);
        Assert.Equal(2, modSyncedCount);
        Assert.Equal("928597,928793", srv1.Mods);
        Assert.Equal("928597,928793", srv2.Mods);
        Assert.True(File.Exists(Path.Combine(srv1.InstallDirectory, "ShooterGame", "Saved", "Config", "WindowsServer", "GameUserSettings.ini.bak")));

        var bp = new ServerBlueprint
        {
            Name = "Cluster QoL",
            GameId = "asa",
            ModIds = "928597,928793,929420",
            ProfileOverrides = new BlueprintProfileOverrides { MaxPlayers = 42 }
        };

        var bpSynced = _clusterService.ApplyBlueprintSync(cluster, bp, [srv1, srv2], _ => _asaGame);
        Assert.Equal(2, bpSynced);
        Assert.Equal(42, srv1.MaxPlayers);
        Assert.Equal(42, srv2.MaxPlayers);
        Assert.Equal("928597,928793,929420", srv1.Mods);
    }
}

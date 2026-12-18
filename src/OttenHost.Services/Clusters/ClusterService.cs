using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Services.Blueprints;
using OttenHost.Services.Config;
using OttenHost.Services.Mods;
using OttenHost.Services.Storage;

namespace OttenHost.Services.Clusters;

/// <summary>
/// Manages ASA Cross-ARK cluster definitions, server membership, config synchronization,
/// blueprint/mod rollouts, and trash exclusion.
/// </summary>
public sealed class ClusterService
{
    private readonly JsonDataStore _dataStore;
    private readonly ProfileConfigSyncService _syncService;
    private readonly BlueprintService _blueprintService;
    private readonly TrashService? _trashService;
    private readonly object _clusterLock = new();

    public ClusterService(
        JsonDataStore dataStore,
        ProfileConfigSyncService syncService,
        BlueprintService blueprintService,
        TrashService? trashService = null)
    {
        _dataStore = dataStore;
        _syncService = syncService;
        _blueprintService = blueprintService;
        _trashService = trashService;
    }

    public List<ClusterDefinition> GetAll() => GetAll(out _);

    public List<ClusterDefinition> GetAll(out bool recoveredFromBackup)
    {
        lock (_clusterLock)
        {
            return _dataStore.LoadClusters(out recoveredFromBackup)
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public ClusterDefinition? GetById(string clusterId)
    {
        if (string.IsNullOrWhiteSpace(clusterId))
            return null;

        lock (_clusterLock)
        {
            return _dataStore.LoadClusters()
                .FirstOrDefault(c => string.Equals(c.Id, clusterId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void SaveCluster(ClusterDefinition cluster)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        if (string.IsNullOrWhiteSpace(cluster.Id))
            cluster.Id = Guid.NewGuid().ToString("N");

        cluster.Name = string.IsNullOrWhiteSpace(cluster.Name) ? "ASA Cluster" : cluster.Name.Trim();
        cluster.ClusterId = cluster.ClusterId.Trim();
        cluster.ClusterDirectory = cluster.ClusterDirectory.Trim();
        cluster.StartStaggerSeconds = Math.Clamp(cluster.StartStaggerSeconds, 0, 600);
        cluster.ServerIds = cluster.ServerIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        lock (_clusterLock)
        {
            var all = _dataStore.LoadClusters();
            var idx = all.FindIndex(c => string.Equals(c.Id, cluster.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
                all[idx] = cluster;
            else
                all.Add(cluster);

            _dataStore.SaveClusters(all);
        }
    }

    public void DeleteCluster(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return;

        lock (_clusterLock)
        {
            var all = _dataStore.LoadClusters();
            all.RemoveAll(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
            _dataStore.SaveClusters(all);
        }
    }

    public List<ServerProfile> GetActiveClusterServers(ClusterDefinition cluster, IEnumerable<ServerProfile> allProfiles)
    {
        var trashedIds = _trashService?.GetAll()
            .Select(t => t.Profile.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var memberIds = cluster.ServerIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return allProfiles
            .Where(p => memberIds.Contains(p.Id) && !trashedIds.Contains(p.Id))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void AssignServer(
        ClusterDefinition cluster,
        ServerProfile profile,
        IGameDefinition? game,
        bool syncConfigs = true)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        ArgumentNullException.ThrowIfNull(profile);

        lock (_clusterLock)
        {
            var all = _dataStore.LoadClusters();
            foreach (var other in all)
            {
                if (!string.Equals(other.Id, cluster.Id, StringComparison.OrdinalIgnoreCase))
                    other.ServerIds.RemoveAll(id => string.Equals(id, profile.Id, StringComparison.OrdinalIgnoreCase));
            }

            if (!cluster.ServerIds.Contains(profile.Id, StringComparer.OrdinalIgnoreCase))
                cluster.ServerIds.Add(profile.Id);

            var idx = all.FindIndex(c => string.Equals(c.Id, cluster.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) all[idx] = cluster;
            else all.Add(cluster);

            _dataStore.SaveClusters(all);
        }

        profile.ClusterId = cluster.ClusterId;
        profile.ClusterDirectory = cluster.ClusterDirectory;

        if (syncConfigs && game is not null)
            _syncService.SyncProfileToConfigs(profile, game);
    }

    public void UnassignServer(
        ClusterDefinition cluster,
        ServerProfile profile,
        IGameDefinition? game,
        bool clearClusterFields = true,
        bool syncConfigs = true)
    {
        ArgumentNullException.ThrowIfNull(cluster);
        ArgumentNullException.ThrowIfNull(profile);

        cluster.ServerIds.RemoveAll(id => string.Equals(id, profile.Id, StringComparison.OrdinalIgnoreCase));
        SaveCluster(cluster);

        if (clearClusterFields)
        {
            profile.ClusterId = string.Empty;
            profile.ClusterDirectory = string.Empty;
            if (syncConfigs && game is not null)
                _syncService.SyncProfileToConfigs(profile, game);
        }
    }

    public int SyncClusterSettingsToMembers(
        ClusterDefinition cluster,
        IEnumerable<ServerProfile> allProfiles,
        Func<string, IGameDefinition?> resolveGame)
    {
        var active = GetActiveClusterServers(cluster, allProfiles);
        var updated = 0;

        foreach (var profile in active)
        {
            profile.ClusterId = cluster.ClusterId;
            profile.ClusterDirectory = cluster.ClusterDirectory;

            var game = resolveGame(profile.GameId);
            if (game is not null)
                _syncService.SyncProfileToConfigs(profile, game);

            updated++;
        }

        return updated;
    }

    public List<ClusterSyncDiffItem> PreviewModSync(
        ClusterDefinition cluster,
        string modIds,
        IEnumerable<ServerProfile> allProfiles)
    {
        var normalizedNew = string.Join(",", ModManagerService.ParseBulkModIds(modIds));
        var active = GetActiveClusterServers(cluster, allProfiles);
        var diffs = new List<ClusterSyncDiffItem>();

        foreach (var profile in active)
        {
            if (!string.Equals(profile.Mods?.Trim() ?? string.Empty, normalizedNew, StringComparison.Ordinal))
            {
                diffs.Add(new ClusterSyncDiffItem
                {
                    ServerId = profile.Id,
                    ServerName = profile.Name,
                    Scope = "Mods",
                    Key = "ActiveMods",
                    OldValue = string.IsNullOrWhiteSpace(profile.Mods) ? "(keine)" : profile.Mods,
                    NewValue = string.IsNullOrWhiteSpace(normalizedNew) ? "(keine)" : normalizedNew
                });
            }
        }

        return diffs;
    }

    public int ApplyModSync(
        ClusterDefinition cluster,
        string modIds,
        IEnumerable<ServerProfile> allProfiles,
        Func<string, IGameDefinition?> resolveGame,
        IReadOnlyList<AsaModEntry>? structuredMods = null)
    {
        var parsedIds = ModManagerService.ParseBulkModIds(modIds);
        var normalizedNew = string.Join(",", parsedIds);
        var active = GetActiveClusterServers(cluster, allProfiles);
        var updated = 0;

        foreach (var profile in active)
        {
            profile.Mods = normalizedNew;
            if (structuredMods is not null)
            {
                profile.AsaMods = structuredMods.Select(m => new AsaModEntry
                {
                    ModId = m.ModId,
                    Name = m.Name,
                    Note = m.Note,
                    IconUrl = m.IconUrl,
                    Enabled = m.Enabled
                }).ToList();
            }
            else
            {
                profile.AsaMods = parsedIds.Select(id => new AsaModEntry
                {
                    ModId = id,
                    Name = ModManagerService.GetBuiltInCatalog().TryGetValue(id, out var meta) ? meta.Name : $"Mod {id}",
                    Note = ModManagerService.GetBuiltInCatalog().TryGetValue(id, out var metaNote) ? metaNote.Summary : string.Empty,
                    Enabled = true
                }).ToList();
            }

            var game = resolveGame(profile.GameId);
            if (game is not null)
                _syncService.SyncProfileToConfigs(profile, game);

            updated++;
        }

        return updated;
    }

    public List<ClusterSyncDiffItem> PreviewBlueprintSync(
        ClusterDefinition cluster,
        ServerBlueprint blueprint,
        IEnumerable<ServerProfile> allProfiles,
        Func<string, IGameDefinition?> resolveGame)
    {
        var active = GetActiveClusterServers(cluster, allProfiles);
        var diffs = new List<ClusterSyncDiffItem>();

        foreach (var profile in active)
        {
            var game = resolveGame(profile.GameId);
            if (game is null) continue;

            var serverDiffs = _blueprintService.PreviewApply(blueprint, profile, game);
            foreach (var d in serverDiffs)
            {
                diffs.Add(new ClusterSyncDiffItem
                {
                    ServerId = profile.Id,
                    ServerName = profile.Name,
                    Scope = d.Scope,
                    Key = d.Key,
                    OldValue = d.OldValue,
                    NewValue = d.NewValue
                });
            }
        }

        return diffs;
    }

    public int ApplyBlueprintSync(
        ClusterDefinition cluster,
        ServerBlueprint blueprint,
        IEnumerable<ServerProfile> allProfiles,
        Func<string, IGameDefinition?> resolveGame)
    {
        var active = GetActiveClusterServers(cluster, allProfiles);
        var updated = 0;

        foreach (var profile in active)
        {
            var game = resolveGame(profile.GameId);
            if (game is null) continue;

            _blueprintService.ApplyBlueprintToServer(blueprint, profile, game);
            updated++;
        }

        return updated;
    }
}

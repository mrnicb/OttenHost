using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OttenHost.Core;
using OttenHost.Core.Models;

namespace OttenHost.Services.Storage;

/// <summary>
/// Thread-safe atomic JSON persistence with rolling .bak1-.bak3 backups for settings, profiles, and runtime state.
/// </summary>
public sealed class JsonDataStore
{
    private const int RollingBackupCount = 3;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly AppPaths _paths;
    private readonly object _lock = new();

    public JsonDataStore(AppPaths paths)
    {
        _paths = paths;
        _paths.EnsureDirectoriesExist();
    }

    public AppSettings LoadSettings() => LoadSettings(out _);

    public AppSettings LoadSettings(out bool recoveredFromBackup)
    {
        lock (_lock)
        {
            return LoadJsonWithBackupFallback(_paths.SettingsFile, static () => new AppSettings(), out recoveredFromBackup);
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        lock (_lock)
        {
            _paths.EnsureDirectoriesExist();
            WriteAtomic(_paths.SettingsFile, JsonSerializer.Serialize(settings, JsonOptions), keepRollingBackups: true);
        }
    }

    public List<ServerProfile> LoadProfiles() => LoadProfiles(out _);

    public List<ServerProfile> LoadProfiles(out bool recoveredFromBackup)
    {
        lock (_lock)
        {
            return LoadJsonWithBackupFallback(_paths.ProfilesFile, static () => new List<ServerProfile>(), out recoveredFromBackup);
        }
    }

    public void SaveProfiles(IEnumerable<ServerProfile> profiles)
    {
        lock (_lock)
        {
            _paths.EnsureDirectoriesExist();
            WriteAtomic(_paths.ProfilesFile, JsonSerializer.Serialize(profiles.ToList(), JsonOptions), keepRollingBackups: true);
        }
    }

    public List<TrashedServerEntry> LoadTrash() => LoadTrash(out _);

    public List<TrashedServerEntry> LoadTrash(out bool recoveredFromBackup)
    {
        lock (_lock)
        {
            return LoadJsonWithBackupFallback(_paths.TrashFile, static () => new List<TrashedServerEntry>(), out recoveredFromBackup);
        }
    }

    public void SaveTrash(IEnumerable<TrashedServerEntry> entries)
    {
        lock (_lock)
        {
            _paths.EnsureDirectoriesExist();
            WriteAtomic(_paths.TrashFile, JsonSerializer.Serialize(entries.ToList(), JsonOptions), keepRollingBackups: true);
        }
    }

    public List<ClusterDefinition> LoadClusters() => LoadClusters(out _);

    public List<ClusterDefinition> LoadClusters(out bool recoveredFromBackup)
    {
        lock (_lock)
        {
            return LoadJsonWithBackupFallback(_paths.ClustersFile, static () => new List<ClusterDefinition>(), out recoveredFromBackup);
        }
    }

    public void SaveClusters(IEnumerable<ClusterDefinition> clusters)
    {
        lock (_lock)
        {
            _paths.EnsureDirectoriesExist();
            WriteAtomic(_paths.ClustersFile, JsonSerializer.Serialize(clusters.ToList(), JsonOptions), keepRollingBackups: true);
        }
    }

    public List<TrackedProcessEntry> LoadRuntimeState()
    {
        lock (_lock)
        {
            if (!File.Exists(_paths.RuntimeStateFile))
                return [];

            try
            {
                var json = File.ReadAllText(_paths.RuntimeStateFile, Encoding.UTF8);
                return JsonSerializer.Deserialize<List<TrackedProcessEntry>>(json, JsonOptions) ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public void SaveRuntimeState(IEnumerable<TrackedProcessEntry> entries)
    {
        lock (_lock)
        {
            _paths.EnsureDirectoriesExist();
            WriteAtomic(_paths.RuntimeStateFile, JsonSerializer.Serialize(entries.ToList(), JsonOptions), keepRollingBackups: false);
        }
    }

    private static T LoadJsonWithBackupFallback<T>(string primaryPath, Func<T> createDefault, out bool recoveredFromBackup) where T : class
    {
        recoveredFromBackup = false;

        if (TryDeserializeFile<T>(primaryPath, out var primaryVal))
            return primaryVal!;

        for (int i = 1; i <= RollingBackupCount; i++)
        {
            var bakPath = $"{primaryPath}.bak{i}";
            if (TryDeserializeFile<T>(bakPath, out var backupVal))
            {
                recoveredFromBackup = true;
                try
                {
                    var recoveredJson = File.ReadAllText(bakPath, Encoding.UTF8);
                    WriteAtomic(primaryPath, recoveredJson, keepRollingBackups: false);
                }
                catch
                {
                    // Non-fatal if disk is read-only
                }

                return backupVal!;
            }
        }

        return createDefault();
    }

    private static bool TryDeserializeFile<T>(string path, out T? result) where T : class
    {
        result = null;
        if (!File.Exists(path))
            return false;

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
                return false;

            result = JsonSerializer.Deserialize<T>(json, JsonOptions);
            return result is not null;
        }
        catch
        {
            return false;
        }
    }

    private static void WriteAtomic(string targetPath, string content, bool keepRollingBackups)
    {
        if (keepRollingBackups && File.Exists(targetPath))
        {
            RotateRollingBackups(targetPath);
        }

        var tmpPath = targetPath + ".tmp";
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
        using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }

        if (File.Exists(targetPath))
        {
            try
            {
                File.Replace(tmpPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
            {
                // Fallback to atomic overwrite move below
            }
        }

        File.Move(tmpPath, targetPath, overwrite: true);
    }

    private static void RotateRollingBackups(string targetPath)
    {
        try
        {
            for (int i = RollingBackupCount; i >= 2; i--)
            {
                var src = $"{targetPath}.bak{i - 1}";
                var dst = $"{targetPath}.bak{i}";
                if (File.Exists(src))
                    File.Move(src, dst, overwrite: true);
            }

            File.Copy(targetPath, $"{targetPath}.bak1", overwrite: true);
        }
        catch
        {
            // Rolling backup failure must not block primary write
        }
    }
}

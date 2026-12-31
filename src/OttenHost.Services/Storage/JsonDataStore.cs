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
            var settings = LoadJsonWithBackupFallback(_paths.SettingsFile, static () => new AppSettings(), out recoveredFromBackup);
            var needsMigration = UnprotectSettingsSecrets(settings);

            if (!_paths.IsPortable)
            {
                if (needsMigration && File.Exists(_paths.SettingsFile))
                {
                    var toPersist = PrepareSettingsForSave(settings, isPortable: false);
                    WriteAtomic(_paths.SettingsFile, JsonSerializer.Serialize(toPersist, JsonOptions), keepRollingBackups: false);
                }

                MigrateOrCleanPlaintextBackups<AppSettings>(
                    _paths.SettingsFile,
                    s =>
                    {
                        var hadPlain = UnprotectSettingsSecrets(s);
                        return hadPlain ? PrepareSettingsForSave(s, isPortable: false) : null;
                    });
            }

            return settings;
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        lock (_lock)
        {
            _paths.EnsureDirectoriesExist();
            var toPersist = PrepareSettingsForSave(settings, _paths.IsPortable);
            WriteAtomic(_paths.SettingsFile, JsonSerializer.Serialize(toPersist, JsonOptions), keepRollingBackups: true);
        }
    }

    public List<ServerProfile> LoadProfiles() => LoadProfiles(out _);

    public List<ServerProfile> LoadProfiles(out bool recoveredFromBackup)
    {
        lock (_lock)
        {
            var profiles = LoadJsonWithBackupFallback(_paths.ProfilesFile, static () => new List<ServerProfile>(), out recoveredFromBackup);
            var needsMigration = false;
            foreach (var profile in profiles)
                needsMigration |= UnprotectProfileSecrets(profile);

            if (!_paths.IsPortable)
            {
                if (needsMigration && File.Exists(_paths.ProfilesFile))
                {
                    var toPersist = profiles.Select(p => PrepareProfileForSave(p, isPortable: false)).ToList();
                    WriteAtomic(_paths.ProfilesFile, JsonSerializer.Serialize(toPersist, JsonOptions), keepRollingBackups: false);
                }

                MigrateOrCleanPlaintextBackups<List<ServerProfile>>(
                    _paths.ProfilesFile,
                    list =>
                    {
                        var anyPlain = false;
                        foreach (var p in list)
                            anyPlain |= UnprotectProfileSecrets(p);
                        return anyPlain ? list.Select(p => PrepareProfileForSave(p, isPortable: false)).ToList() : null;
                    });
            }

            return profiles;
        }
    }

    public void SaveProfiles(IEnumerable<ServerProfile> profiles)
    {
        lock (_lock)
        {
            _paths.EnsureDirectoriesExist();
            var toPersist = profiles.Select(p => PrepareProfileForSave(p, _paths.IsPortable)).ToList();
            WriteAtomic(_paths.ProfilesFile, JsonSerializer.Serialize(toPersist, JsonOptions), keepRollingBackups: true);
        }
    }

    public List<TrashedServerEntry> LoadTrash() => LoadTrash(out _);

    public List<TrashedServerEntry> LoadTrash(out bool recoveredFromBackup)
    {
        lock (_lock)
        {
            var entries = LoadJsonWithBackupFallback(_paths.TrashFile, static () => new List<TrashedServerEntry>(), out recoveredFromBackup);
            var needsMigration = false;
            foreach (var entry in entries)
                needsMigration |= UnprotectProfileSecrets(entry.Profile);

            if (!_paths.IsPortable)
            {
                if (needsMigration && File.Exists(_paths.TrashFile))
                {
                    var toPersist = entries.Select(PrepareTrashEntryForSave).ToList();
                    WriteAtomic(_paths.TrashFile, JsonSerializer.Serialize(toPersist, JsonOptions), keepRollingBackups: false);
                }

                MigrateOrCleanPlaintextBackups<List<TrashedServerEntry>>(
                    _paths.TrashFile,
                    list =>
                    {
                        var anyPlain = false;
                        foreach (var e in list)
                            anyPlain |= UnprotectProfileSecrets(e.Profile);
                        return anyPlain ? list.Select(PrepareTrashEntryForSave).ToList() : null;
                    });
            }

            return entries;
        }
    }

    public void SaveTrash(IEnumerable<TrashedServerEntry> entries)
    {
        lock (_lock)
        {
            _paths.EnsureDirectoriesExist();
            var toPersist = entries.Select(PrepareTrashEntryForSave).ToList();
            WriteAtomic(_paths.TrashFile, JsonSerializer.Serialize(toPersist, JsonOptions), keepRollingBackups: true);
        }
    }

    private TrashedServerEntry PrepareTrashEntryForSave(TrashedServerEntry source)
    {
        var clone = CloneJson(source);
        ApplySaveProtectionToProfile(clone.Profile, source.Profile.ProtectedSecretShadows, _paths.IsPortable);
        source.Profile.SecretNeedsReentry = source.Profile.ProtectedSecretShadows.Count > 0;
        return clone;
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
            var pathToRead = File.Exists(_paths.RunningServersFile)
                ? _paths.RunningServersFile
                : _paths.RuntimeStateFile;

            if (!File.Exists(pathToRead))
                return [];

            try
            {
                var json = File.ReadAllText(pathToRead, Encoding.UTF8);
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
            WriteAtomicJson(_paths.RunningServersFile, entries.ToList(), keepRollingBackups: false);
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

    private static void WriteAtomicJson<T>(string targetPath, T value, bool keepRollingBackups)
        => WriteAtomic(targetPath, JsonSerializer.Serialize(value, JsonOptions), keepRollingBackups);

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

    private static T CloneJson<T>(T source) where T : class, new()
        => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(source, JsonOptions), JsonOptions) ?? new T();

    private static AppSettings PrepareSettingsForSave(AppSettings source, bool isPortable)
    {
        var clone = CloneJson(source);
        var shadows = source.ProtectedSecretShadows;
        clone.CurseForgeApiKey = TransformSecretForSave(clone.CurseForgeApiKey, nameof(AppSettings.CurseForgeApiKey), shadows, isPortable);
        clone.DiscordWebhook.WebhookUrl = TransformSecretForSave(clone.DiscordWebhook.WebhookUrl, "DiscordWebhook.WebhookUrl", shadows, isPortable);
        clone.DiscordBot.BotToken = TransformSecretForSave(clone.DiscordBot.BotToken, "DiscordBot.BotToken", shadows, isPortable);
        source.SecretNeedsReentry = shadows.Count > 0;
        return clone;
    }

    private static ServerProfile PrepareProfileForSave(ServerProfile source, bool isPortable)
    {
        var clone = CloneJson(source);
        ApplySaveProtectionToProfile(clone, source.ProtectedSecretShadows, isPortable);
        source.SecretNeedsReentry = source.ProtectedSecretShadows.Count > 0;
        return clone;
    }

    private static void ApplySaveProtectionToProfile(
        ServerProfile profile,
        Dictionary<string, string> shadows,
        bool isPortable)
    {
        profile.AdminPassword = TransformSecretForSave(profile.AdminPassword, nameof(ServerProfile.AdminPassword), shadows, isPortable);
        profile.ServerPassword = TransformSecretForSave(profile.ServerPassword, nameof(ServerProfile.ServerPassword), shadows, isPortable);
        profile.SatisfactoryApiToken = TransformSecretForSave(profile.SatisfactoryApiToken, nameof(ServerProfile.SatisfactoryApiToken), shadows, isPortable);
        profile.ServerToken = TransformSecretForSave(profile.ServerToken, nameof(ServerProfile.ServerToken), shadows, isPortable);
        profile.ExtraLaunchArgs = TransformSecretForSave(profile.ExtraLaunchArgs, nameof(ServerProfile.ExtraLaunchArgs), shadows, isPortable);

        foreach (var key in profile.ExtraProperties.Keys.ToList())
        {
            var shadowKey = $"ExtraProperties.{key}";
            if (SecretProtector.IsSecretPropertyKey(key) || shadows.ContainsKey(shadowKey) || SecretProtector.IsProtected(profile.ExtraProperties[key]))
                profile.ExtraProperties[key] = TransformSecretForSave(profile.ExtraProperties[key], shadowKey, shadows, isPortable);
        }

        // Preserve shadows for any ExtraProperties keys removed only because they were empty/omitted
        foreach (var shadowKey in shadows.Keys.Where(k => k.StartsWith("ExtraProperties.", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            var propKey = shadowKey["ExtraProperties.".Length..];
            if (!profile.ExtraProperties.ContainsKey(propKey))
                profile.ExtraProperties[propKey] = shadows[shadowKey];
        }
    }

    private static string TransformSecretForSave(
        string? value,
        string shadowKey,
        Dictionary<string, string> shadows,
        bool isPortable)
    {
        if (string.IsNullOrEmpty(value))
        {
            // Non-destructive: preserve unreadable dpapi1: ciphertext until user enters a new value
            return shadows.TryGetValue(shadowKey, out var preservedCiphertext)
                ? preservedCiphertext
                : string.Empty;
        }

        shadows.Remove(shadowKey);

        if (isPortable)
            return SecretProtector.TryUnprotect(value, out var plain) ? plain : value;

        return SecretProtector.Protect(value);
    }

    private static bool UnprotectSettingsSecrets(AppSettings settings)
    {
        var hadPlaintext = false;
        var shadows = settings.ProtectedSecretShadows;

        settings.CurseForgeApiKey = UnprotectField(settings.CurseForgeApiKey, nameof(AppSettings.CurseForgeApiKey), shadows, out var p1);
        hadPlaintext |= p1;

        settings.DiscordWebhook.WebhookUrl = UnprotectField(settings.DiscordWebhook.WebhookUrl, "DiscordWebhook.WebhookUrl", shadows, out var p2);
        hadPlaintext |= p2;

        settings.DiscordBot.BotToken = UnprotectField(settings.DiscordBot.BotToken, "DiscordBot.BotToken", shadows, out var p3);
        hadPlaintext |= p3;

        settings.SecretNeedsReentry = shadows.Count > 0;
        return hadPlaintext;
    }

    private static bool UnprotectProfileSecrets(ServerProfile profile)
    {
        var hadPlaintext = false;
        var shadows = profile.ProtectedSecretShadows;

        profile.AdminPassword = UnprotectField(profile.AdminPassword, nameof(ServerProfile.AdminPassword), shadows, out var p1);
        hadPlaintext |= p1;

        profile.ServerPassword = UnprotectField(profile.ServerPassword, nameof(ServerProfile.ServerPassword), shadows, out var p2);
        hadPlaintext |= p2;

        profile.SatisfactoryApiToken = UnprotectField(profile.SatisfactoryApiToken, nameof(ServerProfile.SatisfactoryApiToken), shadows, out var p3);
        hadPlaintext |= p3;

        profile.ServerToken = UnprotectField(profile.ServerToken, nameof(ServerProfile.ServerToken), shadows, out var p4);
        hadPlaintext |= p4;

        profile.ExtraLaunchArgs = UnprotectField(profile.ExtraLaunchArgs, nameof(ServerProfile.ExtraLaunchArgs), shadows, out var p5);
        hadPlaintext |= p5;

        foreach (var key in profile.ExtraProperties.Keys.ToList())
        {
            var rawVal = profile.ExtraProperties[key];
            if (!SecretProtector.IsSecretPropertyKey(key) && !SecretProtector.IsProtected(rawVal))
                continue;

            profile.ExtraProperties[key] = UnprotectField(rawVal, $"ExtraProperties.{key}", shadows, out var pk);
            hadPlaintext |= pk;
        }

        profile.SecretNeedsReentry = shadows.Count > 0;
        return hadPlaintext;
    }

    private static string UnprotectField(
        string? rawValue,
        string shadowKey,
        Dictionary<string, string> shadows,
        out bool hadPlaintextSecret)
    {
        hadPlaintextSecret = false;

        if (string.IsNullOrEmpty(rawValue))
            return string.Empty;

        if (!SecretProtector.IsProtected(rawValue))
        {
            shadows.Remove(shadowKey);
            hadPlaintextSecret = !string.IsNullOrWhiteSpace(rawValue);
            return rawValue;
        }

        if (SecretProtector.TryUnprotect(rawValue, out var plain))
        {
            shadows.Remove(shadowKey);
            return plain;
        }

        // Preserve original ciphertext non-destructively so save without re-entry does not wipe it
        shadows[shadowKey] = rawValue;
        return string.Empty;
    }

    private static void MigrateOrCleanPlaintextBackups<T>(string primaryPath, Func<T, T?> migrateIfPlaintext) where T : class
    {
        for (int i = 1; i <= RollingBackupCount; i++)
        {
            var bakPath = $"{primaryPath}.bak{i}";
            if (!File.Exists(bakPath))
                continue;

            try
            {
                if (TryDeserializeFile<T>(bakPath, out var parsed) && parsed is not null)
                {
                    var migrated = migrateIfPlaintext(parsed);
                    if (migrated is not null)
                        WriteAtomic(bakPath, JsonSerializer.Serialize(migrated, JsonOptions), keepRollingBackups: false);
                }
                else
                {
                    // Remove unreadable legacy backup file so plaintext cannot linger on disk
                    File.Delete(bakPath);
                }
            }
            catch
            {
                try { File.Delete(bakPath); } catch { }
            }
        }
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

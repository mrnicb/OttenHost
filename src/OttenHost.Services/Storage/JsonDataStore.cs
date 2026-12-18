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
            UnprotectSettingsSecrets(settings);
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
            foreach (var profile in profiles)
                UnprotectProfileSecrets(profile);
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
            foreach (var entry in entries)
                UnprotectProfileSecrets(entry.Profile);
            return entries;
        }
    }

    public void SaveTrash(IEnumerable<TrashedServerEntry> entries)
    {
        lock (_lock)
        {
            _paths.EnsureDirectoriesExist();
            var toPersist = entries.Select(e =>
            {
                var clone = CloneJson(e);
                ApplySaveProtectionToProfile(clone.Profile, _paths.IsPortable);
                return clone;
            }).ToList();
            WriteAtomic(_paths.TrashFile, JsonSerializer.Serialize(toPersist, JsonOptions), keepRollingBackups: true);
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

    private static T CloneJson<T>(T source) where T : class, new()
        => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(source, JsonOptions), JsonOptions) ?? new T();

    private static AppSettings PrepareSettingsForSave(AppSettings source, bool isPortable)
    {
        var clone = CloneJson(source);
        clone.CurseForgeApiKey = TransformSecretForSave(clone.CurseForgeApiKey, isPortable);
        clone.DiscordWebhook.WebhookUrl = TransformSecretForSave(clone.DiscordWebhook.WebhookUrl, isPortable);
        clone.DiscordBot.BotToken = TransformSecretForSave(clone.DiscordBot.BotToken, isPortable);
        return clone;
    }

    private static ServerProfile PrepareProfileForSave(ServerProfile source, bool isPortable)
    {
        var clone = CloneJson(source);
        ApplySaveProtectionToProfile(clone, isPortable);
        return clone;
    }

    private static void ApplySaveProtectionToProfile(ServerProfile profile, bool isPortable)
    {
        profile.AdminPassword = TransformSecretForSave(profile.AdminPassword, isPortable);
        profile.ServerPassword = TransformSecretForSave(profile.ServerPassword, isPortable);
        profile.SatisfactoryApiToken = TransformSecretForSave(profile.SatisfactoryApiToken, isPortable);

        foreach (var key in profile.ExtraProperties.Keys.ToList())
        {
            if (IsSecretPropertyKey(key) && !string.IsNullOrWhiteSpace(profile.ExtraProperties[key]))
                profile.ExtraProperties[key] = TransformSecretForSave(profile.ExtraProperties[key], isPortable);
        }
    }

    private static string TransformSecretForSave(string? value, bool isPortable)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        if (isPortable)
            return SecretProtector.TryUnprotect(value, out var plain) ? plain : string.Empty;

        return SecretProtector.Protect(value);
    }

    private static void UnprotectSettingsSecrets(AppSettings settings)
    {
        var needsReentry = false;

        if (SecretProtector.TryUnprotect(settings.CurseForgeApiKey, out var cfKey))
            settings.CurseForgeApiKey = cfKey;
        else
        {
            settings.CurseForgeApiKey = string.Empty;
            needsReentry = true;
        }

        if (SecretProtector.TryUnprotect(settings.DiscordWebhook.WebhookUrl, out var webhook))
            settings.DiscordWebhook.WebhookUrl = webhook;
        else
        {
            settings.DiscordWebhook.WebhookUrl = string.Empty;
            needsReentry = true;
        }

        if (SecretProtector.TryUnprotect(settings.DiscordBot.BotToken, out var botToken))
            settings.DiscordBot.BotToken = botToken;
        else
        {
            settings.DiscordBot.BotToken = string.Empty;
            needsReentry = true;
        }

        if (needsReentry)
            settings.SecretNeedsReentry = true;
    }

    private static void UnprotectProfileSecrets(ServerProfile profile)
    {
        var needsReentry = false;

        if (SecretProtector.TryUnprotect(profile.AdminPassword, out var adminPwd))
            profile.AdminPassword = adminPwd;
        else
        {
            profile.AdminPassword = string.Empty;
            needsReentry = true;
        }

        if (SecretProtector.TryUnprotect(profile.ServerPassword, out var srvPwd))
            profile.ServerPassword = srvPwd;
        else
        {
            profile.ServerPassword = string.Empty;
            needsReentry = true;
        }

        if (SecretProtector.TryUnprotect(profile.SatisfactoryApiToken, out var apiToken))
            profile.SatisfactoryApiToken = apiToken;
        else
        {
            profile.SatisfactoryApiToken = string.Empty;
            needsReentry = true;
        }

        foreach (var key in profile.ExtraProperties.Keys.ToList())
        {
            var rawVal = profile.ExtraProperties[key];
            if (!IsSecretPropertyKey(key) && !SecretProtector.IsProtected(rawVal))
                continue;

            if (SecretProtector.TryUnprotect(rawVal, out var plain))
                profile.ExtraProperties[key] = plain;
            else
            {
                profile.ExtraProperties[key] = string.Empty;
                needsReentry = true;
            }
        }

        if (needsReentry)
            profile.SecretNeedsReentry = true;
    }

    private static bool IsSecretPropertyKey(string key)
        => key.Contains("pass", StringComparison.OrdinalIgnoreCase) ||
           key.Contains("token", StringComparison.OrdinalIgnoreCase) ||
           key.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
           key.Contains("key", StringComparison.OrdinalIgnoreCase);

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

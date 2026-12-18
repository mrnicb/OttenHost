using System.Globalization;
using System.Text.Json;
using OttenHost.Core;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Services.Config;

namespace OttenHost.Services.Blueprints;

public sealed class BlueprintService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> IdentityAndNetworkKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "SessionSettings/SessionName",
        "ServerName",
        "ServerSettings/Port",
        "ServerSettings/QueryPort",
        "ServerSettings/RCONPort",
        "ServerSettings/ClusterId",
        "PublicPort",
        "RCONPort",
        "RESTAPIPort",
        "ServerPort",
        "TelnetPort",
        "WebDashboardPort",
        "GameWorld",
        "GameName",
        "SaveGameFolder"
    };

    private static readonly HashSet<string> PasswordKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "ServerSettings/ServerAdminPassword",
        "ServerSettings/ServerPassword",
        "AdminPassword",
        "ServerPassword",
        "TelnetPassword"
    };

    private readonly AppPaths _paths;
    private readonly ConfigFileService _configService;
    private readonly ProfileConfigSyncService _syncService;

    public BlueprintService(AppPaths paths, ConfigFileService configService, ProfileConfigSyncService syncService)
    {
        _paths = paths;
        _configService = configService;
        _syncService = syncService;
    }

    public static string NormalizeGameId(string? gameId) => (gameId ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "ark-ascended" or "ark_ascended" or "ark" => "asa",
        "7-days-to-die" or "7daystodie" => "7dtd",
        "pal" => "palworld",
        var other => other
    };

    public IReadOnlyList<ServerBlueprint> ListBlueprints(string? gameId = null)
    {
        Directory.CreateDirectory(_paths.BlueprintsDir);
        var normalizedFilter = string.IsNullOrWhiteSpace(gameId) ? null : NormalizeGameId(gameId);

        var list = new List<ServerBlueprint>();
        foreach (var file in Directory.EnumerateFiles(_paths.BlueprintsDir, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var bp = JsonSerializer.Deserialize<ServerBlueprint>(File.ReadAllText(file), JsonOptions);
                if (bp is null || string.IsNullOrWhiteSpace(bp.Name))
                    continue;

                bp.GameId = NormalizeGameId(bp.GameId);
                if (normalizedFilter is not null && !string.Equals(bp.GameId, normalizedFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                list.Add(bp);
            }
            catch
            {
                // Ignore corrupt blueprint file
            }
        }

        return list.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void SaveBlueprint(ServerBlueprint blueprint)
    {
        Directory.CreateDirectory(_paths.BlueprintsDir);
        if (string.IsNullOrWhiteSpace(blueprint.Id))
            blueprint.Id = Guid.NewGuid().ToString("N");

        blueprint.GameId = NormalizeGameId(blueprint.GameId);
        blueprint.UpdatedAt = DateTimeOffset.UtcNow;

        var path = GetBlueprintFilePath(blueprint.Id);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(blueprint, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    public void DeleteBlueprint(string id)
    {
        var path = GetBlueprintFilePath(id);
        if (File.Exists(path))
            File.Delete(path);
    }

    public ServerBlueprint DuplicateBlueprint(ServerBlueprint source)
    {
        var json = JsonSerializer.Serialize(source, JsonOptions);
        var copy = JsonSerializer.Deserialize<ServerBlueprint>(json, JsonOptions) ?? new ServerBlueprint();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = source.Name + " (Kopie)";
        copy.CreatedAt = DateTimeOffset.UtcNow;
        copy.UpdatedAt = DateTimeOffset.UtcNow;
        SaveBlueprint(copy);
        return copy;
    }

    public void ExportBlueprint(ServerBlueprint blueprint, string destinationJsonPath)
    {
        var dir = Path.GetDirectoryName(destinationJsonPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllText(destinationJsonPath, JsonSerializer.Serialize(blueprint, JsonOptions));
    }

    public ServerBlueprint ImportBlueprint(string sourceJsonPath)
    {
        var bp = JsonSerializer.Deserialize<ServerBlueprint>(File.ReadAllText(sourceJsonPath), JsonOptions)
            ?? throw new InvalidDataException("Ungültige Blueprint-JSON-Datei.");

        if (string.IsNullOrWhiteSpace(bp.Name))
            bp.Name = Path.GetFileNameWithoutExtension(sourceJsonPath);

        bp.Id = Guid.NewGuid().ToString("N");
        bp.GameId = NormalizeGameId(bp.GameId);
        bp.CreatedAt = DateTimeOffset.UtcNow;
        bp.UpdatedAt = DateTimeOffset.UtcNow;
        SaveBlueprint(bp);
        return bp;
    }

    public ServerBlueprint CreateBlueprintFromServer(
        ServerProfile profile,
        IGameDefinition game,
        BlueprintCaptureOptions options)
    {
        var bp = new ServerBlueprint
        {
            Name = string.IsNullOrWhiteSpace(options.Name) ? $"{profile.Name} Blueprint" : options.Name.Trim(),
            Description = options.Description.Trim(),
            GameId = NormalizeGameId(game.Id),
            Tags = options.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            ModIds = options.IncludeMods ? profile.Mods.Trim() : string.Empty
        };

        if (options.IncludeAutomationAndBackups)
        {
            bp.ProfileOverrides = new BlueprintProfileOverrides
            {
                MaxPlayers = profile.MaxPlayers,
                RconEnabled = profile.RconEnabled,
                TelnetEnabled = profile.TelnetEnabled,
                RestApiEnabled = profile.RestApiEnabled,
                ExtraLaunchArgs = string.IsNullOrWhiteSpace(profile.ExtraLaunchArgs) ? null : profile.ExtraLaunchArgs.Trim(),
                AutoRestartOnCrash = profile.AutoRestartOnCrash,
                AutoUpdateOnStart = profile.AutoUpdateOnStart,
                AutoUpdateCheckEnabled = profile.AutoUpdateCheckEnabled,
                ValidateOnUpdate = profile.ValidateOnUpdate,
                BackupEnabled = profile.BackupSchedule.Enabled,
                BackupIntervalMinutes = profile.BackupSchedule.IntervalMinutes,
                BackupMaxBackups = profile.BackupSchedule.MaxBackups,
                BackupMaxAgeDays = profile.BackupSchedule.MaxAgeDays,
                BackupOnlyWhenRunning = profile.BackupSchedule.OnlyWhenRunning,
                BackupOnStop = profile.BackupSchedule.BackupOnStop,
                BackupBeforeUpdate = profile.BackupSchedule.BackupBeforeUpdate,
                RestartScheduleEnabled = profile.RestartSchedule.Enabled,
                RestartDailyTimes = profile.RestartSchedule.DailyTimes
            };
        }

        if (options.IncludeConfigDiffsFromDefault)
        {
            foreach (var cfgDef in game.ConfigFiles)
            {
                var fullPath = Path.Combine(profile.InstallDirectory, cfgDef.RelativePath);
                if (!File.Exists(fullPath))
                    continue;

                var loaded = _configService.Load(profile, cfgDef);
                var schemaMap = game.GetConfigSchema(cfgDef.Key)
                    .ToDictionary(s => s.Key, s => s.DefaultValue, StringComparer.OrdinalIgnoreCase);

                var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in loaded.ParsedValues)
                {
                    if (IdentityAndNetworkKeys.Contains(kv.Key))
                        continue;

                    if (!options.IncludePasswords && PasswordKeys.Contains(kv.Key))
                        continue;

                    var baseline = loaded.DefaultTemplateValues.TryGetValue(kv.Key, out var tpl)
                        ? tpl
                        : (schemaMap.TryGetValue(kv.Key, out var defVal) ? defVal : null);

                    if (baseline is null || !string.Equals(kv.Value, baseline, StringComparison.OrdinalIgnoreCase))
                    {
                        overrides[kv.Key] = kv.Value;
                    }
                }

                if (overrides.Count > 0)
                    bp.ConfigOverrides[cfgDef.Key] = overrides;
            }
        }

        return bp;
    }

    public List<BlueprintDiffItem> PreviewApply(ServerBlueprint blueprint, ServerProfile targetProfile, IGameDefinition game)
    {
        var diffs = new List<BlueprintDiffItem>();

        if (game.SupportsMods && !string.IsNullOrWhiteSpace(blueprint.ModIds) &&
            !string.Equals(targetProfile.Mods, blueprint.ModIds, StringComparison.Ordinal))
        {
            diffs.Add(new BlueprintDiffItem
            {
                Scope = "Profil",
                Key = "Mods",
                OldValue = string.IsNullOrWhiteSpace(targetProfile.Mods) ? "(keine)" : targetProfile.Mods,
                NewValue = blueprint.ModIds
            });
        }

        var po = blueprint.ProfileOverrides;
        AddProfileDiffIfChanged(diffs, "MaxPlayers", targetProfile.MaxPlayers.ToString(CultureInfo.InvariantCulture), po.MaxPlayers?.ToString(CultureInfo.InvariantCulture));
        AddProfileDiffIfChanged(diffs, "ExtraLaunchArgs", targetProfile.ExtraLaunchArgs, po.ExtraLaunchArgs);
        AddProfileDiffIfChanged(diffs, "AutoRestartOnCrash", targetProfile.AutoRestartOnCrash.ToString(), po.AutoRestartOnCrash?.ToString());
        AddProfileDiffIfChanged(diffs, "BackupIntervalMinutes", targetProfile.BackupSchedule.IntervalMinutes.ToString(CultureInfo.InvariantCulture), po.BackupIntervalMinutes?.ToString(CultureInfo.InvariantCulture));
        AddProfileDiffIfChanged(diffs, "BackupMaxBackups", targetProfile.BackupSchedule.MaxBackups.ToString(CultureInfo.InvariantCulture), po.BackupMaxBackups?.ToString(CultureInfo.InvariantCulture));
        AddProfileDiffIfChanged(diffs, "RestartDailyTimes", targetProfile.RestartSchedule.DailyTimes, po.RestartDailyTimes);

        foreach (var fileKv in blueprint.ConfigOverrides)
        {
            var cfgDef = game.ConfigFiles.FirstOrDefault(f => string.Equals(f.Key, fileKv.Key, StringComparison.OrdinalIgnoreCase));
            if (cfgDef is null) continue;

            var loaded = _configService.Load(targetProfile, cfgDef);
            foreach (var entry in fileKv.Value)
            {
                if (IdentityAndNetworkKeys.Contains(entry.Key))
                    continue;

                loaded.ParsedValues.TryGetValue(entry.Key, out var oldVal);
                if (!string.Equals(oldVal, entry.Value, StringComparison.Ordinal))
                {
                    diffs.Add(new BlueprintDiffItem
                    {
                        Scope = cfgDef.DisplayName,
                        Key = entry.Key,
                        OldValue = oldVal ?? "(nicht gesetzt)",
                        NewValue = entry.Value
                    });
                }
            }
        }

        return diffs;
    }

    public List<string> ApplyBlueprintToServer(
        ServerBlueprint blueprint,
        ServerProfile targetProfile,
        IGameDefinition game,
        bool createConfigFilesIfMissing = false)
    {
        var appliedSummary = new List<string>();

        if (game.SupportsMods && !string.IsNullOrWhiteSpace(blueprint.ModIds))
        {
            targetProfile.Mods = blueprint.ModIds.Trim();
            appliedSummary.Add("Mods");
        }

        var po = blueprint.ProfileOverrides;
        if (po.MaxPlayers is > 0) targetProfile.MaxPlayers = po.MaxPlayers.Value;
        if (po.RconEnabled.HasValue) targetProfile.RconEnabled = po.RconEnabled.Value;
        if (po.TelnetEnabled.HasValue) targetProfile.TelnetEnabled = po.TelnetEnabled.Value;
        if (po.RestApiEnabled.HasValue) targetProfile.RestApiEnabled = po.RestApiEnabled.Value;
        if (po.ExtraLaunchArgs is not null) targetProfile.ExtraLaunchArgs = po.ExtraLaunchArgs;
        if (po.AutoRestartOnCrash.HasValue) targetProfile.AutoRestartOnCrash = po.AutoRestartOnCrash.Value;
        if (po.AutoUpdateOnStart.HasValue) targetProfile.AutoUpdateOnStart = po.AutoUpdateOnStart.Value;
        if (po.AutoUpdateCheckEnabled.HasValue) targetProfile.AutoUpdateCheckEnabled = po.AutoUpdateCheckEnabled.Value;
        if (po.ValidateOnUpdate.HasValue) targetProfile.ValidateOnUpdate = po.ValidateOnUpdate.Value;
        if (po.BackupEnabled.HasValue) targetProfile.BackupSchedule.Enabled = po.BackupEnabled.Value;
        if (po.BackupIntervalMinutes is > 0) targetProfile.BackupSchedule.IntervalMinutes = po.BackupIntervalMinutes.Value;
        if (po.BackupMaxBackups is > 0) targetProfile.BackupSchedule.MaxBackups = po.BackupMaxBackups.Value;
        if (po.BackupMaxAgeDays.HasValue) targetProfile.BackupSchedule.MaxAgeDays = po.BackupMaxAgeDays.Value;
        if (po.BackupOnlyWhenRunning.HasValue) targetProfile.BackupSchedule.OnlyWhenRunning = po.BackupOnlyWhenRunning.Value;
        if (po.BackupOnStop.HasValue) targetProfile.BackupSchedule.BackupOnStop = po.BackupOnStop.Value;
        if (po.BackupBeforeUpdate.HasValue) targetProfile.BackupSchedule.BackupBeforeUpdate = po.BackupBeforeUpdate.Value;
        if (po.RestartScheduleEnabled.HasValue) targetProfile.RestartSchedule.Enabled = po.RestartScheduleEnabled.Value;
        if (!string.IsNullOrWhiteSpace(po.RestartDailyTimes)) targetProfile.RestartSchedule.DailyTimes = po.RestartDailyTimes;

        foreach (var fileKv in blueprint.ConfigOverrides)
        {
            var cfgDef = game.ConfigFiles.FirstOrDefault(f => string.Equals(f.Key, fileKv.Key, StringComparison.OrdinalIgnoreCase));
            if (cfgDef is null) continue;

            var fullPath = Path.Combine(targetProfile.InstallDirectory, cfgDef.RelativePath);
            if (!File.Exists(fullPath) && !createConfigFilesIfMissing)
                continue;

            var filteredChanges = fileKv.Value
                .Where(kv => !IdentityAndNetworkKeys.Contains(kv.Key))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

            if (filteredChanges.Count == 0)
                continue;

            var loaded = _configService.Load(targetProfile, cfgDef);
            var adapter = ConfigFileService.GetAdapter(cfgDef.Format);
            var updatedRaw = adapter.ApplyChanges(loaded.RawContent, filteredChanges);
            _configService.SaveWithBackup(fullPath, updatedRaw, cfgDef.Format);
            appliedSummary.Add(cfgDef.DisplayName);
        }

        // Finally ensure target server's own mirrored profile fields (Name, Ports, MaxPlayers, Mods, etc.) are synced into configs
        _syncService.SyncProfileToConfigs(targetProfile, game, createIfMissing: createConfigFilesIfMissing);
        return appliedSummary;
    }

    private string GetBlueprintFilePath(string id)
    {
        var safeId = new string(id.Where(char.IsLetterOrDigit).ToArray());
        if (string.IsNullOrEmpty(safeId))
            safeId = Guid.NewGuid().ToString("N");
        return Path.Combine(_paths.BlueprintsDir, $"{safeId}.json");
    }

    private static void AddProfileDiffIfChanged(List<BlueprintDiffItem> diffs, string key, string current, string? incoming)
    {
        if (incoming is null || string.Equals(current, incoming, StringComparison.Ordinal))
            return;

        diffs.Add(new BlueprintDiffItem
        {
            Scope = "Profil",
            Key = key,
            OldValue = string.IsNullOrEmpty(current) ? "(leer)" : current,
            NewValue = string.IsNullOrEmpty(incoming) ? "(leer)" : incoming
        });
    }
}

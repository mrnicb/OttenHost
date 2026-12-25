using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OttenHost.Core.Config;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.Services.Config;

public sealed record PreStartSyncResult(IReadOnlyList<string> ChangeLogs, int? EnforcedJavaMajor);

/// <summary>
/// Synchronizes critical profile settings (ports, max players, RCON, passwords, JVM args) into
/// game configuration files before server start while preserving comments and unmanaged keys.
/// Secrets are never emitted in plaintext into change logs.
/// </summary>
public sealed partial class PreStartConfigSyncService
{
    private const string PresetBlockStart = "# OttenHost JVM Preset (auto-managed)";
    private const string PresetBlockEnd = "# End OttenHost JVM Preset";

    private readonly ConfigFileService _configService;
    private readonly ProfileConfigSyncService _profileConfigSync;

    public PreStartConfigSyncService(ConfigFileService? configService = null, ProfileConfigSyncService? profileConfigSync = null)
    {
        _configService = configService ?? new ConfigFileService();
        _profileConfigSync = profileConfigSync ?? new ProfileConfigSyncService(_configService);
    }

    public PreStartSyncResult SyncBeforeStart(ServerProfile profile, IGameDefinition game)
    {
        var logs = new List<string>();
        if (string.IsNullOrWhiteSpace(profile.InstallDirectory))
            return new PreStartSyncResult(logs, null);

        if (game.SupportsJavaRuntime || string.Equals(game.Id, "minecraft", StringComparison.OrdinalIgnoreCase))
        {
            var enforcedJava = ResolveEnforcedJavaMajor(profile.JvmPreset);
            SyncMinecraftProperties(profile, logs);
            SyncMinecraftUserJvmArgs(profile, enforcedJava, logs);
            return new PreStartSyncResult(logs, enforcedJava);
        }

        SyncStandardGameConfigs(profile, game, logs);
        return new PreStartSyncResult(logs, null);
    }

    public static int? ResolveEnforcedJavaMajor(string? jvmPreset)
        => MinecraftJvmPresets.Normalize(jvmPreset) switch
        {
            MinecraftJvmPresets.Java25Compact => 25,
            MinecraftJvmPresets.GenerationalZgc => 21,
            _ => null
        };

    private void SyncMinecraftProperties(ServerProfile profile, List<string> logs)
    {
        var propsPath = Path.Combine(profile.InstallDirectory, "server.properties");
        var isNewFile = !File.Exists(propsPath);
        var adapter = new JavaPropertiesConfigAdapter();

        string rawContent;
        if (isNewFile)
        {
            rawContent = string.Empty;
        }
        else
        {
            rawContent = File.ReadAllText(propsPath);
        }

        var existing = adapter.Parse(rawContent);
        var changes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void QueueChange(string key, string desiredValue, bool isSecret = false)
        {
            var hasExisting = existing.TryGetValue(key, out var oldVal);
            if (!hasExisting || !string.Equals(oldVal, desiredValue, StringComparison.Ordinal))
            {
                changes[key] = desiredValue;
                if (isSecret)
                {
                    logs.Add($"[Pre-Start] server.properties: {key} (updated)");
                }
                else
                {
                    var oldDisplay = hasExisting && !string.IsNullOrEmpty(oldVal) ? oldVal : "(unset)";
                    logs.Add($"[Pre-Start] server.properties: {key} {oldDisplay} → {desiredValue}");
                }
            }
        }

        if (profile.GamePort > 0)
            QueueChange("server-port", profile.GamePort.ToString(CultureInfo.InvariantCulture));

        if (profile.QueryPort > 0)
            QueueChange("query.port", profile.QueryPort.ToString(CultureInfo.InvariantCulture));

        QueueChange("enable-rcon", profile.RconEnabled ? "true" : "false");

        if (profile.RconPort > 0)
            QueueChange("rcon.port", profile.RconPort.ToString(CultureInfo.InvariantCulture));

        if (profile.RconEnabled && !string.IsNullOrEmpty(profile.AdminPassword))
            QueueChange("rcon.password", profile.AdminPassword, isSecret: true);

        if (profile.MaxPlayers > 0)
            QueueChange("max-players", profile.MaxPlayers.ToString(CultureInfo.InvariantCulture));

        var hasExistingMotd = existing.TryGetValue("motd", out var existingMotd) && !string.IsNullOrWhiteSpace(existingMotd);
        if ((isNewFile || !hasExistingMotd) && !string.IsNullOrWhiteSpace(profile.Name))
            QueueChange("motd", profile.Name.Trim());

        if (changes.Count == 0 && !isNewFile)
            return;

        var updatedRaw = adapter.ApplyChanges(rawContent, changes);
        if (isNewFile || !string.Equals(updatedRaw, rawContent, StringComparison.Ordinal))
        {
            _configService.SaveWithBackup(propsPath, updatedRaw, ConfigFormat.JavaProperties);
            if (isNewFile)
                logs.Insert(0, "[Pre-Start] server.properties erstellt.");
        }
    }

    private static void SyncMinecraftUserJvmArgs(ServerProfile profile, int? enforcedJavaMajor, List<string> logs)
    {
        var userJvmArgsPath = Path.Combine(profile.InstallDirectory, "user_jvm_args.txt");
        var fileExists = File.Exists(userJvmArgsPath);

        if (!fileExists)
        {
            var inspection = MinecraftLoaderInspector.InspectDirectory(profile.InstallDirectory);
            var isModernForgeOrNeoForge =
                string.Equals(inspection.LaunchMode, "ArgsFile", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(inspection.Loader, "NeoForge", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(inspection.Loader, "Forge", StringComparison.OrdinalIgnoreCase));

            if (!isModernForgeOrNeoForge)
                return;
        }

        var rawContent = fileExists ? File.ReadAllText(userJvmArgsPath) : string.Empty;
        var nl = rawContent.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = string.IsNullOrEmpty(rawContent)
            ? new List<string>()
            : rawContent.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();

        if (lines.Count > 0 && lines[^1] == string.Empty)
            lines.RemoveAt(lines.Count - 1);

        var minRam = Math.Clamp(profile.MinRamMb > 0 ? profile.MinRamMb : 2048, 512, 131072);
        var maxRam = Math.Max(minRam, Math.Clamp(profile.MaxRamMb > 0 ? profile.MaxRamMb : 6144, 512, 131072));
        var desiredXms = $"-Xms{minRam}M";
        var desiredXmx = $"-Xmx{maxRam}M";

        var modified = false;
        var foundXms = false;
        var foundXmx = false;

        // First strip any existing auto-managed preset block so we can inspect pure user args and re-emit cleanly
        var existingPresetLines = new List<string>();
        var inPresetBlock = false;
        var cleanedLines = new List<string>(lines.Count);

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (string.Equals(trimmed, PresetBlockStart, StringComparison.OrdinalIgnoreCase))
            {
                inPresetBlock = true;
                continue;
            }

            if (inPresetBlock)
            {
                if (string.Equals(trimmed, PresetBlockEnd, StringComparison.OrdinalIgnoreCase))
                {
                    inPresetBlock = false;
                }
                else if (!string.IsNullOrWhiteSpace(trimmed))
                {
                    existingPresetLines.Add(trimmed);
                }

                continue;
            }

            cleanedLines.Add(line);
        }

        // Update -Xms and -Xmx in active (non-comment) lines while preserving comments & unrelated args
        for (var i = 0; i < cleanedLines.Count; i++)
        {
            var line = cleanedLines[i];
            var trimmedStart = line.TrimStart();
            if (trimmedStart.Length == 0 || trimmedStart[0] == '#')
                continue;

            var updatedLine = XmsTokenRegex().Replace(line, m =>
            {
                var currentMb = ParseRamTokenToMb(m.Groups[1].Value, m.Groups[2].Value);
                foundXms = true;
                if (currentMb != minRam)
                {
                    modified = true;
                    logs.Add($"[Pre-Start] user_jvm_args.txt: -Xms {m.Groups[1].Value}{m.Groups[2].Value} → {minRam}M");
                    return desiredXms;
                }

                return m.Value;
            });

            updatedLine = XmxTokenRegex().Replace(updatedLine, m =>
            {
                var currentMb = ParseRamTokenToMb(m.Groups[1].Value, m.Groups[2].Value);
                foundXmx = true;
                if (currentMb != maxRam)
                {
                    modified = true;
                    logs.Add($"[Pre-Start] user_jvm_args.txt: -Xmx {m.Groups[1].Value}{m.Groups[2].Value} → {maxRam}M");
                    return desiredXmx;
                }

                return m.Value;
            });

            cleanedLines[i] = updatedLine;
        }

        if (!foundXms)
        {
            cleanedLines.Add(desiredXms);
            modified = true;
            logs.Add($"[Pre-Start] user_jvm_args.txt: -Xms (unset) → {minRam}M");
        }

        if (!foundXmx)
        {
            cleanedLines.Add(desiredXmx);
            modified = true;
            logs.Add($"[Pre-Start] user_jvm_args.txt: -Xmx (unset) → {maxRam}M");
        }

        // Collect user-defined extra args (outside auto-managed block) to prevent conflicting GC selectors
        var userArgsOutsideBlock = new List<string>();
        foreach (var line in cleanedLines)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#')
                continue;

            foreach (var token in trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.StartsWith("-Xms", StringComparison.OrdinalIgnoreCase) ||
                    token.StartsWith("-Xmx", StringComparison.OrdinalIgnoreCase))
                    continue;

                userArgsOutsideBlock.Add(token);
            }
        }

        var normalizedPreset = MinecraftJvmPresets.Normalize(profile.JvmPreset);
        var effectiveJavaMajor = profile.JavaMajorVersion > 0
            ? profile.JavaMajorVersion
            : MinecraftLoaderInspector.RecommendJavaMajorVersion(
                profile.MinecraftVersion,
                profile.MinecraftLoader,
                string.Join(' ', userArgsOutsideBlock),
                profile.Name);

        if (enforcedJavaMajor.HasValue && effectiveJavaMajor < enforcedJavaMajor.Value)
            effectiveJavaMajor = enforcedJavaMajor.Value;

        var rawPresetFlags = MinecraftJvmPresets.GetFlags(normalizedPreset, maxRam, effectiveJavaMajor);
        var desiredPresetFlags = rawPresetFlags.Count > 0
            ? MinecraftJvmPresets.FilterNonConflictingFlags(rawPresetFlags, userArgsOutsideBlock)
            : [];

        var presetChanged = !existingPresetLines.SequenceEqual(desiredPresetFlags, StringComparer.Ordinal);
        if (presetChanged)
        {
            modified = true;
            if (desiredPresetFlags.Count > 0)
            {
                logs.Add($"[Pre-Start] user_jvm_args.txt: JVM-Preset → {normalizedPreset} (Java {effectiveJavaMajor}, {desiredPresetFlags.Count} Flags)");
            }
            else if (existingPresetLines.Count > 0)
            {
                logs.Add("[Pre-Start] user_jvm_args.txt: Auto-managed JVM-Preset entfernt (Standard)");
            }
        }

        if (desiredPresetFlags.Count > 0)
        {
            // Trim trailing blank lines before appending block
            while (cleanedLines.Count > 0 && string.IsNullOrWhiteSpace(cleanedLines[^1]))
                cleanedLines.RemoveAt(cleanedLines.Count - 1);

            cleanedLines.Add(PresetBlockStart);
            cleanedLines.AddRange(desiredPresetFlags);
            cleanedLines.Add(PresetBlockEnd);
        }

        if (!modified && fileExists)
            return;

        var sb = new StringBuilder();
        foreach (var l in cleanedLines)
            sb.Append(l).Append(nl);

        var updatedContent = sb.ToString();
        if (!fileExists || !string.Equals(updatedContent, rawContent, StringComparison.Ordinal))
        {
            var dir = Path.GetDirectoryName(userJvmArgsPath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            if (fileExists)
                File.Copy(userJvmArgsPath, userJvmArgsPath + ".bak", overwrite: true);

            var tmpPath = userJvmArgsPath + ".tmp";
            File.WriteAllText(tmpPath, updatedContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmpPath, userJvmArgsPath, overwrite: true);

            if (!fileExists)
                logs.Insert(0, "[Pre-Start] user_jvm_args.txt erstellt.");
        }
    }

    private void SyncStandardGameConfigs(ServerProfile profile, IGameDefinition game, List<string> logs)
    {
        var bindingsByFile = game.GetProfileConfigBindings()
            .GroupBy(b => b.ConfigFileKey, StringComparer.OrdinalIgnoreCase);

        var pendingLogs = new List<string>();
        foreach (var group in bindingsByFile)
        {
            var cfgDef = game.ConfigFiles.FirstOrDefault(f => string.Equals(f.Key, group.Key, StringComparison.OrdinalIgnoreCase));
            if (cfgDef is null)
                continue;

            var fullPath = Path.Combine(profile.InstallDirectory, cfgDef.RelativePath);
            if (!File.Exists(fullPath))
                continue;

            var loaded = _configService.Load(profile, cfgDef);
            foreach (var binding in group)
            {
                var desiredVal = ProfileConfigSyncService.ReadValueFromProfile(profile, binding.ProfileField);
                if (binding.OmitWhenEmpty && string.IsNullOrWhiteSpace(desiredVal) && !loaded.ParsedValues.ContainsKey(binding.ConfigKey))
                    continue;

                var hasExisting = loaded.ParsedValues.TryGetValue(binding.ConfigKey, out var existingVal);
                if (!hasExisting || !string.Equals(existingVal, desiredVal, StringComparison.Ordinal))
                {
                    if (IsSecretFieldOrKey(binding.ProfileField, binding.ConfigKey))
                    {
                        pendingLogs.Add($"[Pre-Start] {cfgDef.DisplayName}: {binding.ConfigKey} (updated)");
                    }
                    else
                    {
                        var oldDisplay = hasExisting && !string.IsNullOrEmpty(existingVal) ? existingVal : "(unset)";
                        pendingLogs.Add($"[Pre-Start] {cfgDef.DisplayName}: {binding.ConfigKey} {oldDisplay} → {desiredVal}");
                    }
                }
            }
        }

        if (pendingLogs.Count == 0)
            return;

        var updatedFiles = _profileConfigSync.SyncProfileToConfigs(profile, game, createIfMissing: false);
        if (updatedFiles.Count > 0)
            logs.AddRange(pendingLogs);
    }

    private static bool IsSecretFieldOrKey(ProfileMirroredField field, string key)
    {
        if (field is ProfileMirroredField.AdminPassword or ProfileMirroredField.ServerPassword)
            return true;

        return key.Contains("password", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("token", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("apikey", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("api-key", StringComparison.OrdinalIgnoreCase);
    }

    private static int ParseRamTokenToMb(string numberStr, string unit)
    {
        if (!int.TryParse(numberStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val) || val <= 0)
            return 0;

        return unit.Equals("G", StringComparison.OrdinalIgnoreCase) ? val * 1024 : val;
    }

    [GeneratedRegex(@"-Xms(\d+)([GMgm])")]
    private static partial Regex XmsTokenRegex();

    [GeneratedRegex(@"-Xmx(\d+)([GMgm])")]
    private static partial Regex XmxTokenRegex();
}

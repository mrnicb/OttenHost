using System.Globalization;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.Services.Config;

/// <summary>
/// Keeps mirrored values in ServerProfile and game configuration files in bidirectional sync.
/// </summary>
public sealed class ProfileConfigSyncService
{
    private readonly ConfigFileService _configService;

    public ProfileConfigSyncService(ConfigFileService configService)
    {
        _configService = configService;
    }

    public List<string> SyncConfigToProfile(
        ServerProfile profile,
        IGameDefinition game,
        string configFileKey,
        IDictionary<string, string> parsedConfigValues)
    {
        var changedFields = new List<string>();
        var bindings = game.GetProfileConfigBindings()
            .Where(b => string.Equals(b.ConfigFileKey, configFileKey, StringComparison.OrdinalIgnoreCase));

        foreach (var binding in bindings)
        {
            if (!parsedConfigValues.TryGetValue(binding.ConfigKey, out var rawVal))
                continue;

            var cleanVal = rawVal.Trim();
            if (ApplyValueToProfile(profile, binding.ProfileField, cleanVal))
                changedFields.Add(binding.ProfileField.ToString());
        }

        return changedFields;
    }

    public List<string> SyncProfileToConfigs(
        ServerProfile profile,
        IGameDefinition game,
        bool createIfMissing = false)
    {
        var updatedFiles = new List<string>();
        var bindingsByFile = game.GetProfileConfigBindings()
            .GroupBy(b => b.ConfigFileKey, StringComparer.OrdinalIgnoreCase);

        foreach (var group in bindingsByFile)
        {
            var cfgDef = game.ConfigFiles.FirstOrDefault(f => string.Equals(f.Key, group.Key, StringComparison.OrdinalIgnoreCase));
            if (cfgDef is null)
                continue;

            var fullPath = Path.Combine(profile.InstallDirectory, cfgDef.RelativePath);
            if (!File.Exists(fullPath) && !createIfMissing)
                continue;

            var loaded = _configService.Load(profile, cfgDef);
            var adapter = ConfigFileService.GetAdapter(cfgDef.Format);
            var changes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var binding in group)
            {
                var profileVal = ReadValueFromProfile(profile, binding.ProfileField);
                if (cfgDef.Format is ConfigFormat.JavaProperties or ConfigFormat.Json &&
                    binding.ProfileField is ProfileMirroredField.RconEnabled or ProfileMirroredField.TelnetEnabled or ProfileMirroredField.RestApiEnabled)
                {
                    profileVal = profileVal.ToLowerInvariant();
                }

                if (binding.OmitWhenEmpty && string.IsNullOrWhiteSpace(profileVal) && !loaded.ParsedValues.ContainsKey(binding.ConfigKey))
                    continue;

                if (!loaded.ParsedValues.TryGetValue(binding.ConfigKey, out var existingVal) ||
                    !string.Equals(existingVal, profileVal, StringComparison.Ordinal))
                {
                    changes[binding.ConfigKey] = profileVal;
                }
            }

            if (changes.Count == 0 && File.Exists(fullPath))
                continue;

            var updatedRaw = adapter.ApplyChanges(loaded.RawContent, changes);
            if (!string.Equals(updatedRaw, loaded.RawContent, StringComparison.Ordinal) || !File.Exists(fullPath))
            {
                _configService.SaveWithBackup(fullPath, updatedRaw, cfgDef.Format);
                updatedFiles.Add(cfgDef.DisplayName);
            }
        }

        return updatedFiles;
    }

    public static string ReadValueFromProfile(ServerProfile profile, ProfileMirroredField field) => field switch
    {
        ProfileMirroredField.Name => profile.Name,
        ProfileMirroredField.MapName => profile.MapName,
        ProfileMirroredField.MaxPlayers => Math.Max(1, profile.MaxPlayers).ToString(CultureInfo.InvariantCulture),
        ProfileMirroredField.GamePort => profile.GamePort.ToString(CultureInfo.InvariantCulture),
        ProfileMirroredField.QueryPort => profile.QueryPort.ToString(CultureInfo.InvariantCulture),
        ProfileMirroredField.RconPort => profile.RconPort.ToString(CultureInfo.InvariantCulture),
        ProfileMirroredField.WebAdminPort => profile.WebAdminPort.ToString(CultureInfo.InvariantCulture),
        ProfileMirroredField.RestApiPort => profile.RestApiPort.ToString(CultureInfo.InvariantCulture),
        ProfileMirroredField.RconEnabled => profile.RconEnabled ? "True" : "False",
        ProfileMirroredField.TelnetEnabled => profile.TelnetEnabled ? "True" : "False",
        ProfileMirroredField.RestApiEnabled => profile.RestApiEnabled ? "True" : "False",
        ProfileMirroredField.AdminPassword => profile.AdminPassword,
        ProfileMirroredField.ServerPassword => profile.ServerPassword,
        ProfileMirroredField.ServerToken => profile.ServerToken,
        ProfileMirroredField.Mods => profile.Mods,
        ProfileMirroredField.ClusterId => profile.ClusterId,
        _ => string.Empty
    };

    private static bool ApplyValueToProfile(ServerProfile profile, ProfileMirroredField field, string raw)
    {
        switch (field)
        {
            case ProfileMirroredField.Name:
                var unquotedName = raw.Trim('"');
                if (!string.IsNullOrWhiteSpace(unquotedName) && !string.Equals(profile.Name, unquotedName, StringComparison.Ordinal))
                {
                    profile.Name = unquotedName;
                    return true;
                }
                return false;

            case ProfileMirroredField.MapName:
                if (!string.IsNullOrWhiteSpace(raw) && !string.Equals(profile.MapName, raw, StringComparison.Ordinal))
                {
                    profile.MapName = raw;
                    return true;
                }
                return false;

            case ProfileMirroredField.MaxPlayers:
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxP) && maxP > 0 && profile.MaxPlayers != maxP)
                {
                    profile.MaxPlayers = maxP;
                    return true;
                }
                return false;

            case ProfileMirroredField.GamePort:
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var gp) && gp > 0 && profile.GamePort != gp)
                {
                    profile.GamePort = gp;
                    return true;
                }
                return false;

            case ProfileMirroredField.QueryPort:
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var qp) && qp > 0 && profile.QueryPort != qp)
                {
                    profile.QueryPort = qp;
                    return true;
                }
                return false;

            case ProfileMirroredField.RconPort:
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rp) && rp > 0 && profile.RconPort != rp)
                {
                    profile.RconPort = rp;
                    return true;
                }
                return false;

            case ProfileMirroredField.WebAdminPort:
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var wp) && wp > 0 && profile.WebAdminPort != wp)
                {
                    profile.WebAdminPort = wp;
                    return true;
                }
                return false;

            case ProfileMirroredField.RestApiPort:
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rap) && rap > 0 && profile.RestApiPort != rap)
                {
                    profile.RestApiPort = rap;
                    return true;
                }
                return false;

            case ProfileMirroredField.RconEnabled:
                if (bool.TryParse(raw, out var rconEn) && profile.RconEnabled != rconEn)
                {
                    profile.RconEnabled = rconEn;
                    return true;
                }
                return false;

            case ProfileMirroredField.TelnetEnabled:
                if (bool.TryParse(raw, out var telEn) && profile.TelnetEnabled != telEn)
                {
                    profile.TelnetEnabled = telEn;
                    return true;
                }
                return false;

            case ProfileMirroredField.RestApiEnabled:
                if (bool.TryParse(raw, out var restEn) && profile.RestApiEnabled != restEn)
                {
                    profile.RestApiEnabled = restEn;
                    return true;
                }
                return false;

            case ProfileMirroredField.AdminPassword:
                if (!string.Equals(profile.AdminPassword, raw, StringComparison.Ordinal))
                {
                    profile.AdminPassword = raw;
                    return true;
                }
                return false;

            case ProfileMirroredField.ServerPassword:
                if (!string.Equals(profile.ServerPassword, raw, StringComparison.Ordinal))
                {
                    profile.ServerPassword = raw;
                    return true;
                }
                return false;

            case ProfileMirroredField.ServerToken:
                if (!string.Equals(profile.ServerToken, raw, StringComparison.Ordinal))
                {
                    profile.ServerToken = raw;
                    return true;
                }
                return false;

            case ProfileMirroredField.Mods:
                if (!string.Equals(profile.Mods, raw, StringComparison.Ordinal))
                {
                    profile.Mods = raw;
                    return true;
                }
                return false;

            case ProfileMirroredField.ClusterId:
                if (!string.Equals(profile.ClusterId, raw, StringComparison.Ordinal))
                {
                    profile.ClusterId = raw;
                    return true;
                }
                return false;

            default:
                return false;
        }
    }
}

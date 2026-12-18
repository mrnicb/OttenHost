using System.Text.RegularExpressions;
using OttenHost.Core.Models;

namespace OttenHost.Core.Games;

public sealed class GameManifest
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ShortName { get; set; } = string.Empty;
    public int SteamAppId { get; set; }
    public string AccentHex { get; set; } = "#3B82F6";
    public string IconGlyph { get; set; } = "G";
    public string Description { get; set; } = string.Empty;

    public string ServerExecutableRelativePath { get; set; } = string.Empty;
    public string? FallbackExecutableRelativePath { get; set; }
    public string ProcessName { get; set; } = string.Empty;

    public string DefaultMap { get; set; } = string.Empty;
    public List<string> AvailableMaps { get; set; } = [];

    public int DefaultGamePort { get; set; } = 7777;
    public int DefaultQueryPort { get; set; } = 27015;
    public int DefaultRconPort { get; set; } = 27020;
    public int DefaultWebAdminPort { get; set; }
    public int DefaultRestApiPort { get; set; }
    public int DefaultMaxPlayers { get; set; } = 32;
    public int PortStep { get; set; } = 1;
    public bool ReservesPeerPort { get; set; }

    public RemoteAdminProtocol PrimaryRemoteAdmin { get; set; } = RemoteAdminProtocol.None;
    public RemoteAdminProtocol SecondaryRemoteAdmin { get; set; } = RemoteAdminProtocol.None;

    public bool SupportsMods { get; set; }
    public bool SupportsCluster { get; set; }
    public bool SupportsWebAdmin { get; set; }
    public bool SupportsRestApi { get; set; }

    public string LaunchArgumentsTemplate { get; set; } = string.Empty;
    public List<string> SaveDirectoryRelativePaths { get; set; } = [];
    public List<string> LogFileRelativePaths { get; set; } = [];
    public List<ConfigFileDefinition> ConfigFiles { get; set; } = [];
    public Dictionary<string, List<ConfigFieldSchema>> ConfigSchemas { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<QuickCommandDefinition> QuickCommands { get; set; } = [];
    public List<string> ShutdownCommandsTemplate { get; set; } = [];
    public string? SaveWorldCommand { get; set; }
    public string? PlayerListCommand { get; set; }
}

/// <summary>
/// Adapter that turns a deserialized JSON GameManifest into a live IGameDefinition.
/// </summary>
public sealed class ManifestGameDefinition : IGameDefinition
{
    private readonly GameManifest _manifest;

    public ManifestGameDefinition(GameManifest manifest)
    {
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        if (string.IsNullOrWhiteSpace(_manifest.Id))
            throw new ArgumentException("Manifest Id cannot be empty.", nameof(manifest));
    }

    public string Id => _manifest.Id;
    public string DisplayName => _manifest.DisplayName;
    public string ShortName => string.IsNullOrWhiteSpace(_manifest.ShortName) ? _manifest.DisplayName : _manifest.ShortName;
    public int SteamAppId => _manifest.SteamAppId;
    public string AccentHex => _manifest.AccentHex;
    public string IconGlyph => _manifest.IconGlyph;
    public string Description => _manifest.Description;
    public string ServerExecutableRelativePath => _manifest.ServerExecutableRelativePath;
    public string? FallbackExecutableRelativePath => _manifest.FallbackExecutableRelativePath;
    public string ProcessName => _manifest.ProcessName;
    public string DefaultMap => _manifest.DefaultMap;
    public IReadOnlyList<string> AvailableMaps => _manifest.AvailableMaps;
    public int DefaultGamePort => _manifest.DefaultGamePort;
    public int DefaultQueryPort => _manifest.DefaultQueryPort;
    public int DefaultRconPort => _manifest.DefaultRconPort;
    public int DefaultWebAdminPort => _manifest.DefaultWebAdminPort;
    public int DefaultRestApiPort => _manifest.DefaultRestApiPort;
    public int DefaultMaxPlayers => _manifest.DefaultMaxPlayers;
    public int PortStep => _manifest.PortStep > 0 ? _manifest.PortStep : 1;
    public bool ReservesPeerPort => _manifest.ReservesPeerPort;
    public RemoteAdminProtocol PrimaryRemoteAdmin => _manifest.PrimaryRemoteAdmin;
    public RemoteAdminProtocol SecondaryRemoteAdmin => _manifest.SecondaryRemoteAdmin;
    public bool SupportsMods => _manifest.SupportsMods;
    public bool SupportsCluster => _manifest.SupportsCluster;
    public bool SupportsWebAdmin => _manifest.SupportsWebAdmin;
    public bool SupportsRestApi => _manifest.SupportsRestApi;
    public IReadOnlyList<ConfigFileDefinition> ConfigFiles => _manifest.ConfigFiles;

    public IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey)
        => _manifest.ConfigSchemas.TryGetValue(configKey, out var list) ? list : [];

    public IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings() => [];

    public IReadOnlyList<string> GetSaveDirectories(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.CustomSaveDirectory))
            return [profile.CustomSaveDirectory];

        return _manifest.SaveDirectoryRelativePaths
            .Select(rel => Path.Combine(profile.InstallDirectory, rel))
            .ToList();
    }

    public IReadOnlyList<string> GetLogFilePaths(ServerProfile profile)
        => _manifest.LogFileRelativePaths
            .Select(rel => Path.Combine(profile.InstallDirectory, rel))
            .ToList();

    public string BuildLaunchArguments(ServerProfile profile)
    {
        var firstConfig = _manifest.ConfigFiles.FirstOrDefault() is { } cfg
            ? Path.Combine(profile.InstallDirectory, cfg.RelativePath)
            : string.Empty;
        var firstLog = _manifest.LogFileRelativePaths.FirstOrDefault() is { } log
            ? Path.Combine(profile.InstallDirectory, log)
            : string.Empty;

        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["{Map}"] = string.IsNullOrWhiteSpace(profile.MapName) ? DefaultMap : profile.MapName,
            ["{SessionName}"] = profile.Name,
            ["{GamePort}"] = profile.GamePort.ToString(),
            ["{QueryPort}"] = profile.QueryPort.ToString(),
            ["{RconPort}"] = profile.RconPort.ToString(),
            ["{MaxPlayers}"] = profile.MaxPlayers.ToString(),
            ["{AdminPassword}"] = profile.AdminPassword,
            ["{ServerPassword}"] = profile.ServerPassword,
            ["{Mods}"] = profile.Mods,
            ["{ClusterId}"] = profile.ClusterId,
            ["{ClusterDir}"] = profile.ClusterDirectory,
            ["{ConfigFile}"] = firstConfig,
            ["{LogFile}"] = firstLog,
            ["{ExtraArgs}"] = profile.ExtraLaunchArgs
        };

        var result = _manifest.LaunchArgumentsTemplate;
        foreach (var pair in tokens)
        {
            result = result.Replace(pair.Key, pair.Value, StringComparison.OrdinalIgnoreCase);
        }

        return Regex.Replace(result, @"\s{2,}", " ").Trim();
    }

    public IReadOnlyList<QuickCommandDefinition> GetQuickCommands() => _manifest.QuickCommands;

    public IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage)
        => _manifest.ShutdownCommandsTemplate
            .Select(cmd => cmd.Replace("{Warning}", warningMessage, StringComparison.OrdinalIgnoreCase))
            .ToList();

    public string? GetSaveWorldCommand() => _manifest.SaveWorldCommand;

    public string? GetPlayerListCommand() => _manifest.PlayerListCommand;

    public int? TryParsePlayerCount(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;

        var match = Regex.Match(response, @"(\d+)\s+players?", RegexOptions.IgnoreCase);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var count))
            return count;

        return null;
    }
}

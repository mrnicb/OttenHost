using OttenHost.Core.Models;

namespace OttenHost.Core.Games;

/// <summary>
/// Provider interface for supported dedicated server games.
/// Implement this interface or provide a JSON manifest in the games folder to add new games.
/// </summary>
public interface IGameDefinition
{
    string Id { get; }
    string DisplayName { get; }
    string ShortName { get; }
    int SteamAppId { get; }
    int SteamClientAppId => 0;
    string AccentHex { get; }
    string IconGlyph { get; }
    string Description { get; }

    string ServerExecutableRelativePath { get; }
    string? FallbackExecutableRelativePath { get; }
    string ProcessName { get; }

    string DefaultMap { get; }
    IReadOnlyList<string> AvailableMaps { get; }

    int DefaultGamePort { get; }
    int DefaultQueryPort { get; }
    int DefaultRconPort { get; }
    int DefaultWebAdminPort { get; }
    int DefaultRestApiPort { get; }
    int DefaultReliablePort => 0;
    int DefaultHttpStatusPort => 0;
    int DefaultMaxPlayers { get; }
    int PortStep { get; }
    bool ReservesPeerPort { get; }
    bool UsesSteamCmd => SteamAppId > 0;

    RemoteAdminProtocol PrimaryRemoteAdmin { get; }
    RemoteAdminProtocol SecondaryRemoteAdmin { get; }

    bool SupportsMods { get; }
    bool SupportsCluster { get; }
    bool SupportsWebAdmin { get; }
    bool SupportsRestApi { get; }
    bool SupportsBetaBranch => false;
    bool SupportsJavaRuntime => false;
    bool SupportsSatisfactoryApi => false;

    GameCapabilities Capabilities => new()
    {
        SupportsSteamCmd = UsesSteamCmd,
        SupportsSteamStaging = UsesSteamCmd,
        SupportsRcon = PrimaryRemoteAdmin is RemoteAdminProtocol.SourceRcon or RemoteAdminProtocol.Telnet
                       || SecondaryRemoteAdmin is RemoteAdminProtocol.SourceRcon or RemoteAdminProtocol.Telnet,
        SupportsHttpStatusApi = DefaultHttpStatusPort > 0,
        SupportsModLoaders = SupportsJavaRuntime,
        SupportsClusters = SupportsCluster,
        SupportsWorldSelection = AvailableMaps.Count > 0,
        RequiresExternalDatabaseOptional = false,
        DefaultConfigFileName = ConfigFiles.Count > 0
            ? Path.GetFileName(ConfigFiles[0].RelativePath)
            : string.Empty,
        SupportedConfigFormat = ConfigFiles.Count > 0
            ? ConfigFiles[0].Format switch
            {
                ConfigFormat.JavaProperties => ConfigFormatKind.Properties,
                ConfigFormat.XmlServerConfig => ConfigFormatKind.Xml,
                ConfigFormat.Json => ConfigFormatKind.Json,
                _ => ConfigFormatKind.Ini
            }
            : ConfigFormatKind.Ini
    };

    IReadOnlyList<ConfigFileDefinition> ConfigFiles { get; }

    IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey);
    IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings();
    IReadOnlyList<string> GetSaveDirectories(ServerProfile profile);
    IReadOnlyList<string> GetLogFilePaths(ServerProfile profile);
    string BuildLaunchArguments(ServerProfile profile);
    IReadOnlyList<QuickCommandDefinition> GetQuickCommands();
    IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage);
    string? GetSaveWorldCommand();
    string? GetPlayerListCommand();
    int? TryParsePlayerCount(string response);

    IReadOnlyList<FirewallPortRule> GetFirewallPortRules(ServerProfile profile)
    {
        var rules = new List<FirewallPortRule>();
        if (profile.GamePort > 0)
        {
            rules.Add(new FirewallPortRule(profile.GamePort, "UDP", "Game-Port"));
            if (ReservesPeerPort && profile.GamePort < 65535)
                rules.Add(new FirewallPortRule(profile.GamePort + 1, "UDP", "Peer-Port (Game+1)"));
        }

        if (profile.QueryPort > 0)
            rules.Add(new FirewallPortRule(profile.QueryPort, "UDP", "Query-Port"));

        if ((profile.RconEnabled || profile.TelnetEnabled) && profile.RconPort > 0)
        {
            var label = profile.TelnetEnabled && !profile.RconEnabled ? "Telnet" : "RCON";
            rules.Add(new FirewallPortRule(profile.RconPort, "TCP", label));
        }

        if (profile.WebAdminPort > 0)
            rules.Add(new FirewallPortRule(profile.WebAdminPort, "TCP", "Web-Admin"));

        if (profile.RestApiEnabled && profile.RestApiPort > 0)
            rules.Add(new FirewallPortRule(profile.RestApiPort, "TCP", "REST-API"));

        return rules;
    }
}

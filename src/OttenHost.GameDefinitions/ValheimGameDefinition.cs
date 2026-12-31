using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.GameDefinitions;

public sealed class ValheimGameDefinition : IGameDefinition
{
    public string Id => "valheim";
    public string DisplayName => "Valheim Dedicated Server";
    public string ShortName => "Valheim";
    public int SteamAppId => 896660;
    public int SteamClientAppId => 892970;
    public string AccentHex => "#14B8A6";
    public string IconGlyph => "VH";
    public string Description => "Valheim Dedicated Server (App-ID 896660) mit automatischer Port-Reservierung (Game/Peer/Query) und lokaler Weltsicherung.";

    public string ServerExecutableRelativePath => "valheim_server.exe";
    public string? FallbackExecutableRelativePath => null;
    public string ProcessName => "valheim_server";

    public string DefaultMap => "Dedicated";
    public IReadOnlyList<string> AvailableMaps { get; } = ["Dedicated"];

    public int DefaultGamePort => 2456;
    public int DefaultQueryPort => 2457;
    public int DefaultRconPort => 0;
    public int DefaultWebAdminPort => 0;
    public int DefaultRestApiPort => 0;
    public int DefaultMaxPlayers => 10;
    public int PortStep => 3;
    public bool ReservesPeerPort => true;

    public RemoteAdminProtocol PrimaryRemoteAdmin => RemoteAdminProtocol.None;
    public RemoteAdminProtocol SecondaryRemoteAdmin => RemoteAdminProtocol.None;

    public bool SupportsMods => true;
    public bool SupportsCluster => false;
    public bool SupportsWebAdmin => false;
    public bool SupportsRestApi => false;

    public GameCapabilities Capabilities { get; } = new()
    {
        SupportsSteamCmd = true,
        SupportsSteamStaging = true,
        SupportsRcon = false,
        SupportsHttpStatusApi = false,
        SupportsModLoaders = false,
        SupportsClusters = false,
        SupportsWorldSelection = false,
        RequiresExternalDatabaseOptional = false,
        DefaultConfigFileName = string.Empty,
        SupportedConfigFormat = ConfigFormatKind.Ini
    };

    public IReadOnlyList<ConfigFileDefinition> ConfigFiles { get; } = [];

    public IReadOnlyList<ConfigFieldSchema> GetConfigSchema(string configKey) => [];

    public IReadOnlyList<ProfileConfigBinding> GetProfileConfigBindings() => [];

    public IReadOnlyList<string> GetSaveDirectories(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.CustomSaveDirectory))
            return [profile.CustomSaveDirectory];

        return [Path.Combine(profile.InstallDirectory, "saves")];
    }

    public IReadOnlyList<string> GetLogFilePaths(ServerProfile profile)
        => [Path.Combine(profile.InstallDirectory, "valheim_server.log")];

    public string BuildLaunchArguments(ServerProfile profile)
    {
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "OttenHost Valheim Server" : profile.Name.Trim();
        var port = profile.GamePort > 0 ? profile.GamePort : DefaultGamePort;
        var world = string.IsNullOrWhiteSpace(profile.MapName) ? DefaultMap : profile.MapName.Trim();
        var saveDir = GetSaveDirectories(profile)[0];

        var args = new List<string>
        {
            "-nographics",
            "-batchmode",
            $"-name \"{name}\"",
            $"-port {port}",
            $"-world \"{world}\""
        };

        if (!string.IsNullOrWhiteSpace(profile.ServerPassword))
            args.Add($"-password \"{profile.ServerPassword}\"");

        if (!string.IsNullOrWhiteSpace(saveDir))
            args.Add($"-savedir \"{saveDir}\"");

        if (!string.IsNullOrWhiteSpace(profile.ExtraLaunchArgs))
            args.Add(profile.ExtraLaunchArgs.Trim());

        return string.Join(" ", args);
    }

    public IReadOnlyList<FirewallPortRule> GetFirewallPortRules(ServerProfile profile)
    {
        var rules = new List<FirewallPortRule>();
        var gamePort = profile.GamePort > 0 ? profile.GamePort : DefaultGamePort;
        if (gamePort > 0)
        {
            rules.Add(new FirewallPortRule(gamePort, "UDP", "Valheim Game (UDP)"));
            if (gamePort < 65535)
                rules.Add(new FirewallPortRule(gamePort + 1, "UDP", "Valheim Query / Peer (+1, UDP)"));
            if (gamePort < 65534)
                rules.Add(new FirewallPortRule(gamePort + 2, "UDP", "Valheim Peer (+2, UDP)"));
        }

        if (profile.QueryPort > 0 &&
            profile.QueryPort != gamePort &&
            profile.QueryPort != gamePort + 1 &&
            profile.QueryPort != gamePort + 2)
        {
            rules.Add(new FirewallPortRule(profile.QueryPort, "UDP", "Valheim Query (UDP)"));
        }

        return rules;
    }

    public IReadOnlyList<QuickCommandDefinition> GetQuickCommands() => [];

    public IReadOnlyList<string> GetGracefulShutdownCommands(string warningMessage) => [];

    public string? GetSaveWorldCommand() => null;

    public string? GetPlayerListCommand() => null;

    public int? TryParsePlayerCount(string response) => null;
}

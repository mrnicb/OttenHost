using System.Net.NetworkInformation;
using System.Security.Cryptography;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.Services.Validation;

public sealed record SuggestedPortSet(
    int GamePort,
    int QueryPort,
    int RconPort,
    int WebAdminPort,
    int RestApiPort,
    int ReliablePort = 0)
{
    public bool DiffersFrom(ServerProfile current) =>
        GamePort != current.GamePort ||
        QueryPort != current.QueryPort ||
        RconPort != current.RconPort ||
        WebAdminPort != current.WebAdminPort ||
        RestApiPort != current.RestApiPort ||
        ReliablePort != current.ReliablePort;

    public string FormatChangeSummary(ServerProfile current)
    {
        var parts = new List<string>();
        if (GamePort != current.GamePort)
            parts.Add($"Game: {current.GamePort} → {GamePort}");
        if (QueryPort != current.QueryPort)
            parts.Add($"Query: {current.QueryPort} → {QueryPort}");
        if (RconPort != current.RconPort)
            parts.Add($"RCON: {current.RconPort} → {RconPort}");
        if (WebAdminPort != current.WebAdminPort)
            parts.Add($"WebAdmin: {current.WebAdminPort} → {WebAdminPort}");
        if (RestApiPort != current.RestApiPort)
            parts.Add($"REST API: {current.RestApiPort} → {RestApiPort}");
        if (ReliablePort != current.ReliablePort)
            parts.Add($"Reliable: {current.ReliablePort} → {ReliablePort}");

        return parts.Count > 0 ? string.Join(" · ", parts) : "Keine Port-Änderungen erforderlich.";
    }
}

public sealed class PortConflictService
{
    public IReadOnlyList<PortConflict> DetectConflicts(
        IEnumerable<ServerProfile> profiles,
        Func<string, IGameDefinition?>? resolveGame = null)
    {
        var entries = new List<(ServerProfile Profile, int Port, string PortType)>();

        foreach (var p in profiles)
        {
            var reservesPeer = ReservesPeerPort(p, resolveGame);
            foreach (var (port, portType) in GetOccupiedPorts(p, reservesPeer))
                entries.Add((p, port, portType));
        }

        var conflicts = new List<PortConflict>();
        for (int i = 0; i < entries.Count; i++)
        {
            for (int j = i + 1; j < entries.Count; j++)
            {
                var a = entries[i];
                var b = entries[j];
                if (a.Port != b.Port)
                    continue;

                // When two ASA servers share GamePort 7777, skip the redundant Peer-vs-Peer match on 7778
                // while still reporting Peer-vs-Game (e.g. 7777 peer colliding with 7778 game).
                if (a.PortType == "Peer-Port (Game+1)" && b.PortType == "Peer-Port (Game+1)")
                    continue;

                // Within the same Minecraft server, Game-Port (TCP) and Query-Port (UDP) legitimately share port 25565.
                if (string.Equals(a.Profile.Id, b.Profile.Id, StringComparison.Ordinal) &&
                    string.Equals(a.Profile.GameId, "minecraft", StringComparison.OrdinalIgnoreCase) &&
                    ((a.PortType == "Game-Port" && b.PortType == "Query-Port") ||
                     (a.PortType == "Query-Port" && b.PortType == "Game-Port")))
                    continue;

                conflicts.Add(new PortConflict
                {
                    ServerAId = a.Profile.Id,
                    ServerAName = a.Profile.Name,
                    PortTypeA = a.PortType,
                    ServerBId = b.Profile.Id,
                    ServerBName = b.Profile.Name,
                    PortTypeB = b.PortType,
                    Port = a.Port
                });
            }
        }

        return conflicts;
    }

    public SuggestedPortSet SuggestFreePorts(
        ServerProfile target,
        IEnumerable<ServerProfile> existingServers,
        IGameDefinition game,
        bool checkSystemLocalPorts = false,
        Func<string, IGameDefinition?>? resolveGame = null)
    {
        var usedPorts = CollectUsedPorts(
            existingServers.Where(p => string.IsNullOrEmpty(target.Id) || !string.Equals(p.Id, target.Id, StringComparison.Ordinal)),
            game,
            resolveGame);

        if (checkSystemLocalPorts)
            usedPorts.UnionWith(GetSystemOccupiedPorts());

        var step = Math.Max(1, game.PortStep);

        var preferredGame = target.GamePort > 0 ? target.GamePort : game.DefaultGamePort;
        var newGame = preferredGame > 0
            ? AllocatePort(usedPorts, preferredGame, step, game.ReservesPeerPort)
            : 0;

        var preferredQuery = target.QueryPort > 0 ? target.QueryPort : game.DefaultQueryPort;
        int newQuery;
        if (preferredQuery > 0 && string.Equals(game.Id, "minecraft", StringComparison.OrdinalIgnoreCase) && preferredQuery == preferredGame)
        {
            newQuery = newGame;
        }
        else
        {
            newQuery = preferredQuery > 0
                ? AllocatePort(usedPorts, preferredQuery, step, reservePeerPort: false)
                : 0;
        }

        int newRcon = target.RconPort;
        if (target.RconEnabled || target.TelnetEnabled)
        {
            var preferredRcon = target.RconPort > 0 ? target.RconPort : game.DefaultRconPort;
            if (preferredRcon > 0)
                newRcon = AllocatePort(usedPorts, preferredRcon, step, reservePeerPort: false);
        }

        var preferredWebAdmin = target.WebAdminPort > 0 ? target.WebAdminPort : game.DefaultWebAdminPort;
        var newWebAdmin = preferredWebAdmin > 0
            ? AllocatePort(usedPorts, preferredWebAdmin, step, reservePeerPort: false)
            : 0;

        int newRestApi = target.RestApiPort;
        if (target.RestApiEnabled)
        {
            var preferredRest = target.RestApiPort > 0 ? target.RestApiPort : game.DefaultRestApiPort;
            if (preferredRest > 0)
                newRestApi = AllocatePort(usedPorts, preferredRest, step, reservePeerPort: false);
        }

        var preferredReliable = target.ReliablePort > 0 ? target.ReliablePort : game.DefaultReliablePort;
        var newReliable = preferredReliable > 0
            ? AllocatePort(usedPorts, preferredReliable, step, reservePeerPort: false)
            : 0;

        return new SuggestedPortSet(newGame, newQuery, newRcon, newWebAdmin, newRestApi, newReliable);
    }

    public IReadOnlyList<(ServerProfile Profile, SuggestedPortSet Suggested)> PlanConflictFreePortsForAll(
        IReadOnlyList<ServerProfile> profiles,
        Func<string, IGameDefinition?> resolveGame,
        bool checkSystemLocalPorts = false)
    {
        var plan = new List<(ServerProfile Profile, SuggestedPortSet Suggested)>();
        var allocated = new List<ServerProfile>();
        var systemPorts = checkSystemLocalPorts ? GetSystemOccupiedPorts() : [];

        foreach (var profile in profiles)
        {
            var game = resolveGame(profile.GameId);
            var reservesPeer = ReservesPeerPort(profile, resolveGame);

            bool hasConflict = allocated.Count > 0 && DetectConflicts(allocated.Append(profile), resolveGame).Count > 0;
            if (!hasConflict && DetectConflicts([profile], resolveGame).Count > 0)
                hasConflict = true;
            if (!hasConflict && checkSystemLocalPorts &&
                GetOccupiedPorts(profile, reservesPeer).Any(p => systemPorts.Contains(p.Port)))
                hasConflict = true;

            if (!hasConflict || game is null)
            {
                allocated.Add(CloneWithPorts(profile, new SuggestedPortSet(
                    profile.GamePort, profile.QueryPort, profile.RconPort, profile.WebAdminPort, profile.RestApiPort, profile.ReliablePort)));
                continue;
            }

            var suggested = SuggestFreePorts(profile, allocated, game, checkSystemLocalPorts, resolveGame);
            if (suggested.DiffersFrom(profile))
                plan.Add((profile, suggested));

            allocated.Add(CloneWithPorts(profile, suggested));
        }

        return plan;
    }

    public static bool SupportsRcon(IGameDefinition game)
        => game.PrimaryRemoteAdmin == RemoteAdminProtocol.SourceRcon ||
           game.SecondaryRemoteAdmin == RemoteAdminProtocol.SourceRcon;

    public static bool SupportsTelnet(IGameDefinition game)
        => game.PrimaryRemoteAdmin == RemoteAdminProtocol.Telnet ||
           game.SecondaryRemoteAdmin == RemoteAdminProtocol.Telnet;

    public static string GenerateSecurePassword(int length = 16)
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string lower = "abcdefghijkmnopqrstuvwxyz";
        const string digits = "23456789";
        const string all = upper + lower + digits;

        var targetLen = Math.Max(8, length);
        var chars = new char[targetLen];
        chars[0] = upper[RandomNumberGenerator.GetInt32(upper.Length)];
        chars[1] = lower[RandomNumberGenerator.GetInt32(lower.Length)];
        chars[2] = digits[RandomNumberGenerator.GetInt32(digits.Length)];

        for (var i = 3; i < targetLen; i++)
            chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];

        // Fisher-Yates shuffle with CSPRNG
        for (var i = chars.Length - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }

        return new string(chars);
    }

    public SuggestedPortSet EnsureRconAndConflictFreePorts(
        ServerProfile profile,
        IEnumerable<ServerProfile> existingServers,
        IGameDefinition game,
        bool checkSystemLocalPorts = false,
        Func<string, IGameDefinition?>? resolveGame = null)
    {
        if (SupportsRcon(game))
            profile.RconEnabled = true;

        if (SupportsTelnet(game))
            profile.TelnetEnabled = true;

        if (profile.RconEnabled || profile.TelnetEnabled)
        {
            if (profile.RconPort <= 0 && game.DefaultRconPort > 0)
                profile.RconPort = game.DefaultRconPort;

            if (string.IsNullOrWhiteSpace(profile.AdminPassword))
                profile.AdminPassword = GenerateSecurePassword();
        }

        var suggested = SuggestFreePorts(profile, existingServers, game, checkSystemLocalPorts, resolveGame);
        profile.GamePort = suggested.GamePort;
        profile.QueryPort = suggested.QueryPort;
        profile.RconPort = suggested.RconPort;
        profile.WebAdminPort = suggested.WebAdminPort;
        profile.RestApiPort = suggested.RestApiPort;
        profile.ReliablePort = suggested.ReliablePort;
        return suggested;
    }

    public int FindNextAvailablePort(IEnumerable<ServerProfile> existingProfiles, int preferredStart, int step = 1)
    {
        var used = CollectUsedPorts(existingProfiles, null, null);
        return AllocatePort(used, preferredStart, Math.Max(1, step), reservePeerPort: false);
    }

    public static HashSet<int> GetSystemOccupiedPorts()
    {
        var ports = new HashSet<int>();
        try
        {
            var props = IPGlobalProperties.GetIPGlobalProperties();
            foreach (var ep in props.GetActiveTcpListeners())
                ports.Add(ep.Port);
            foreach (var ep in props.GetActiveUdpListeners())
                ports.Add(ep.Port);
            foreach (var conn in props.GetActiveTcpConnections())
                ports.Add(conn.LocalEndPoint.Port);
        }
        catch
        {
            // Ignore OS/network sandbox restrictions and fall back to profile-based allocation
        }

        return ports;
    }

    private static HashSet<int> CollectUsedPorts(
        IEnumerable<ServerProfile> profiles,
        IGameDefinition? currentGame,
        Func<string, IGameDefinition?>? resolveGame)
    {
        var used = new HashSet<int>();
        foreach (var p in profiles)
        {
            bool reservesPeer = resolveGame?.Invoke(p.GameId)?.ReservesPeerPort
                ?? (currentGame is not null && string.Equals(p.GameId, currentGame.Id, StringComparison.OrdinalIgnoreCase)
                    ? currentGame.ReservesPeerPort
                    : string.Equals(p.GameId, "asa", StringComparison.OrdinalIgnoreCase));

            foreach (var (port, _) in GetOccupiedPorts(p, reservesPeer))
                used.Add(port);
        }

        return used;
    }

    private static bool ReservesPeerPort(ServerProfile profile, Func<string, IGameDefinition?>? resolveGame)
        => resolveGame?.Invoke(profile.GameId)?.ReservesPeerPort
           ?? string.Equals(profile.GameId, "asa", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(int Port, string PortType)> GetOccupiedPorts(ServerProfile p, bool reservesPeerPort)
    {
        if (p.GamePort > 0)
        {
            yield return (p.GamePort, "Game-Port");
            if (reservesPeerPort && p.GamePort < 65535)
                yield return (p.GamePort + 1, "Peer-Port (Game+1)");
        }

        if (p.QueryPort > 0)
            yield return (p.QueryPort, "Query-Port");
        if ((p.RconEnabled || p.TelnetEnabled) && p.RconPort > 0)
            yield return (p.RconPort, !p.RconEnabled && p.TelnetEnabled ? "Telnet-Port" : "RCON-Port");
        if (p.WebAdminPort > 0)
            yield return (p.WebAdminPort, "WebAdmin-Port");
        if (p.RestApiEnabled && p.RestApiPort > 0)
            yield return (p.RestApiPort, "REST-API-Port");
        if (p.ReliablePort > 0)
            yield return (p.ReliablePort, "Reliable-Port");
    }

    private static int AllocatePort(HashSet<int> usedPorts, int preferredStart, int step, bool reservePeerPort)
    {
        int start = Math.Clamp(preferredStart, 1024, reservePeerPort ? 65534 : 65535);
        int maxPort = reservePeerPort ? 65534 : 65535;

        for (int candidate = start; candidate <= maxPort; candidate += step)
        {
            if (IsFree(usedPorts, candidate, reservePeerPort))
            {
                Reserve(usedPorts, candidate, reservePeerPort);
                return candidate;
            }
        }

        if (step > 1)
        {
            for (int candidate = start + 1; candidate <= maxPort; candidate++)
            {
                if (IsFree(usedPorts, candidate, reservePeerPort))
                {
                    Reserve(usedPorts, candidate, reservePeerPort);
                    return candidate;
                }
            }
        }

        return start;
    }

    private static bool IsFree(HashSet<int> usedPorts, int candidate, bool reservePeerPort)
        => !usedPorts.Contains(candidate) && (!reservePeerPort || !usedPorts.Contains(candidate + 1));

    private static void Reserve(HashSet<int> usedPorts, int port, bool reservePeerPort)
    {
        usedPorts.Add(port);
        if (reservePeerPort && port < 65535)
            usedPorts.Add(port + 1);
    }

    private static ServerProfile CloneWithPorts(ServerProfile source, SuggestedPortSet ports) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Name = source.Name,
        GameId = source.GameId,
        GamePort = ports.GamePort,
        QueryPort = ports.QueryPort,
        RconPort = ports.RconPort,
        WebAdminPort = ports.WebAdminPort,
        RestApiPort = ports.RestApiPort,
        ReliablePort = ports.ReliablePort,
        RconEnabled = source.RconEnabled,
        TelnetEnabled = source.TelnetEnabled,
        RestApiEnabled = source.RestApiEnabled
    };
}

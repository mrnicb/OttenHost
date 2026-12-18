using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Validation;
using Xunit;

namespace OttenHost.Tests;

public sealed class PortConflictServiceTests
{
    private static IGameDefinition? ResolveBuiltInGame(string gameId) => gameId switch
    {
        "asa" => new ArkAscendedGameDefinition(),
        "palworld" => new PalworldGameDefinition(),
        "7dtd" => new SevenDaysToDieGameDefinition(),
        _ => null
    };

    [Fact]
    public void DetectConflicts_FindsOverlappingActivePortsAndIgnoresDisabledPorts()
    {
        var service = new PortConflictService();
        var profiles = new[]
        {
            new ServerProfile { Id = "1", Name = "ASA 1", GameId = "asa", GamePort = 7777, QueryPort = 27015, RconPort = 27020, RconEnabled = true },
            new ServerProfile { Id = "2", Name = "Pal 1", GameId = "palworld", GamePort = 8211, QueryPort = 27015, RconPort = 27020, RconEnabled = false, RestApiEnabled = true, RestApiPort = 8212 }
        };

        var conflicts = service.DetectConflicts(profiles);

        // Only QueryPort 27015 collides; RconPort 27020 is disabled on Pal 1 so it must NOT collide.
        var conflict = Assert.Single(conflicts);
        Assert.Equal(27015, conflict.Port);
    }

    [Fact]
    public void DetectConflicts_DetectsAsaPeerPortPlusOneCollision()
    {
        var service = new PortConflictService();
        var profiles = new[]
        {
            new ServerProfile { Id = "1", Name = "ASA Island", GameId = "asa", GamePort = 7777, QueryPort = 27015, RconPort = 27020, RconEnabled = true },
            new ServerProfile { Id = "2", Name = "ASA Scorched", GameId = "asa", GamePort = 7778, QueryPort = 27017, RconPort = 27022, RconEnabled = true }
        };

        var conflicts = service.DetectConflicts(profiles, ResolveBuiltInGame);

        var conflict = Assert.Single(conflicts);
        Assert.Equal(7778, conflict.Port);
        Assert.Contains("Peer-Port", conflict.PortTypeA);
    }

    [Fact]
    public void SuggestFreePorts_AsaCluster_StepsByTwoAndAvoidsPeerPort()
    {
        var service = new PortConflictService();
        var asa = new ArkAscendedGameDefinition();

        var s1 = new ServerProfile { Id = "1", Name = "ASA 1", GameId = "asa", GamePort = 7777, QueryPort = 27015, RconPort = 27020, RconEnabled = true };
        var s2Probe = new ServerProfile { Id = "2", Name = "ASA 2", GameId = "asa", GamePort = 7777, QueryPort = 27015, RconPort = 27020, RconEnabled = true };

        var s2Ports = service.SuggestFreePorts(s2Probe, [s1], asa, checkSystemLocalPorts: false, resolveGame: ResolveBuiltInGame);
        Assert.Equal(7779, s2Ports.GamePort);
        Assert.Equal(27017, s2Ports.QueryPort);
        Assert.Equal(27022, s2Ports.RconPort);

        var s2 = new ServerProfile
        {
            Id = "2",
            Name = "ASA 2",
            GameId = "asa",
            GamePort = s2Ports.GamePort,
            QueryPort = s2Ports.QueryPort,
            RconPort = s2Ports.RconPort,
            RconEnabled = true
        };
        var s3Probe = new ServerProfile { Id = "3", Name = "ASA 3", GameId = "asa", GamePort = 7777, QueryPort = 27015, RconPort = 27020, RconEnabled = true };

        var s3Ports = service.SuggestFreePorts(s3Probe, [s1, s2], asa, checkSystemLocalPorts: false, resolveGame: ResolveBuiltInGame);
        Assert.Equal(7781, s3Ports.GamePort);
        Assert.Equal(27019, s3Ports.QueryPort);
        Assert.Equal(27024, s3Ports.RconPort);

        // Even starting explicitly on 7778 must skip s1's reserved peer port 7778 and s2's 7779/7780, landing on 7782.
        var peerCollideProbe = new ServerProfile { Id = "4", Name = "ASA PeerProbe", GameId = "asa", GamePort = 7778, QueryPort = 27015, RconPort = 27020, RconEnabled = true };
        var peerAvoidPorts = service.SuggestFreePorts(peerCollideProbe, [s1, s2], asa, checkSystemLocalPorts: false, resolveGame: ResolveBuiltInGame);
        Assert.Equal(7782, peerAvoidPorts.GamePort);
    }

    [Fact]
    public void PlanConflictFreePortsForAll_ResolvesThreeAsaClusterServersCleanly()
    {
        var service = new PortConflictService();
        var profiles = new List<ServerProfile>
        {
            new() { Id = "1", Name = "ASA 1", GameId = "asa", GamePort = 7777, QueryPort = 27015, RconPort = 27020, RconEnabled = true },
            new() { Id = "2", Name = "ASA 2", GameId = "asa", GamePort = 7777, QueryPort = 27015, RconPort = 27020, RconEnabled = true },
            new() { Id = "3", Name = "ASA 3", GameId = "asa", GamePort = 7777, QueryPort = 27015, RconPort = 27020, RconEnabled = true }
        };

        var plan = service.PlanConflictFreePortsForAll(profiles, ResolveBuiltInGame, checkSystemLocalPorts: false);

        Assert.Equal(2, plan.Count);
        Assert.Equal("2", plan[0].Profile.Id);
        Assert.Equal(new SuggestedPortSet(7779, 27017, 27022, 0, 0), plan[0].Suggested);
        Assert.Equal("3", plan[1].Profile.Id);
        Assert.Equal(new SuggestedPortSet(7781, 27019, 27024, 0, 0), plan[1].Suggested);

        foreach (var (profile, suggested) in plan)
        {
            profile.GamePort = suggested.GamePort;
            profile.QueryPort = suggested.QueryPort;
            profile.RconPort = suggested.RconPort;
        }

        Assert.Empty(service.DetectConflicts(profiles, ResolveBuiltInGame));
    }

    [Fact]
    public void SuggestFreePorts_PalworldAnd7Dtd_AllocatesRestApiAndWebAdminPorts()
    {
        var service = new PortConflictService();
        var palworld = new PalworldGameDefinition();
        var sevenDtd = new SevenDaysToDieGameDefinition();

        var pal1 = new ServerProfile { Id = "p1", Name = "Pal 1", GameId = "palworld", GamePort = 8211, QueryPort = 27015, RconPort = 25575, RconEnabled = true, RestApiPort = 8212, RestApiEnabled = true };
        var pal2 = new ServerProfile { Id = "p2", Name = "Pal 2", GameId = "palworld", GamePort = 8211, QueryPort = 27015, RconPort = 25575, RconEnabled = true, RestApiPort = 8212, RestApiEnabled = true };

        var pal2Suggested = service.SuggestFreePorts(pal2, [pal1], palworld, checkSystemLocalPorts: false, resolveGame: ResolveBuiltInGame);
        Assert.Equal(8213, pal2Suggested.GamePort);
        Assert.Equal(27016, pal2Suggested.QueryPort);
        Assert.Equal(25576, pal2Suggested.RconPort);
        Assert.Equal(8214, pal2Suggested.RestApiPort);

        var sd1 = new ServerProfile { Id = "s1", Name = "7DTD 1", GameId = "7dtd", GamePort = 26900, QueryPort = 26901, RconPort = 8081, RconEnabled = true, WebAdminPort = 8080 };
        var sd2 = new ServerProfile { Id = "s2", Name = "7DTD 2", GameId = "7dtd", GamePort = 26900, QueryPort = 26901, RconPort = 8081, RconEnabled = true, WebAdminPort = 8080 };

        var sd2Suggested = service.SuggestFreePorts(sd2, [sd1], sevenDtd, checkSystemLocalPorts: false, resolveGame: ResolveBuiltInGame);
        Assert.Equal(26902, sd2Suggested.GamePort);
        Assert.Equal(26903, sd2Suggested.QueryPort);
        Assert.Equal(8083, sd2Suggested.RconPort);
        Assert.Equal(8082, sd2Suggested.WebAdminPort);
    }
}

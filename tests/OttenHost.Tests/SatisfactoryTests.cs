using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Firewall;
using OttenHost.Services.Validation;
using Xunit;

namespace OttenHost.Tests;

public sealed class SatisfactoryTests
{
    [Fact]
    public void Registry_ContainsMinecraftAndSatisfactoryDefinitions()
    {
        var registry = new GameDefinitionRegistry();

        var sf = registry.GetById("satisfactory");
        var mc = registry.GetById("minecraft");

        Assert.NotNull(sf);
        Assert.Equal(1690800, sf.SteamAppId);
        Assert.True(sf.UsesSteamCmd);
        Assert.True(sf.SupportsBetaBranch);
        Assert.Equal(7777, sf.DefaultGamePort);
        Assert.Equal(8888, sf.DefaultReliablePort);

        Assert.NotNull(mc);
        Assert.False(mc.UsesSteamCmd);
        Assert.True(mc.SupportsJavaRuntime);
        Assert.Equal(25565, mc.DefaultGamePort);
        Assert.Equal(25575, mc.DefaultRconPort);
    }

    [Fact]
    public void Satisfactory_FirewallRulesAndLaunchArgs_Include7777UdpTcpAnd8888Tcp()
    {
        var sf = new SatisfactoryGameDefinition();
        var fw = new WindowsFirewallService();

        var profile = new ServerProfile
        {
            Name = "Satisfactory 1.0",
            GameId = "satisfactory",
            GamePort = 7777,
            ReliablePort = 8888,
            ExternalReliablePort = 18888
        };

        var rules = fw.GetRequiredRules(profile, sf);
        Assert.Equal(3, rules.Count);
        Assert.Contains(rules, r => r.Port == 7777 && r.Protocol == "UDP");
        Assert.Contains(rules, r => r.Port == 7777 && r.Protocol == "TCP");
        Assert.Contains(rules, r => r.Port == 8888 && r.Protocol == "TCP");

        var args = sf.BuildLaunchArguments(profile);
        Assert.Contains("-Port=7777", args);
        Assert.Contains("-ReliablePort=8888", args);
        Assert.Contains("-ExternalReliablePort=18888", args);
    }

    [Fact]
    public void PortConflictService_DetectsAsa7777VsSatisfactory7777_AndStepsTwoSatisfactoryServers()
    {
        var registry = new GameDefinitionRegistry();
        var conflictsSvc = new PortConflictService();

        var asa = new ServerProfile { Id = "asa-1", Name = "ASA", GameId = "asa", GamePort = 7777, QueryPort = 27015, RconPort = 27020, RconEnabled = true };
        var sf1 = new ServerProfile { Id = "sf-1", Name = "SF 1", GameId = "satisfactory", GamePort = 7777, ReliablePort = 8888, QueryPort = 0, RconPort = 0, RconEnabled = false };

        var collisions = conflictsSvc.DetectConflicts([asa, sf1], id => registry.GetById(id));
        Assert.Contains(collisions, c => c.Port == 7777);

        var sfDef = new SatisfactoryGameDefinition();
        var sf2Probe = new ServerProfile { Id = "sf-2", Name = "SF 2", GameId = "satisfactory", GamePort = 7777, ReliablePort = 8888, QueryPort = 0, RconPort = 0, RconEnabled = false };
        var suggested = conflictsSvc.SuggestFreePorts(sf2Probe, [sf1], sfDef, checkSystemLocalPorts: false, resolveGame: id => registry.GetById(id));

        Assert.Equal(7779, suggested.GamePort);
        Assert.Equal(8890, suggested.ReliablePort);
    }

    [Fact]
    public void PortConflictService_MinecraftSameServerShares25565TcpAndUdpWithoutFalseSelfConflict()
    {
        var registry = new GameDefinitionRegistry();
        var conflictsSvc = new PortConflictService();

        var mc1 = new ServerProfile { Id = "mc-1", Name = "MC 1", GameId = "minecraft", GamePort = 25565, QueryPort = 25565, RconPort = 25575, RconEnabled = true };
        Assert.Empty(conflictsSvc.DetectConflicts([mc1], id => registry.GetById(id)));

        var mc2Probe = new ServerProfile { Id = "mc-2", Name = "MC 2", GameId = "minecraft", GamePort = 25565, QueryPort = 25565, RconPort = 25575, RconEnabled = true };
        var mcDef = new MinecraftGameDefinition();
        var suggested = conflictsSvc.SuggestFreePorts(mc2Probe, [mc1], mcDef, checkSystemLocalPorts: false, resolveGame: id => registry.GetById(id));

        Assert.Equal(25566, suggested.GamePort);
        Assert.Equal(25566, suggested.QueryPort);
        Assert.Equal(25576, suggested.RconPort);
    }
}

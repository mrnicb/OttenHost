using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Firewall;
using Xunit;

namespace OttenHost.Tests;

public sealed class WindowsFirewallServiceTests
{
    [Fact]
    public void GetRequiredRules_GeneratesSeparateUdpAndTcpRulesAcrossGames()
    {
        var service = new WindowsFirewallService();

        // ASA: Game(7777 UDP), Peer(7778 UDP), Query(27015 UDP), RCON(27020 TCP)
        var asaProfile = new ServerProfile { Name = "ASA Island [PvE]", GameId = "asa", GamePort = 7777, QueryPort = 27015, RconPort = 27020, RconEnabled = true };
        var asaRules = service.GetRequiredRules(asaProfile, new ArkAscendedGameDefinition());
        Assert.Contains(asaRules, r => r.Port == 7777 && r.Protocol == "UDP");
        Assert.Contains(asaRules, r => r.Port == 7778 && r.Protocol == "UDP");
        Assert.Contains(asaRules, r => r.Port == 27015 && r.Protocol == "UDP");
        Assert.Contains(asaRules, r => r.Port == 27020 && r.Protocol == "TCP");

        // 7DTD: Game(26900 TCP AND 26900 UDP), +1/+2 UDP, Telnet(8081 TCP), WebAdmin(8080 TCP)
        var sdtdProfile = new ServerProfile { Name = "7DTD", GameId = "7dtd", GamePort = 26900, QueryPort = 26901, RconPort = 8081, TelnetEnabled = true, WebAdminPort = 8080 };
        var sdtdRules = service.GetRequiredRules(sdtdProfile, new SevenDaysToDieGameDefinition());
        Assert.Contains(sdtdRules, r => r.Port == 26900 && r.Protocol == "TCP");
        Assert.Contains(sdtdRules, r => r.Port == 26900 && r.Protocol == "UDP");
        Assert.Contains(sdtdRules, r => r.Port == 26901 && r.Protocol == "UDP");
        Assert.Contains(sdtdRules, r => r.Port == 26902 && r.Protocol == "UDP");
        Assert.Contains(sdtdRules, r => r.Port == 8081 && r.Protocol == "TCP");
        Assert.Contains(sdtdRules, r => r.Port == 8080 && r.Protocol == "TCP");

        var commands = service.BuildNetshCommands(asaProfile, new ArkAscendedGameDefinition());
        Assert.Contains(commands, c => c.Contains("protocol=UDP localport=7777") && c.Contains("OttenHost - ASA Island PvE (UDP 7777)"));
        Assert.Contains(commands, c => c.Contains("protocol=TCP localport=27020"));
    }
}

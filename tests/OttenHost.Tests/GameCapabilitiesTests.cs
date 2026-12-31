using OttenHost.Core.Games;
using OttenHost.GameDefinitions;
using Xunit;

namespace OttenHost.Tests;

public sealed class GameCapabilitiesTests
{
    private readonly GameDefinitionRegistry _registry = new();

    [Fact]
    public void Registry_RegistersAllElevenBuiltInGames()
    {
        var all = _registry.GetAll();
        Assert.Equal(11, all.Count);

        string[] expectedIds =
        [
            "asa",
            "7dtd",
            "palworld",
            "minecraft",
            "satisfactory",
            "arcanemp",
            "valheim",
            "vrising",
            "projectzomboid",
            "enshrouded",
            "rust"
        ];

        foreach (var id in expectedIds)
            Assert.NotNull(_registry.GetById(id));
    }

    [Theory]
    [InlineData("asa", 2430930, 2399830, true, true, true, false, false, true, true, false, "GameUserSettings.ini", ConfigFormatKind.Ini, 2)]
    [InlineData("7dtd", 294420, 251570, true, true, false, false, false, false, true, false, "serverconfig.xml", ConfigFormatKind.Xml, 1)]
    [InlineData("palworld", 2394010, 1623730, true, true, true, false, false, false, false, false, "PalWorldSettings.ini", ConfigFormatKind.Ini, 1)]
    [InlineData("minecraft", 0, 0, false, false, true, false, true, false, true, false, "server.properties", ConfigFormatKind.Properties, 1)]
    [InlineData("satisfactory", 1690800, 526870, true, true, false, true, false, false, false, false, "Game.ini", ConfigFormatKind.Ini, 2)]
    [InlineData("arcanemp", 0, 0, false, false, false, true, false, false, false, true, "server.json", ConfigFormatKind.Json, 1)]
    [InlineData("valheim", 896660, 892970, true, true, false, false, false, false, false, false, "", ConfigFormatKind.Ini, 0)]
    [InlineData("vrising", 1829350, 1604030, true, true, true, false, false, false, false, false, "ServerHostSettings.json", ConfigFormatKind.Json, 1)]
    [InlineData("projectzomboid", 380870, 108600, true, true, true, false, false, false, false, false, "servertest.ini", ConfigFormatKind.Ini, 1)]
    [InlineData("enshrouded", 2278520, 1203620, true, true, false, false, false, false, false, false, "enshrouded_server.json", ConfigFormatKind.Json, 1)]
    [InlineData("rust", 258550, 252490, true, true, true, false, false, false, true, false, "server.cfg", ConfigFormatKind.Ini, 1)]
    public void BuiltInGame_HasAccurateCapabilitiesSteamIdsAndConfigFiles(
        string gameId,
        int expectedSteamAppId,
        int expectedSteamClientAppId,
        bool supportsSteamCmd,
        bool supportsSteamStaging,
        bool supportsRcon,
        bool supportsHttpStatusApi,
        bool supportsModLoaders,
        bool supportsClusters,
        bool supportsWorldSelection,
        bool requiresExternalDatabaseOptional,
        string expectedDefaultConfigFileName,
        ConfigFormatKind expectedConfigFormat,
        int expectedConfigFileCount)
    {
        var game = _registry.GetById(gameId);
        Assert.NotNull(game);

        Assert.Equal(expectedSteamAppId, game!.SteamAppId);
        Assert.Equal(expectedSteamClientAppId, game.SteamClientAppId);
        Assert.Equal(expectedConfigFileCount, game.ConfigFiles.Count);

        var caps = game.Capabilities;
        Assert.Equal(supportsSteamCmd, caps.SupportsSteamCmd);
        Assert.Equal(supportsSteamStaging, caps.SupportsSteamStaging);
        Assert.Equal(supportsRcon, caps.SupportsRcon);
        Assert.Equal(supportsHttpStatusApi, caps.SupportsHttpStatusApi);
        Assert.Equal(supportsModLoaders, caps.SupportsModLoaders);
        Assert.Equal(supportsClusters, caps.SupportsClusters);
        Assert.Equal(supportsWorldSelection, caps.SupportsWorldSelection);
        Assert.Equal(requiresExternalDatabaseOptional, caps.RequiresExternalDatabaseOptional);
        Assert.Equal(expectedDefaultConfigFileName, caps.DefaultConfigFileName);
        Assert.Equal(expectedConfigFormat, caps.SupportedConfigFormat);

        if (expectedConfigFileCount > 0)
        {
            var primary = game.ConfigFiles[0];
            Assert.Equal(expectedDefaultConfigFileName, Path.GetFileName(primary.RelativePath));
            var mappedKind = primary.Format switch
            {
                ConfigFormat.JavaProperties => ConfigFormatKind.Properties,
                ConfigFormat.XmlServerConfig => ConfigFormatKind.Xml,
                ConfigFormat.Json => ConfigFormatKind.Json,
                _ => ConfigFormatKind.Ini
            };
            Assert.Equal(expectedConfigFormat, mappedKind);
        }
    }

    [Fact]
    public void Tier1SteamCmdGames_HaveExpectedPortsAndLaunchArguments()
    {
        var valheim = _registry.GetById("valheim")!;
        Assert.Equal(2456, valheim.DefaultGamePort);
        Assert.Equal(2457, valheim.DefaultQueryPort);
        Assert.Equal(3, valheim.PortStep);
        Assert.True(valheim.ReservesPeerPort);

        var valheimArgs = valheim.BuildLaunchArguments(new Core.Models.ServerProfile
        {
            Name = "Nordheim",
            GamePort = 2456,
            MapName = "Midgard",
            ServerPassword = "vikingpass",
            InstallDirectory = @"C:\Servers\Valheim"
        });
        Assert.Contains("-nographics -batchmode", valheimArgs);
        Assert.Contains("-name \"Nordheim\"", valheimArgs);
        Assert.Contains("-port 2456", valheimArgs);
        Assert.Contains("-world \"Midgard\"", valheimArgs);
        Assert.Contains("-password \"vikingpass\"", valheimArgs);

        var vrising = _registry.GetById("vrising")!;
        Assert.Equal(9876, vrising.DefaultGamePort);
        Assert.Equal(9877, vrising.DefaultQueryPort);
        Assert.Equal(25575, vrising.DefaultRconPort);

        var pz = _registry.GetById("projectzomboid")!;
        Assert.Equal(16261, pz.DefaultGamePort);
        Assert.Equal(16262, pz.DefaultQueryPort);
        Assert.Equal(27015, pz.DefaultRconPort);

        var enshrouded = _registry.GetById("enshrouded")!;
        Assert.Equal(15636, enshrouded.DefaultGamePort);
        Assert.Equal(15637, enshrouded.DefaultQueryPort);

        var rust = _registry.GetById("rust")!;
        Assert.Equal(28015, rust.DefaultGamePort);
        Assert.Equal(28016, rust.DefaultQueryPort);
        Assert.Equal(28017, rust.DefaultRconPort);
    }
}

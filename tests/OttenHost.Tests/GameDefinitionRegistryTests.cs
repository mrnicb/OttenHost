using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using Xunit;

namespace OttenHost.Tests;

public sealed class GameDefinitionRegistryTests : IDisposable
{
    private readonly string _tempGamesDir = Path.Combine(Path.GetTempPath(), "OttenHost_Games_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Registry_ContainsAllMvpGamesAndLoadsCustomManifest()
    {
        Directory.CreateDirectory(_tempGamesDir);
        var manifestJson = """
        {
          "id": "valheim",
          "displayName": "Valheim Dedicated Server",
          "shortName": "Valheim",
          "steamAppId": 896660,
          "serverExecutableRelativePath": "valheim_server.exe",
          "defaultMap": "Dedicated",
          "defaultGamePort": 2456,
          "launchArgumentsTemplate": "-name \"{SessionName}\" -port {GamePort} -world \"{Map}\""
        }
        """;
        File.WriteAllText(Path.Combine(_tempGamesDir, "valheim.json"), manifestJson);

        var registry = new GameDefinitionRegistry(_tempGamesDir);

        var asa = registry.GetById("asa");
        var sdtd = registry.GetById("7dtd");
        var pal = registry.GetById("palworld");
        var valheim = registry.GetById("valheim");

        Assert.NotNull(asa);
        Assert.Equal(2430930, asa.SteamAppId);
        Assert.NotNull(sdtd);
        Assert.Equal(294420, sdtd.SteamAppId);
        Assert.NotNull(pal);
        Assert.Equal(2394010, pal.SteamAppId);
        Assert.NotNull(valheim);
        Assert.Equal(896660, valheim.SteamAppId);

        var asaArgs = asa.BuildLaunchArguments(new ServerProfile
        {
            Name = "My ASA",
            MapName = "TheCenter_WP",
            GamePort = 7777,
            QueryPort = 27015,
            RconPort = 27020,
            RconEnabled = true,
            Mods = "123,456",
            ClusterId = "ClusterA"
        });
        Assert.Contains("TheCenter_WP?listen?", asaArgs);
        Assert.Contains("-mods=123,456", asaArgs);
        Assert.Contains("-clusterid=ClusterA", asaArgs);
    }

    [Fact]
    public void ArkAscended_AvailableMaps_ContainsAllOfficialMapsAndSupportsCustomMapsInLaunchArgs()
    {
        var asa = new ArkAscendedGameDefinition();

        string[] expectedMaps =
        [
            "TheIsland_WP",
            "ScorchedEarth_WP",
            "TheCenter_WP",
            "Aberration_WP",
            "Extinction_WP",
            "Astraeos_WP",
            "Ragnarok_WP",
            "Valguero_WP",
            "LostColony_WP",
            "Genesis_WP",
            "Dragontopia_WP",
            "BobsMissions_WP"
        ];

        Assert.Equal(expectedMaps, asa.AvailableMaps);
        Assert.Contains("Dragontopia_WP", asa.AvailableMaps);
        Assert.Contains("Genesis_WP", asa.AvailableMaps);
        Assert.Contains("Valguero_WP", asa.AvailableMaps);

        foreach (var map in new[] { "Dragontopia_WP", "Genesis_WP", "Valguero_WP", "Svartalfheim_WP" })
        {
            var args = asa.BuildLaunchArguments(new ServerProfile
            {
                Name = $"ASA {map}",
                MapName = map,
                GamePort = 7777,
                QueryPort = 27015,
                RconPort = 27020,
                RconEnabled = true
            });
            Assert.StartsWith($"{map}?listen?", args, StringComparison.Ordinal);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempGamesDir))
            Directory.Delete(_tempGamesDir, recursive: true);
    }
}

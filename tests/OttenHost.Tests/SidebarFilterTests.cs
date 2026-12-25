using OttenHost.Core.Search;
using Xunit;

namespace OttenHost.Tests;

public sealed class SidebarFilterTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("island", true)]
    [InlineData("ISLAND", true)]
    [InlineData("survival", true)]
    [InlineData("asa", true)]
    [InlineData("palworld", false)]
    [InlineData("minecraft", false)]
    public void Matches_FiltersByNameAndGameCaseInsensitively(string? query, bool expected)
    {
        var actual = SidebarFilterHelper.Matches(
            serverName: "Cluster The Island",
            gameDisplayName: "ARK: Survival Ascended",
            gameShortName: "ASA",
            query: query);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Matches_EmptyQueryResetsFilter()
    {
        Assert.True(SidebarFilterHelper.Matches("ATM10 Modpack", "Minecraft", "MC", ""));
        Assert.True(SidebarFilterHelper.Matches("ATM10 Modpack", "Minecraft", "MC", "   "));
        Assert.False(SidebarFilterHelper.Matches("ATM10 Modpack", "Minecraft", "MC", "satisfactory"));
        Assert.True(SidebarFilterHelper.Matches("ATM10 Modpack", "Minecraft", "MC", "mc"));
    }
}

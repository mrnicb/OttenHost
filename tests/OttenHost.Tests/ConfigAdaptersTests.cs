using System.Globalization;
using OttenHost.Core.Config;
using Xunit;

namespace OttenHost.Tests;

public sealed class ConfigAdaptersTests
{
    [Fact]
    public void IniAdapter_PreservesCommentsAndUpdatesExistingAndAddsNewKeys()
    {
        var raw = "; Comment header\r\n[SessionSettings]\r\nSessionName=OldServer\r\n\r\n[ServerSettings]\r\nDifficultyOffset=1.0\r\n";
        var adapter = new IniConfigAdapter();

        var parsed = adapter.Parse(raw);
        Assert.Equal("OldServer", parsed["SessionSettings/SessionName"]);
        Assert.Equal("1.0", parsed["ServerSettings/DifficultyOffset"]);

        var updated = adapter.ApplyChanges(raw, new Dictionary<string, string>
        {
            ["SessionSettings/SessionName"] = "OttenHost ASA",
            ["ServerSettings/RCONEnabled"] = "True",
            ["/Script/Engine.GameSession/MaxPlayers"] = "50"
        });

        Assert.Contains("; Comment header", updated);
        Assert.Contains("SessionName=OttenHost ASA", updated);
        Assert.Contains("RCONEnabled=True", updated);
        Assert.Contains("[/Script/Engine.GameSession]", updated);
        Assert.Contains("MaxPlayers=50", updated);
    }

    [Fact]
    public void IniAdapter_RoundTripSafe_PreservesUnknownModSectionsAndRepeatedGameIniKeys()
    {
        var raw =
            "; Custom Game.ini Header\r\n" +
            "[/Script/ShooterGame.ShooterGameMode]\r\n" +
            "EggHatchSpeedMultiplier=2.0\r\n" +
            "ConfigOverrideItemMaxQuantity=(ItemClassString=\"PrimalItemResource_Metal_C\",Quantity=(MaxItemQuantity=1000,bIgnoreMultiplier=true))\r\n" +
            "ConfigOverrideItemMaxQuantity=(ItemClassString=\"PrimalItemResource_Stone_C\",Quantity=(MaxItemQuantity=500,bIgnoreMultiplier=true))\r\n" +
            "ExcludeItemIndices=101\r\n" +
            "ExcludeItemIndices=202\r\n" +
            "\r\n" +
            "[AwesomeSpyGlass]\r\n" +
            "AllowOutline=True\r\n";

        var adapter = new IniConfigAdapter();
        var detailed = adapter.ParseDetailed(raw);

        Assert.Contains("/Script/ShooterGame.ShooterGameMode/ConfigOverrideItemMaxQuantity", detailed.RepeatedKeys);
        Assert.Contains("/Script/ShooterGame.ShooterGameMode/ExcludeItemIndices", detailed.RepeatedKeys);
        Assert.Equal(2, detailed.MultiValues["/Script/ShooterGame.ShooterGameMode/ConfigOverrideItemMaxQuantity"].Count);
        Assert.Equal("True", detailed.SingleValues["AwesomeSpyGlass/AllowOutline"]);

        // Updating only a single key must NOT destroy repeated keys, comments, or unknown mod sections
        var updatedSingleOnly = adapter.ApplyChanges(raw, new Dictionary<string, string>
        {
            ["/Script/ShooterGame.ShooterGameMode/EggHatchSpeedMultiplier"] = "5.0"
        });

        Assert.Contains("; Custom Game.ini Header", updatedSingleOnly);
        Assert.Contains("EggHatchSpeedMultiplier=5.0", updatedSingleOnly);
        Assert.Contains("PrimalItemResource_Metal_C", updatedSingleOnly);
        Assert.Contains("PrimalItemResource_Stone_C", updatedSingleOnly);
        Assert.Contains("ExcludeItemIndices=101", updatedSingleOnly);
        Assert.Contains("ExcludeItemIndices=202", updatedSingleOnly);
        Assert.Contains("[AwesomeSpyGlass]", updatedSingleOnly);
        Assert.Contains("AllowOutline=True", updatedSingleOnly);

        // Explicitly updating repeated keys replaces only that repeated key cleanly while preserving everything else
        var updatedMulti = adapter.ApplyChanges(
            updatedSingleOnly,
            new Dictionary<string, string>(),
            new Dictionary<string, IReadOnlyList<string>>
            {
                ["/Script/ShooterGame.ShooterGameMode/ExcludeItemIndices"] = ["101", "202", "303"]
            });

        var reparsed = adapter.ParseDetailed(updatedMulti);
        Assert.Equal(["101", "202", "303"], reparsed.MultiValues["/Script/ShooterGame.ShooterGameMode/ExcludeItemIndices"]);
        Assert.Equal(2, reparsed.MultiValues["/Script/ShooterGame.ShooterGameMode/ConfigOverrideItemMaxQuantity"].Count);
        Assert.Equal("True", reparsed.SingleValues["AwesomeSpyGlass/AllowOutline"]);
    }

    [Fact]
    public void PalworldIniAdapter_HandlesQuotedCommasAndUnknownKeys()
    {
        var raw = "[/Script/Pal.PalGameWorldSettings]\r\nOptionSettings=(Difficulty=None,DayTimeSpeedRate=1.000000,ServerName=\"Hello, World\",UnknownSetting=42,RCONEnabled=False)\r\n";
        var adapter = new PalWorldIniConfigAdapter();

        var parsed = adapter.Parse(raw);
        Assert.Equal("Hello, World", parsed["ServerName"]);
        Assert.Equal("42", parsed["UnknownSetting"]);
        Assert.Equal("False", parsed["RCONEnabled"]);

        var updated = adapter.ApplyChanges(raw, new Dictionary<string, string>
        {
            ["ServerName"] = "OttenHost, Palworld",
            ["RCONEnabled"] = "true",
            ["RESTAPIEnabled"] = "True"
        });

        Assert.True(adapter.TryValidate(updated, out var err), err);
        var reparsed = adapter.Parse(updated);
        Assert.Equal("OttenHost, Palworld", reparsed["ServerName"]);
        Assert.Equal("True", reparsed["RCONEnabled"]);
        Assert.Equal("42", reparsed["UnknownSetting"]);
    }

    [Fact]
    public void PalworldIniAdapter_ParsesAndRoundTripsNestedParenthesesLikeCrossplayPlatforms()
    {
        var raw =
            "[/Script/Pal.PalGameWorldSettings]\r\n" +
            "OptionSettings=(Difficulty=None,ExpRate=1.000000,ServerName=\"Otten, Pal\",CrossplayPlatforms=(Steam,PS5,Xbox,Mac),RCONEnabled=True)\r\n";
        var adapter = new PalWorldIniConfigAdapter();

        Assert.True(adapter.TryValidate(raw, out var err), err);
        var parsed = adapter.Parse(raw);

        Assert.Equal("(Steam,PS5,Xbox,Mac)", parsed["CrossplayPlatforms"]);
        Assert.Equal("Otten, Pal", parsed["ServerName"]);
        Assert.Equal("True", parsed["RCONEnabled"]);

        var updated = adapter.ApplyChanges(raw, new Dictionary<string, string>
        {
            ["ExpRate"] = "2.5",
            ["CrossplayPlatforms"] = "(Steam,PS5,Xbox)"
        });

        Assert.True(adapter.TryValidate(updated, out var err2), err2);
        Assert.Contains("CrossplayPlatforms=(Steam,PS5,Xbox)", updated);
        Assert.DoesNotContain("CrossplayPlatforms=\"", updated);

        var reparsed = adapter.Parse(updated);
        Assert.Equal("(Steam,PS5,Xbox)", reparsed["CrossplayPlatforms"]);
        Assert.Equal("2.500000", reparsed["ExpRate"]);
        Assert.Equal("Otten, Pal", reparsed["ServerName"]);
        Assert.Equal("True", reparsed["RCONEnabled"]);
    }

    [Fact]
    public void PalworldIniAdapter_AlwaysFormatsFloatsWithInvariantDotUnderGermanLocale()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var raw = "[/Script/Pal.PalGameWorldSettings]\r\nOptionSettings=(DayTimeSpeedRate=1.000000,ExpRate=1.000000,ServerName=\"Test\")\r\n";
            var adapter = new PalWorldIniConfigAdapter();

            var updated = adapter.ApplyChanges(raw, new Dictionary<string, string>
            {
                ["DayTimeSpeedRate"] = "1,5",
                ["ExpRate"] = "2.25",
                ["PalCaptureRate"] = "1.8",
                ["ServerDescription"] = "Willkommen, Überlebende (PvE)"
            });

            Assert.Contains("DayTimeSpeedRate=1.500000", updated);
            Assert.Contains("ExpRate=2.250000", updated);
            Assert.Contains("PalCaptureRate=1.800000", updated);
            Assert.Contains("ServerDescription=\"Willkommen, Überlebende (PvE)\"", updated);
            Assert.DoesNotContain("DayTimeSpeedRate=1,5", updated);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void XmlServerConfigAdapter_UpdatesPropertiesPreservingCommentsAndRejectsInvalidXml()
    {
        var raw = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<ServerSettings>\n  <!-- Server identity -->\n  <property name=\"ServerName\" value=\"Old 7DTD\"/>\n  <property name=\"ServerPort\" value=\"26900\"/>\n</ServerSettings>";
        var adapter = new XmlServerConfigAdapter();

        var parsed = adapter.Parse(raw);
        Assert.Equal("Old 7DTD", parsed["ServerName"]);
        Assert.Equal("26900", parsed["ServerPort"]);

        var updated = adapter.ApplyChanges(raw, new Dictionary<string, string>
        {
            ["ServerName"] = "OttenHost 7DTD",
            ["TelnetEnabled"] = "true"
        });

        Assert.Contains("<!-- Server identity -->", updated);
        var reparsed = adapter.Parse(updated);
        Assert.Equal("OttenHost 7DTD", reparsed["ServerName"]);
        Assert.Equal("true", reparsed["TelnetEnabled"]);

        Assert.False(adapter.TryValidate("<ServerSettings><unclosed></ServerSettings>", out _));
    }
}

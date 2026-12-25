using OttenHost.Core.Config;
using OttenHost.Core.Games;
using Xunit;

namespace OttenHost.Tests;

public sealed class ConfigLocalizationTests
{
    [Fact]
    public void LocalizeCategory_SwitchesCleanlyBetweenDeAndEn_AndSupportsCacheInvalidation()
    {
        ConfigSchemaLocalizer.InvalidateCache();

        Assert.Equal("Alle", ConfigSchemaLocalizer.LocalizeCategory(ConfigSchemaLocalizer.AllCategoryKey, "de"));
        Assert.Equal("All", ConfigSchemaLocalizer.LocalizeCategory(ConfigSchemaLocalizer.AllCategoryKey, "en"));

        Assert.Equal("Allgemein", ConfigSchemaLocalizer.LocalizeCategory("Allgemein", "de"));
        Assert.Equal("General", ConfigSchemaLocalizer.LocalizeCategory("Allgemein", "en"));

        Assert.Equal("Welt & Regeln", ConfigSchemaLocalizer.LocalizeCategory("Welt & Regeln", "de"));
        Assert.Equal("World & Rules", ConfigSchemaLocalizer.LocalizeCategory("Welt & Regeln", "en"));

        Assert.Equal("Netzwerk & RCON", ConfigSchemaLocalizer.LocalizeCategory("Netzwerk & RCON", "de"));
        Assert.Equal("Network & RCON", ConfigSchemaLocalizer.LocalizeCategory("Netzwerk & RCON", "en"));

        Assert.Equal("Sicherheit", ConfigSchemaLocalizer.LocalizeCategory("Sicherheit", "de"));
        Assert.Equal("Security", ConfigSchemaLocalizer.LocalizeCategory("Sicherheit", "en"));

        Assert.Equal("Mod / Unknown Keys", ConfigSchemaLocalizer.LocalizeCategory(ConfigSchemaLocalizer.UnknownCategoryKey, "en"));

        ConfigSchemaLocalizer.InvalidateCache();
        Assert.Equal("World & Rules", ConfigSchemaLocalizer.LocalizeCategory("Welt & Regeln", "en-US"));
    }

    [Fact]
    public void LocalizeField_TranslatesKnownMinecraftSchema_AndHumanizesUnknownKeyInEnglish()
    {
        ConfigSchemaLocalizer.InvalidateCache();

        var known = new ConfigFieldSchema
        {
            Key = "motd",
            DisplayName = "Server-MOTD / Name",
            Category = "Allgemein",
            Description = "Beschreibung in der Minecraft-Serverliste.",
            DefaultValue = "A Minecraft Server"
        };

        var de = ConfigSchemaLocalizer.LocalizeField(known, "de");
        var en = ConfigSchemaLocalizer.LocalizeField(known, "en");

        Assert.Equal("Server-MOTD / Name", de.DisplayName);
        Assert.Equal("Allgemein", de.CategoryDisplayName);
        Assert.Equal("Server MOTD / Name", en.DisplayName);
        Assert.Equal("General", en.CategoryDisplayName);
        Assert.Contains("multiplayer server list", en.Description);

        var unknown = new ConfigFieldSchema
        {
            Key = "CustomSection/MyModSetting",
            DisplayName = "Mein deutsches Label",
            Category = "Sicherheit",
            Description = "Deutsche Beschreibung",
            DefaultValue = ""
        };

        var unknownEn = ConfigSchemaLocalizer.LocalizeField(unknown, "en");
        Assert.Equal("My Mod Setting", unknownEn.DisplayName);
        Assert.DoesNotContain("Deutsche Beschreibung", unknownEn.Description);
        Assert.Equal("Security", unknownEn.CategoryDisplayName);
        Assert.Equal("(empty)", ConfigSchemaLocalizer.FormatDefaultLabel(unknown.DefaultValue, "en"));
        Assert.Equal("(leer)", ConfigSchemaLocalizer.FormatDefaultLabel(unknown.DefaultValue, "de"));
    }
}

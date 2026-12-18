using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.Services.Mods;
using Xunit;

namespace OttenHost.Tests;

public sealed class ModManagerServiceTests : IDisposable
{
    private readonly string _rootDir;
    private readonly AppPaths _paths;
    private readonly ModManagerService _modService;

    public ModManagerServiceTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "OttenHostModTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(explicitDataRoot: _rootDir);
        _paths.EnsureDirectoriesExist();
        _modService = new ModManagerService(_paths);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_rootDir))
                Directory.Delete(_rootDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void AsaModList_SupportsLoadOrderMoveAndEnableDisableSync()
    {
        var entries = new List<AsaModEntry>
        {
            new() { ModId = "928597", Name = "Automated Ark", Enabled = true },
            new() { ModId = "928793", Name = "Cryo Storage", Enabled = true },
            new() { ModId = "929420", Name = "Super Spyglass Plus", Enabled = true }
        };

        Assert.True(ModManagerService.MoveModUp(entries, 2));
        Assert.Equal("929420", entries[1].ModId);

        entries[0].Enabled = false;
        var profile = new ServerProfile();
        ModManagerService.ApplyAsaModsToProfile(profile, entries);

        Assert.Equal("929420,928793", profile.Mods);
        Assert.Equal(3, profile.AsaMods.Count);
        Assert.False(profile.AsaMods[0].Enabled);
    }

    [Fact]
    public void ParseBulkModIds_ExtractsUniqueNumericIdsAcrossDelimiters()
    {
        var parsed = ModManagerService.ParseBulkModIds("928597, 928793\n-mods=929420; 928597\nabc");
        Assert.Equal(["928597", "928793", "929420"], parsed);
    }

    [Fact]
    public void MinecraftMods_ListsAndTogglesJarAndDisabledExtension()
    {
        var serverDir = Path.Combine(_rootDir, "mc_server");
        var modsDir = Path.Combine(serverDir, "mods");
        Directory.CreateDirectory(modsDir);
        File.WriteAllBytes(Path.Combine(modsDir, "jei-1.21.jar"), [1, 2, 3, 4]);
        File.WriteAllBytes(Path.Combine(modsDir, "journeymap.jar.disabled"), [5, 6]);

        var list = ModManagerService.ListMinecraftMods(serverDir);
        Assert.Equal(2, list.Count);

        var jei = Assert.Single(list, m => m.DisplayName == "jei-1.21");
        Assert.True(jei.IsEnabled);

        var journey = Assert.Single(list, m => m.DisplayName == "journeymap");
        Assert.False(journey.IsEnabled);

        var toggledJei = ModManagerService.ToggleMinecraftMod(jei);
        Assert.False(toggledJei.IsEnabled);
        Assert.Equal("jei-1.21.jar.disabled", toggledJei.FileName);
        Assert.True(File.Exists(toggledJei.FullPath));
        Assert.False(File.Exists(jei.FullPath));

        var toggledJourney = ModManagerService.ToggleMinecraftMod(journey);
        Assert.True(toggledJourney.IsEnabled);
        Assert.Equal("journeymap.jar", toggledJourney.FileName);
        Assert.True(File.Exists(toggledJourney.FullPath));
    }
}

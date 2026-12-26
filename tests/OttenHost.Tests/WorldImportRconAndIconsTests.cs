using System.IO.Compression;
using OttenHost.Core;
using OttenHost.Core.Config;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Artwork;
using OttenHost.Services.Config;
using OttenHost.Services.Import;
using OttenHost.Services.Java;
using OttenHost.Services.Validation;
using Xunit;

namespace OttenHost.Tests;

public sealed class WorldImportRconAndIconsTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly AppPaths _paths;

    public WorldImportRconAndIconsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"OttenHost_WorldRconIcons_{Guid.NewGuid():N}");
        _paths = new AppPaths(explicitDataRoot: _tempRoot, forcePortable: false);
        _paths.EnsureDirectoriesExist();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup locks
        }
    }

    private WorldImportService CreateWorldImportService()
    {
        var cfg = new ConfigFileService();
        var sync = new ProfileConfigSyncService(cfg);
        var mig = new MinecraftMigrationService(cfg, sync);
        return new WorldImportService(mig, cfg, sync);
    }

    [Fact]
    public async Task WorldImport_FromWorldFolderAfterZipExtract_UpdatesLevelNameAndPreservesServerName()
    {
        var packZip = Path.Combine(_tempRoot, "modpack.zip");
        using (var z = ZipFile.Open(packZip, ZipArchiveMode.Create))
        {
            var props = z.CreateEntry("pack/server.properties");
            using (var w = new StreamWriter(props.Open()))
                w.Write("motd=Original Pack Name\nlevel-name=world\nenable-rcon=false\n");
            var jar = z.CreateEntry("pack/server.jar");
            using (var w = new StreamWriter(jar.Open()))
                w.Write("JAR");
        }

        var worldSrc = Path.Combine(_tempRoot, "my_custom_world");
        Directory.CreateDirectory(Path.Combine(worldSrc, "region"));
        File.WriteAllText(Path.Combine(worldSrc, "level.dat"), "LEVEL_DATA");
        File.WriteAllText(Path.Combine(worldSrc, "session.lock"), "LOCKED");
        File.WriteAllText(Path.Combine(worldSrc, "region", "r.0.0.mca"), "REGION");

        var destDir = Path.Combine(_paths.DefaultServersDir, "FreshModpack");
        var importer = new ServerImportService();
        var candidate = await importer.ExtractAndInspectCurseForgeZipAsync(packZip, destDir);

        var profile = importer.ImportInPlace(candidate, overrides: new ServerProfile { Name = "My Chosen Server" }, allowSteamCmdUpdates: false);
        var mcGame = new MinecraftGameDefinition();
        var worldImport = CreateWorldImportService();

        var result = await worldImport.ApplyWorldAsync(
            new WorldImportRequest { SourceKind = WorldImportSourceKind.WorldFolder, SourcePath = worldSrc },
            profile,
            mcGame);

        Assert.True(result.Applied);
        Assert.Equal("my_custom_world", result.WorldName);
        Assert.Equal("my_custom_world", profile.MapName);
        Assert.Equal("My Chosen Server", profile.Name);
        Assert.True(File.Exists(Path.Combine(destDir, "my_custom_world", "level.dat")));
        Assert.True(File.Exists(Path.Combine(destDir, "my_custom_world", "region", "r.0.0.mca")));
        Assert.False(File.Exists(Path.Combine(destDir, "my_custom_world", "session.lock")));

        var parsed = new JavaPropertiesConfigAdapter().Parse(File.ReadAllText(Path.Combine(destDir, "server.properties")));
        Assert.Equal("my_custom_world", parsed["level-name"]);
        Assert.Equal("Original Pack Name", parsed["motd"]);
    }

    [Fact]
    public async Task WorldImport_FromNestedAndFlatWorldZip_ExtractsCleanlyAndBlocksZipSlip()
    {
        var destDir = Path.Combine(_paths.DefaultServersDir, "ZipWorldTarget");
        Directory.CreateDirectory(destDir);
        var mcGame = new MinecraftGameDefinition();
        var worldImport = CreateWorldImportService();

        // 1. Nested world ZIP (<world>/level.dat)
        var nestedZip = Path.Combine(_tempRoot, "nested.zip");
        using (var z = ZipFile.Open(nestedZip, ZipArchiveMode.Create))
        {
            using var w1 = new StreamWriter(z.CreateEntry("AdventureWorld/level.dat").Open());
            w1.Write("NESTED_LEVEL");
        }

        var profile = new ServerProfile { Name = "Target Nested", GameId = "minecraft", InstallDirectory = destDir };
        var r1 = await worldImport.ApplyWorldAsync(
            new WorldImportRequest { SourceKind = WorldImportSourceKind.WorldZip, SourcePath = nestedZip },
            profile, mcGame);
        Assert.True(r1.Applied);
        Assert.Equal("AdventureWorld", r1.WorldName);
        Assert.Equal("Target Nested", profile.Name);
        Assert.True(File.Exists(Path.Combine(destDir, "AdventureWorld", "level.dat")));

        // 2. Flat world ZIP (level.dat at root) -> uses ZIP filename stem
        var flatZip = Path.Combine(_tempRoot, "FlatRealm.zip");
        using (var z = ZipFile.Open(flatZip, ZipArchiveMode.Create))
        {
            using var w1 = new StreamWriter(z.CreateEntry("level.dat").Open());
            w1.Write("FLAT_LEVEL");
        }

        var r2 = await worldImport.ApplyWorldAsync(
            new WorldImportRequest { SourceKind = WorldImportSourceKind.WorldZip, SourcePath = flatZip },
            profile, mcGame);
        Assert.True(r2.Applied);
        Assert.Equal("FlatRealm", r2.WorldName);
        Assert.Equal("Target Nested", profile.Name);
        Assert.True(File.Exists(Path.Combine(destDir, "FlatRealm", "level.dat")));

        // 3. Zip-Slip attack rejected
        var evilZip = Path.Combine(_tempRoot, "evil.zip");
        using (var z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            using var w1 = new StreamWriter(z.CreateEntry("../../escape.txt").Open());
            w1.Write("BAD");
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => worldImport.ApplyWorldAsync(
            new WorldImportRequest { SourceKind = WorldImportSourceKind.WorldZip, SourcePath = evilZip },
            profile, mcGame));
    }

    [Fact]
    public async Task WorldImport_FromBackupZip_IgnoresSourceConfigsAndPreservesTargetName()
    {
        var destDir = Path.Combine(_paths.DefaultServersDir, "BackupTarget");
        Directory.CreateDirectory(destDir);
        File.WriteAllText(Path.Combine(destDir, "server.properties"), "motd=Brand New Name\nlevel-name=world\n");

        var backupZip = Path.Combine(_tempRoot, "old_backup.zip");
        using (var z = ZipFile.Open(backupZip, ZipArchiveMode.Create))
        {
            using (var m = new StreamWriter(z.CreateEntry("ottenhost-backup.json").Open()))
                m.Write("""{"ServerName":"Old Source Server","MapName":"SeasonTwoWorld"}""");
            using (var s = new StreamWriter(z.CreateEntry("saves/level.dat").Open()))
                s.Write("SAVED_WORLD");
            using (var c = new StreamWriter(z.CreateEntry("configs/server.properties").Open()))
                c.Write("motd=Old Source Server\nrcon.port=25599\nserver-port=25569\n");
        }

        var profile = new ServerProfile
        {
            Name = "Brand New Name",
            GameId = "minecraft",
            InstallDirectory = destDir,
            GamePort = 25565,
            RconPort = 25575
        };

        var result = await CreateWorldImportService().ApplyWorldAsync(
            new WorldImportRequest { SourceKind = WorldImportSourceKind.BackupZip, SourcePath = backupZip },
            profile,
            new MinecraftGameDefinition());

        Assert.True(result.Applied);
        Assert.Equal("SeasonTwoWorld", result.WorldName);
        Assert.Equal("Brand New Name", profile.Name);
        Assert.Equal(25565, profile.GamePort);
        Assert.Equal(25575, profile.RconPort);
        Assert.True(File.Exists(Path.Combine(destDir, "SeasonTwoWorld", "level.dat")));

        var parsed = new JavaPropertiesConfigAdapter().Parse(File.ReadAllText(Path.Combine(destDir, "server.properties")));
        Assert.Equal("Brand New Name", parsed["motd"]);
        Assert.Equal("SeasonTwoWorld", parsed["level-name"]);
        Assert.False(parsed.ContainsKey("rcon.port"));
    }

    [Fact]
    public void EnsureUniqueServerName_HandlesEmptyAndCollisionsWithImportSuffix()
    {
        var existing = new[]
        {
            new ServerProfile { Name = "OttenWorld" },
            new ServerProfile { Name = "OttenWorld (Import)" }
        };

        Assert.Equal("FreshName", ServerPathGuard.EnsureUniqueServerName("FreshName", existing, preferImportSuffixOnCollision: true));
        Assert.Equal("ottenworld (Import 2)", ServerPathGuard.EnsureUniqueServerName("ottenworld", existing, preferImportSuffixOnCollision: true));
        Assert.Equal("Server", ServerPathGuard.EnsureUniqueServerName("   ", existing, "Server", preferImportSuffixOnCollision: true));
        Assert.Equal("OttenWorld 2", ServerPathGuard.EnsureUniqueServerName("OttenWorld", existing, preferImportSuffixOnCollision: false));
    }

    [Fact]
    public void EnsureRconAndConflictFreePorts_EnablesRconGeneratesPasswordAndAvoidsCollisions()
    {
        var registry = new GameDefinitionRegistry();
        var conflicts = new PortConflictService();

        var existingMc = new ServerProfile
        {
            Id = "mc-1",
            Name = "MC 1",
            GameId = "minecraft",
            GamePort = 25565,
            QueryPort = 25565,
            RconPort = 25575,
            RconEnabled = true
        };

        var existing7dtd = new ServerProfile
        {
            Id = "dtd-1",
            Name = "7DTD 1",
            GameId = "7dtd",
            GamePort = 26900,
            QueryPort = 26901,
            RconPort = 8081,
            WebAdminPort = 8080,
            TelnetEnabled = true
        };

        // Minecraft with RCON disabled, empty password, and colliding RCON port
        var newMc = new ServerProfile
        {
            Id = "mc-2",
            Name = "MC 2",
            GameId = "minecraft",
            GamePort = 25565,
            QueryPort = 25565,
            RconPort = 25575,
            RconEnabled = false,
            AdminPassword = string.Empty
        };
        conflicts.EnsureRconAndConflictFreePorts(newMc, [existingMc], registry.GetById("minecraft")!, checkSystemLocalPorts: false, id => registry.GetById(id));
        Assert.True(newMc.RconEnabled);
        Assert.NotEqual(25575, newMc.RconPort);
        Assert.False(string.IsNullOrWhiteSpace(newMc.AdminPassword));
        Assert.True(newMc.AdminPassword.Length >= 16);

        // Existing password is kept untouched
        var newAsa = new ServerProfile
        {
            Id = "asa-1",
            Name = "ASA 1",
            GameId = "asa",
            GamePort = 7777,
            QueryPort = 27015,
            RconPort = 0,
            RconEnabled = false,
            AdminPassword = "KeepMyPassword123"
        };
        conflicts.EnsureRconAndConflictFreePorts(newAsa, [], registry.GetById("asa")!, checkSystemLocalPorts: false, id => registry.GetById(id));
        Assert.True(newAsa.RconEnabled);
        Assert.Equal(27020, newAsa.RconPort);
        Assert.Equal("KeepMyPassword123", newAsa.AdminPassword);

        // Palworld enables Source RCON
        var newPal = new ServerProfile { Id = "pal-1", Name = "Pal 1", GameId = "palworld", RconEnabled = false, GamePort = 8211, RconPort = 25575 };
        conflicts.EnsureRconAndConflictFreePorts(newPal, [existingMc], registry.GetById("palworld")!, checkSystemLocalPorts: false, id => registry.GetById(id));
        Assert.True(newPal.RconEnabled);
        Assert.NotEqual(25575, newPal.RconPort);
        Assert.False(string.IsNullOrWhiteSpace(newPal.AdminPassword));

        // 7DTD enables Telnet and shifts colliding Telnet port
        var new7dtd = new ServerProfile { Id = "dtd-2", Name = "7DTD 2", GameId = "7dtd", TelnetEnabled = false, RconEnabled = false, GamePort = 26900, RconPort = 8081 };
        conflicts.EnsureRconAndConflictFreePorts(new7dtd, [existing7dtd], registry.GetById("7dtd")!, checkSystemLocalPorts: false, id => registry.GetById(id));
        Assert.True(new7dtd.TelnetEnabled);
        Assert.False(new7dtd.RconEnabled);
        Assert.NotEqual(8081, new7dtd.RconPort);
        Assert.False(string.IsNullOrWhiteSpace(new7dtd.AdminPassword));

        // Satisfactory does NOT enable RCON/Telnet
        var newSf = new ServerProfile { Id = "sf-1", Name = "SF 1", GameId = "satisfactory", RconEnabled = false, TelnetEnabled = false, GamePort = 7777, ReliablePort = 8888 };
        conflicts.EnsureRconAndConflictFreePorts(newSf, [], registry.GetById("satisfactory")!, checkSystemLocalPorts: false, id => registry.GetById(id));
        Assert.False(newSf.RconEnabled);
        Assert.False(newSf.TelnetEnabled);
    }

    [Fact]
    public void GameArtworkService_ResolveBadgeIcon_UsesCentralPriorityAndFallbackExeWithoutLeakingCustomIcons()
    {
        using var service = new GameArtworkService(_paths);

        var palDir = Path.Combine(_paths.DefaultServersDir, "Pal1");
        Directory.CreateDirectory(palDir);
        var fallbackPalExe = Path.Combine(palDir, "PalServer.exe");
        File.WriteAllBytes(fallbackPalExe, new byte[64]);

        var mcDir = Path.Combine(_paths.DefaultServersDir, "Mc1");
        Directory.CreateDirectory(mcDir);
        var mcWorldIcon = Path.Combine(mcDir, "server-icon.png");
        File.WriteAllBytes(mcWorldIcon, new byte[64]);

        var customSource = Path.Combine(_tempRoot, "my_icon.png");
        File.WriteAllBytes(customSource, new byte[64]);
        var customPath = service.ImportCustomServerIcon("pal-1", customSource);

        string? lastEvent = null;
        service.ArtworkUpdated += key => lastEvent = key;

        service.RefreshGameIconFallbacks(
        [
            new GameIconDescriptor("palworld", 1623730, palDir, @"Pal\Binaries\Win64\PalServer-Win64-Shipping-Cmd.exe", "PalServer.exe", customPath),
            new GameIconDescriptor("minecraft", 0, mcDir, "server.jar", "fabric-server-launch.jar", null)
        ]);

        Assert.Equal("icon:refresh", lastEvent);

        // Server with custom icon gets ImageFile
        var rCustom = service.ResolveBadgeIcon("palworld", 1623730, palDir, @"Pal\Binaries\Win64\PalServer-Win64-Shipping-Cmd.exe", customPath, "PalServer.exe");
        Assert.Equal(ResolvedBadgeIconKind.ImageFile, rCustom.Kind);
        Assert.Equal(customPath, rCustom.Path);

        // Wizard / Archive view with no InstallDirectory gets shared local .exe fallback (NOT another server's custom icon)
        var rFallback = service.ResolveBadgeIcon("palworld", 1623730, null, @"Pal\Binaries\Win64\PalServer-Win64-Shipping-Cmd.exe", null, "PalServer.exe");
        Assert.Equal(ResolvedBadgeIconKind.LocalExecutable, rFallback.Kind);
        Assert.Equal(fallbackPalExe, rFallback.Path);

        // Minecraft server-icon.png must NOT leak to another Minecraft entry without a world icon
        var rMcOther = service.ResolveBadgeIcon("minecraft", 0, null, "server.jar", null, "fabric-server-launch.jar");
        Assert.Equal(ResolvedBadgeIconKind.None, rMcOther.Kind);

        // SelectBestRepresentative prefers custom -> world -> exe
        var best = service.SelectBestRepresentative(
        [
            new GameIconDescriptor("minecraft", 0, null, "server.jar", null, null),
            new GameIconDescriptor("minecraft", 0, mcDir, "server.jar", null, null)
        ]);
        Assert.Equal(mcDir, best?.InstallDirectory);
    }

    [Fact]
    public void ProfileConfigSync_JavaProperties_WritesLowercaseBooleans()
    {
        var serverDir = Path.Combine(_paths.DefaultServersDir, "McProps");
        Directory.CreateDirectory(serverDir);

        var cfg = new ConfigFileService();
        var sync = new ProfileConfigSyncService(cfg);
        var profile = new ServerProfile
        {
            Name = "Test MC",
            GameId = "minecraft",
            InstallDirectory = serverDir,
            RconEnabled = true,
            RconPort = 25575,
            AdminPassword = "TestPassword123"
        };

        sync.SyncProfileToConfigs(profile, new MinecraftGameDefinition(), createIfMissing: true);

        var raw = File.ReadAllText(Path.Combine(serverDir, "server.properties"));
        Assert.Contains("enable-rcon=true", raw);
        Assert.DoesNotContain("enable-rcon=True", raw);
    }
}

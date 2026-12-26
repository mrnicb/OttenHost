using System.Collections.Concurrent;
using System.IO.Compression;
using OttenHost.Core.Config;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Config;
using OttenHost.Services.Import;
using OttenHost.Services.Java;
using OttenHost.Services.Process;
using Xunit;

namespace OttenHost.Tests;

public sealed class JavaRuntimeAndMinecraftTests : IDisposable
{
    private readonly string _tempRoot;

    public JavaRuntimeAndMinecraftTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ottenhost-mc-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Theory]
    [InlineData("1.18.2", 17)]
    [InlineData("1.19.2", 17)]
    [InlineData("1.20.1", 17)]
    [InlineData("1.20.4", 17)]
    [InlineData("1.20.5", 21)]
    [InlineData("1.21.1", 21)]
    [InlineData("1.21.11", 21)]
    [InlineData("26.1", 25)]
    [InlineData("26.1.2", 25)]
    [InlineData("26.4", 25)]
    [InlineData("ATM11-26.1.1", 25)]
    public void RecommendJavaMajorVersion_MapsMinecraft2026AndLegacyVersionsToCorrectLts(string mcVersion, int expectedJava)
    {
        Assert.Equal(expectedJava, JavaRuntimeService.RecommendJavaMajorVersion(mcVersion));
    }

    [Theory]
    [InlineData("openjdk version \"25.0.1\" 2025-10-21", 25)]
    [InlineData("openjdk version \"21.0.5\" 2024-10-15 LTS", 21)]
    [InlineData("openjdk version \"17.0.12\" 2024-07-16", 17)]
    [InlineData("java version \"1.8.0_402\"", 8)]
    public void ParseJavaMajorVersion_ParsesStandardOpenJdkOutputs(string versionText, int expectedMajor)
    {
        Assert.Equal(expectedMajor, JavaRuntimeService.ParseJavaMajorVersion(versionText));
    }

    [Fact]
    public void MinecraftLoaderInspector_DetectsNeoForgeForgeFabricPaperAndVanilla()
    {
        // 1) NeoForge (including 26.1 -> Java 25)
        var neoDir = Path.Combine(_tempRoot, "neo26");
        var neoLib = Path.Combine(neoDir, "libraries", "net", "neoforged", "neoforge", "26.1.3-beta");
        Directory.CreateDirectory(neoLib);
        Directory.CreateDirectory(Path.Combine(neoDir, "mods"));
        File.WriteAllText(Path.Combine(neoLib, "win_args.txt"), "-cp server.jar net.neoforged.fml.startup.ServerCore");
        File.WriteAllText(Path.Combine(neoDir, "user_jvm_args.txt"), "-Xms4G\n-Xmx10G\n-XX:+UseG1GC\n");
        File.WriteAllText(Path.Combine(neoDir, "eula.txt"), "eula=true\n");
        File.WriteAllText(Path.Combine(neoDir, "mods", "sample.jar"), "dummy");

        var neoResult = MinecraftLoaderInspector.InspectDirectory(neoDir);
        Assert.Equal("NeoForge", neoResult.Loader);
        Assert.Equal("26.1", neoResult.MinecraftVersion);
        Assert.Equal(25, neoResult.RecommendedJavaMajor);
        Assert.Equal("ArgsFile", neoResult.LaunchMode);
        Assert.True(neoResult.HasEulaAccepted);
        Assert.Equal(4096, neoResult.SuggestedMinRamMb);
        Assert.Equal(10240, neoResult.SuggestedMaxRamMb);
        Assert.Equal(1, neoResult.DetectedModsCount);

        // 2) Forge (1.20.1 -> Java 17)
        var forgeDir = Path.Combine(_tempRoot, "forge1201");
        var forgeLib = Path.Combine(forgeDir, "libraries", "net", "minecraftforge", "forge", "1.20.1-47.2.0");
        Directory.CreateDirectory(forgeLib);
        File.WriteAllText(Path.Combine(forgeLib, "win_args.txt"), "-cp forge.jar");

        var forgeResult = MinecraftLoaderInspector.InspectDirectory(forgeDir);
        Assert.Equal("Forge", forgeResult.Loader);
        Assert.Equal("1.20.1", forgeResult.MinecraftVersion);
        Assert.Equal(17, forgeResult.RecommendedJavaMajor);

        // 3) Fabric (1.21.4 -> Java 21)
        var fabricDir = Path.Combine(_tempRoot, "fabric1214");
        Directory.CreateDirectory(fabricDir);
        File.WriteAllText(Path.Combine(fabricDir, "fabric-server-launch.jar"), "dummy");
        File.WriteAllText(Path.Combine(fabricDir, "version.json"), """{"id":"1.21.4"}""");

        var fabricResult = MinecraftLoaderInspector.InspectDirectory(fabricDir);
        Assert.Equal("Fabric", fabricResult.Loader);
        Assert.Equal("1.21.4", fabricResult.MinecraftVersion);
        Assert.Equal(21, fabricResult.RecommendedJavaMajor);

        // 4) Paper & Vanilla
        var paperDir = Path.Combine(_tempRoot, "paper1211");
        Directory.CreateDirectory(paperDir);
        File.WriteAllText(Path.Combine(paperDir, "paper-1.21.1-132.jar"), "dummy");
        var paperResult = MinecraftLoaderInspector.InspectDirectory(paperDir);
        Assert.Equal("Paper", paperResult.Loader);
        Assert.Equal(21, paperResult.RecommendedJavaMajor);

        var vanillaDir = Path.Combine(_tempRoot, "vanilla");
        Directory.CreateDirectory(vanillaDir);
        File.WriteAllText(Path.Combine(vanillaDir, "server.jar"), "dummy");
        var vanillaResult = MinecraftLoaderInspector.InspectDirectory(vanillaDir);
        Assert.Equal("Vanilla", vanillaResult.Loader);
        Assert.Equal("Jar", vanillaResult.LaunchMode);
    }

    [Fact]
    public void JavaPropertiesAdapter_ParsesPreservesCommentsAndUpdatesKeys()
    {
        var raw = "#Minecraft server properties\r\n#Generated header\r\nmotd=Old Server\r\nserver-port=25565\r\nenable-rcon=false\r\n";
        var adapter = new JavaPropertiesConfigAdapter();

        var parsed = adapter.Parse(raw);
        Assert.Equal("Old Server", parsed["motd"]);
        Assert.Equal("25565", parsed["server-port"]);

        var updated = adapter.ApplyChanges(raw, new Dictionary<string, string>
        {
            ["motd"] = "OttenHost ATM11",
            ["enable-rcon"] = "true",
            ["rcon.password"] = "Pass123"
        });

        Assert.Contains("#Minecraft server properties", updated);
        Assert.Contains("motd=OttenHost ATM11", updated);
        Assert.Contains("enable-rcon=true", updated);
        Assert.Contains("rcon.password=Pass123", updated);
    }

    [Fact]
    public async Task CurseForgeZipImport_FlattensTopLevelFolderAndDetectsArgsLaunch()
    {
        var zipPath = Path.Combine(_tempRoot, "ATM11-ServerPack.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            void AddText(string rel, string content)
            {
                var entry = archive.CreateEntry($"ATM11-1.0/{rel}");
                using var w = new StreamWriter(entry.Open());
                w.Write(content);
            }

            AddText("run.bat", "java @user_jvm_args.txt @libraries/net/neoforged/neoforge/26.1.2/win_args.txt nogui");
            AddText("user_jvm_args.txt", "-Xms4G\n-Xmx8G\n-XX:+UseZGC\n");
            AddText("libraries/net/neoforged/neoforge/26.1.2/win_args.txt", "-p libraries/cpw/mods");
            AddText("server.properties", "motd=ATM11 Local\nserver-port=25565\nenable-rcon=true\nrcon.port=25575\n");
        }

        var extractDest = Path.Combine(_tempRoot, "ExtractedATM11");
        var importer = new ServerImportService();
        var candidate = await importer.ExtractAndInspectCurseForgeZipAsync(zipPath, extractDest);

        Assert.Equal("minecraft", candidate.GameId);
        Assert.Equal("NeoForge", candidate.MinecraftLoader);
        Assert.Equal("26.1", candidate.MinecraftVersion);
        Assert.Equal(4096, candidate.MinRamMb);
        Assert.Equal(8192, candidate.MaxRamMb);

        var mc = new MinecraftGameDefinition();
        var launchArgs = mc.BuildLaunchArguments(importer.ImportInPlace(candidate));
        Assert.Contains("-Xms4096M -Xmx8192M", launchArgs);
        Assert.Contains("-XX:+UseZGC", launchArgs);
        Assert.Contains("win_args.txt", launchArgs);
        Assert.Contains("nogui", launchArgs);
    }

    [Fact]
    public async Task LogFileTailer_StreamsSharedLogLinesWithoutLockingWriter()
    {
        var logFile = Path.Combine(_tempRoot, "latest.log");
        var received = new ConcurrentQueue<string>();

        using var writer = new StreamWriter(new FileStream(logFile, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            AutoFlush = true
        };
        await writer.WriteLineAsync("[Server] Starting...");

        using var tailer = new LogFileTailer(logFile, line => received.Enqueue(line));
        tailer.Start(startFromEnd: false);

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (received.IsEmpty && DateTime.UtcNow < deadline)
            await Task.Delay(50);

        await writer.WriteLineAsync("[Server] Done!");
        deadline = DateTime.UtcNow.AddSeconds(3);
        while (received.Count < 2 && DateTime.UtcNow < deadline)
            await Task.Delay(50);

        var lines = received.ToArray();
        Assert.Contains("[Server] Starting...", lines);
        Assert.Contains("[Server] Done!", lines);
    }

    [Fact]
    public void MinecraftLoaderInspector_DetectsFtbStartServerBatAndServerInstallExeAsNeedsFirstTimeInstall()
    {
        var ftbBatDir = Path.Combine(_tempRoot, "ftb-bat");
        Directory.CreateDirectory(ftbBatDir);
        File.WriteAllText(Path.Combine(ftbBatDir, "startserver.bat"), "@echo off\nserverinstall_123.exe\n");

        var inspectBat = MinecraftLoaderInspector.InspectDirectory(ftbBatDir);
        Assert.True(inspectBat.NeedsFirstTimeInstall);
        Assert.Equal("startserver.bat", inspectBat.BootstrapScriptPath);
        Assert.Equal("Bootstrap", inspectBat.LaunchMode);

        var ftbExeDir = Path.Combine(_tempRoot, "ftb-exe");
        Directory.CreateDirectory(ftbExeDir);
        File.WriteAllText(Path.Combine(ftbExeDir, "serverinstall_128_2450.exe"), "stub");

        var inspectExe = MinecraftLoaderInspector.InspectDirectory(ftbExeDir);
        Assert.True(inspectExe.NeedsFirstTimeInstall);
        Assert.Equal("serverinstall_128_2450.exe", inspectExe.BootstrapScriptPath);

        // Once bootstrap generates NeoForge win_args.txt + run.bat, NeedsFirstTimeInstall switches to false
        var neoLib = Path.Combine(ftbBatDir, "libraries", "net", "neoforged", "neoforge", "26.1.2");
        Directory.CreateDirectory(neoLib);
        File.WriteAllText(Path.Combine(neoLib, "win_args.txt"), "-cp server.jar");
        File.WriteAllText(Path.Combine(ftbBatDir, "run.bat"), "java @user_jvm_args.txt @libraries/net/neoforged/neoforge/26.1.2/win_args.txt");

        var afterBootstrap = MinecraftLoaderInspector.InspectDirectory(ftbBatDir);
        Assert.False(afterBootstrap.NeedsFirstTimeInstall);
        Assert.Equal("NeoForge", afterBootstrap.Loader);
        Assert.Equal("startserver.bat", afterBootstrap.BootstrapScriptPath);
    }

    [Fact]
    public async Task MinecraftMigrationService_MigratesWorldAndMergesServerPropertiesWithoutModifyingSource()
    {
        var srcDir = Path.Combine(_tempRoot, "mc-old");
        var dstDir = Path.Combine(_tempRoot, "mc-new");
        var backupDir = Path.Combine(_tempRoot, "mc-backups");

        Directory.CreateDirectory(Path.Combine(srcDir, "my_atm_world", "region"));
        File.WriteAllText(Path.Combine(srcDir, "my_atm_world", "level.dat"), "SOURCE_WORLD_DATA");
        File.WriteAllText(Path.Combine(srcDir, "my_atm_world", "region", "r.0.0.mca"), "REGION_BYTES");
        File.WriteAllText(
            Path.Combine(srcDir, "server.properties"),
            "motd=OttenCrew Season 3\nlevel-name=my_atm_world\nmax-players=40\nenable-rcon=true\nrcon.port=25585\nrcon.password=RconSecret!\nlegacy-old-key=should-not-overwrite\n");
        File.WriteAllText(Path.Combine(srcDir, "whitelist.json"), """[{"name":"Otten"}]""");
        File.WriteAllText(Path.Combine(srcDir, "ops.json"), """[{"name":"Nic","level":4}]""");
        File.WriteAllText(Path.Combine(srcDir, "banned-players.json"), "[]");
        File.WriteAllText(Path.Combine(srcDir, "eula.txt"), "eula=true\n");

        Directory.CreateDirectory(Path.Combine(dstDir, "world"));
        File.WriteAllText(Path.Combine(dstDir, "world", "level.dat"), "TARGET_OLD_DEFAULT");
        File.WriteAllText(Path.Combine(dstDir, "server.properties"), "motd=Fresh Pack\nnew-pack-setting=keep-me\n");

        var targetProfile = new ServerProfile
        {
            Name = "New ATM11",
            GameId = "minecraft",
            InstallDirectory = dstDir,
            MapName = "world",
            MaxPlayers = 20,
            RconPort = 25575
        };

        var cfgService = new ConfigFileService();
        var migrationService = new MinecraftMigrationService(cfgService, new ProfileConfigSyncService(cfgService));

        var result = await migrationService.MigrateAsync(
            srcDir,
            targetProfile,
            new MinecraftGameDefinition(),
            new MinecraftMigrationOptions(),
            backupDir);

        Assert.True(result.Success);
        Assert.NotNull(result.PreMigrationBackupPath);
        Assert.True(File.Exists(result.PreMigrationBackupPath));

        // PreMigration backup preserved old target files
        using (var bakZip = ZipFile.OpenRead(result.PreMigrationBackupPath!))
        {
            Assert.NotNull(bakZip.GetEntry("world/level.dat"));
            Assert.NotNull(bakZip.GetEntry("server.properties"));
        }

        // World & admin lists migrated accurately
        Assert.True(File.Exists(Path.Combine(dstDir, "my_atm_world", "level.dat")));
        Assert.Equal("REGION_BYTES", File.ReadAllText(Path.Combine(dstDir, "my_atm_world", "region", "r.0.0.mca")));
        Assert.Equal("""[{"name":"Otten"}]""", File.ReadAllText(Path.Combine(dstDir, "whitelist.json")));
        Assert.Equal("""[{"name":"Nic","level":4}]""", File.ReadAllText(Path.Combine(dstDir, "ops.json")));
        Assert.True(File.Exists(Path.Combine(dstDir, "banned-players.json")));
        Assert.True(targetProfile.EulaAccepted);

        // server.properties merged important keys while preserving target motd/name and target-specific keys
        var mergedProps = new JavaPropertiesConfigAdapter().Parse(File.ReadAllText(Path.Combine(dstDir, "server.properties")));
        Assert.Equal("Fresh Pack", mergedProps["motd"]);
        Assert.Equal("my_atm_world", mergedProps["level-name"]);
        Assert.Equal("40", mergedProps["max-players"]);
        Assert.Equal("RconSecret!", mergedProps["rcon.password"]);
        Assert.Equal("keep-me", mergedProps["new-pack-setting"]);
        Assert.False(mergedProps.ContainsKey("legacy-old-key"));

        // Target ServerProfile keeps its own display name while syncing world/ports/secrets
        Assert.Equal("New ATM11", targetProfile.Name);
        Assert.Equal("my_atm_world", targetProfile.MapName);
        Assert.Equal(40, targetProfile.MaxPlayers);
        Assert.Equal(25585, targetProfile.RconPort);
        Assert.Equal("RconSecret!", targetProfile.AdminPassword);

        // Source remains intact
        Assert.Equal("SOURCE_WORLD_DATA", File.ReadAllText(Path.Combine(srcDir, "my_atm_world", "level.dat")));
        Assert.True(File.Exists(Path.Combine(srcDir, "whitelist.json")));
    }

    [Fact]
    public void UseCompactObjectHeaders_ForcesJava25RegardlessOfMissingVersion()
    {
        var packDir = Path.Combine(_tempRoot, "atm11-compact-headers");
        Directory.CreateDirectory(packDir);
        File.WriteAllText(Path.Combine(packDir, "user_jvm_args.txt"), "-Xms4G\n-Xmx8G\n-XX:+UseCompactObjectHeaders\n");
        File.WriteAllText(Path.Combine(packDir, "server.jar"), "stub");

        var inspection = MinecraftLoaderInspector.InspectDirectory(packDir);

        Assert.True(inspection.RequiresJava25);
        Assert.Equal(25, inspection.RecommendedJavaMajor);
        Assert.Equal(25, JavaRuntimeService.RecommendJavaMajorVersion(minecraftVersion: null, loader: null, installDirectory: packDir));
        Assert.Equal(25, MinecraftLoaderInspector.RecommendJavaMajorVersion("1.21.1", "NeoForge", "-XX:+UseCompactObjectHeaders", packName: null));
    }

    [Fact]
    public void MinecraftGameDefinition_DisablesSteamCmdWhileSteamGamesEnableIt()
    {
        var registry = new GameDefinitionRegistry();

        var mc = registry.GetById("minecraft");
        Assert.NotNull(mc);
        Assert.False(mc.UsesSteamCmd);
        Assert.Equal(0, mc.SteamAppId);

        foreach (var steamId in new[] { "asa", "7dtd", "palworld", "satisfactory" })
        {
            var game = registry.GetById(steamId);
            Assert.NotNull(game);
            Assert.True(game.UsesSteamCmd);
            Assert.True(game.SteamAppId > 0);
        }
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

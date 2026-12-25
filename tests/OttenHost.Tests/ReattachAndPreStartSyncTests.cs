using OttenHost.Core;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Config;
using OttenHost.Services.Process;
using OttenHost.Services.RemoteAdmin;
using OttenHost.Services.Storage;
using Xunit;

namespace OttenHost.Tests;

public sealed class ReattachAndPreStartSyncTests : IDisposable
{
    private readonly string _tempRoot;

    public ReattachAndPreStartSyncTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ottenhost-reattach-sync-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void RunningServersFile_SavesAtomicallyAndFallsBackToLegacyRuntimeState()
    {
        var paths = new AppPaths(explicitDataRoot: _tempRoot);
        var store = new JsonDataStore(paths);

        // Legacy fallback when running-servers.json does not exist yet
        const string legacyJson = """
            [
              {
                "ServerId": "legacy-mc",
                "Pid": 1111,
                "ExecutablePath": "C:\\Java\\java.exe",
                "InstallDirectory": "C:\\Servers\\LegacyMC",
                "ProcessName": "java",
                "StartTimeUtcTicks": 638000000000000000
              }
            ]
            """;
        File.WriteAllText(paths.RuntimeStateFile, legacyJson);
        Assert.False(File.Exists(paths.RunningServersFile));

        var legacyLoaded = store.LoadRuntimeState();
        var legacyItem = Assert.Single(legacyLoaded);
        Assert.Equal("legacy-mc", legacyItem.ServerId);
        Assert.Equal(1111, legacyItem.Pid);

        // Saving writes running-servers.json and takes precedence over legacy file
        store.SaveRuntimeState([
            new TrackedProcessEntry
            {
                ServerId = "new-mc",
                Pid = 2222,
                ExecutablePath = @"C:\Java\java.exe",
                InstallDirectory = @"C:\Servers\NewMC",
                ProcessName = "java",
                StartTimeUtcTicks = 638000000000000001L
            }
        ]);

        Assert.True(File.Exists(paths.RunningServersFile));
        var newLoaded = store.LoadRuntimeState();
        var newItem = Assert.Single(newLoaded);
        Assert.Equal("new-mc", newItem.ServerId);
        Assert.Equal(2222, newItem.Pid);
    }

    [Fact]
    public void IsTrackedProcessMatch_EnforcesTwoSecondToleranceAndProcessNameFallback()
    {
        var startTime = new DateTime(2026, 12, 25, 19, 0, 0, DateTimeKind.Utc);
        var saved = new TrackedProcessEntry
        {
            ServerId = "mc-1",
            Pid = 5500,
            ExecutablePath = @"C:\Java\bin\java.exe",
            InstallDirectory = @"D:\Servers\MC1",
            ProcessName = "java",
            StartTimeUtcTicks = startTime.Ticks
        };

        // Within ±2s tolerance -> accept
        Assert.True(ServerProcessManager.IsTrackedProcessMatch(
            saved, 5500, saved.ExecutablePath, startTime.AddSeconds(2).Ticks, saved.InstallDirectory, "java"));
        Assert.True(ServerProcessManager.IsTrackedProcessMatch(
            saved, 5500, saved.ExecutablePath, startTime.AddMilliseconds(-1900).Ticks, saved.InstallDirectory, "java"));

        // Beyond ±2s tolerance (PID reuse) -> reject
        Assert.False(ServerProcessManager.IsTrackedProcessMatch(
            saved, 5500, saved.ExecutablePath, startTime.AddMilliseconds(2100).Ticks, saved.InstallDirectory, "java"));
        Assert.False(ServerProcessManager.IsTrackedProcessMatch(
            saved, 5500, saved.ExecutablePath, startTime.AddSeconds(-3).Ticks, saved.InstallDirectory, "java"));

        // Executable path unavailable: matching ProcessName -> accept, wrong ProcessName -> reject
        Assert.True(ServerProcessManager.IsTrackedProcessMatch(
            saved, 5500, candidateExecutablePath: null, startTime.Ticks, saved.InstallDirectory, "java"));
        Assert.False(ServerProcessManager.IsTrackedProcessMatch(
            saved, 5500, candidateExecutablePath: null, startTime.Ticks, saved.InstallDirectory, "notepad"));
    }

    [Fact]
    public void CommandLineMatchesInstallDir_MatchesBoundaryAndAvoidsPrefixCollision()
    {
        Assert.True(ServerProcessManager.CommandLineMatchesInstallDir(
            "\"C:\\Java\\java.exe\" -jar \"D:\\Servers\\MC1\\server.jar\" nogui",
            @"D:\Servers\MC1"));
        Assert.True(ServerProcessManager.CommandLineMatchesInstallDir(
            "java -Duser.dir=D:\\Servers\\MC1 nogui",
            @"D:\Servers\MC1\"));
        Assert.False(ServerProcessManager.CommandLineMatchesInstallDir(
            "java -jar D:\\Servers\\MC10\\server.jar nogui",
            @"D:\Servers\MC1"));
    }

    [Fact]
    public void PreStartConfigSync_MinecraftServerProperties_PreservesCommentsAndCustomKeysAndRedactsPassword()
    {
        var serverDir = Path.Combine(_tempRoot, "mc-existing");
        Directory.CreateDirectory(serverDir);
        var propsPath = Path.Combine(serverDir, "server.properties");
        File.WriteAllText(propsPath, """
            # Custom server comment
            motd=Keep My Existing MOTD
            server-port=25565
            query.port=25565
            enable-rcon=false
            rcon.port=25575
            rcon.password=old-secret-value
            max-players=10
            custom-modpack-key=awesome-value
            """);

        var secret = "SuperSecretRcon!99";
        var profile = new ServerProfile
        {
            Id = "mc-1",
            Name = "My Profile Name",
            GameId = "minecraft",
            InstallDirectory = serverDir,
            GamePort = 25570,
            QueryPort = 25571,
            RconEnabled = true,
            RconPort = 25580,
            AdminPassword = secret,
            MaxPlayers = 24
        };

        var sync = new PreStartConfigSyncService();
        var result = sync.SyncBeforeStart(profile, new MinecraftGameDefinition());

        var updated = File.ReadAllText(propsPath);
        Assert.Contains("# Custom server comment", updated);
        Assert.Contains("custom-modpack-key=awesome-value", updated);
        Assert.Contains("motd=Keep My Existing MOTD", updated); // Existing non-empty motd preserved
        Assert.Contains("server-port=25570", updated);
        Assert.Contains("query.port=25571", updated);
        Assert.Contains("enable-rcon=true", updated);
        Assert.Contains("rcon.port=25580", updated);
        Assert.Contains($"rcon.password={secret}", updated);
        Assert.Contains("max-players=24", updated);

        Assert.Contains(result.ChangeLogs, l => l.Contains("server-port 25565 → 25570", StringComparison.Ordinal));
        Assert.Contains(result.ChangeLogs, l => l.Contains("rcon.password (updated)", StringComparison.Ordinal));
        Assert.DoesNotContain(result.ChangeLogs, l => l.Contains(secret, StringComparison.Ordinal));
        Assert.DoesNotContain(result.ChangeLogs, l => l.Contains("old-secret-value", StringComparison.Ordinal));
    }

    [Fact]
    public void PreStartConfigSync_MinecraftServerProperties_CreatesMissingFileCleanly()
    {
        var serverDir = Path.Combine(_tempRoot, "mc-new");
        var secret = "InitialRconPw!42";
        var profile = new ServerProfile
        {
            Id = "mc-new",
            Name = "Fresh Modpack Server",
            GameId = "minecraft",
            InstallDirectory = serverDir,
            GamePort = 25566,
            QueryPort = 25566,
            RconEnabled = true,
            RconPort = 25576,
            AdminPassword = secret,
            MaxPlayers = 12
        };

        var sync = new PreStartConfigSyncService();
        var result = sync.SyncBeforeStart(profile, new MinecraftGameDefinition());

        var propsPath = Path.Combine(serverDir, "server.properties");
        Assert.True(File.Exists(propsPath));
        var content = File.ReadAllText(propsPath);
        Assert.Contains("motd=Fresh Modpack Server", content);
        Assert.Contains("server-port=25566", content);
        Assert.Contains("enable-rcon=true", content);
        Assert.Contains("rcon.port=25576", content);
        Assert.Contains($"rcon.password={secret}", content);
        Assert.Contains("max-players=12", content);
        Assert.DoesNotContain(result.ChangeLogs, l => l.Contains(secret, StringComparison.Ordinal));
    }

    [Fact]
    public void PreStartConfigSync_UserJvmArgs_PreservesCommentsAndEnforcesJava21And25Guards()
    {
        var serverDir = Path.Combine(_tempRoot, "neoforge-srv");
        Directory.CreateDirectory(serverDir);
        var jvmArgsPath = Path.Combine(serverDir, "user_jvm_args.txt");
        File.WriteAllText(jvmArgsPath, """
            # Forge / NeoForge JVM args comment
            # -Xmx4G
            -Xms2G
            -Xmx4G
            -Dfile.encoding=UTF-8
            """);

        var profile = new ServerProfile
        {
            Id = "nf-1",
            Name = "NeoForge Pack",
            GameId = "minecraft",
            InstallDirectory = serverDir,
            MinRamMb = 4096,
            MaxRamMb = 8192,
            JavaMajorVersion = 17,
            JvmPreset = MinecraftJvmPresets.GenerationalZgc
        };

        var sync = new PreStartConfigSyncService();
        var mcGame = new MinecraftGameDefinition();

        // GenerationalZgc enforces Java >= 21
        var zgcResult = sync.SyncBeforeStart(profile, mcGame);
        Assert.Equal(21, zgcResult.EnforcedJavaMajor);
        var zgcContent = File.ReadAllText(jvmArgsPath);
        Assert.Contains("# Forge / NeoForge JVM args comment", zgcContent);
        Assert.Contains("# -Xmx4G", zgcContent);
        Assert.Contains("-Dfile.encoding=UTF-8", zgcContent);
        Assert.Contains("-Xms4096M", zgcContent);
        Assert.Contains("-Xmx8192M", zgcContent);
        Assert.Contains("-XX:+UseZGC", zgcContent);
        Assert.Contains("-XX:+ZGenerational", zgcContent);
        Assert.Contains(zgcResult.ChangeLogs, l => l.Contains("-Xms 2G → 4096M", StringComparison.Ordinal));
        Assert.Contains(zgcResult.ChangeLogs, l => l.Contains("-Xmx 4G → 8192M", StringComparison.Ordinal));

        // Java25Compact enforces Java 25 and cleanly replaces the managed preset block
        profile.JvmPreset = MinecraftJvmPresets.Java25Compact;
        var compactResult = sync.SyncBeforeStart(profile, mcGame);
        Assert.Equal(25, compactResult.EnforcedJavaMajor);
        var compactContent = File.ReadAllText(jvmArgsPath);
        Assert.Contains("-XX:+UseZGC", compactContent);
        Assert.Contains("-XX:+UseCompactObjectHeaders", compactContent);
        Assert.DoesNotContain("-XX:+ZGenerational", compactContent);
        Assert.Contains("-Dfile.encoding=UTF-8", compactContent);

        // Switching back to Default removes only the managed block
        profile.JvmPreset = MinecraftJvmPresets.Default;
        var defaultResult = sync.SyncBeforeStart(profile, mcGame);
        Assert.Null(defaultResult.EnforcedJavaMajor);
        var defaultContent = File.ReadAllText(jvmArgsPath);
        Assert.DoesNotContain("-XX:+UseZGC", defaultContent);
        Assert.DoesNotContain("-XX:+UseCompactObjectHeaders", defaultContent);
        Assert.Contains("-Dfile.encoding=UTF-8", defaultContent);
        Assert.Contains("-Xms4096M", defaultContent);
        Assert.Contains("-Xmx8192M", defaultContent);
    }

    [Fact]
    public void PreStartConfigSync_StandardGame_SyncsExistingConfigAndRedactsPasswords()
    {
        var serverDir = Path.Combine(_tempRoot, "asa-srv");
        var cfgDir = Path.Combine(serverDir, "ShooterGame", "Saved", "Config", "WindowsServer");
        Directory.CreateDirectory(cfgDir);
        var iniPath = Path.Combine(cfgDir, "GameUserSettings.ini");
        File.WriteAllText(iniPath, """
            [ServerSettings]
            Port=7777
            QueryPort=27015
            RCONPort=27020
            RCONEnabled=True
            ServerAdminPassword=OldAdminPassword
            ServerPassword=OldJoinPassword

            [/Script/Engine.GameSession]
            MaxPlayers=20
            """);

        var newAdminPw = "NewSecretAdmin#1";
        var newJoinPw = "NewSecretJoin#2";
        var profile = new ServerProfile
        {
            Id = "asa-1",
            Name = "ASA Cluster",
            GameId = "asa",
            InstallDirectory = serverDir,
            GamePort = 7779,
            QueryPort = 27017,
            RconPort = 27022,
            RconEnabled = true,
            MaxPlayers = 32,
            AdminPassword = newAdminPw,
            ServerPassword = newJoinPw
        };

        var sync = new PreStartConfigSyncService();
        var result = sync.SyncBeforeStart(profile, new ArkAscendedGameDefinition());

        var updated = File.ReadAllText(iniPath);
        Assert.Contains("Port=7779", updated);
        Assert.Contains("QueryPort=27017", updated);
        Assert.Contains("RCONPort=27022", updated);
        Assert.Contains("MaxPlayers=32", updated);
        Assert.Contains($"ServerAdminPassword={newAdminPw}", updated);
        Assert.Contains($"ServerPassword={newJoinPw}", updated);

        Assert.Contains(result.ChangeLogs, l => l.Contains("ServerSettings/Port 7777 → 7779", StringComparison.Ordinal));
        Assert.DoesNotContain(result.ChangeLogs, l => l.Contains(newAdminPw, StringComparison.Ordinal));
        Assert.DoesNotContain(result.ChangeLogs, l => l.Contains(newJoinPw, StringComparison.Ordinal));
        Assert.DoesNotContain(result.ChangeLogs, l => l.Contains("OldAdminPassword", StringComparison.Ordinal));
        Assert.DoesNotContain(result.ChangeLogs, l => l.Contains("OldJoinPassword", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PlayerAdminService_Minecraft_FallsBackToStdInWhenRconDisabled()
    {
        var sentCommands = new List<(string ServerId, string Command)>();
        using var router = new RemoteAdminRouter();
        var admin = new PlayerAdminService(router, (serverId, cmd, _) =>
        {
            sentCommands.Add((serverId, cmd));
            return Task.FromResult(true);
        });

        var mcGame = new MinecraftGameDefinition();
        var profile = new ServerProfile
        {
            Id = "mc-stdin-1",
            GameId = "minecraft",
            RconEnabled = false,
            RconPort = 0
        };
        var player = new OnlinePlayerInfo { Name = "Steve", PlayerId = "Steve" };

        await admin.SendMessageAsync(profile, mcGame, "Restart in 5m");
        await admin.KickPlayerAsync(profile, mcGame, player, "AFK");
        await admin.BanPlayerAsync(profile, mcGame, player, "Griefing");
        await admin.ExecuteMinecraftAdminCommandAsync(profile, mcGame, "op Alex");
        await admin.ExecuteMinecraftAdminCommandAsync(profile, mcGame, "whitelist reload");

        Assert.Equal(5, sentCommands.Count);
        Assert.Equal(("mc-stdin-1", "say Restart in 5m"), sentCommands[0]);
        Assert.Equal(("mc-stdin-1", "kick Steve AFK"), sentCommands[1]);
        Assert.Equal(("mc-stdin-1", "ban Steve Griefing"), sentCommands[2]);
        Assert.Equal(("mc-stdin-1", "op Alex"), sentCommands[3]);
        Assert.Equal(("mc-stdin-1", "whitelist reload"), sentCommands[4]);
    }

    [Fact]
    public async Task PlayerAdminService_Minecraft_FallsBackToStdInWhenRconRefused()
    {
        var sentCommands = new List<string>();
        using var router = new RemoteAdminRouter();
        var admin = new PlayerAdminService(router, (_, cmd, _) =>
        {
            sentCommands.Add(cmd);
            return Task.FromResult(true);
        });

        var mcGame = new MinecraftGameDefinition();
        // Port 1 on localhost fails fast without a listener
        var profile = new ServerProfile
        {
            Id = "mc-refused",
            GameId = "minecraft",
            RconEnabled = true,
            RconPort = 1,
            AdminPassword = "pw"
        };

        var result = await admin.ExecuteMinecraftAdminCommandAsync(profile, mcGame, "pardon Alex");

        Assert.Contains("StdIn", result, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["pardon Alex"], sentCommands);
    }

    [Fact]
    public async Task PlayerAdminService_Minecraft_ThrowsFriendlyErrorWhenNeitherRconNorStdInAvailable()
    {
        using var router = new RemoteAdminRouter();
        var adminNoStdIn = new PlayerAdminService(router);
        var adminStdInUnavailable = new PlayerAdminService(router, (_, _, _) => Task.FromResult(false));

        var mcGame = new MinecraftGameDefinition();
        var disabledProfile = new ServerProfile
        {
            Id = "mc-none",
            GameId = "minecraft",
            RconEnabled = false,
            RconPort = 0
        };
        var refusedProfile = new ServerProfile
        {
            Id = "mc-refused-2",
            GameId = "minecraft",
            RconEnabled = true,
            RconPort = 1,
            AdminPassword = "pw"
        };

        var ex1 = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            adminNoStdIn.SendMessageAsync(disabledProfile, mcGame, "Hello"));
        Assert.Contains("RCON", ex1.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("neu", ex1.Message, StringComparison.OrdinalIgnoreCase);

        var ex2 = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            adminStdInUnavailable.KickPlayerAsync(refusedProfile, mcGame, new OnlinePlayerInfo { Name = "Steve" }));
        Assert.Contains("RCON", ex2.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("neu", ex2.Message, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

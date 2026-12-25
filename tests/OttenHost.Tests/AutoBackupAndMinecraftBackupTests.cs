using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Automation;
using OttenHost.Services.Backup;
using OttenHost.Services.Discord;
using OttenHost.Services.Process;
using OttenHost.Services.RemoteAdmin;
using OttenHost.Services.SteamCmd;
using Xunit;

namespace OttenHost.Tests;

public sealed class AutoBackupAndMinecraftBackupTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "OttenHost_AutoBackupTest_" + Guid.NewGuid().ToString("N"));

    private (ServerProfile Profile, string WorldDir) CreateMinecraftServer(string id, bool createWorld = true, int saveWaitSeconds = 0)
    {
        var serverRoot = Path.Combine(_tempRoot, "servers", id);
        var worldDir = Path.Combine(serverRoot, "world");
        if (createWorld)
        {
            Directory.CreateDirectory(worldDir);
            Directory.CreateDirectory(Path.Combine(worldDir, "region"));
            File.WriteAllText(Path.Combine(worldDir, "level.dat"), "level-data");
            File.WriteAllText(Path.Combine(worldDir, "region", "r.0.0.mca"), "chunk-data");
            File.WriteAllText(Path.Combine(serverRoot, "server.properties"), "server-port=25565\r\n");
        }

        var profile = new ServerProfile
        {
            Id = id,
            Name = $"MC {id}",
            GameId = "minecraft",
            MapName = "world",
            InstallDirectory = serverRoot,
            RconEnabled = false,
            BackupSchedule = new BackupScheduleSettings
            {
                Enabled = true,
                IntervalMinutes = 120,
                OnlyWhenRunning = true,
                SaveWaitSeconds = saveWaitSeconds,
                MaxBackups = 10
            }
        };

        return (profile, worldDir);
    }

    [Fact]
    public async Task MinecraftLiveBackup_SendsSaveOffSaveAll_SkipsLockFilesAndLockedFile_AndSendsSaveOn()
    {
        var paths = new AppPaths(explicitDataRoot: Path.Combine(_tempRoot, "data_mc_ok"));
        var (profile, worldDir) = CreateMinecraftServer("mc-live-ok");
        var sessionLockPath = Path.Combine(worldDir, "session.lock");
        var customLockPath = Path.Combine(worldDir, "world.lock");
        var lckPath = Path.Combine(worldDir, "temp.lck");
        var lockedRegionPath = Path.Combine(worldDir, "region", "r.locked.mca");

        await File.WriteAllTextAsync(sessionLockPath, "locked");
        await File.WriteAllTextAsync(customLockPath, "locked");
        await File.WriteAllTextAsync(lckPath, "locked");
        await File.WriteAllTextAsync(lockedRegionPath, "exclusive-chunk");

        var commands = new List<string>();
        var backupService = new BackupService(
            paths,
            () => new AppSettings(),
            remoteAdmin: null,
            trySendConsoleCommand: (_, cmd, _) =>
            {
                commands.Add(cmd);
                return Task.FromResult(true);
            });

        // Exclusively lock session.lock and one regular region file
        using var sessionLockStream = new FileStream(sessionLockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var lockedRegionStream = new FileStream(lockedRegionPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var entry = await backupService.CreateBackupAsync(
            profile,
            new MinecraftGameDefinition(),
            trigger: "Auto",
            isServerRunning: true);

        Assert.Equal(["save-off", "save-all", "save-on"], commands);
        Assert.True(File.Exists(entry.FullPath));

        using var archive = ZipFile.OpenRead(entry.FullPath);
        var names = archive.Entries.Select(e => e.FullName).ToList();

        Assert.Contains("saves/level.dat", names);
        Assert.Contains("saves/region/r.0.0.mca", names);
        Assert.Contains("configs/server.properties", names);
        Assert.DoesNotContain("saves/session.lock", names);
        Assert.DoesNotContain("saves/world.lock", names);
        Assert.DoesNotContain("saves/temp.lck", names);
        Assert.DoesNotContain("saves/region/r.locked.mca", names);
    }

    [Fact]
    public async Task MinecraftLiveBackup_SendsSaveOn_WhenBackupFails()
    {
        var paths = new AppPaths(explicitDataRoot: Path.Combine(_tempRoot, "data_mc_fail"));
        var (profile, _) = CreateMinecraftServer("mc-live-fail", createWorld: false);

        var commands = new List<string>();
        var backupService = new BackupService(
            paths,
            () => new AppSettings(),
            remoteAdmin: null,
            trySendConsoleCommand: (_, cmd, _) =>
            {
                commands.Add(cmd);
                return Task.FromResult(true);
            });

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            backupService.CreateBackupAsync(
                profile,
                new MinecraftGameDefinition(),
                trigger: "Auto",
                isServerRunning: true));

        Assert.Equal(["save-off", "save-all", "save-on"], commands);
    }

    [Fact]
    public async Task MinecraftLiveBackup_SendsSaveOn_WhenCancelledDuringSaveWait()
    {
        var paths = new AppPaths(explicitDataRoot: Path.Combine(_tempRoot, "data_mc_cancel"));
        var (profile, _) = CreateMinecraftServer("mc-live-cancel", createWorld: true, saveWaitSeconds: 15);

        using var cts = new CancellationTokenSource();
        var commands = new List<string>();
        var backupService = new BackupService(
            paths,
            () => new AppSettings(),
            remoteAdmin: null,
            trySendConsoleCommand: (_, cmd, ct) =>
            {
                Assert.False(ct.IsCancellationRequested);
                commands.Add(cmd);
                if (cmd == "save-all")
                    cts.Cancel();
                return Task.FromResult(true);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            backupService.CreateBackupAsync(
                profile,
                new MinecraftGameDefinition(),
                trigger: "Auto",
                isServerRunning: true,
                cancellationToken: cts.Token));

        Assert.Equal(["save-off", "save-all", "save-on"], commands);
    }

    [Fact]
    public async Task MinecraftLiveBackup_PrefersRconWhenConfigured_AndSendsSaveOffSaveAllSaveOn()
    {
        var rconCommands = new ConcurrentQueue<string>();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var serverCts = new CancellationTokenSource();
        var acceptTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(serverCts.Token);
                }
                catch
                {
                    break;
                }

                _ = Task.Run(async () =>
                {
                    using var _ = client;
                    await using var stream = client.GetStream();
                    var buffer = new List<byte>();
                    var recv = new byte[1024];

                    while (!serverCts.IsCancellationRequested)
                    {
                        var read = await stream.ReadAsync(recv, serverCts.Token);
                        if (read == 0)
                            break;

                        buffer.AddRange(recv.AsSpan(0, read));
                        while (SourceRconClient.TryDecodePacket(buffer.ToArray(), out var id, out var type, out var body, out var consumed))
                        {
                            buffer.RemoveRange(0, consumed);
                            if (type == SourceRconClient.PacketTypeAuth)
                            {
                                var authResp = SourceRconClient.EncodePacket(id, SourceRconClient.PacketTypeAuthResponse, string.Empty);
                                await stream.WriteAsync(authResp, serverCts.Token);
                            }
                            else if (type == SourceRconClient.PacketTypeExecCommand)
                            {
                                rconCommands.Enqueue(body);
                                var cmdResp = SourceRconClient.EncodePacket(id, SourceRconClient.PacketTypeResponseValue, "OK");
                                await stream.WriteAsync(cmdResp, serverCts.Token);
                            }
                            else if (type == SourceRconClient.PacketTypeResponseValue)
                            {
                                var probeResp = SourceRconClient.EncodePacket(id, SourceRconClient.PacketTypeResponseValue, string.Empty);
                                await stream.WriteAsync(probeResp, serverCts.Token);
                            }
                            await stream.FlushAsync(serverCts.Token);
                        }
                    }
                });
            }
        });

        try
        {
            var paths = new AppPaths(explicitDataRoot: Path.Combine(_tempRoot, "data_mc_rcon"));
            var (profile, _) = CreateMinecraftServer("mc-live-rcon");
            profile.RconEnabled = true;
            profile.RconPort = port;
            profile.AdminPassword = "secret";

            var stdInCalled = false;
            using var remoteAdmin = new RemoteAdminRouter();
            var backupService = new BackupService(
                paths,
                () => new AppSettings(),
                remoteAdmin,
                trySendConsoleCommand: (_, _, _) =>
                {
                    stdInCalled = true;
                    return Task.FromResult(true);
                });

            await backupService.CreateBackupAsync(
                profile,
                new MinecraftGameDefinition(),
                trigger: "Auto",
                isServerRunning: true);

            Assert.False(stdInCalled);
            Assert.Equal(["save-off", "save-all", "save-on"], rconCommands.ToArray());
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
            await Task.WhenAny(acceptTask, Task.Delay(1000));
        }
    }

    [Fact]
    public async Task Scheduler_TriggersForReattachedLongRunningServer_AndTracksStatus()
    {
        var paths = new AppPaths(explicitDataRoot: Path.Combine(_tempRoot, "data_sched_ok"));
        var (profile, _) = CreateMinecraftServer("mc-reattached");
        profile.BackupSchedule.IntervalMinutes = 120;
        profile.BackupSchedule.OnlyWhenRunning = true;

        var nowUtc = new DateTimeOffset(2026, 12, 25, 18, 0, 0, TimeSpan.Zero);
        var startedAt = nowUtc.AddDays(-3);
        var state = new ServerRuntimeState
        {
            ServerId = profile.Id,
            Status = ServerStatus.Online,
            ProcessId = 4321,
            StartedAt = startedAt
        };

        var registry = new GameDefinitionRegistry();
        using var remoteAdmin = new RemoteAdminRouter();
        var steamCmd = new SteamCmdService(paths);
        var discord = new DiscordWebhookService();
        var backupService = new BackupService(paths, () => new AppSettings());
        using var processManager = new ServerProcessManager(registry, remoteAdmin, steamCmd, discord, () => new AppSettings(), backupService);

        using var scheduler = new AutomationSchedulerService(
            () => [profile],
            () => new AppSettings(),
            registry,
            processManager,
            backupService,
            remoteAdmin,
            steamCmd,
            discord,
            getServerState: _ => state);

        var createdTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        scheduler.BackupCreated += id => createdTcs.TrySetResult(id);

        // Before first tick: LastBackupUtc is null (no backups yet), NextBackupUtc anchored to StartedAt + 120m (overdue)
        var beforeStatus = scheduler.GetBackupStatus(profile);
        Assert.Null(beforeStatus.LastBackupUtc);
        Assert.Equal(startedAt.AddMinutes(120), beforeStatus.NextBackupUtc);
        Assert.Null(beforeStatus.LastError);

        await scheduler.RunTickAsync(nowUtc, nowUtc.LocalDateTime);

        var completed = await Task.WhenAny(createdTcs.Task, Task.Delay(5000));
        Assert.Same(createdTcs.Task, completed);
        Assert.Equal(profile.Id, await createdTcs.Task);

        var afterStatus = scheduler.GetBackupStatus(profile);
        Assert.Equal(nowUtc, afterStatus.LastBackupUtc);
        Assert.Equal(nowUtc.AddMinutes(120), afterStatus.NextBackupUtc);
        Assert.Null(afterStatus.LastError);
        Assert.Null(afterStatus.LastErrorUtc);
        Assert.Single(backupService.ListBackups(profile));
    }

    [Fact]
    public async Task Scheduler_RecordsErrorAndRetriesAfterCooldown_ThenClearsErrorOnSuccess()
    {
        var paths = new AppPaths(explicitDataRoot: Path.Combine(_tempRoot, "data_sched_retry"));
        var (profile, worldDir) = CreateMinecraftServer("mc-retry", createWorld: false);
        profile.BackupSchedule.IntervalMinutes = 120;
        profile.BackupSchedule.OnlyWhenRunning = true;

        var baseNow = new DateTimeOffset(2026, 12, 25, 18, 0, 0, TimeSpan.Zero);
        var state = new ServerRuntimeState
        {
            ServerId = profile.Id,
            Status = ServerStatus.Online,
            ProcessId = 7777,
            StartedAt = baseNow.AddHours(-6)
        };

        var registry = new GameDefinitionRegistry();
        using var remoteAdmin = new RemoteAdminRouter();
        var steamCmd = new SteamCmdService(paths);
        var discord = new DiscordWebhookService();
        var backupService = new BackupService(paths, () => new AppSettings());
        using var processManager = new ServerProcessManager(registry, remoteAdmin, steamCmd, discord, () => new AppSettings(), backupService);

        using var scheduler = new AutomationSchedulerService(
            () => [profile],
            () => new AppSettings(),
            registry,
            processManager,
            backupService,
            remoteAdmin,
            steamCmd,
            discord,
            getServerState: _ => state);

        var failedTcs = new TaskCompletionSource<(string Id, string Msg)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var createdTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failCount = 0;

        scheduler.BackupFailed += (id, msg) =>
        {
            Interlocked.Increment(ref failCount);
            failedTcs.TrySetResult((id, msg));
        };
        scheduler.BackupCreated += id => createdTcs.TrySetResult(id);

        // First tick fails because world dir does not exist
        await scheduler.RunTickAsync(baseNow, baseNow.LocalDateTime);
        Assert.Same(failedTcs.Task, await Task.WhenAny(failedTcs.Task, Task.Delay(5000)));
        var (failedId, failedMsg) = await failedTcs.Task;
        Assert.Equal(profile.Id, failedId);
        Assert.False(string.IsNullOrWhiteSpace(failedMsg));

        var errorStatus = scheduler.GetBackupStatus(profile);
        Assert.Null(errorStatus.LastBackupUtc);
        Assert.Equal(failedMsg, errorStatus.LastError);
        Assert.Equal(baseNow, errorStatus.LastErrorUtc);

        // Tick after 2 minutes must NOT retry yet (5 min cooldown)
        await scheduler.RunTickAsync(baseNow.AddMinutes(2), baseNow.AddMinutes(2).LocalDateTime);
        await Task.Delay(150);
        Assert.Equal(1, Volatile.Read(ref failCount));

        // Create world dir and tick after 6 minutes -> retry succeeds and clears LastError
        Directory.CreateDirectory(worldDir);
        await File.WriteAllTextAsync(Path.Combine(worldDir, "level.dat"), "recovered");

        var retryTime = baseNow.AddMinutes(6);
        await scheduler.RunTickAsync(retryTime, retryTime.LocalDateTime);
        Assert.Same(createdTcs.Task, await Task.WhenAny(createdTcs.Task, Task.Delay(5000)));

        var recoveredStatus = scheduler.GetBackupStatus(profile);
        Assert.Equal(retryTime, recoveredStatus.LastBackupUtc);
        Assert.Equal(retryTime.AddMinutes(120), recoveredStatus.NextBackupUtc);
        Assert.Null(recoveredStatus.LastError);
        Assert.Null(recoveredStatus.LastErrorUtc);
    }

    [Fact]
    public async Task Scheduler_RecordManualBackup_ClearsErrorAndUpdatesSchedule_AndSurvivesBadProfile()
    {
        var paths = new AppPaths(explicitDataRoot: Path.Combine(_tempRoot, "data_sched_manual"));
        var (throwingProfile, _) = CreateMinecraftServer("mc-throw", createWorld: true);
        var (failingProfile, _) = CreateMinecraftServer("mc-manual", createWorld: false);
        var (healthyProfile, _) = CreateMinecraftServer("mc-healthy", createWorld: true);

        var baseNow = new DateTimeOffset(2026, 12, 25, 18, 0, 0, TimeSpan.Zero);
        var registry = new GameDefinitionRegistry();
        using var remoteAdmin = new RemoteAdminRouter();
        var steamCmd = new SteamCmdService(paths);
        var discord = new DiscordWebhookService();
        var backupService = new BackupService(paths, () => new AppSettings());
        using var processManager = new ServerProcessManager(registry, remoteAdmin, steamCmd, discord, () => new AppSettings(), backupService);

        using var scheduler = new AutomationSchedulerService(
            () => [throwingProfile, failingProfile, healthyProfile],
            () => new AppSettings(),
            registry,
            processManager,
            backupService,
            remoteAdmin,
            steamCmd,
            discord,
            getServerState: p =>
            {
                if (p.Id == throwingProfile.Id)
                    throw new InvalidOperationException("Simulated state failure");

                return new ServerRuntimeState
                {
                    ServerId = p.Id,
                    Status = ServerStatus.Online,
                    StartedAt = baseNow.AddHours(-5)
                };
            });

        var failedTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthyCreatedTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        scheduler.BackupFailed += (id, _) => { if (id == failingProfile.Id) failedTcs.TrySetResult(id); };
        scheduler.BackupCreated += id => { if (id == healthyProfile.Id) healthyCreatedTcs.TrySetResult(id); };

        await scheduler.RunTickAsync(baseNow, baseNow.LocalDateTime);
        Assert.Same(failedTcs.Task, await Task.WhenAny(failedTcs.Task, Task.Delay(5000)));
        Assert.Same(healthyCreatedTcs.Task, await Task.WhenAny(healthyCreatedTcs.Task, Task.Delay(5000)));

        Assert.NotNull(scheduler.GetBackupStatus(failingProfile).LastError);

        var manualAt = DateTimeOffset.UtcNow;
        scheduler.RecordManualBackup(failingProfile.Id, manualAt);

        var statusAfterManual = scheduler.GetBackupStatus(failingProfile);
        Assert.Equal(manualAt.ToUniversalTime(), statusAfterManual.LastBackupUtc);
        Assert.Equal(manualAt.ToUniversalTime().AddMinutes(120), statusAfterManual.NextBackupUtc);
        Assert.Null(statusAfterManual.LastError);
        Assert.Null(statusAfterManual.LastErrorUtc);
    }

    [Fact]
    public void Scheduler_GetBackupStatus_ComputesFixedTimeAndDisabledAndOfflineStates()
    {
        var paths = new AppPaths(explicitDataRoot: Path.Combine(_tempRoot, "data_sched_status"));
        var (profile, _) = CreateMinecraftServer("mc-status");
        profile.BackupSchedule.UseFixedTimes = true;
        profile.BackupSchedule.FixedTimes = "03:00, 15:30";
        profile.BackupSchedule.OnlyWhenRunning = false;

        var registry = new GameDefinitionRegistry();
        using var remoteAdmin = new RemoteAdminRouter();
        var steamCmd = new SteamCmdService(paths);
        var discord = new DiscordWebhookService();
        var backupService = new BackupService(paths, () => new AppSettings());
        using var processManager = new ServerProcessManager(registry, remoteAdmin, steamCmd, discord, () => new AppSettings(), backupService);

        using var scheduler = new AutomationSchedulerService(
            () => [profile],
            () => new AppSettings(),
            registry,
            processManager,
            backupService,
            remoteAdmin,
            steamCmd,
            discord,
            getServerState: _ => new ServerRuntimeState { ServerId = profile.Id, Status = ServerStatus.Offline });

        var fixedStatus = scheduler.GetBackupStatus(profile);
        Assert.NotNull(fixedStatus.NextBackupUtc);
        Assert.True(fixedStatus.NextBackupUtc > DateTimeOffset.UtcNow);
        var nextLocal = fixedStatus.NextBackupUtc.Value.ToLocalTime();
        Assert.True(
            (nextLocal.Hour == 3 && nextLocal.Minute == 0) ||
            (nextLocal.Hour == 15 && nextLocal.Minute == 30));

        // OnlyWhenRunning = true while Offline -> NextBackupUtc is null
        profile.BackupSchedule.OnlyWhenRunning = true;
        Assert.Null(scheduler.GetBackupStatus(profile).NextBackupUtc);

        // Enabled = false -> NextBackupUtc is null
        profile.BackupSchedule.OnlyWhenRunning = false;
        profile.BackupSchedule.Enabled = false;
        Assert.Null(scheduler.GetBackupStatus(profile).NextBackupUtc);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }
}

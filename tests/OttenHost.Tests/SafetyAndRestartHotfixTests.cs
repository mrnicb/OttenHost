using System.Diagnostics;
using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Discord;
using OttenHost.Services.Process;
using OttenHost.Services.RemoteAdmin;
using OttenHost.Services.SteamCmd;
using OttenHost.Services.Storage;
using OttenHost.Services.Validation;
using Xunit;

namespace OttenHost.Tests;

public sealed class SafetyAndRestartHotfixTests : IDisposable
{
    private readonly string _tempRoot;

    public SafetyAndRestartHotfixTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"OttenHost_v052_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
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
            // Ignore transient cleanup locks
        }
    }

    [Fact]
    public void ValidateNewServer_BlocksDuplicateName_CaseInsensitiveAndTrimmed()
    {
        var active = new[]
        {
            new ServerProfile { Id = "p1", Name = "MyModpack", InstallDirectory = Path.Combine(_tempRoot, "servers", "s1") }
        };

        var result = ServerPathGuard.ValidateNewServer(
            "  mymodpack  ",
            Path.Combine(_tempRoot, "servers", "s2"),
            active);

        Assert.Equal(NewServerValidationStatus.DuplicateName, result.Status);
        Assert.Equal("MyModpack", result.ConflictingServerName);
    }

    [Fact]
    public void ValidateNewServer_BlocksOverlappingActiveAndTrashedInstallPaths()
    {
        var sharedDir = Path.Combine(_tempRoot, "servers", "shared");
        var childDir = Path.Combine(sharedDir, "sub");
        var trashDir = Path.Combine(_tempRoot, "servers", "trashed");

        var active = new[]
        {
            new ServerProfile { Id = "p1", Name = "Primary", InstallDirectory = sharedDir }
        };
        var trash = new[]
        {
            new TrashedServerEntry
            {
                Id = "t1",
                Profile = new ServerProfile { Id = "p2", Name = "OldServer", InstallDirectory = trashDir }
            }
        };

        var sameActive = ServerPathGuard.ValidateNewServer("Second", sharedDir, active, trash);
        Assert.Equal(NewServerValidationStatus.InstallPathUsedByActiveProfile, sameActive.Status);
        Assert.Equal("Primary", sameActive.ConflictingServerName);
        Assert.False(string.IsNullOrWhiteSpace(sameActive.SuggestedUniqueDirectory));

        var childActive = ServerPathGuard.ValidateNewServer("Third", childDir, active, trash);
        Assert.Equal(NewServerValidationStatus.InstallPathUsedByActiveProfile, childActive.Status);

        var sameTrash = ServerPathGuard.ValidateNewServer("Fourth", trashDir, active, trash);
        Assert.Equal(NewServerValidationStatus.InstallPathUsedByTrash, sameTrash.Status);
        Assert.Equal("OldServer", sameTrash.ConflictingServerName);
    }

    [Fact]
    public void ValidateNewServer_WarnsOnExistingNonEmptyDirectory_WithUniqueSuggestion()
    {
        var existingDir = Path.Combine(_tempRoot, "servers", "Modpack");
        Directory.CreateDirectory(existingDir);
        File.WriteAllText(Path.Combine(existingDir, "world.dat"), "data");

        var result = ServerPathGuard.ValidateNewServer("FreshModpack", existingDir, []);

        Assert.Equal(NewServerValidationStatus.ExistingNonEmptyDirectory, result.Status);
        Assert.Equal(existingDir + "_2", result.SuggestedUniqueDirectory);
    }

    [Fact]
    public async Task DeletePermanentlyAsync_SharedInstallPath_RemovesOnlyProfileAndKeepsDiskFiles()
    {
        var dataRoot = Path.Combine(_tempRoot, "data");
        var paths = new AppPaths(explicitDataRoot: dataRoot);
        paths.EnsureDirectoriesExist();
        var store = new JsonDataStore(paths);
        var trashService = new TrashService(paths, store);

        var sharedDir = Path.Combine(paths.DefaultServersDir, "SharedMc");
        Directory.CreateDirectory(sharedDir);
        var worldFile = Path.Combine(sharedDir, "level.dat");
        File.WriteAllText(worldFile, "important-world-data");

        var keepProfile = new ServerProfile
        {
            Id = "keep-1",
            Name = "Main MC",
            GameId = "minecraft",
            InstallDirectory = sharedDir
        };
        var duplicateProfile = new ServerProfile
        {
            Id = "dup-2",
            Name = "Main MC Duplicate",
            GameId = "minecraft",
            InstallDirectory = sharedDir
        };

        store.SaveProfiles([keepProfile]);
        var trashed = trashService.MoveToTrash(duplicateProfile, new AppSettings(), backupDirectory: null);

        var result = await trashService.DeletePermanentlyAsync(
            trashed.Id,
            deleteInstallFolder: true,
            deleteBackups: false,
            activeProfiles: [keepProfile]);

        Assert.True(result.ProfileRemoved);
        Assert.False(result.InstallFolderDeleted);
        Assert.NotEmpty(result.Warnings);
        Assert.True(File.Exists(worldFile));
        Assert.Equal("important-world-data", File.ReadAllText(worldFile));
        Assert.Empty(trashService.GetAll());
    }

    [Fact]
    public async Task StopServerAsync_ReattachedProcessWithoutStdIn_TerminatesCleanlyInsteadOfReturningEarly()
    {
        var dataRoot = Path.Combine(_tempRoot, "data-stop");
        var paths = new AppPaths(explicitDataRoot: dataRoot);
        paths.EnsureDirectoriesExist();
        var store = new JsonDataStore(paths);
        var registry = new GameDefinitionRegistry();
        using var remoteAdmin = new RemoteAdminRouter();
        var steamCmd = new SteamCmdService(paths);
        var webhook = new DiscordWebhookService();
        using var manager = new ServerProcessManager(
            registry, remoteAdmin, steamCmd, webhook,
            () => new AppSettings { GracefulShutdownTimeoutSeconds = 3 },
            dataStore: store);

        var installDir = Path.Combine(paths.DefaultServersDir, "ReattachedMc");
        Directory.CreateDirectory(Path.Combine(installDir, "logs"));
        File.WriteAllText(Path.Combine(installDir, "logs", "latest.log"), "boot\n");

        var profile = new ServerProfile
        {
            Id = "mc-reattach-stop",
            Name = "Reattached MC",
            GameId = "minecraft",
            InstallDirectory = installDir,
            GamePort = 25991,
            RconEnabled = false
        };

        // Start a detached process WITHOUT redirected StandardInput/Output (simulating a re-attached server)
        var (child, trackedEntry) = await StartDetachedKeepAliveProcessAsync(profile.Id, installDir);

        using (child)
        {
            try
            {
                store.SaveRuntimeState([trackedEntry]);

                var reattached = manager.ReattachRunningServers([profile]);
                Assert.Equal(1, reattached);
                Assert.True(manager.HasActiveLogTailers(profile.Id));
                Assert.False(await manager.TrySendConsoleCommandAsync(profile.Id, "say hello"));

                await manager.StopServerAsync(profile, force: false);

                Assert.True(child.HasExited);
                Assert.Equal(ServerStatus.Offline, manager.GetState(profile).Status);
                Assert.False(manager.HasActiveLogTailers(profile.Id));
            }
            finally
            {
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
            }
        }
    }

    [Fact]
    public async Task RestartServerAsync_ReattachedWithoutStdIn_StopsOldPidAndStopsLogTailerBeforeNextStart()
    {
        var dataRoot = Path.Combine(_tempRoot, "data-restart");
        var paths = new AppPaths(explicitDataRoot: dataRoot);
        paths.EnsureDirectoriesExist();
        var store = new JsonDataStore(paths);
        var registry = new GameDefinitionRegistry();
        using var remoteAdmin = new RemoteAdminRouter();
        var steamCmd = new SteamCmdService(paths);
        var webhook = new DiscordWebhookService();
        using var manager = new ServerProcessManager(
            registry, remoteAdmin, steamCmd, webhook,
            () => new AppSettings { GracefulShutdownTimeoutSeconds = 3 },
            dataStore: store);

        var installDir = Path.Combine(paths.DefaultServersDir, "ReattachedRestartMc");
        Directory.CreateDirectory(Path.Combine(installDir, "logs"));
        File.WriteAllText(Path.Combine(installDir, "logs", "latest.log"), "boot\n");

        var profile = new ServerProfile
        {
            Id = "mc-reattach-restart",
            Name = "Reattached Restart MC",
            GameId = "minecraft",
            InstallDirectory = installDir,
            GamePort = 25992,
            RconEnabled = false,
            EulaAccepted = false // Causes StartServerAsync to stop safely after StopServerAsync finishes
        };

        var (child, trackedEntry) = await StartDetachedKeepAliveProcessAsync(profile.Id, installDir);

        using (child)
        {
            try
            {
                store.SaveRuntimeState([trackedEntry]);

                Assert.Equal(1, manager.ReattachRunningServers([profile]));
                Assert.True(manager.HasActiveLogTailers(profile.Id));

                // Restart stops the old PID cleanly first, tears down its LogFile tailer, and fails on EULA without starting a 2nd instance.
                await Assert.ThrowsAsync<InvalidOperationException>(() => manager.RestartServerAsync(profile));
                Assert.True(child.HasExited);
                Assert.False(manager.HasActiveLogTailers(profile.Id));
            }
            finally
            {
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
            }
        }
    }

    private static async Task<(Process Child, TrackedProcessEntry Entry)> StartDetachedKeepAliveProcessAsync(
        string serverId,
        string installDir)
    {
        var fallbackExePath = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.SystemDirectory, "ping.exe")
            : "/bin/sh";

        var child = Process.Start(new ProcessStartInfo
        {
            FileName = fallbackExePath,
            Arguments = OperatingSystem.IsWindows() ? "-n 60 127.0.0.1" : "-c \"sleep 60\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false
        }) ?? throw new InvalidOperationException($"Failed to start keep-alive test process: {fallbackExePath}");

        try
        {
            // Wait briefly for Windows process loader/PEB initialization so MainModule, ProcessName,
            // and StartTime are deterministically readable before ReattachRunningServers probes the PID.
            var deadline = DateTime.UtcNow.AddSeconds(3);
            string exePath = string.Empty;
            string processName = string.Empty;
            long startTicks = 0;

            while (DateTime.UtcNow < deadline)
            {
                child.Refresh();
                Assert.False(child.HasExited, $"Dummy child process exited unexpectedly before re-attach (ExitCode={TryGetExitCode(child)}).");

                exePath = TryGetExecutablePath(child);
                processName = TryGetProcessName(child);
                startTicks = TryGetStartTimeUtcTicks(child);

                if (!string.IsNullOrWhiteSpace(exePath) &&
                    !string.IsNullOrWhiteSpace(processName) &&
                    startTicks > 0)
                {
                    break;
                }

                await Task.Delay(25);
            }

            child.Refresh();
            Assert.False(child.HasExited, $"Dummy child process exited before metadata stabilized (ExitCode={TryGetExitCode(child)}).");

            if (string.IsNullOrWhiteSpace(exePath))
                exePath = fallbackExePath;
            if (string.IsNullOrWhiteSpace(processName))
                processName = Path.GetFileNameWithoutExtension(fallbackExePath);
            if (startTicks <= 0)
                startTicks = child.StartTime.ToUniversalTime().Ticks;

            var entry = new TrackedProcessEntry
            {
                ServerId = serverId,
                Pid = child.Id,
                ProcessName = processName,
                ExecutablePath = exePath,
                InstallDirectory = installDir,
                StartTimeUtcTicks = startTicks
            };

            return (child, entry);
        }
        catch
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
            child.Dispose();
            throw;
        }
    }

    private static string TryGetExecutablePath(Process proc)
    {
        try
        {
            var mainModule = proc.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(mainModule))
                return mainModule;
        }
        catch
        {
            // Fall through to kernel QueryFullProcessImageNameW
        }

        return WindowsPortProcessInspector.TryGetProcessExecutablePath(proc.Id) ?? string.Empty;
    }

    private static string TryGetProcessName(Process proc)
    {
        try { return proc.ProcessName; }
        catch { return string.Empty; }
    }

    private static long TryGetStartTimeUtcTicks(Process proc)
    {
        try { return proc.StartTime.ToUniversalTime().Ticks; }
        catch { return 0; }
    }

    private static string TryGetExitCode(Process proc)
    {
        try { return proc.HasExited ? proc.ExitCode.ToString() : "running"; }
        catch { return "unknown"; }
    }
}

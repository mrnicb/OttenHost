using System.Collections.Concurrent;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Backup;
using OttenHost.Services.Process;
using OttenHost.Services.RemoteAdmin;

namespace OttenHost.Services.Automation;

public enum WatchdogCheckOutcome
{
    Disabled,
    NotRunning,
    PausedForMaintenance,
    InGracePeriod,
    IntervalNotElapsed,
    UnsupportedProtocol,
    Healthy,
    FailureCounted,
    RestartTriggered,
    PausedForCrashLoop
}

/// <summary>
/// Opt-in watchdog that detects frozen servers whose OS process is still alive by sending lightweight
/// protocol pings after the startup grace period and triggering a graceful restart (with crash-loop integration).
/// </summary>
public sealed class HangWatchdogService : IDisposable
{
    private sealed class ServerTracker
    {
        public int? LastProcessId { get; set; }
        public DateTimeOffset? LastStartedAt { get; set; }
        public DateTimeOffset? LastCheckUtc { get; set; }
        public int ConsecutiveFailures { get; set; }
        public bool PausedForCurrentRun { get; set; }
        public bool LoggedUnsupportedForRun { get; set; }
    }

    private readonly Func<IReadOnlyList<ServerProfile>> _getProfiles;
    private readonly Func<ServerProfile, ServerRuntimeState> _getState;
    private readonly Func<string, IGameDefinition?> _resolveGame;
    private readonly Func<string, bool> _isBackupRunning;
    private readonly Func<ServerProfile, IGameDefinition, CancellationToken, Task<WatchdogPingResult>> _pingServerAsync;
    private readonly Func<ServerProfile, int, string, CancellationToken, Task<bool>> _onHangTriggeredAsync;
    private readonly Action<string, string, LogLevel>? _onLog;

    private readonly ConcurrentDictionary<string, ServerTracker> _trackers = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public HangWatchdogService(
        Func<IReadOnlyList<ServerProfile>> getProfiles,
        ServerProcessManager processManager,
        GameDefinitionRegistry registry,
        RemoteAdminRouter remoteAdmin,
        BackupService backupService)
        : this(
            getProfiles,
            processManager.GetState,
            registry.GetById,
            backupService.IsBackupRunning,
            remoteAdmin.PingServerAsync,
            processManager.HandleHangDetectedAsync,
            (serverId, message, level) => processManager.AppendSystemLog(serverId, message, LogSource.System, level))
    {
    }

    public HangWatchdogService(
        Func<IReadOnlyList<ServerProfile>> getProfiles,
        Func<ServerProfile, ServerRuntimeState> getState,
        Func<string, IGameDefinition?> resolveGame,
        Func<string, bool> isBackupRunning,
        Func<ServerProfile, IGameDefinition, CancellationToken, Task<WatchdogPingResult>> pingServerAsync,
        Func<ServerProfile, int, string, CancellationToken, Task<bool>> onHangTriggeredAsync,
        Action<string, string, LogLevel>? onLog = null)
    {
        _getProfiles = getProfiles;
        _getState = getState;
        _resolveGame = resolveGame;
        _isBackupRunning = isBackupRunning;
        _pingServerAsync = pingServerAsync;
        _onHangTriggeredAsync = onHangTriggeredAsync;
        _onLog = onLog;
    }

    public void Start()
    {
        if (_cts is not null)
            return;

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public async Task EvaluateAllOnceAsync(DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var profiles = _getProfiles();
        if (profiles.Count == 0)
            return;

        await Parallel.ForEachAsync(
            profiles,
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            async (profile, token) =>
            {
                try
                {
                    await EvaluateServerAsync(profile, nowUtc, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    // Loop cancelled
                }
                catch
                {
                    // Keep watchdog loop resilient across individual server errors
                }
            }).ConfigureAwait(false);
    }

    public async Task<WatchdogCheckOutcome> EvaluateServerAsync(
        ServerProfile profile,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        if (!profile.EnableHangWatchdog)
        {
            _trackers.TryRemove(profile.Id, out _);
            return WatchdogCheckOutcome.Disabled;
        }

        var state = _getState(profile);
        if (state.Status is ServerStatus.Installing or ServerStatus.Updating or ServerStatus.Stopping or ServerStatus.Starting ||
            _isBackupRunning(profile.Id))
        {
            return WatchdogCheckOutcome.PausedForMaintenance;
        }

        if (state.Status != ServerStatus.Online)
        {
            _trackers.TryRemove(profile.Id, out _);
            return WatchdogCheckOutcome.NotRunning;
        }

        var tracker = _trackers.GetOrAdd(profile.Id, _ => new ServerTracker());
        if (tracker.LastProcessId != state.ProcessId || tracker.LastStartedAt != state.StartedAt)
        {
            tracker.LastProcessId = state.ProcessId;
            tracker.LastStartedAt = state.StartedAt;
            tracker.LastCheckUtc = null;
            tracker.ConsecutiveFailures = 0;
            tracker.PausedForCurrentRun = false;
            tracker.LoggedUnsupportedForRun = false;
        }

        if (tracker.PausedForCurrentRun)
            return WatchdogCheckOutcome.PausedForCrashLoop;

        var grace = TimeSpan.FromMinutes(Math.Max(0, profile.HangWatchdogGracePeriodMinutes));
        if (state.StartedAt.HasValue && (nowUtc - state.StartedAt.Value) < grace)
            return WatchdogCheckOutcome.InGracePeriod;

        var interval = TimeSpan.FromSeconds(Math.Clamp(profile.HangWatchdogIntervalSeconds, 10, 3600));
        if (tracker.LastCheckUtc.HasValue && (nowUtc - tracker.LastCheckUtc.Value) < interval)
            return WatchdogCheckOutcome.IntervalNotElapsed;

        var game = _resolveGame(profile.GameId);
        if (game is null)
            return WatchdogCheckOutcome.UnsupportedProtocol;

        tracker.LastCheckUtc = nowUtc;
        var ping = await _pingServerAsync(profile, game, ct).ConfigureAwait(false);

        if (!ping.IsSupported)
        {
            if (!tracker.LoggedUnsupportedForRun)
            {
                tracker.LoggedUnsupportedForRun = true;
                _onLog?.Invoke(profile.Id, $"Hang-Watchdog: {ping.Reason}", LogLevel.Warning);
            }
            return WatchdogCheckOutcome.UnsupportedProtocol;
        }

        if (ping.IsResponsive)
        {
            tracker.ConsecutiveFailures = 0;
            return WatchdogCheckOutcome.Healthy;
        }

        tracker.ConsecutiveFailures++;
        var threshold = Math.Clamp(profile.HangWatchdogFailureThreshold, 1, 20);
        _onLog?.Invoke(
            profile.Id,
            $"Hang-Watchdog: Health-Check fehlgeschlagen ({tracker.ConsecutiveFailures}/{threshold}): {ping.Reason}",
            LogLevel.Warning);

        if (tracker.ConsecutiveFailures < threshold)
            return WatchdogCheckOutcome.FailureCounted;

        var failures = tracker.ConsecutiveFailures;
        tracker.ConsecutiveFailures = 0;

        var restarted = await _onHangTriggeredAsync(profile, failures, ping.Reason, ct).ConfigureAwait(false);
        if (!restarted)
        {
            tracker.PausedForCurrentRun = true;
            return WatchdogCheckOutcome.PausedForCrashLoop;
        }

        return WatchdogCheckOutcome.RestartTriggered;
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            await EvaluateAllOnceAsync(DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (_cts is null)
            return;

        _cts.Cancel();
        try { _loopTask?.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
        _cts = null;
    }
}

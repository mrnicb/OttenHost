using System.Collections.Concurrent;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Backup;
using OttenHost.Services.Discord;
using OttenHost.Services.Process;
using OttenHost.Services.RemoteAdmin;
using OttenHost.Services.SteamCmd;

namespace OttenHost.Services.Automation;

public sealed record BackupScheduleStatus(
    DateTimeOffset? LastBackupUtc,
    DateTimeOffset? NextBackupUtc,
    string? LastError,
    DateTimeOffset? LastErrorUtc);

public sealed class AutomationSchedulerService : IDisposable
{
    private static readonly TimeSpan BackupRetryCooldown = TimeSpan.FromMinutes(5);

    private sealed record DeferredRestartState(DateTimeOffset ScheduledUtc, DateTimeOffset LastCheckedUtc);
    private sealed record BackupErrorState(string Message, DateTimeOffset TimestampUtc);

    private readonly Func<IReadOnlyList<ServerProfile>> _getProfiles;
    private readonly Func<AppSettings> _getSettings;
    private readonly GameDefinitionRegistry _registry;
    private readonly ServerProcessManager _processManager;
    private readonly BackupService _backupService;
    private readonly RemoteAdminRouter _remoteAdmin;
    private readonly SteamCmdService _steamCmd;
    private readonly DiscordWebhookService _discord;
    private readonly Func<ServerProfile, ServerRuntimeState> _getServerState;

    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastBackupUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _scheduleAnchorsUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _retryAfterUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, BackupErrorState> _lastBackupErrors = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _inFlightBackups = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _triggeredMinuteKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DeferredRestartState> _deferredRestarts = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastUpdateCheckUtc = DateTimeOffset.MinValue;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public event Action<string, string?>? UpdateCheckCompleted;
    public event Action<string>? BackupCreated;
    public event Action<string, string>? BackupFailed;

    public AutomationSchedulerService(
        Func<IReadOnlyList<ServerProfile>> getProfiles,
        Func<AppSettings> getSettings,
        GameDefinitionRegistry registry,
        ServerProcessManager processManager,
        BackupService backupService,
        RemoteAdminRouter remoteAdmin,
        SteamCmdService steamCmd,
        DiscordWebhookService discord,
        Func<ServerProfile, ServerRuntimeState>? getServerState = null)
    {
        _getProfiles = getProfiles;
        _getSettings = getSettings;
        _registry = registry;
        _processManager = processManager;
        _backupService = backupService;
        _remoteAdmin = remoteAdmin;
        _steamCmd = steamCmd;
        _discord = discord;
        _getServerState = getServerState ?? _processManager.GetState;
    }

    public void RecordManualBackup(string serverId, DateTimeOffset? createdAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(serverId))
            return;

        var timestamp = (createdAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        _lastBackupUtc[serverId] = timestamp;
        _scheduleAnchorsUtc.TryRemove(serverId, out _);
        _retryAfterUtc.TryRemove(serverId, out _);
        _lastBackupErrors.TryRemove(serverId, out _);
    }

    public BackupScheduleStatus GetBackupStatus(ServerProfile profile)
    {
        if (profile is null)
            return new BackupScheduleStatus(null, null, null, null);

        DateTimeOffset? lastBackup = null;
        if (_lastBackupUtc.TryGetValue(profile.Id, out var cachedLast))
        {
            lastBackup = cachedLast;
        }
        else if (TryGetLatestBackupUtc(profile, out var diskLast) && diskLast.HasValue)
        {
            lastBackup = diskLast.Value;
            _lastBackupUtc[profile.Id] = diskLast.Value;
        }

        _lastBackupErrors.TryGetValue(profile.Id, out var err);

        if (!profile.BackupSchedule.Enabled)
            return new BackupScheduleStatus(lastBackup, null, err?.Message, err?.TimestampUtc);

        var nowUtc = DateTimeOffset.UtcNow;
        var nowLocal = DateTime.Now;
        var currentState = _getServerState(profile);
        var isRunning = currentState.Status == ServerStatus.Online;

        DateTimeOffset? nextBackup = null;
        if (!profile.BackupSchedule.OnlyWhenRunning || isRunning)
        {
            if (_retryAfterUtc.TryGetValue(profile.Id, out var retryAt) && retryAt > nowUtc)
            {
                nextBackup = retryAt;
            }
            else if (profile.BackupSchedule.UseFixedTimes)
            {
                nextBackup = ComputeNextFixedTimeUtc(profile.BackupSchedule, nowLocal);
            }

            if (nextBackup is null && profile.BackupSchedule.IntervalMinutes > 0)
            {
                DateTimeOffset? anchor = lastBackup ?? currentState.StartedAt;
                if (anchor is null && _scheduleAnchorsUtc.TryGetValue(profile.Id, out var storedAnchor))
                    anchor = storedAnchor;
                if (anchor is null && (isRunning || !profile.BackupSchedule.OnlyWhenRunning))
                    anchor = nowUtc;

                if (anchor.HasValue)
                    nextBackup = anchor.Value + TimeSpan.FromMinutes(profile.BackupSchedule.IntervalMinutes);
            }
        }

        return new BackupScheduleStatus(lastBackup, nextBackup, err?.Message, err?.TimestampUtc);
    }

    public void Start()
    {
        if (_loopTask is not null)
            return;

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (true)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(ct))
                    break;

                await RunTickAsync(DateTimeOffset.UtcNow, DateTime.Now, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Keep the scheduler loop alive even if an unexpected tick-level error occurs
            }
        }
    }

    public async Task RunTickAsync(DateTimeOffset nowUtc, DateTime nowLocal, CancellationToken ct = default)
    {
        IReadOnlyList<ServerProfile> profiles;
        AppSettings settings;
        try
        {
            profiles = _getProfiles();
            settings = _getSettings();
        }
        catch
        {
            return;
        }

        foreach (var profile in profiles)
        {
            try
            {
                var game = _registry.GetById(profile.GameId);
                if (game is null) continue;

                // 1) Scheduled Backups (interval + optional fixed times + allowed weekdays)
                var currentState = _getServerState(profile);
                if (profile.BackupSchedule.Enabled)
                {
                    var isRunning = currentState.Status == ServerStatus.Online;
                    var dayAllowed = ScheduleEvaluator.IsDayAllowed(profile.BackupSchedule.AllowedDays, nowLocal.DayOfWeek);

                    if (dayAllowed && (!profile.BackupSchedule.OnlyWhenRunning || isRunning))
                    {
                        var triggeredFixedTime = profile.BackupSchedule.UseFixedTimes &&
                            ScheduleEvaluator.ShouldTriggerAtMinute(profile.BackupSchedule.FixedTimes, profile.BackupSchedule.AllowedDays, nowLocal, out _);

                        if (triggeredFixedTime)
                        {
                            var fixedKey = $"{profile.Id}:{nowLocal:yyyyMMddHHmm}:fixedbackup";
                            if (_triggeredMinuteKeys.TryAdd(fixedKey, fixedKey))
                            {
                                TriggerScheduledBackup(profile, game, settings, isRunning, "Auto-Zeitplan", nowUtc, ct);
                            }
                        }
                        else if (profile.BackupSchedule.IntervalMinutes > 0)
                        {
                            var inCooldown = _retryAfterUtc.TryGetValue(profile.Id, out var retryAfter) && nowUtc < retryAfter;
                            if (!inCooldown && !_backupService.IsBackupRunning(profile.Id))
                            {
                                DateTimeOffset? anchor = null;
                                if (_lastBackupUtc.TryGetValue(profile.Id, out var knownLast))
                                {
                                    anchor = knownLast;
                                }
                                else if (TryGetLatestBackupUtc(profile, out var diskLast))
                                {
                                    if (diskLast.HasValue)
                                    {
                                        _lastBackupUtc[profile.Id] = diskLast.Value;
                                        anchor = diskLast.Value;
                                    }
                                    else
                                    {
                                        // Anchor to server uptime (StartedAt) so long-running / re-attached servers
                                        // without prior backups trigger cleanly instead of resetting to nowUtc on restart.
                                        anchor = _scheduleAnchorsUtc.GetOrAdd(profile.Id, _ => currentState.StartedAt ?? nowUtc);
                                    }
                                }

                                if (anchor.HasValue &&
                                    nowUtc - anchor.Value >= TimeSpan.FromMinutes(profile.BackupSchedule.IntervalMinutes))
                                {
                                    TriggerScheduledBackup(profile, game, settings, isRunning, "Auto", nowUtc, ct);
                                }
                            }
                        }
                    }
                }

                // 2) Scheduled Restarts (allowed weekdays, pre-warnings & 0-player deferral)
                if (profile.RestartSchedule.Enabled)
                {
                    await ProcessScheduledRestartsAsync(profile, game, nowLocal, nowUtc, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                try
                {
                    _processManager.AppendSystemLog(profile.Id, $"Scheduler-Fehler: {ex.Message}", LogSource.System, LogLevel.Warning);
                }
                catch
                {
                    // Never allow logging failures to kill the scheduler tick
                }
            }
        }

        // 3) Periodic SteamCMD Update Check
        try
        {
            if (settings.AutoCheckSteamCmdUpdates &&
                _steamCmd.IsInstalled &&
                nowUtc - _lastUpdateCheckUtc >= TimeSpan.FromMinutes(Math.Max(15, settings.AutoUpdateCheckIntervalMinutes)))
            {
                _lastUpdateCheckUtc = nowUtc;
                foreach (var profile in profiles.Where(p => p.AutoUpdateCheckEnabled && p.AllowSteamCmdUpdates))
                {
                    var game = _registry.GetById(profile.GameId);
                    if (game is null) continue;

                    try
                    {
                        var result = await _steamCmd.CheckForUpdateAsync(profile, game, ct);
                        if (result.UpdateAvailable)
                        {
                            UpdateCheckCompleted?.Invoke(profile.Id, result.LatestBuildId);
                            await _discord.SendEventAsync(settings.DiscordWebhook, "Server-Update verfügbar",
                                $"Für **{profile.Name}** ist ein Steam-Update verfügbar (Build `{result.LatestBuildId}`).", 0xF59E0B);
                        }
                    }
                    catch
                    {
                        // Ignore transient update check failures
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Keep scheduler running if update checks fail unexpectedly
        }
    }

    private void TriggerScheduledBackup(
        ServerProfile profile,
        IGameDefinition game,
        AppSettings settings,
        bool isRunning,
        string triggerLabel,
        DateTimeOffset attemptUtc,
        CancellationToken ct)
    {
        if (_backupService.IsBackupRunning(profile.Id))
            return;

        if (!_inFlightBackups.TryAdd(profile.Id, 1))
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                var entry = await _backupService.CreateBackupAsync(
                    profile,
                    game,
                    trigger: triggerLabel,
                    note: null,
                    isServerRunning: isRunning,
                    cancellationToken: ct);

                _lastBackupUtc[profile.Id] = attemptUtc;
                _scheduleAnchorsUtc.TryRemove(profile.Id, out _);
                _retryAfterUtc.TryRemove(profile.Id, out _);
                _lastBackupErrors.TryRemove(profile.Id, out _);

                _processManager.AppendSystemLog(profile.Id, $"Geplantes Backup erstellt: {entry.FileName}");
                BackupCreated?.Invoke(profile.Id);
                await _discord.SendEventAsync(settings.DiscordWebhook, "Backup erstellt",
                    $"Geplantes Backup für **{profile.Name}**: `{entry.FileName}`", 0x3B82F6);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // App shutting down
            }
            catch (Exception ex)
            {
                _retryAfterUtc[profile.Id] = attemptUtc + BackupRetryCooldown;
                _lastBackupErrors[profile.Id] = new BackupErrorState(ex.Message, attemptUtc);
                _processManager.AppendSystemLog(profile.Id, $"Geplantes Backup fehlgeschlagen: {ex.Message}", LogSource.System, LogLevel.Warning);
                BackupFailed?.Invoke(profile.Id, ex.Message);
            }
            finally
            {
                _inFlightBackups.TryRemove(profile.Id, out _);
            }
        }, ct);
    }

    private bool TryGetLatestBackupUtc(ServerProfile profile, out DateTimeOffset? latestUtc)
    {
        try
        {
            latestUtc = _backupService.ListBackups(profile).FirstOrDefault()?.CreatedAt.ToUniversalTime();
            return true;
        }
        catch
        {
            latestUtc = null;
            return false;
        }
    }

    private static DateTimeOffset? ComputeNextFixedTimeUtc(BackupScheduleSettings schedule, DateTime nowLocal)
    {
        var times = ScheduleEvaluator.ParseTimes(schedule.FixedTimes).OrderBy(t => t).ToList();
        if (times.Count == 0)
            return null;

        for (var dayOffset = 0; dayOffset <= 7; dayOffset++)
        {
            var date = nowLocal.Date.AddDays(dayOffset);
            if (!ScheduleEvaluator.IsDayAllowed(schedule.AllowedDays, date.DayOfWeek))
                continue;

            foreach (var time in times)
            {
                var candidateLocal = date + time.ToTimeSpan();
                if (candidateLocal > nowLocal)
                    return new DateTimeOffset(candidateLocal, TimeZoneInfo.Local.GetUtcOffset(candidateLocal)).ToUniversalTime();
            }
        }

        return null;
    }

    private async Task ProcessScheduledRestartsAsync(
        ServerProfile profile,
        IGameDefinition game,
        DateTime nowLocal,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        var state = _getServerState(profile);
        if (state.Status != ServerStatus.Online)
        {
            _deferredRestarts.TryRemove(profile.Id, out _);
            return;
        }

        // Handle pending deferred zero-player restarts
        if (_deferredRestarts.TryGetValue(profile.Id, out var deferred))
        {
            var recheckInterval = Math.Max(1, profile.RestartSchedule.DeferRecheckMinutes);
            if (nowUtc - deferred.LastCheckedUtc >= TimeSpan.FromMinutes(recheckInterval))
            {
                var playerCount = await QueryLiveOrCachedPlayerCountAsync(profile, game, state, ct);
                var decision = ScheduleEvaluator.EvaluateZeroPlayerRestart(profile.RestartSchedule, deferred.ScheduledUtc, nowUtc, playerCount);

                if (decision == RestartDecision.ExecuteNow)
                {
                    _deferredRestarts.TryRemove(profile.Id, out _);
                    _processManager.AppendSystemLog(profile.Id, "0 Spieler online – verschobener geplanter Neustart wird jetzt ausgeführt.", LogSource.System);
                    _ = _processManager.RestartServerAsync(profile, ct);
                    return;
                }

                if (decision == RestartDecision.ForceAfterMaxDefer)
                {
                    _deferredRestarts.TryRemove(profile.Id, out _);
                    _processManager.AppendSystemLog(profile.Id, "Maximale Neustart-Verschiebung erreicht – geplanter Neustart wird ausgeführt.", LogSource.System, LogLevel.Warning);
                    _ = _processManager.RestartServerAsync(profile, ct);
                    return;
                }

                _deferredRestarts[profile.Id] = deferred with { LastCheckedUtc = nowUtc };
            }
        }

        if (!ScheduleEvaluator.IsDayAllowed(profile.RestartSchedule.AllowedDays, nowLocal.DayOfWeek))
            return;

        foreach (var targetTime in ScheduleEvaluator.ParseTimes(profile.RestartSchedule.DailyTimes))
        {
            var targetToday = nowLocal.Date + targetTime.ToTimeSpan();
            var diffMinutes = (int)Math.Round((targetToday - nowLocal).TotalMinutes);

            if (diffMinutes == 0)
            {
                var key = $"{profile.Id}:{nowLocal:yyyyMMddHHmm}:restart";
                if (!_triggeredMinuteKeys.TryAdd(key, key))
                    continue;

                if (profile.RestartSchedule.OnlyWhenZeroPlayers)
                {
                    var playerCount = await QueryLiveOrCachedPlayerCountAsync(profile, game, state, ct);
                    var decision = ScheduleEvaluator.EvaluateZeroPlayerRestart(profile.RestartSchedule, nowUtc, nowUtc, playerCount);
                    if (decision == RestartDecision.DeferWaitForEmpty)
                    {
                        _deferredRestarts[profile.Id] = new DeferredRestartState(nowUtc, nowUtc);
                        _processManager.AppendSystemLog(
                            profile.Id,
                            $"Geplanter Neustart verschoben ({playerCount?.ToString() ?? "?"} Spieler online) – erneute Prüfung alle {Math.Max(1, profile.RestartSchedule.DeferRecheckMinutes)} Min.",
                            LogSource.System,
                            LogLevel.Info);
                        continue;
                    }
                }

                _processManager.AppendSystemLog(profile.Id, "Geplanter Neustart wird ausgeführt...", LogSource.System);
                _ = _processManager.RestartServerAsync(profile, ct);
            }
            else if (profile.RestartSchedule.WarningMinutes.Contains(diffMinutes))
            {
                var warnKey = $"{profile.Id}:{nowLocal:yyyyMMddHHmm}:warn{diffMinutes}";
                if (_triggeredMinuteKeys.TryAdd(warnKey, warnKey) && _remoteAdmin.IsConfigured(profile, game))
                {
                    try
                    {
                        var suffix = profile.RestartSchedule.OnlyWhenZeroPlayers ? " (sofern 0 Spieler online)" : string.Empty;
                        var cmd = game.GetGracefulShutdownCommands($"Geplanter Server-Neustart in {diffMinutes} Minute(n)!{suffix}").FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(cmd))
                            await _remoteAdmin.ExecuteCommandAsync(profile, game, cmd, ct);
                    }
                    catch
                    {
                        // Best-effort warning
                    }
                }
            }
        }
    }

    private async Task<int?> QueryLiveOrCachedPlayerCountAsync(
        ServerProfile profile,
        IGameDefinition game,
        ServerRuntimeState state,
        CancellationToken ct)
    {
        var live = await _remoteAdmin.GetPlayerCountAsync(profile, game, ct);
        return live ?? state.PlayerCount;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
    }
}

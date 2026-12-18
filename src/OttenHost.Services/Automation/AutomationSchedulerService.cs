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

public sealed class AutomationSchedulerService : IDisposable
{
    private sealed record DeferredRestartState(DateTimeOffset ScheduledUtc, DateTimeOffset LastCheckedUtc);

    private readonly Func<IReadOnlyList<ServerProfile>> _getProfiles;
    private readonly Func<AppSettings> _getSettings;
    private readonly GameDefinitionRegistry _registry;
    private readonly ServerProcessManager _processManager;
    private readonly BackupService _backupService;
    private readonly RemoteAdminRouter _remoteAdmin;
    private readonly SteamCmdService _steamCmd;
    private readonly DiscordWebhookService _discord;

    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastBackupUtc = new();
    private readonly ConcurrentDictionary<string, string> _triggeredMinuteKeys = new();
    private readonly ConcurrentDictionary<string, DeferredRestartState> _deferredRestarts = new();
    private DateTimeOffset _lastUpdateCheckUtc = DateTimeOffset.MinValue;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public event Action<string, string?>? UpdateCheckCompleted;
    public event Action<string>? BackupCreated;

    public AutomationSchedulerService(
        Func<IReadOnlyList<ServerProfile>> getProfiles,
        Func<AppSettings> getSettings,
        GameDefinitionRegistry registry,
        ServerProcessManager processManager,
        BackupService backupService,
        RemoteAdminRouter remoteAdmin,
        SteamCmdService steamCmd,
        DiscordWebhookService discord)
    {
        _getProfiles = getProfiles;
        _getSettings = getSettings;
        _registry = registry;
        _processManager = processManager;
        _backupService = backupService;
        _remoteAdmin = remoteAdmin;
        _steamCmd = steamCmd;
        _discord = discord;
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
        while (await timer.WaitForNextTickAsync(ct))
        {
            var profiles = _getProfiles();
            var settings = _getSettings();
            var nowUtc = DateTimeOffset.UtcNow;
            var nowLocal = DateTime.Now;

            foreach (var profile in profiles)
            {
                var game = _registry.GetById(profile.GameId);
                if (game is null) continue;

                // 1) Scheduled Backups (interval + optional fixed times + allowed weekdays)
                var currentState = _processManager.GetState(profile);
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
                                _lastBackupUtc[profile.Id] = nowUtc;
                                TriggerScheduledBackup(profile, game, settings, isRunning, "Auto-Zeitplan", ct);
                            }
                        }
                        else if (profile.BackupSchedule.IntervalMinutes > 0)
                        {
                            var last = _lastBackupUtc.GetOrAdd(profile.Id, _ =>
                            {
                                var latest = _backupService.ListBackups(profile).FirstOrDefault();
                                return latest?.CreatedAt ?? nowUtc;
                            });

                            if (nowUtc - last >= TimeSpan.FromMinutes(profile.BackupSchedule.IntervalMinutes))
                            {
                                _lastBackupUtc[profile.Id] = nowUtc;
                                TriggerScheduledBackup(profile, game, settings, isRunning, "Auto", ct);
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

            // 3) Periodic SteamCMD Update Check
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
    }

    private void TriggerScheduledBackup(
        ServerProfile profile,
        IGameDefinition game,
        AppSettings settings,
        bool isRunning,
        string triggerLabel,
        CancellationToken ct)
    {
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
                _processManager.AppendSystemLog(profile.Id, $"Geplantes Backup erstellt: {entry.FileName}");
                BackupCreated?.Invoke(profile.Id);
                await _discord.SendEventAsync(settings.DiscordWebhook, "Backup erstellt",
                    $"Geplantes Backup für **{profile.Name}**: `{entry.FileName}`", 0x3B82F6);
            }
            catch (Exception ex)
            {
                _processManager.AppendSystemLog(profile.Id, $"Geplantes Backup fehlgeschlagen: {ex.Message}", LogSource.System, LogLevel.Warning);
            }
        }, ct);
    }

    private async Task ProcessScheduledRestartsAsync(
        ServerProfile profile,
        IGameDefinition game,
        DateTime nowLocal,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        var state = _processManager.GetState(profile);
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

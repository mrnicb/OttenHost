using OttenHost.Core.Models;
using SystemProcess = System.Diagnostics.Process;

namespace OttenHost.Services.Process;

public sealed partial class ServerProcessManager
{
    public async Task<bool> HandleHangDetectedAsync(
        ServerProfile profile,
        int consecutiveFailures,
        string lastReason,
        CancellationToken cancellationToken = default)
    {
        if (!_servers.TryGetValue(profile.Id, out var managed) || managed.State.Status != ServerStatus.Online)
            return true;

        var summary = $"Hang-Watchdog: Server reagiert seit {consecutiveFailures} Prüfungen nicht ({lastReason}).";
        AppendSystemLog(profile.Id, summary, LogSource.System, LogLevel.Error);
        _appLog?.Warn("Watchdog", $"{profile.Name}: {summary}");

        var now = DateTimeOffset.UtcNow;
        if (ShouldPauseForCrashLoop(managed.RecentCrashTimestampsUtc, now))
        {
            const string pauseReason = "Hang-Watchdog pausiert: 3 Abstürze/Hänger innerhalb von 5 Minuten (Crash-Loop-Schutz).";
            managed.State.LastError = pauseReason;
            AppendSystemLog(profile.Id, pauseReason, LogSource.System, LogLevel.Error);
            _appLog?.Error("Watchdog", $"Crash-loop protection paused Hang-Watchdog restarts for '{profile.Name}'.");
            NotifyState(managed);
            CrashLoopPaused?.Invoke(profile.Id, $"Hang-Watchdog für \"{profile.Name}\" wegen Crash-Loop pausiert (3× in 5 Min.).");
            await _discordWebhook.SendEventAsync(_getSettings().DiscordWebhook, "Hang-Watchdog pausiert (Crash-Loop)",
                $"**{profile.Name}** ist innerhalb von 5 Minuten 3× abgestürzt oder eingefroren. Automatische Neustarts wurden pausiert.", 0xF59E0B).ConfigureAwait(false);
            return false;
        }

        AppendSystemLog(profile.Id, $"Hang-Watchdog startet Server sauber neu ({managed.RecentCrashTimestampsUtc.Count}/3 im 5-Minuten-Fenster)...", LogSource.System, LogLevel.Warning);
        await _discordWebhook.SendEventAsync(_getSettings().DiscordWebhook, "Server reagiert nicht (Hang-Watchdog)",
            $"**{profile.Name}** antwortete {consecutiveFailures}× in Folge nicht (`{lastReason}`). Neustart wird ausgeführt ({managed.RecentCrashTimestampsUtc.Count}/3).", 0xF59E0B).ConfigureAwait(false);

        managed.PreserveCrashHistoryOnNextStop = true;
        try
        {
            await StopServerAsync(profile, force: false, cancellationToken).ConfigureAwait(false);
            await Task.Delay(1500, cancellationToken).ConfigureAwait(false);
            await StartServerAsync(profile, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            managed.PreserveCrashHistoryOnNextStop = false;
        }

        return true;
    }

    public static bool ShouldPauseForCrashLoop(
        List<DateTimeOffset> recentCrashTimestampsUtc,
        DateTimeOffset nowUtc,
        int maxCrashesInWindow = 3,
        TimeSpan? window = null)
    {
        var effectiveWindow = window ?? TimeSpan.FromMinutes(5);
        recentCrashTimestampsUtc.RemoveAll(ts => (nowUtc - ts) > effectiveWindow);
        recentCrashTimestampsUtc.Add(nowUtc);
        return recentCrashTimestampsUtc.Count >= maxCrashesInWindow;
    }

    private async Task HandleProcessExitedAsync(ManagedServer managed, SystemProcess? senderProcess = null)
    {
        if (senderProcess is not null && managed.Process is not null && !ReferenceEquals(managed.Process, senderProcess))
            return;

        // Before flagging a crash, verify whether a wrapper launcher (e.g. PalServer.exe) handed off to its real server child process
        if (!managed.IntentionalStop)
        {
            await Task.Delay(750);
            if (TryPromoteWrapperChild(managed))
                return;
        }

        var exitCode = 0;
        try { exitCode = managed.Process?.ExitCode ?? 0; } catch { }

        CleanupProcessResources(managed);
        var wasIntentional = managed.IntentionalStop;

        managed.State.ProcessId = null;
        managed.State.CpuPercent = 0;
        managed.State.MemoryMb = 0;
        managed.State.PlayerCount = null;
        managed.State.StartedAt = null;
        PersistRuntimeState();

        if (wasIntentional)
        {
            if (!managed.PreserveCrashHistoryOnNextStop)
                managed.RecentCrashTimestampsUtc.Clear();
            managed.PreserveCrashHistoryOnNextStop = false;
            managed.State.Status = ServerStatus.Offline;
            NotifyState(managed);
            return;
        }

        managed.State.Status = ServerStatus.Error;
        managed.State.LastError = $"Unerwartet beendet (ExitCode {exitCode}).";
        AppendSystemLog(managed.Profile.Id, managed.State.LastError, LogSource.System, LogLevel.Error);
        _appLog?.Warn("Process", $"Server '{managed.Profile.Name}' exited unexpectedly (ExitCode {exitCode}).");
        NotifyState(managed);

        await _discordWebhook.SendEventAsync(_getSettings().DiscordWebhook, "Server abgestürzt!",
            $"**{managed.Profile.Name}** ist unerwartet abgestürzt (ExitCode `{exitCode}`).", 0xEF4444);

        if (managed.Profile.AutoRestartOnCrash)
        {
            var now = DateTimeOffset.UtcNow;
            if (ShouldPauseForCrashLoop(managed.RecentCrashTimestampsUtc, now))
            {
                const string pauseReason = "Auto-Restart pausiert: 3 Abstürze innerhalb von 5 Minuten (Crash-Loop-Schutz).";
                managed.State.LastError = pauseReason;
                AppendSystemLog(managed.Profile.Id, pauseReason, LogSource.System, LogLevel.Error);
                _appLog?.Error("Process", $"Crash-loop protection paused Auto-Restart for '{managed.Profile.Name}'.");
                NotifyState(managed);
                CrashLoopPaused?.Invoke(managed.Profile.Id, $"Auto-Restart für \"{managed.Profile.Name}\" wegen Crash-Loop pausiert (3× in 5 Min.).");
                await _discordWebhook.SendEventAsync(_getSettings().DiscordWebhook, "Auto-Restart pausiert (Crash-Loop)",
                    $"**{managed.Profile.Name}** ist innerhalb von 5 Minuten 3× abgestürzt. Auto-Restart wurde zum Schutz pausiert.", 0xF59E0B);
            }
            else
            {
                AppendSystemLog(managed.Profile.Id, $"Auto-Restart nach Absturz in 5 Sekunden ({managed.RecentCrashTimestampsUtc.Count}/3 im 5-Minuten-Fenster)...", LogSource.System, LogLevel.Warning);
                await Task.Delay(5000);
                try
                {
                    await StartServerAsync(managed.Profile);
                }
                catch (Exception ex)
                {
                    AppendSystemLog(managed.Profile.Id, $"Auto-Restart fehlgeschlagen: {ex.Message}", LogSource.System, LogLevel.Error);
                }
            }
        }
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(ct))
        {
            var activeRootPids = new HashSet<int>();
            foreach (var m in _servers.Values)
            {
                var p = m.Process;
                if (p is not null && !SafeHasExited(p))
                    activeRootPids.Add(p.Id);
            }

            if (activeRootPids.Count == 0)
                continue;

            var processSnapshot = ProcessMemoryMetrics.CaptureWindowsProcessSnapshot();

            foreach (var managed in _servers.Values)
            {
                var proc = managed.Process;
                if (proc is null || proc.HasExited)
                    continue;

                try
                {
                    proc.Refresh();
                    var nowUtc = DateTime.UtcNow;
                    var totalCpu = proc.TotalProcessorTime;
                    var elapsedMs = (nowUtc - managed.LastCpuSampleUtc).TotalMilliseconds;

                    if (elapsedMs > 200 && managed.LastTotalProcessorTime != TimeSpan.Zero)
                    {
                        var cpuUsedMs = (totalCpu - managed.LastTotalProcessorTime).TotalMilliseconds;
                        var cpuPct = cpuUsedMs / (Environment.ProcessorCount * elapsedMs) * 100.0;
                        managed.State.CpuPercent = Math.Clamp(Math.Round(cpuPct, 1), 0, 100);
                    }

                    managed.LastTotalProcessorTime = totalCpu;
                    managed.LastCpuSampleUtc = nowUtc;

                    HashSet<int>? excludedPids = null;
                    if (activeRootPids.Count > 1)
                    {
                        excludedPids = new HashSet<int>(activeRootPids);
                        excludedPids.Remove(proc.Id);
                    }

                    managed.State.MemoryMb = ProcessMemoryMetrics.MeasureProcessTreeMemoryMb(proc, processSnapshot, excludedPids);

                    if ((nowUtc - managed.LastPlayerPollUtc).TotalSeconds >= 15 && managed.State.Status == ServerStatus.Online)
                    {
                        managed.LastPlayerPollUtc = nowUtc;
                        _ = PollPlayersAsync(managed);
                    }

                    if ((nowUtc - managed.LastTelemetrySampleUtc).TotalSeconds >= 15 && managed.State.Status == ServerStatus.Online)
                    {
                        managed.LastTelemetrySampleUtc = nowUtc;
                        var sample = new TelemetrySample
                        {
                            TimestampUtc = new DateTimeOffset(nowUtc, TimeSpan.Zero),
                            CpuPercent = managed.State.CpuPercent,
                            MemoryMb = managed.State.MemoryMb,
                            PlayerCount = managed.State.PlayerCount ?? 0
                        };
                        _telemetry?.RecordSample(managed.Profile.Id, sample);
                        TelemetrySampled?.Invoke(managed.Profile.Id, sample);
                    }

                    if (managed.RecentCrashTimestampsUtc.Count > 0 &&
                        managed.State.Status == ServerStatus.Online &&
                        managed.State.StartedAt.HasValue &&
                        (DateTimeOffset.UtcNow - managed.State.StartedAt.Value) >= TimeSpan.FromMinutes(2))
                    {
                        managed.RecentCrashTimestampsUtc.Clear();
                    }

                    NotifyState(managed);
                }
                catch
                {
                    // Process exited mid-refresh
                }
            }
        }
    }

    private async Task PollPlayersAsync(ManagedServer managed)
    {
        var count = await _remoteAdmin.GetPlayerCountAsync(managed.Profile, managed.Game).ConfigureAwait(false);
        if (count.HasValue)
        {
            managed.State.PlayerCount = count.Value;
            NotifyState(managed);
            return;
        }

        if (managed.Game.Capabilities.SupportsHttpStatusApi && managed.State.Status == ServerStatus.Online)
        {
            var statusPort = managed.Profile.HttpStatusPort > 0
                ? managed.Profile.HttpStatusPort
                : managed.Game.DefaultHttpStatusPort;

            if (statusPort > 0)
            {
                var snapshot = await _arcaneMpStatusClient.ProbeAsync("127.0.0.1", statusPort).ConfigureAwait(false);
                if (snapshot.IsReachable && snapshot.PlayerCount.HasValue)
                {
                    managed.State.PlayerCount = snapshot.PlayerCount.Value;
                    if (snapshot.MaxPlayers is > 0)
                        managed.State.MaxPlayers = snapshot.MaxPlayers.Value;
                    NotifyState(managed);
                    return;
                }
            }
        }

        if (string.Equals(managed.Game.Id, "minecraft", StringComparison.OrdinalIgnoreCase) &&
            managed.State.Status == ServerStatus.Online)
        {
            int trackedCount;
            lock (managed.ConsolePlayersLock)
                trackedCount = managed.ConsolePlayers.Count;

            managed.State.PlayerCount = trackedCount;
            NotifyState(managed);
        }
    }
}

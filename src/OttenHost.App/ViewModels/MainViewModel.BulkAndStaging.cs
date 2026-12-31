using System.Windows;
using CommunityToolkit.Mvvm.Input;
using OttenHost.Core.Models;
using OttenHost.Services;
using OttenHost.Services.SteamCmd;
using OttenHost.Services.Storage;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public sealed partial class MainViewModel
{
    [RelayCommand]
    public async Task StartAllServersAsync()
    {
        var candidates = Servers.Where(s => s.CanStart).ToList();
        if (candidates.Count == 0)
        {
            ShowToast("Alle Server laufen bereits.");
            return;
        }

        foreach (var card in candidates)
            await card.StartAsync();

        ShowToast($"{candidates.Count} Server gestartet.");
    }

    [RelayCommand]
    public async Task StopAllServersAsync()
    {
        if (!ProcessManager.HasAnyRunningServer())
        {
            ShowToast("Keine laufenden Server aktiv.");
            return;
        }

        await ProcessManager.StopAllRunningAsync();
        ShowToast("Alle laufenden Server wurden gestoppt.");
    }

    [RelayCommand]
    public async Task BackupTabServersAsync()
    {
        var targets = FilteredDashboardServers.ToList();
        if (targets.Count == 0)
        {
            ShowToast("Keine Server im aktuellen Tab zum Sichern vorhanden.");
            return;
        }

        var canProceed = await DiskSpacePreflightUi.ConfirmGroupedSpaceAsync(
            DiskSpacePreflight,
            async ct =>
            {
                var reqs = new List<(string TargetPath, long RequiredBytes, bool IsAdditive)>(targets.Count);
                foreach (var card in targets)
                {
                    var backupDir = BackupService.GetBackupDirectory(card.Profile);
                    var required = await DiskSpacePreflightUi.EstimateServerBackupBytesAsync(
                        DiskSpacePreflight, card.Profile, card.Game, ct).ConfigureAwait(false);
                    reqs.Add((backupDir, required, true));
                }
                return reqs;
            });

        if (!canProceed)
            return;

        var tabLabel = GetCurrentTabDisplayShortName();
        var tcs = new TaskCompletionSource();

        BackgroundTasks.StartJob($"Alle sichern: {tabLabel} ({targets.Count})", "Bulk-Backup", isCancellable: true, async (reporter, ct) =>
        {
            int succeeded = 0, failed = 0;
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var card = targets[i];
                    var basePct = i * 100.0 / targets.Count;
                    var slice = 100.0 / targets.Count;
                    var prefix = $"Backup {i + 1}/{targets.Count}: {card.Name}";
                    reporter.Report(basePct, prefix);

                    try
                    {
                        var prog = new Progress<double>(pct => reporter.Report(basePct + slice * (pct / 100.0), $"{prefix} ({pct:F0}%)"));
                        var entry = await BackupService.CreateBackupAsync(
                            card.Profile,
                            card.Game,
                            trigger: "Manuell",
                            note: "Bulk-Backup über Dashboard",
                            isServerRunning: card.IsRunningOrStarting,
                            progress: prog,
                            cancellationToken: ct).ConfigureAwait(false);

                        Scheduler.RecordManualBackup(card.Id, entry.CreatedAt);
                        succeeded++;
                        await _dispatcher.InvokeAsync(card.RefreshBackups);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failed++;
                        AppLog.Warn("BulkBackup", $"Backup für '{card.Name}' fehlgeschlagen: {ex.Message}");
                    }
                }

                await _dispatcher.InvokeAsync(() =>
                {
                    RefreshAllBackups();
                    ShowToast($"Bulk-Backup abgeschlossen: {succeeded} gesichert, {failed} Fehler.");
                });
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    RefreshAllBackups();
                    ShowToast($"Bulk-Backup abgebrochen ({succeeded} gesichert, {failed} Fehler).");
                });
            }
            finally
            {
                tcs.TrySetResult();
            }
        });

        await tcs.Task;
    }

    [RelayCommand]
    public async Task StartTabServersAsync()
    {
        var targets = FilteredDashboardServers.Where(s => s.CanStart).ToList();
        if (targets.Count == 0)
        {
            ShowToast("Alle Server in diesem Tab laufen bereits.");
            return;
        }

        RefreshPortConflicts();
        var targetIds = targets.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var activeConflicts = PortConflicts
            .Where(c => targetIds.Contains(c.ServerAId) || targetIds.Contains(c.ServerBId))
            .ToList();

        if (activeConflicts.Count > 0)
        {
            var conflictSummary = string.Join("\n", activeConflicts.Take(5).Select(c => $"• {c.Summary}"));
            var (confirmed, _) = ConfirmActionDialog.Show(
                Application.Current.MainWindow,
                title: "Port-Kollisionen erkannt",
                header: "Server trotz Port-Konflikt starten?",
                message: $"Für den aktuellen Tab liegen aktive Port-Konflikte vor:\n\n{conflictSummary}",
                confirmButtonText: "Trotzdem starten",
                isDanger: false,
                cancelButtonText: "Abbrechen",
                warningText: "Konflikte verhindern meist den parallelen Start auf denselben Ports.");

            if (!confirmed)
                return;
        }

        var tabLabel = GetCurrentTabDisplayShortName();
        var staggerSeconds = Math.Max(0, Settings.AutoStartStaggerSeconds);
        var tcs = new TaskCompletionSource();

        BackgroundTasks.StartJob($"Starte {tabLabel} ({targets.Count})", "Bulk-Start", isCancellable: true, async (reporter, ct) =>
        {
            int started = 0;
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var card = targets[i];
                    var pct = i * 100.0 / targets.Count;

                    if (i > 0 && staggerSeconds > 0)
                    {
                        for (int s = staggerSeconds; s > 0; s--)
                        {
                            ct.ThrowIfCancellationRequested();
                            reporter.Report(pct, $"Warte {s}s bis zum Start von {card.Name} ({i + 1}/{targets.Count})...");
                            await Task.Delay(1000, ct).ConfigureAwait(false);
                        }
                    }

                    reporter.Report((i + 0.5) * 100.0 / targets.Count, $"Starte {i + 1}/{targets.Count}: {card.Name}...");
                    await await _dispatcher.InvokeAsync(async () =>
                    {
                        if (card.CanStart)
                        {
                            await card.StartAsync();
                            started++;
                        }
                    }).Task.ConfigureAwait(false);
                }

                await _dispatcher.InvokeAsync(() => ShowToast($"{started} Server gestartet."));
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() => ShowToast($"Bulk-Start abgebrochen ({started} Server gestartet)."));
            }
            catch (Exception ex)
            {
                AppLog.Error("BulkStart", "Fehler beim gestaffelten Starten.", ex);
                await _dispatcher.InvokeAsync(() => ShowToast($"Fehler beim Bulk-Start: {ex.Message}"));
            }
            finally
            {
                tcs.TrySetResult();
            }
        });

        await tcs.Task;
    }

    [RelayCommand]
    public async Task StopTabServersAsync()
    {
        var targets = FilteredDashboardServers.Where(s => s.IsRunningOrStarting).ToList();
        if (targets.Count == 0)
        {
            ShowToast("Keine laufenden Server in diesem Tab.");
            return;
        }

        var tabLabel = GetCurrentTabDisplayShortName();
        var msg = string.Equals(SelectedDashboardGameTab, "ALL", StringComparison.OrdinalIgnoreCase)
            ? $"{targets.Count} laufende Server sauber stoppen?\n\nBetroffene Server: {string.Join(", ", targets.Select(t => t.Name))}"
            : $"{targets.Count} laufende {tabLabel}-Server sauber stoppen?\n\nBetroffene Server: {string.Join(", ", targets.Select(t => t.Name))}";

        var (confirmed, _) = ConfirmActionDialog.Show(
            Application.Current.MainWindow,
            title: "Server sauber stoppen",
            header: "Alle laufenden Server stoppen?",
            message: msg,
            confirmButtonText: "Alle stoppen",
            isDanger: true,
            cancelButtonText: "Abbrechen");

        if (!confirmed)
            return;

        var tcs = new TaskCompletionSource();
        BackgroundTasks.StartJob($"Stoppe {tabLabel} ({targets.Count})", "Bulk-Stop", isCancellable: true, async (reporter, ct) =>
        {
            int stopped = 0;
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var card = targets[i];
                    reporter.Report(i * 100.0 / targets.Count, $"Stoppe {i + 1}/{targets.Count}: {card.Name}...");
                    await ProcessManager.StopServerAsync(card.Profile, force: false, cancellationToken: ct).ConfigureAwait(false);
                    stopped++;
                }

                await _dispatcher.InvokeAsync(() => ShowToast($"{stopped} Server sauber gestoppt."));
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() => ShowToast($"Bulk-Stopp abgebrochen ({stopped} Server gestoppt)."));
            }
            catch (Exception ex)
            {
                AppLog.Error("BulkStop", "Fehler beim Bulk-Stopp.", ex);
                await _dispatcher.InvokeAsync(() => ShowToast($"Fehler beim Stoppen: {ex.Message}"));
            }
            finally
            {
                tcs.TrySetResult();
            }
        });

        await tcs.Task;
    }

    [RelayCommand]
    public async Task UpdateTabServersAsync()
    {
        if (!CanBulkUpdateCurrentTab)
            return;

        var steamCandidates = FilteredDashboardServers
            .Where(s => s.SupportsSteamCmd && s.Game.SteamAppId > 0)
            .ToList();

        if (steamCandidates.Count == 0)
        {
            ShowToast("Keine SteamCMD-Server in diesem Tab vorhanden.");
            return;
        }

        var enabledTargets = steamCandidates.Where(s => s.Profile.AllowSteamCmdUpdates).ToList();
        var skippedDisabled = steamCandidates.Where(s => !s.Profile.AllowSteamCmdUpdates).ToList();

        if (enabledTargets.Count == 0)
        {
            ShowToast($"0 aktualisiert, {skippedDisabled.Count} übersprungen (Update deaktiviert).");
            return;
        }

        var runningTargets = enabledTargets.Where(s => s.IsRunningOrStarting).ToList();
        var restartRunningAfterUpdate = false;
        var tabLabel = string.Equals(SelectedDashboardGameTab, "ALL", StringComparison.OrdinalIgnoreCase)
            ? "Steam-Server"
            : GetCurrentTabDisplayShortName();

        if (runningTargets.Count > 0)
        {
            var runningNames = string.Join(", ", runningTargets.Select(r => r.Name));
            var (confirmed, restartChecked) = ConfirmActionDialog.Show(
                Application.Current.MainWindow,
                title: "Bulk-Update bestätigen",
                header: $"{tabLabel}-Updates starten ({enabledTargets.Count} Server)",
                message: $"{runningTargets.Count} Ziel-Server laufen aktuell ({runningNames}) und werden vor dem jeweiligen Update sauber gestoppt.\n\nAlle {enabledTargets.Count} Update-Aufträge laufen nacheinander über SteamCMD.",
                confirmButtonText: "Updates starten",
                isDanger: false,
                cancelButtonText: "Abbrechen",
                warningText: skippedDisabled.Count > 0
                    ? $"{skippedDisabled.Count} Server mit deaktiviertem SteamCMD-Update werden übersprungen."
                    : null,
                checkBoxLabel: "Vorher laufende Server nach dem Update automatisch wieder starten",
                defaultCheckBoxValue: true);

            if (!confirmed)
                return;

            restartRunningAfterUpdate = restartChecked;
        }

        var canProceed = await DiskSpacePreflightUi.ConfirmGroupedSpaceAsync(
            DiskSpacePreflight,
            ct => Task.Run<IReadOnlyList<(string TargetPath, long RequiredBytes, bool IsAdditive)>>(() =>
            {
                var reqs = new List<(string TargetPath, long RequiredBytes, bool IsAdditive)>();
                var preflightGroups = enabledTargets
                    .GroupBy(c => (
                        GameId: c.Game.Id,
                        c.Game.SteamAppId,
                        Beta: c.Game.SupportsBetaBranch ? (c.Profile.SteamBetaBranch?.Trim() ?? string.Empty) : string.Empty))
                    .ToList();

                foreach (var group in preflightGroups)
                {
                    ct.ThrowIfCancellationRequested();
                    var groupCards = group.ToList();
                    if (groupCards.Count >= 2 && groupCards[0].SupportsSteamStaging)
                    {
                        var stagingDir = SteamStaging.GetStagingDirectory(group.Key.SteamAppId, group.Key.Beta);
                        var stagingExists = DiskSpacePreflightService.HasExistingDirectoryContent(stagingDir);
                        var stagingRequired = DiskSpacePreflightService.EstimateSteamCmdRequiredBytes(group.Key.GameId, stagingExists);
                        reqs.Add((Paths.SteamStagingDir, stagingRequired, !stagingExists));

                        foreach (var card in groupCards)
                        {
                            var installExists = DiskSpacePreflightService.HasExistingDirectoryContent(card.Profile.InstallDirectory);
                            var installRequired = DiskSpacePreflightService.EstimateSteamCmdRequiredBytes(card.Game.Id, installExists);
                            reqs.Add((card.Profile.InstallDirectory, installRequired, !installExists));
                        }
                    }
                    else
                    {
                        var singleCard = groupCards[0];
                        var installExists = DiskSpacePreflightService.HasExistingDirectoryContent(singleCard.Profile.InstallDirectory);
                        var installRequired = DiskSpacePreflightService.EstimateSteamCmdRequiredBytes(singleCard.Game.Id, installExists);
                        reqs.Add((singleCard.Profile.InstallDirectory, installRequired, !installExists));
                    }
                }

                return reqs;
            }, ct));

        if (!canProceed)
            return;

        var validate = DashboardBulkValidate;
        var tcs = new TaskCompletionSource();

        BackgroundTasks.StartJob($"Update {tabLabel} ({enabledTargets.Count})", "Bulk-Update", isCancellable: true, async (reporter, ct) =>
        {
            int updated = 0;
            int failed = 0;
            var toRestart = new List<ServerCardViewModel>();

            try
            {
                var groups = enabledTargets
                    .GroupBy(c => (
                        GameId: c.Game.Id,
                        c.Game.SteamAppId,
                        Beta: c.Game.SupportsBetaBranch ? (c.Profile.SteamBetaBranch?.Trim() ?? string.Empty) : string.Empty))
                    .ToList();

                var processedCount = 0;
                foreach (var group in groups)
                {
                    ct.ThrowIfCancellationRequested();
                    var groupCards = group.ToList();

                    if (groupCards.Count >= 2 && groupCards[0].SupportsSteamStaging)
                    {
                        // Multi-instance optimization: download once into central staging cache, then delta-sync locally.
                        var first = groupCards[0];
                        var basePct = processedCount * 100.0 / enabledTargets.Count;
                        var groupSlice = groupCards.Count * 100.0 / enabledTargets.Count;

                        foreach (var card in groupCards)
                        {
                            if (card.IsRunningOrStarting)
                            {
                                reporter.Report(basePct, $"Stoppe {card.Name} vor Staging-Update...");
                                await ProcessManager.StopServerAsync(card.Profile, force: false, cancellationToken: ct).ConfigureAwait(false);
                                if (restartRunningAfterUpdate)
                                    toRestart.Add(card);
                            }

                            if (card.Profile.BackupSchedule.BackupBeforeUpdate)
                            {
                                try
                                {
                                    reporter.Report(basePct + groupSlice * 0.05, $"Backup vor Update: {card.Name}...");
                                    await BackupService.CreateBackupAsync(
                                        card.Profile,
                                        card.Game,
                                        trigger: "Vor Update",
                                        note: "Automatisches Backup vor Staging-Update",
                                        isServerRunning: false,
                                        cancellationToken: ct).ConfigureAwait(false);
                                    await _dispatcher.InvokeAsync(card.RefreshBackups);
                                }
                                catch (Exception backupEx)
                                {
                                    ProcessManager.AppendSystemLog(card.Profile.Id, $"Backup vor Staging-Update übersprungen: {backupEx.Message}", LogSource.System, LogLevel.Warning);
                                }
                            }

                            await _dispatcher.InvokeAsync(() => ProcessManager.SetStatus(card.Profile.Id, ServerStatus.Updating));
                            card.BeginSteamCmdProgress(isInitialInstall: false, $"Staging-Download für {first.Game.ShortName} ({groupCards.Count} Server)...");
                        }

                        var stageProg = new DirectProgress<SteamCmdProgress>(p =>
                        {
                            var mapped = basePct + groupSlice * (0.08 + (p.Percent / 100.0) * 0.62);
                            reporter.Report(mapped, $"Staging {first.Game.ShortName} ({groupCards.Count}×): {p.Stage} – {p.Message}", isIndeterminate: p.IsIndeterminate);
                            foreach (var card in groupCards)
                                card.ReportSteamCmdProgress(p);
                        });

                        (bool Success, SteamStagingState? State) stageResult = (false, null);
                        try
                        {
                            stageResult = await SteamStaging.StageAppAsync(
                                first.Game,
                                group.Key.Beta,
                                validate,
                                stageProg,
                                line =>
                                {
                                    foreach (var card in groupCards)
                                        ProcessManager.AppendSystemLog(card.Profile.Id, line, LogSource.SteamCmd);
                                },
                                ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            AppLog.Error("StagingUpdate", $"Staging-Download für '{first.Game.DisplayName}' fehlgeschlagen.", ex);
                            foreach (var card in groupCards)
                                ProcessManager.AppendSystemLog(card.Profile.Id, $"Staging-Download Fehler: {ex.Message}", LogSource.System, LogLevel.Error);
                        }

                        if (!stageResult.Success)
                        {
                            foreach (var card in groupCards)
                            {
                                card.EndSteamCmdProgress();
                                await _dispatcher.InvokeAsync(() =>
                                {
                                    ProcessManager.SetStatus(card.Profile.Id, ServerStatus.Error, "SteamCMD-Staging-Update fehlgeschlagen");
                                    failed++;
                                });
                            }
                            processedCount += groupCards.Count;
                            continue;
                        }

                        var syncSlice = groupSlice * 0.28 / groupCards.Count;
                        var stagedDir = stageResult.State?.SourcePath ?? SteamStaging.GetStagingDirectory(group.Key.SteamAppId, group.Key.Beta);
                        var syncMode = Settings.SteamStagingSyncMode;

                        for (var sIdx = 0; sIdx < groupCards.Count; sIdx++)
                        {
                            ct.ThrowIfCancellationRequested();
                            var card = groupCards[sIdx];
                            var syncBase = basePct + groupSlice * 0.70 + syncSlice * sIdx;
                            var syncProg = new Progress<StagingSyncProgress>(sp =>
                            {
                                var mapped = syncBase + syncSlice * (sp.Percent / 100.0);
                                reporter.Report(mapped, $"Delta-Sync {sIdx + 1}/{groupCards.Count}: {card.Name} ({sp.ProcessedFiles}/{sp.TotalFiles})");
                                card.ReportSteamCmdProgress(new SteamCmdProgress(sp.Percent, "Delta-Sync", $"{sp.ProcessedFiles}/{sp.TotalFiles}: {sp.CurrentFile}"));
                            });

                            try
                            {
                                var summary = await SteamStaging.SyncToServerAsync(
                                    stagedDir,
                                    card.Profile,
                                    card.Game,
                                    syncMode,
                                    stageResult.State?.BuildId,
                                    syncProg,
                                    line => ProcessManager.AppendSystemLog(card.Profile.Id, line, LogSource.System),
                                    ct).ConfigureAwait(false);

                                card.EndSteamCmdProgress();
                                await _dispatcher.InvokeAsync(() =>
                                {
                                    SteamCmdStagingService.InvalidateUpdateFlags(
                                        [card.Profile],
                                        summary.BuildId,
                                        (id, build) => ProcessManager.ClearUpdateAvailable(id, build));
                                    card.UpdateAvailable = false;
                                    if (!string.IsNullOrWhiteSpace(summary.BuildId))
                                        card.LatestBuildId = summary.BuildId;
                                    ProcessManager.SetStatus(card.Profile.Id, ServerStatus.Offline);
                                    updated++;
                                    SaveProfiles();
                                });
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                card.EndSteamCmdProgress();
                                AppLog.Error("StagingSync", $"Delta-Sync für '{card.Name}' fehlgeschlagen.", ex);
                                ProcessManager.AppendSystemLog(card.Profile.Id, $"Delta-Sync Fehler: {ex.Message}", LogSource.System, LogLevel.Error);
                                await _dispatcher.InvokeAsync(() =>
                                {
                                    ProcessManager.SetStatus(card.Profile.Id, ServerStatus.Error, "Delta-Sync fehlgeschlagen");
                                    failed++;
                                });
                            }
                        }

                        processedCount += groupCards.Count;
                        continue;
                    }

                    // Single-server fallback: direct SteamCMD update
                    var singleCard = groupCards[0];
                    var singleBasePct = processedCount * 100.0 / enabledTargets.Count;
                    var singleSlice = 100.0 / enabledTargets.Count;
                    var prefix = $"Update {tabLabel}: {processedCount + 1}/{enabledTargets.Count} – {singleCard.Name}";

                    if (singleCard.IsRunningOrStarting)
                    {
                        reporter.Report(singleBasePct, $"{prefix} (stoppe Server...)");
                        await ProcessManager.StopServerAsync(singleCard.Profile, force: false, cancellationToken: ct).ConfigureAwait(false);
                        if (restartRunningAfterUpdate)
                            toRestart.Add(singleCard);
                    }

                    if (singleCard.Profile.BackupSchedule.BackupBeforeUpdate)
                    {
                        try
                        {
                            reporter.Report(singleBasePct + singleSlice * 0.08, $"{prefix} (Backup vor Update...)");
                            await BackupService.CreateBackupAsync(
                                singleCard.Profile,
                                singleCard.Game,
                                trigger: "Vor Update",
                                note: "Automatisches Backup vor Bulk-Update",
                                isServerRunning: false,
                                cancellationToken: ct).ConfigureAwait(false);

                            await _dispatcher.InvokeAsync(singleCard.RefreshBackups);
                        }
                        catch (Exception backupEx)
                        {
                            ProcessManager.AppendSystemLog(singleCard.Profile.Id, $"Backup vor Bulk-Update übersprungen: {backupEx.Message}", LogSource.System, LogLevel.Warning);
                        }
                    }

                    await _dispatcher.InvokeAsync(() => ProcessManager.SetStatus(singleCard.Profile.Id, ServerStatus.Updating));
                    singleCard.BeginSteamCmdProgress(isInitialInstall: false, $"{prefix} – Starte SteamCMD...");

                    var prog = new DirectProgress<SteamCmdProgress>(p =>
                    {
                        var mapped = singleBasePct + singleSlice * (0.15 + (p.Percent / 100.0) * 0.80);
                        reporter.Report(mapped, $"{prefix} – {p.Stage}: {p.Message}", isIndeterminate: enabledTargets.Count == 1 && p.IsIndeterminate);
                        singleCard.ReportSteamCmdProgress(p);
                    });

                    var ok = false;
                    try
                    {
                        ok = await SteamCmd.InstallOrUpdateServerAsync(
                            singleCard.Profile,
                            singleCard.Game,
                            validate,
                            prog,
                            line => ProcessManager.AppendSystemLog(singleCard.Profile.Id, line, LogSource.SteamCmd),
                            ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        AppLog.Error("BulkUpdate", $"Update für '{singleCard.Name}' fehlgeschlagen.", ex);
                        ProcessManager.AppendSystemLog(singleCard.Profile.Id, $"Bulk-Update Fehler: {ex.Message}", LogSource.System, LogLevel.Error);
                    }
                    finally
                    {
                        singleCard.EndSteamCmdProgress();
                    }

                    await _dispatcher.InvokeAsync(() =>
                    {
                        if (ok)
                        {
                            ProcessManager.ClearUpdateAvailable(singleCard.Profile.Id, singleCard.Profile.InstalledBuildId);
                            singleCard.UpdateAvailable = false;
                            ProcessManager.SetStatus(singleCard.Profile.Id, ServerStatus.Offline);
                            updated++;
                        }
                        else
                        {
                            ProcessManager.SetStatus(singleCard.Profile.Id, ServerStatus.Error, "SteamCMD-Update mit Fehlern beendet");
                            failed++;
                        }
                        SaveProfiles();
                    });

                    processedCount++;
                }

                if (restartRunningAfterUpdate && toRestart.Count > 0 && !ct.IsCancellationRequested)
                {
                    var staggerSeconds = Math.Max(0, Settings.AutoStartStaggerSeconds);
                    for (int r = 0; r < toRestart.Count; r++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var card = toRestart[r];
                        if (r > 0 && staggerSeconds > 0)
                            await Task.Delay(TimeSpan.FromSeconds(staggerSeconds), ct).ConfigureAwait(false);

                        reporter.Report(96, $"Starte {card.Name} nach Update neu ({r + 1}/{toRestart.Count})...");
                        await await _dispatcher.InvokeAsync(async () =>
                        {
                            if (card.CanStart)
                                await card.StartAsync();
                        }).Task.ConfigureAwait(false);
                    }
                }

                if (skippedDisabled.Count > 0)
                {
                    AppLog.Info("BulkUpdate", $"Übersprungen (Update deaktiviert): {string.Join(", ", skippedDisabled.Select(s => s.Name))}");
                }

                await _dispatcher.InvokeAsync(() =>
                {
                    RefreshAllBackups();
                    OnRefreshStagingCacheSize();
                    ShowToast($"{updated} aktualisiert, {skippedDisabled.Count} übersprungen (Update deaktiviert), {failed} Fehler");
                });
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    foreach (var card in enabledTargets.Where(c => c.Status == ServerStatus.Updating))
                        ProcessManager.SetStatus(card.Profile.Id, ServerStatus.Offline);

                    RefreshAllBackups();
                    OnRefreshStagingCacheSize();
                    ShowToast($"Bulk-Update abgebrochen ({updated} aktualisiert, {failed} Fehler).");
                });
            }
            finally
            {
                tcs.TrySetResult();
            }
        });

        await tcs.Task;
    }

    // Discord Bot Command Handler
    public Task<string> HandleStatusCommandAsync()
    {
        if (Servers.Count == 0)
            return Task.FromResult("Keine Server konfiguriert.");

        var lines = Servers.Select(s =>
            $"• **{s.Name}** ({s.GameShortName}): `{s.Status}` | Spieler: `{s.PlayerCountDisplay}` | RAM: `{s.MemoryDisplay}`");
        return Task.FromResult("**OttenHost Server-Status:**\n" + string.Join('\n', lines));
    }

    public async Task<string> HandleStartCommandAsync(string serverQuery)
    {
        var card = FindServerByQuery(serverQuery);
        if (card is null) return $"Server `{serverQuery}` nicht gefunden.";
        await _dispatcher.InvokeAsync(async () => await card.StartAsync());
        return $"Startbefehl für **{card.Name}** gesendet.";
    }

    public async Task<string> HandleStopCommandAsync(string serverQuery)
    {
        var card = FindServerByQuery(serverQuery);
        if (card is null) return $"Server `{serverQuery}` nicht gefunden.";
        await _dispatcher.InvokeAsync(async () => await card.StopAsync());
        return $"Stoppbefehl für **{card.Name}** gesendet.";
    }

    public async Task<string> HandleRestartCommandAsync(string serverQuery)
    {
        var card = FindServerByQuery(serverQuery);
        if (card is null) return $"Server `{serverQuery}` nicht gefunden.";
        await _dispatcher.InvokeAsync(async () => await card.RestartAsync());
        return $"Neustart für **{card.Name}** eingeleitet.";
    }

    public async Task<string> HandleUpdateCommandAsync(string serverQuery)
    {
        var card = FindServerByQuery(serverQuery);
        if (card is null) return $"Server `{serverQuery}` nicht gefunden.";
        if (!card.SupportsSteamCmd || card.Game.SteamAppId <= 0) return $"**{card.Name}** unterstützt keine SteamCMD-Updates.";
        if (card.IsRunningOrStarting) return $"**{card.Name}** läuft aktuell – bitte zuerst stoppen.";
        _ = _dispatcher.InvokeAsync(async () => await card.UpdateViaSteamCmdAsync());
        return $"SteamCMD-Update für **{card.Name}** gestartet.";
    }

    private ServerCardViewModel? FindServerByQuery(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        return Servers.FirstOrDefault(s => string.Equals(s.Name, query, StringComparison.OrdinalIgnoreCase))
               ?? Servers.FirstOrDefault(s => s.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
    }
}

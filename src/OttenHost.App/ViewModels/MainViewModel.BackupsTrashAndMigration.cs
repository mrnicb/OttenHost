using System.Windows;
using CommunityToolkit.Mvvm.Input;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services;
using OttenHost.Services.Archive;
using OttenHost.Services.Storage;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public sealed partial class MainViewModel
{
    public bool CanBackupFilteredServer =>
        !string.Equals(BackupFilterServerId, "ALL", StringComparison.OrdinalIgnoreCase) &&
        Servers.Any(s => string.Equals(s.Id, BackupFilterServerId, StringComparison.OrdinalIgnoreCase));

    partial void OnBackupFilterServerIdChanged(string value)
    {
        OnPropertyChanged(nameof(CanBackupFilteredServer));
        RefreshAllBackups();
    }

    [RelayCommand]
    public async Task CreateBackupForFilteredServerAsync()
    {
        var target = Servers.FirstOrDefault(s => string.Equals(s.Id, BackupFilterServerId, StringComparison.OrdinalIgnoreCase));
        if (target is null)
            return;

        await target.CreateBackupNowAsync();
        RefreshAllBackups();
    }

    public async Task RefreshAllBackupsAsync()
    {
        var cardsSnapshot = Servers.ToList();
        var profilesSnapshot = cardsSnapshot.Select(s => s.Profile).ToList();

        var results = await Task.Run(() =>
        {
            var perServer = new Dictionary<string, IReadOnlyList<BackupEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (var profile in profilesSnapshot)
                perServer[profile.Id] = BackupService.ListBackups(profile, profilesSnapshot);
            return perServer;
        }).ConfigureAwait(false);

        await _dispatcher.InvokeAsync(() =>
        {
            foreach (var card in cardsSnapshot)
            {
                if (results.TryGetValue(card.Id, out var list))
                    card.ApplyBackupsList(list);
            }

            RebuildAllBackupsFromCards();
        });
    }

    public void RefreshAllBackups()
    {
        foreach (var s in Servers)
            s.RefreshBackups();

        RebuildAllBackupsFromCards();
    }

    private void RebuildAllBackupsFromCards()
    {
        AllBackups.Clear();
        OnPropertyChanged(nameof(CanBackupFilteredServer));

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<GlobalBackupRow>();

        foreach (var s in Servers)
        {
            if (!string.Equals(BackupFilterServerId, "ALL", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(s.Id, BackupFilterServerId, StringComparison.OrdinalIgnoreCase))
                continue;

            foreach (var b in s.Backups)
            {
                if (!string.Equals(b.ServerId, s.Id, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!string.IsNullOrWhiteSpace(b.FullPath) && !seenPaths.Add(b.FullPath))
                    continue;

                rows.Add(new GlobalBackupRow { Server = s, Entry = b });
            }
        }

        foreach (var row in rows.OrderByDescending(r => r.Entry.CreatedAt))
            AllBackups.Add(row);
    }

    private void ReloadTrashEntries(bool calculateSizes)
    {
        _trashSizeCts?.Cancel();
        _trashSizeCts?.Dispose();
        _trashSizeCts = new CancellationTokenSource();
        var ct = _trashSizeCts.Token;

        TrashedServers.Clear();
        var entries = TrashService.GetAll();
        foreach (var entry in entries)
        {
            var game = Registry.GetById(entry.Profile.GameId);
            TrashedServers.Add(new TrashedServerItemViewModel(entry, game));
        }

        OnPropertyChanged(nameof(TrashCount));
        OnPropertyChanged(nameof(HasTrashedServers));
        OnPropertyChanged(nameof(TrashNavLabel));

        if (calculateSizes && TrashedServers.Count > 0)
        {
            var items = TrashedServers.ToList();
            _ = Task.Run(async () =>
            {
                foreach (var item in items)
                {
                    if (ct.IsCancellationRequested) break;
                    await item.LoadSizesAsync(TrashService, ct).ConfigureAwait(false);
                }
            }, ct);
        }
    }

    [RelayCommand]
    public void RestoreTrashedServer(TrashedServerItemViewModel? item)
    {
        if (item is null)
            return;

        var restored = TrashService.Restore(item.Id);
        if (restored is null)
        {
            ReloadTrashEntries(calculateSizes: true);
            return;
        }

        AddProfile(restored);
        ReloadTrashEntries(calculateSizes: true);

        var conflictHint = PortConflictsCount > 0
            ? $" Hinweis: Es bestehen {PortConflictsCount} Port-Konflikt(e)."
            : string.Empty;
        ShowToast($"\"{restored.Name}\" wurde wiederhergestellt.{conflictHint}");
    }

    [RelayCommand]
    public async Task DeleteTrashedServerPermanentlyAsync(TrashedServerItemViewModel? item)
    {
        if (item is null)
            return;

        if (item.IsCalculatingSize)
            await item.LoadSizesAsync(TrashService);

        var dlg = new PermanentDeleteDialog([item], TrashService);
        if (Application.Current.MainWindow is { IsLoaded: true } owner)
            dlg.Owner = owner;

        if (dlg.ShowDialog() != true)
            return;

        await ExecutePermanentTrashDeletionAsync([item], dlg.DeleteInstallFolders, dlg.DeleteBackupFolders);
    }

    [RelayCommand]
    public async Task EmptyTrashAsync()
    {
        if (TrashedServers.Count == 0)
            return;

        var items = TrashedServers.ToList();
        if (items.Any(i => i.IsCalculatingSize))
        {
            await Task.WhenAll(items.Where(i => i.IsCalculatingSize).Select(i => i.LoadSizesAsync(TrashService)));
        }

        var dlg = new PermanentDeleteDialog(items, TrashService);
        if (Application.Current.MainWindow is { IsLoaded: true } owner)
            dlg.Owner = owner;

        if (dlg.ShowDialog() != true)
            return;

        await ExecutePermanentTrashDeletionAsync(items, dlg.DeleteInstallFolders, dlg.DeleteBackupFolders);
    }

    private Task ExecutePermanentTrashDeletionAsync(
        IReadOnlyList<TrashedServerItemViewModel> items,
        bool deleteInstallFolders,
        bool deleteBackupFolders)
    {
        if (deleteInstallFolders)
        {
            foreach (var item in items)
            {
                if (!TrashService.IsPathSafeToDelete(item.InstallDirectory, out var reason))
                {
                    DarkMessageDialog.Show(
                        $"Löschen für \"{item.Name}\" aus Sicherheitsgründen blockiert:\n{reason}",
                        "Sicherheitsschutz – Papierkorb",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return Task.CompletedTask;
                }

                if (TrashService.HasRunningProcessFromPath(item.InstallDirectory, out var procDesc))
                {
                    DarkMessageDialog.Show(
                        $"Der Ordner von \"{item.Name}\" wird noch von einem laufenden Prozess verwendet:\n{procDesc}\n\nBitte beende diesen Prozess zuerst.",
                        "Ordner in Verwendung",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return Task.CompletedTask;
                }
            }
        }

        var tcs = new TaskCompletionSource();
        var jobTitle = items.Count == 1
            ? $"Endgültig löschen: {items[0].Name}"
            : $"Papierkorb leeren ({items.Count} Server)";

        BackgroundTasks.StartJob(jobTitle, "Papierkorb", isCancellable: true, async (reporter, ct) =>
        {
            var deletedCount = 0;
            var warnings = new List<string>();
            try
            {
                for (int i = 0; i < items.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = items[i];
                    var basePct = i * 100.0 / items.Count;
                    var slice = 100.0 / items.Count;

                    reporter.Report(basePct, $"Entferne {i + 1}/{items.Count}: {entry.Name}...");
                    var subProgress = new Progress<(double Percent, string Status)>(p =>
                    {
                        var mapped = basePct + (p.Percent / 100.0) * slice;
                        reporter.Report(mapped, $"{entry.Name}: {p.Status}");
                    });

                    var result = await TrashService.DeletePermanentlyAsync(
                        entry.Id,
                        deleteInstallFolders,
                        deleteBackupFolders,
                        subProgress,
                        ct,
                        activeProfiles: Servers.Select(s => s.Profile).ToList()).ConfigureAwait(false);

                    if (result.ProfileRemoved)
                        deletedCount++;

                    warnings.AddRange(result.Warnings);
                }

                await _dispatcher.InvokeAsync(() =>
                {
                    ReloadTrashEntries(calculateSizes: IsTrashActive);
                    if (warnings.Count > 0)
                    {
                        AppLog.Warn("Trash", $"Hinweise beim endgültigen Löschen:\n{string.Join(Environment.NewLine, warnings)}");
                        ShowToast($"{deletedCount} Eintrag/Einträge endgültig gelöscht ({warnings.Count} Hinweis(e) im App-Log).");
                    }
                    else
                    {
                        ShowToast(deletedCount == 1
                            ? $"\"{items[0].Name}\" endgültig gelöscht."
                            : $"{deletedCount} Server endgültig gelöscht.");
                    }
                });
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    ReloadTrashEntries(calculateSizes: IsTrashActive);
                    ShowToast("Löschvorgang abgebrochen.");
                });
            }
            catch (Exception ex)
            {
                AppLog.Error("Trash", "Endgültiges Löschen fehlgeschlagen.", ex);
                await _dispatcher.InvokeAsync(() =>
                {
                    ReloadTrashEntries(calculateSizes: IsTrashActive);
                    DarkMessageDialog.Show($"Löschen fehlgeschlagen:\n{ex.Message}", "Papierkorb", MessageBoxButton.OK, MessageBoxImage.Error);
                });
            }
            finally
            {
                tcs.TrySetResult();
            }
        });

        return tcs.Task;
    }

    [RelayCommand]
    public async Task ArchiveSelectedServerAsync()
    {
        var server = SelectedServer;
        if (server is null)
            return;

        if (server.IsArchiving || Archives.IsServerArchiving(server.Id))
        {
            ShowToast(Loc.Format("Archive_Err_AlreadyArchiving", server.Name));
            return;
        }

        if (server.IsRunningOrStarting)
        {
            DarkMessageDialog.Show(
                Loc.Get("Archive_MustBeOffline"),
                Loc.Get("Archive_DialogHeader"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var game = Registry.GetById(server.Profile.GameId);
        if (game is null)
            return;

        var dialog = new ArchiveServerDialog(
            server.Profile,
            game,
            Servers.Select(s => s.Profile).ToList(),
            TrashService.GetAll())
        {
            Owner = Application.Current.MainWindow
        };

        if (dialog.ShowDialog() != true)
            return;

        var canProceed = await DiskSpacePreflightUi.ConfirmArchiveSpaceAsync(
            DiskSpacePreflight,
            server.Profile,
            game,
            dialog.SelectedMode,
            ArchiveService.GetArchivesDirectory());

        if (!canProceed)
            return;

        Archives.StartBackgroundArchive(
            server,
            game,
            dialog.SelectedMode,
            dialog.SelectedFormat,
            dialog.SelectedCompression,
            dialog.Note);
    }

    internal void CompleteArchivedServerRemoval(ServerCardViewModel server, ArchiveResult result)
    {
        Servers.Remove(server);
        _serverIndex.TryRemove(server.Id, out _);
        _lastStateSnapshot.TryRemove(server.Id, out _);
        if (SelectedServer == server)
        {
            SelectedServer = null;
            CurrentSection = NavSection.Dashboard;
        }

        SaveProfiles();
        RefreshArtworkFallbacks();
        RebuildServerGroups();
        RebuildDashboardTabs();
        Clusters.Refresh();
        RefreshPortConflicts();
        RefreshDashboardStats();
        RefreshAllBackups();
        Archives.Refresh();

        if (result.Warnings.Count > 0)
            AppLog.Warn("Archive", string.Join(Environment.NewLine, result.Warnings));

        var savings = ServerArchiveService.FormatSavings(result.Manifest.OriginalSizeBytes, result.Manifest.ArchiveSizeBytes);
        ShowToast(Loc.Format("Archive_CompletedToast", server.Name, savings));
    }

    [RelayCommand]
    public Task DuplicateSelectedServerAsync()
        => SelectedServer is null ? Task.CompletedTask : DuplicateServerAsync(SelectedServer);

    [RelayCommand]
    public Task DuplicateServerAsync(ServerCardViewModel? source)
    {
        if (source is null)
            return Task.CompletedTask;

        var dlg = new DuplicateServerDialog(source.Profile, source.Game);
        if (Application.Current.MainWindow is { IsLoaded: true } owner)
            dlg.Owner = owner;

        if (dlg.ShowDialog() != true || dlg.ResultOptions is null)
            return Task.CompletedTask;

        var options = dlg.ResultOptions;
        var existingProfiles = Servers.Select(s => s.Profile).ToList();
        var tcs = new TaskCompletionSource();

        BackgroundTasks.StartJob($"Dupliziere: {source.Name}", "Duplizieren", isCancellable: true, async (reporter, ct) =>
        {
            try
            {
                var prog = new Progress<(double Percent, string Status)>(p => reporter.Report(p.Percent, p.Status));
                var cloned = await DuplicateService.DuplicateServerAsync(
                    source.Profile,
                    source.Game,
                    existingProfiles,
                    id => Registry.GetById(id),
                    options,
                    checkSystemLocalPorts: true,
                    progress: prog,
                    cancellationToken: ct).ConfigureAwait(false);

                await _dispatcher.InvokeAsync(() =>
                {
                    var newCard = AddProfile(cloned);
                    ShowToast($"\"{newCard.Name}\" erstellt (Ports: Game {cloned.GamePort}, Query {cloned.QueryPort}).");
                });
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() => ShowToast($"Duplizieren von \"{source.Name}\" abgebrochen."));
            }
            catch (Exception ex)
            {
                AppLog.Error("Duplicate", $"Duplizieren von '{source.Name}' fehlgeschlagen.", ex);
                await _dispatcher.InvokeAsync(() =>
                    DarkMessageDialog.Show($"Server konnte nicht dupliziert werden:\n{ex.Message}", "Server duplizieren", MessageBoxButton.OK, MessageBoxImage.Error));
            }
            finally
            {
                tcs.TrySetResult();
            }
        });

        return tcs.Task;
    }

    public void OpenMinecraftMigrationForServer(ServerCardViewModel targetServer)
    {
        var others = Servers
            .Where(s => string.Equals(s.Game.Id, "minecraft", StringComparison.OrdinalIgnoreCase) && !string.Equals(s.Id, targetServer.Id, StringComparison.Ordinal))
            .ToList();

        var dlg = new MinecraftMigrationDialog(targetServer, others, MinecraftMigration)
        {
            Owner = Application.Current.MainWindow
        };

        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.SelectedSourceDirectory))
            return;

        if (targetServer.IsRunningOrStarting || (dlg.SelectedSourceServer?.IsRunningOrStarting == true))
        {
            DarkMessageDialog.Show("Sowohl Quell- als auch Zielserver müssen vor der Migration gestoppt sein.", "Minecraft-Migration", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var sourceDir = dlg.SelectedSourceDirectory;
        var options = dlg.Options;
        var preBackupDir = BackupService.GetBackupDirectory(targetServer.Profile);

        BackgroundTasks.StartJob($"Migriere MC-Daten → {targetServer.Name}", "Migration", isCancellable: true, async (reporter, ct) =>
        {
            try
            {
                var prog = new Progress<(int Done, int Total, string CurrentItem)>(p =>
                {
                    var pct = p.Total > 0 ? p.Done * 100.0 / p.Total : 0;
                    reporter.Report(pct, $"{p.Done}/{p.Total}: {p.CurrentItem}");
                });

                var result = await MinecraftMigration.MigrateAsync(
                    sourceDir,
                    targetServer.Profile,
                    targetServer.Game,
                    options,
                    preBackupDir,
                    prog,
                    ct).ConfigureAwait(false);

                await _dispatcher.InvokeAsync(() =>
                {
                    var otherProfiles = Servers
                        .Where(s => !string.Equals(s.Id, targetServer.Id, StringComparison.OrdinalIgnoreCase))
                        .Select(s => s.Profile)
                        .ToList();
                    PortConflictService.EnsureRconAndConflictFreePorts(
                        targetServer.Profile,
                        otherProfiles,
                        targetServer.Game,
                        checkSystemLocalPorts: true,
                        resolveGame: id => Registry.GetById(id));
                    ProfileConfigSync.SyncProfileToConfigs(targetServer.Profile, targetServer.Game, createIfMissing: true);
                    SaveProfiles();
                    RefreshPortConflicts();
                    targetServer.RefreshFromSyncedProfile();
                    targetServer.ConfigEditor.LoadSelectedFile();
                    targetServer.RefreshBackups();
                    RefreshAllBackups();
                    ShowToast($"Migration abgeschlossen ({result.CopiedFilesCount} Dateien, {string.Join(", ", result.MigratedItems)}).");
                });
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() => ShowToast($"Migration nach \"{targetServer.Name}\" abgebrochen."));
            }
            catch (Exception ex)
            {
                AppLog.Error("MinecraftMigration", $"Migration nach '{targetServer.Name}' fehlgeschlagen.", ex);
                await _dispatcher.InvokeAsync(() => DarkMessageDialog.Show($"Migration fehlgeschlagen:\n{ex.Message}", "Minecraft-Migration", MessageBoxButton.OK, MessageBoxImage.Error));
            }
        });
    }
}

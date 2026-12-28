using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services;
using OttenHost.Services.Backup;
using OttenHost.Services.Blueprints;
using OttenHost.Services.Clusters;
using OttenHost.Services.Diagnostics;
using OttenHost.Services.Process;
using OttenHost.Services.SteamCmd;
using OttenHost.Services.Storage;
using OttenHost.Services.Tasks;
using OttenHost.Services.Validation;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public sealed partial class ClustersViewModel : ObservableObject
{
    private readonly AppPaths _paths;
    private readonly ClusterService _clusterService;
    private readonly BlueprintService _blueprintService;
    private readonly GameDefinitionRegistry _registry;
    private readonly ServerProcessManager _processManager;
    private readonly SteamCmdService _steamCmd;
    private readonly BackupService _backupService;
    private readonly BackgroundTaskService _backgroundTasks;
    private readonly PortConflictService _portConflicts;
    private readonly AppLogService _appLog;
    private readonly Dispatcher _dispatcher;
    private readonly Func<IReadOnlyList<ServerCardViewModel>> _getAllServers;
    private readonly Action _saveProfiles;
    private readonly Action<string> _showToast;
    private readonly DiskSpacePreflightService _diskSpacePreflight;

    public ObservableCollection<ClusterDefinition> Clusters { get; } = [];
    public ObservableCollection<ServerCardViewModel> ClusterMembers { get; } = [];
    public ObservableCollection<ServerCardViewModel> AvailableAsaServers { get; } = [];
    public ObservableCollection<ServerBlueprint> AvailableAsaBlueprints { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedCluster))]
    private ClusterDefinition? _selectedCluster;

    [ObservableProperty] private ServerCardViewModel? _selectedServerToAdd;
    [ObservableProperty] private ServerBlueprint? _selectedBlueprintToSync;
    [ObservableProperty] private string _editName = string.Empty;
    [ObservableProperty] private string _editClusterId = string.Empty;
    [ObservableProperty] private string _editClusterDirectory = string.Empty;
    [ObservableProperty] private int _editStartStaggerSeconds = 45;
    [ObservableProperty] private bool _validateClusterUpdate;
    [ObservableProperty] private string _syncModsInput = string.Empty;

    public bool HasSelectedCluster => SelectedCluster is not null;
    public bool HasNoClusters => Clusters.Count == 0;
    public bool HasAvailableServersToAdd => AvailableAsaServers.Count > 0;

    public ClustersViewModel(
        AppPaths paths,
        ClusterService clusterService,
        BlueprintService blueprintService,
        GameDefinitionRegistry registry,
        ServerProcessManager processManager,
        SteamCmdService steamCmd,
        BackupService backupService,
        BackgroundTaskService backgroundTasks,
        PortConflictService portConflicts,
        AppLogService appLog,
        Dispatcher dispatcher,
        Func<IReadOnlyList<ServerCardViewModel>> getAllServers,
        Action saveProfiles,
        Action<string> showToast,
        DiskSpacePreflightService? diskSpacePreflight = null)
    {
        _paths = paths;
        _clusterService = clusterService;
        _blueprintService = blueprintService;
        _registry = registry;
        _processManager = processManager;
        _steamCmd = steamCmd;
        _backupService = backupService;
        _backgroundTasks = backgroundTasks;
        _portConflicts = portConflicts;
        _appLog = appLog;
        _dispatcher = dispatcher;
        _getAllServers = getAllServers;
        _saveProfiles = saveProfiles;
        _showToast = showToast;
        _diskSpacePreflight = diskSpacePreflight ?? new DiskSpacePreflightService();
    }

    public void Refresh()
    {
        var previousId = SelectedCluster?.Id;
        Clusters.Clear();
        foreach (var cluster in _clusterService.GetAll())
            Clusters.Add(cluster);

        OnPropertyChanged(nameof(HasNoClusters));

        AvailableAsaBlueprints.Clear();
        foreach (var bp in _blueprintService.ListBlueprints("asa"))
            AvailableAsaBlueprints.Add(bp);
        if (SelectedBlueprintToSync is null && AvailableAsaBlueprints.Count > 0)
            SelectedBlueprintToSync = AvailableAsaBlueprints[0];

        var match = previousId is not null
            ? Clusters.FirstOrDefault(c => string.Equals(c.Id, previousId, StringComparison.OrdinalIgnoreCase))
            : null;
        SelectedCluster = match ?? Clusters.FirstOrDefault();
    }

    partial void OnSelectedClusterChanged(ClusterDefinition? value)
    {
        if (value is not null)
        {
            EditName = value.Name;
            EditClusterId = value.ClusterId;
            EditClusterDirectory = value.ClusterDirectory;
            EditStartStaggerSeconds = value.StartStaggerSeconds;
        }
        else
        {
            EditName = string.Empty;
            EditClusterId = string.Empty;
            EditClusterDirectory = string.Empty;
            EditStartStaggerSeconds = 45;
        }

        RebuildMemberLists();
    }

    private void RebuildMemberLists()
    {
        ClusterMembers.Clear();
        AvailableAsaServers.Clear();

        var allServers = _getAllServers();
        var asaServers = allServers
            .Where(s => string.Equals(s.Game.Id, "asa", StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (SelectedCluster is not null)
        {
            var activeProfiles = _clusterService.GetActiveClusterServers(
                SelectedCluster,
                allServers.Select(s => s.Profile));
            var activeIds = activeProfiles.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var s in asaServers)
            {
                if (activeIds.Contains(s.Id))
                    ClusterMembers.Add(s);
                else
                    AvailableAsaServers.Add(s);
            }

            if (string.IsNullOrWhiteSpace(SyncModsInput))
            {
                var firstWithMods = ClusterMembers.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.Profile.Mods));
                if (firstWithMods is not null)
                    SyncModsInput = firstWithMods.Profile.Mods;
            }
        }
        else
        {
            foreach (var s in asaServers)
                AvailableAsaServers.Add(s);
        }

        SelectedServerToAdd = AvailableAsaServers.FirstOrDefault();
        OnPropertyChanged(nameof(HasAvailableServersToAdd));
    }

    [RelayCommand]
    public void CreateNewCluster()
    {
        var idx = Clusters.Count + 1;
        var clusterId = $"OttenCluster{idx}";
        var defaultDir = Path.Combine(_paths.DefaultServersDir, "_Clusters", clusterId);

        var cluster = new ClusterDefinition
        {
            Name = $"ASA Cluster {idx}",
            ClusterId = clusterId,
            ClusterDirectory = defaultDir,
            GameId = "asa",
            StartStaggerSeconds = 45
        };

        _clusterService.SaveCluster(cluster);
        Refresh();
        SelectedCluster = Clusters.FirstOrDefault(c => c.Id == cluster.Id);
        _showToast($"Cluster \"{cluster.Name}\" erstellt.");
    }

    [RelayCommand]
    public void SaveCluster()
    {
        if (SelectedCluster is null)
            return;

        if (string.IsNullOrWhiteSpace(EditClusterId))
        {
            DarkMessageDialog.Show("Bitte gib eine gültige Cluster-ID ein.", "Cluster", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var runningMembers = ClusterMembers.Where(m => m.IsRunningOrStarting).ToList();
        if (runningMembers.Count > 0)
        {
            var (ok, _) = ConfirmActionDialog.Show(
                Application.Current.MainWindow,
                title: "Cluster-Synchronisierung",
                header: "Laufende Cluster-Server erkannt",
                message: $"{runningMembers.Count} Server in diesem Cluster laufen aktuell ({string.Join(", ", runningMembers.Select(r => r.Name))}).\n\nÄnderungen an Cluster-ID/Pfad greifen erst nach einem Neustart und laufende Server können Config-Dateien beim Herunterfahren überschreiben.",
                confirmButtonText: "Trotzdem speichern & syncen",
                isDanger: false,
                cancelButtonText: "Abbrechen");

            if (!ok)
                return;
        }

        SelectedCluster.Name = EditName.Trim();
        SelectedCluster.ClusterId = EditClusterId.Trim();
        SelectedCluster.ClusterDirectory = EditClusterDirectory.Trim();
        SelectedCluster.StartStaggerSeconds = Math.Clamp(EditStartStaggerSeconds, 0, 600);

        if (!string.IsNullOrWhiteSpace(SelectedCluster.ClusterDirectory))
        {
            try { Directory.CreateDirectory(SelectedCluster.ClusterDirectory); } catch { }
        }

        _clusterService.SaveCluster(SelectedCluster);
        var syncedCount = _clusterService.SyncClusterSettingsToMembers(
            SelectedCluster,
            _getAllServers().Select(s => s.Profile),
            id => _registry.GetById(id));

        foreach (var member in ClusterMembers)
            member.RefreshFromSyncedProfile();

        _saveProfiles();
        Refresh();
        _showToast($"Cluster \"{SelectedCluster.Name}\" gespeichert ({syncedCount} Server synchronisiert).");
    }

    [RelayCommand]
    public void DeleteCluster()
    {
        if (SelectedCluster is null)
            return;

        var (ok, _) = ConfirmActionDialog.Show(
            Application.Current.MainWindow,
            title: "Cluster löschen",
            header: $"Cluster \"{SelectedCluster.Name}\" entfernen?",
            message: "Es wird nur die Cluster-Verwaltungsgruppe entfernt. Deine Server-Profile und Savegames bleiben unverändert.",
            confirmButtonText: "Cluster löschen",
            isDanger: true,
            cancelButtonText: "Abbrechen");

        if (!ok)
            return;

        var name = SelectedCluster.Name;
        _clusterService.DeleteCluster(SelectedCluster.Id);
        Refresh();
        _showToast($"Cluster \"{name}\" entfernt.");
    }

    [RelayCommand]
    public void AssignSelectedServer()
    {
        if (SelectedCluster is null || SelectedServerToAdd is null)
            return;

        var server = SelectedServerToAdd;
        if (server.IsRunningOrStarting)
        {
            var (ok, _) = ConfirmActionDialog.Show(
                Application.Current.MainWindow,
                title: "Server zuordnen",
                header: $"\"{server.Name}\" läuft aktuell",
                message: $"Soll \"{server.Name}\" trotzdem dem Cluster \"{SelectedCluster.Name}\" zugeordnet und seine GameUserSettings.ini (.bak) aktualisiert werden?\n\nÄnderungen an Cluster-ID/-Ordner greifen erst nach Neustart.",
                confirmButtonText: "Trotzdem zuordnen",
                isDanger: false);

            if (!ok)
                return;
        }

        _clusterService.AssignServer(SelectedCluster, server.Profile, server.Game, syncConfigs: true);
        server.RefreshFromSyncedProfile();
        _saveProfiles();
        RebuildMemberLists();
        _showToast($"\"{server.Name}\" wurde zu \"{SelectedCluster.Name}\" hinzugefügt.");
    }

    [RelayCommand]
    public void UnassignServer(ServerCardViewModel? server)
    {
        if (SelectedCluster is null || server is null)
            return;

        if (server.IsRunningOrStarting)
        {
            var (ok, _) = ConfirmActionDialog.Show(
                Application.Current.MainWindow,
                title: "Server aus Cluster lösen",
                header: $"\"{server.Name}\" läuft aktuell",
                message: $"\"{server.Name}\" läuft noch. Trotzdem aus \"{SelectedCluster.Name}\" entfernen?",
                confirmButtonText: "Aus Cluster lösen",
                isDanger: false);

            if (!ok)
                return;
        }

        _clusterService.UnassignServer(SelectedCluster, server.Profile, server.Game, clearClusterFields: true, syncConfigs: true);
        server.RefreshFromSyncedProfile();
        _saveProfiles();
        RebuildMemberLists();
        _showToast($"\"{server.Name}\" aus Cluster entfernt.");
    }

    [RelayCommand]
    public void CopyModsFromMember(ServerCardViewModel? member)
    {
        if (member is null)
            return;

        SyncModsInput = member.Profile.Mods;
        _showToast($"Mod-Liste von \"{member.Name}\" übernommen.");
    }

    [RelayCommand]
    public async Task StartClusterAsync()
    {
        if (SelectedCluster is null)
            return;

        var targets = ClusterMembers.Where(s => s.CanStart).ToList();
        if (targets.Count == 0)
        {
            _showToast("Alle Server in diesem Cluster laufen bereits (oder Cluster ist leer).");
            return;
        }

        var conflicts = _portConflicts.DetectConflicts(_getAllServers().Select(s => s.Profile), id => _registry.GetById(id));
        var targetIds = targets.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var relevantConflicts = conflicts.Where(c => targetIds.Contains(c.ServerAId) || targetIds.Contains(c.ServerBId)).ToList();
        if (relevantConflicts.Count > 0)
        {
            var summary = string.Join("\n", relevantConflicts.Take(5).Select(c => $"• {c.Summary}"));
            var (ok, _) = ConfirmActionDialog.Show(
                Application.Current.MainWindow,
                title: "Port-Konflikte im Cluster",
                header: "Cluster trotz Port-Kollisionen starten?",
                message: $"Es bestehen Port-Konflikte bei Cluster-Servern:\n\n{summary}",
                confirmButtonText: "Trotzdem starten",
                isDanger: false);

            if (!ok)
                return;
        }

        var clusterName = SelectedCluster.Name;
        var stagger = Math.Max(0, EditStartStaggerSeconds);
        var tcs = new TaskCompletionSource();

        _backgroundTasks.StartJob($"Cluster starten: {clusterName} ({targets.Count})", "Cluster", isCancellable: true, async (reporter, ct) =>
        {
            int started = 0;
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var card = targets[i];
                    var pct = i * 100.0 / targets.Count;

                    if (i > 0 && stagger > 0)
                    {
                        for (int sec = stagger; sec > 0; sec--)
                        {
                            ct.ThrowIfCancellationRequested();
                            reporter.Report(pct, $"Cluster {clusterName}: Warte {sec}s vor {card.Name} ({i + 1}/{targets.Count})...");
                            await Task.Delay(1000, ct).ConfigureAwait(false);
                        }
                    }

                    reporter.Report((i + 0.5) * 100.0 / targets.Count, $"Cluster {clusterName}: Starte {i + 1}/{targets.Count} – {card.Name}");
                    await await _dispatcher.InvokeAsync(async () =>
                    {
                        if (card.CanStart)
                        {
                            await card.StartAsync();
                            started++;
                        }
                    }).Task.ConfigureAwait(false);
                }

                await _dispatcher.InvokeAsync(() => _showToast($"Cluster \"{clusterName}\": {started} Server gestartet."));
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() => _showToast($"Cluster-Start abgebrochen ({started} gestartet)."));
            }
            finally
            {
                tcs.TrySetResult();
            }
        });

        await tcs.Task;
    }

    [RelayCommand]
    public async Task StopClusterAsync()
    {
        if (SelectedCluster is null)
            return;

        var targets = ClusterMembers.Where(s => s.IsRunningOrStarting).ToList();
        if (targets.Count == 0)
        {
            _showToast("Keine laufenden Server in diesem Cluster.");
            return;
        }

        var (ok, _) = ConfirmActionDialog.Show(
            Application.Current.MainWindow,
            title: "Cluster sauber stoppen",
            header: $"Cluster \"{SelectedCluster.Name}\" stoppen?",
            message: $"{targets.Count} laufende Server werden sauber gestoppt:\n{string.Join(", ", targets.Select(t => t.Name))}",
            confirmButtonText: "Cluster stoppen",
            isDanger: true);

        if (!ok)
            return;

        var clusterName = SelectedCluster.Name;
        var tcs = new TaskCompletionSource();
        _backgroundTasks.StartJob($"Cluster stoppen: {clusterName} ({targets.Count})", "Cluster", isCancellable: true, async (reporter, ct) =>
        {
            int stopped = 0;
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var card = targets[i];
                    reporter.Report(i * 100.0 / targets.Count, $"Stoppe {i + 1}/{targets.Count}: {card.Name}...");
                    await _processManager.StopServerAsync(card.Profile, force: false, cancellationToken: ct).ConfigureAwait(false);
                    stopped++;
                }

                await _dispatcher.InvokeAsync(() => _showToast($"Cluster \"{clusterName}\": {stopped} Server sauber gestoppt."));
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() => _showToast($"Cluster-Stopp abgebrochen ({stopped} gestoppt)."));
            }
            finally
            {
                tcs.TrySetResult();
            }
        });

        await tcs.Task;
    }

    [RelayCommand]
    public async Task UpdateClusterAsync()
    {
        if (SelectedCluster is null)
            return;

        var candidates = ClusterMembers.Where(s => s.IsSteamCmdGame && s.Game.SteamAppId > 0).ToList();
        var enabledTargets = candidates.Where(s => s.Profile.AllowSteamCmdUpdates).ToList();
        var skipped = candidates.Where(s => !s.Profile.AllowSteamCmdUpdates).ToList();

        if (enabledTargets.Count == 0)
        {
            _showToast($"Cluster-Update übersprungen: {skipped.Count} Server haben Updates deaktiviert.");
            return;
        }

        var running = enabledTargets.Where(s => s.IsRunningOrStarting).ToList();
        var restartRunning = false;

        if (running.Count > 0)
        {
            var (ok, restartChecked) = ConfirmActionDialog.Show(
                Application.Current.MainWindow,
                title: "Cluster-Update bestätigen",
                header: $"Cluster \"{SelectedCluster.Name}\" aktualisieren",
                message: $"{running.Count} Cluster-Server laufen aktuell ({string.Join(", ", running.Select(r => r.Name))}) und werden vor dem Update gestoppt.",
                confirmButtonText: "Cluster updaten",
                isDanger: false,
                checkBoxLabel: "Vorher laufende Cluster-Server nach dem Update gestaffelt wieder starten",
                defaultCheckBoxValue: true);

            if (!ok)
                return;

            restartRunning = restartChecked;
        }

        var canProceed = await DiskSpacePreflightUi.ConfirmGroupedSpaceAsync(
            _diskSpacePreflight,
            ct => Task.Run<IReadOnlyList<(string TargetPath, long RequiredBytes, bool IsAdditive)>>(() =>
            {
                var reqs = new List<(string TargetPath, long RequiredBytes, bool IsAdditive)>(enabledTargets.Count);
                foreach (var card in enabledTargets)
                {
                    ct.ThrowIfCancellationRequested();
                    var installExists = DiskSpacePreflightService.HasExistingDirectoryContent(card.Profile.InstallDirectory);
                    var installRequired = DiskSpacePreflightService.EstimateSteamCmdRequiredBytes(card.Game.Id, installExists);
                    reqs.Add((card.Profile.InstallDirectory, installRequired, !installExists));
                }
                return reqs;
            }, ct));

        if (!canProceed)
            return;

        var clusterName = SelectedCluster.Name;
        var stagger = Math.Max(0, EditStartStaggerSeconds);
        var validate = ValidateClusterUpdate;
        var tcs = new TaskCompletionSource();

        _backgroundTasks.StartJob($"Cluster-Update: {clusterName} ({enabledTargets.Count})", "Cluster", isCancellable: true, async (reporter, ct) =>
        {
            int updated = 0, failed = 0;
            var toRestart = new List<ServerCardViewModel>();

            try
            {
                for (int i = 0; i < enabledTargets.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var card = enabledTargets[i];
                    var basePct = i * 100.0 / enabledTargets.Count;
                    var slice = 100.0 / enabledTargets.Count;
                    var prefix = $"Cluster {clusterName} ({i + 1}/{enabledTargets.Count}): {card.Name}";

                    if (card.IsRunningOrStarting)
                    {
                        reporter.Report(basePct, $"{prefix} – stoppe Server...");
                        await _processManager.StopServerAsync(card.Profile, force: false, cancellationToken: ct).ConfigureAwait(false);
                        if (restartRunning)
                            toRestart.Add(card);
                    }

                    if (card.Profile.BackupSchedule.BackupBeforeUpdate)
                    {
                        try
                        {
                            reporter.Report(basePct + slice * 0.08, $"{prefix} – Backup vor Update...");
                            await _backupService.CreateBackupAsync(card.Profile, card.Game, "Vor Update", "Backup vor Cluster-Update", false, cancellationToken: ct).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            _appLog.Warn("Cluster", $"Backup vor Update für '{card.Name}' fehlgeschlagen: {ex.Message}");
                        }
                    }

                    await _dispatcher.InvokeAsync(() => _processManager.SetStatus(card.Profile.Id, ServerStatus.Updating));
                    card.BeginSteamCmdProgress(isInitialInstall: false, $"{prefix} – Starte SteamCMD...");

                    var prog = new DirectProgress<SteamCmdProgress>(p =>
                    {
                        reporter.Report(basePct + slice * (0.15 + (p.Percent / 100.0) * 0.80), $"{prefix} – {p.Stage}: {p.Message}", isIndeterminate: enabledTargets.Count == 1 && p.IsIndeterminate);
                        card.ReportSteamCmdProgress(p);
                    });

                    bool ok;
                    try
                    {
                        ok = await _steamCmd.InstallOrUpdateServerAsync(
                            card.Profile,
                            card.Game,
                            validate,
                            prog,
                            line => _processManager.AppendSystemLog(card.Profile.Id, line, LogSource.SteamCmd),
                            ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        card.EndSteamCmdProgress();
                    }

                    await _dispatcher.InvokeAsync(() =>
                    {
                        if (ok)
                        {
                            card.UpdateAvailable = false;
                            _processManager.SetStatus(card.Profile.Id, ServerStatus.Offline);
                            updated++;
                        }
                        else
                        {
                            _processManager.SetStatus(card.Profile.Id, ServerStatus.Error, "Cluster-Update fehlgeschlagen");
                            failed++;
                        }
                        _saveProfiles();
                    });
                }

                if (restartRunning && toRestart.Count > 0 && !ct.IsCancellationRequested)
                {
                    for (int r = 0; r < toRestart.Count; r++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (r > 0 && stagger > 0)
                            await Task.Delay(TimeSpan.FromSeconds(stagger), ct).ConfigureAwait(false);

                        var card = toRestart[r];
                        reporter.Report(96, $"Cluster-Neustart: {card.Name} ({r + 1}/{toRestart.Count})");
                        await await _dispatcher.InvokeAsync(async () =>
                        {
                            if (card.CanStart)
                                await card.StartAsync();
                        }).Task.ConfigureAwait(false);
                    }
                }

                await _dispatcher.InvokeAsync(() =>
                    _showToast($"Cluster \"{clusterName}\": {updated} aktualisiert, {skipped.Count} übersprungen, {failed} Fehler."));
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    foreach (var c in enabledTargets.Where(x => x.Status == ServerStatus.Updating))
                        _processManager.SetStatus(c.Profile.Id, ServerStatus.Offline);

                    _showToast($"Cluster-Update abgebrochen ({updated} aktualisiert).");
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
    public void SyncModsToCluster()
    {
        if (SelectedCluster is null || ClusterMembers.Count == 0)
            return;

        var diffs = _clusterService.PreviewModSync(
            SelectedCluster,
            SyncModsInput,
            _getAllServers().Select(s => s.Profile));

        var previewText = diffs.Count == 0
            ? "Alle Server im Cluster haben bereits exakt diese Mod-Liste (Configs werden dennoch mit .bak abgeglichen)."
            : string.Join("\n", diffs.Select(d => $"• {d.ServerName}: {d.OldValue} → {d.NewValue}"));

        var (ok, _) = ConfirmActionDialog.Show(
            Application.Current.MainWindow,
            title: "Mods auf Cluster ausrollen",
            header: $"Mod-Liste auf \"{SelectedCluster.Name}\" anwenden?",
            message: $"Folgende Änderungen werden mit automatischer .bak-Sicherung auf {ClusterMembers.Count} Server angewendet:\n\n{previewText}",
            confirmButtonText: "Mods ausrollen (.bak)",
            isDanger: false,
            warningText: ClusterMembers.Any(m => m.IsRunningOrStarting)
                ? "Hinweis: Laufende Server übernehmen geänderte Mods erst nach einem Neustart."
                : null);

        if (!ok)
            return;

        var count = _clusterService.ApplyModSync(
            SelectedCluster,
            SyncModsInput,
            _getAllServers().Select(s => s.Profile),
            id => _registry.GetById(id));

        foreach (var member in ClusterMembers)
            member.RefreshFromSyncedProfile();

        _saveProfiles();
        _showToast($"Mod-Liste auf {count} Cluster-Server ausgerollt (.bak erstellt).");
    }

    [RelayCommand]
    public void SyncBlueprintToCluster()
    {
        if (SelectedCluster is null || SelectedBlueprintToSync is null || ClusterMembers.Count == 0)
            return;

        var bp = SelectedBlueprintToSync;
        var diffs = _clusterService.PreviewBlueprintSync(
            SelectedCluster,
            bp,
            _getAllServers().Select(s => s.Profile),
            id => _registry.GetById(id));

        var preview = diffs.Count == 0
            ? "Keine abweichenden Profil-/Config-Werte erkannt."
            : string.Join("\n", diffs.Take(12).Select(d => $"• [{d.ServerName}] {d.Scope}/{d.Key}: {d.OldValue} → {d.NewValue}"))
              + (diffs.Count > 12 ? $"\n... und {diffs.Count - 12} weitere Änderungen." : string.Empty);

        var (ok, _) = ConfirmActionDialog.Show(
            Application.Current.MainWindow,
            title: "Blueprint auf Cluster anwenden",
            header: $"Blueprint \"{bp.Name}\" ausrollen?",
            message: $"Der Blueprint wird auf alle {ClusterMembers.Count} aktiven Server im Cluster \"{SelectedCluster.Name}\" angewendet (jeweils mit .bak):\n\n{preview}",
            confirmButtonText: "Auf Cluster anwenden (.bak)",
            isDanger: false,
            warningText: ClusterMembers.Any(m => m.IsRunningOrStarting)
                ? "Hinweis: Laufende Server übernehmen geänderte Einstellungen erst nach einem Neustart."
                : null);

        if (!ok)
            return;

        var count = _clusterService.ApplyBlueprintSync(
            SelectedCluster,
            bp,
            _getAllServers().Select(s => s.Profile),
            id => _registry.GetById(id));

        foreach (var member in ClusterMembers)
            member.RefreshFromSyncedProfile();

        _saveProfiles();
        _showToast($"Blueprint \"{bp.Name}\" auf {count} Cluster-Server angewendet.");
    }
}

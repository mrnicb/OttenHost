using System.Windows;
using CommunityToolkit.Mvvm.Input;
using OttenHost.Core.Models;
using OttenHost.Core.Search;
using OttenHost.GameDefinitions;
using OttenHost.Localization;
using OttenHost.Services.Artwork;
using OttenHost.Services.Validation;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public sealed partial class MainViewModel
{
    private void LoadSavedProfiles()
    {
        var saved = DataStore.LoadProfiles(out _recoveredProfilesFromBackup);
        if (_recoveredProfilesFromBackup)
            AppLog.Warn("Storage", "profiles.json war beschädigt und wurde aus einer automatischen .bak-Sicherung wiederhergestellt.");

        _serverIndex.Clear();
        _lastStateSnapshot.Clear();
        foreach (var p in saved)
        {
            var card = CreateServerCard(p, skipInitialBackupLoad: true);
            Servers.Add(card);
            _serverIndex[card.Id] = card;
        }

        RefreshArtworkFallbacks();
        RebuildServerGroups();
        RebuildDashboardTabs();
        RefreshPortConflicts();
        RefreshDashboardStats();
    }

    public ServerCardViewModel AddProfile(ServerProfile profile)
    {
        var card = CreateServerCard(profile);
        Servers.Add(card);
        _serverIndex[card.Id] = card;
        SaveProfiles();
        RefreshArtworkFallbacks();
        RebuildServerGroups();
        RebuildDashboardTabs();
        Clusters.Refresh();
        RefreshPortConflicts();
        RefreshDashboardStats();
        RefreshAllBackups();
        return card;
    }

    private ServerCardViewModel CreateServerCard(ServerProfile profile, bool skipInitialBackupLoad = false)
    {
        var game = Registry.GetById(profile.GameId) ?? new ArkAscendedGameDefinition();
        ServerCardViewModel? cardRef = null;
        var configEditor = new ConfigEditorViewModel(
            profile,
            game,
            ConfigService,
            syncService: ProfileConfigSync,
            isServerRunning: () => cardRef?.IsRunningOrStarting == true,
            stopServer: () => cardRef is not null ? cardRef.StopAsync() : Task.CompletedTask,
            startServer: () => cardRef is not null ? cardRef.StartAsync() : Task.CompletedTask,
            restartServer: () => cardRef is not null ? cardRef.RestartAsync() : Task.CompletedTask,
            onProfileSynced: () => cardRef?.RefreshFromSyncedProfile(),
            onSaveAsBlueprintRequested: () => { if (cardRef is not null) OpenSaveAsBlueprintForServer(cardRef); });

        cardRef = new ServerCardViewModel(
            profile,
            game,
            _dispatcher,
            ProcessManager,
            BackupService,
            RemoteAdmin,
            SteamCmd,
            BackgroundTasks,
            ProfileConfigSync,
            configEditor,
            PortConflictService,
            () => Servers.Select(s => s.Profile).ToList(),
            id => Registry.GetById(id),
            SaveProfiles,
            ShowToast,
            RefreshPortConflicts,
            OpenSaveAsBlueprintForServer,
            FirewallService,
            JavaRuntime,
            OpenMinecraftMigrationForServer,
            ModManager,
            TelemetryHistory,
            PlayerAdmin,
            () => Settings,
            skipInitialBackupLoad: skipInitialBackupLoad,
            onPinChanged: () =>
            {
                ApplyDashboardTabFilter();
                RebuildServerGroups();
            },
            openMinecraftLoaderInstall: OpenMinecraftLoaderInstallForServer,
            minecraftAccessList: MinecraftAccessList,
            getBackupStatus: p => Scheduler.GetBackupStatus(p),
            recordManualBackup: (id, createdAt) => Scheduler.RecordManualBackup(id, createdAt),
            diskSpacePreflight: DiskSpacePreflight);

        return cardRef;
    }

    public void OpenSaveAsBlueprintForServer(ServerCardViewModel server)
    {
        var dlg = new SaveBlueprintDialog(server.Profile, server.Game.SupportsMods)
        {
            Owner = Application.Current.MainWindow
        };
        if (dlg.ShowDialog() != true || dlg.CaptureOptions is null)
            return;

        var bp = BlueprintService.CreateBlueprintFromServer(server.Profile, server.Game, dlg.CaptureOptions);
        BlueprintService.SaveBlueprint(bp);
        Blueprints.Refresh();
        ShowToast($"Blueprint \"{bp.Name}\" gespeichert.");
    }

    public void OpenMinecraftLoaderInstallForServer(ServerCardViewModel targetServer)
    {
        if (targetServer.IsRunningOrStarting)
        {
            DarkMessageDialog.Show(
                Loc.Get("Mc_LoaderRunningWarning"),
                Loc.Get("Mc_LoaderDialog_Header"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var dlg = new MinecraftLoaderInstallDialog(
            targetServer.Profile,
            targetServer.Game,
            MinecraftLoaderInstaller,
            BackupService,
            isServerRunning: () => targetServer.IsRunningOrStarting,
            onInstalled: result =>
            {
                targetServer.Profile.MinecraftLoader = result.Loader.ToString();
                targetServer.Profile.MinecraftVersion = result.MinecraftVersion;
                targetServer.PersistProfileOnly();
                targetServer.NotifyMinecraftInfoChanged();
                targetServer.ConfigEditor.LoadSelectedFile();
                targetServer.RefreshBackups();
                RefreshAllBackups();
                ShowToast(Loc.Format("Mc_LoaderCompleteToast", result.Loader, result.MinecraftVersion, result.RecommendedJavaMajor));
            })
        {
            Owner = Application.Current.MainWindow
        };

        dlg.ShowDialog();
    }

    [RelayCommand]
    public async Task DeleteSelectedServerAsync()
    {
        if (SelectedServer is null) return;
        await DeleteServerAsync(SelectedServer);
    }

    public async Task DeleteServerAsync(ServerCardViewModel server)
    {
        if (server.IsArchiving || Archives.IsServerArchiving(server.Id))
        {
            ShowToast(Loc.Format("Archive_Err_AlreadyArchiving", server.Name));
            return;
        }

        var owner = Application.Current.MainWindow;
        if (server.IsRunningOrStarting)
        {
            var (stopAndTrash, _) = ConfirmActionDialog.Show(
                owner,
                title: "Server in den Papierkorb verschieben",
                header: $"\"{server.Name}\" läuft aktuell",
                message: $"Der Server \"{server.Name}\" ist noch aktiv. Soll er jetzt sauber gestoppt und anschließend in den Papierkorb verschoben werden?\n\nEs werden dabei noch keine Dateien auf der Festplatte gelöscht.",
                confirmButtonText: "Stoppen & in Papierkorb",
                isDanger: false,
                cancelButtonText: "Abbrechen");

            if (!stopAndTrash)
                return;

            await server.StopAsync();
            if (server.IsRunningOrStarting)
            {
                ShowToast($"\"{server.Name}\" konnte nicht sauber gestoppt werden – Verschieben abgebrochen.");
                return;
            }
        }
        else
        {
            var otherActive = Servers.Select(s => s.Profile).ToList();
            var sharedDir = !ServerPathGuard.CanDeleteInstallDirectory(
                server.Profile.InstallDirectory,
                server.Profile.Id,
                otherActive,
                trashedEntries: null,
                out var conflictName);

            var msg = sharedDir
                ? Loc.Format("Trash_MoveSharedPathMessage", conflictName ?? string.Empty)
                : Loc.Get("Trash_MoveMessage");

            var (confirmed, _) = ConfirmActionDialog.Show(
                owner,
                title: Loc.Get("Trash_MoveTitle"),
                header: Loc.Format("Trash_MoveHeader", server.Name),
                message: msg,
                confirmButtonText: Loc.Get("Trash_MoveConfirm"),
                isDanger: false,
                cancelButtonText: Loc.Get("Common_Cancel"));

            if (!confirmed)
                return;
        }

        var backupDir = BackupService.GetBackupDirectory(server.Profile);
        TrashService.MoveToTrash(server.Profile, Settings, backupDir);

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
        ReloadTrashEntries(calculateSizes: IsTrashActive);
        ShowToast($"\"{server.Name}\" wurde in den Papierkorb verschoben.");
    }

    public void SaveProfiles()
    {
        DataStore.SaveProfiles(Servers.Select(s => s.Profile));
    }

    public void RefreshPortConflicts()
    {
        var conflicts = PortConflictService.DetectConflicts(
            Servers.Select(s => s.Profile),
            id => Registry.GetById(id));
        PortConflicts.Clear();
        foreach (var c in conflicts)
            PortConflicts.Add(c);

        foreach (var s in Servers)
        {
            var serverConflicts = conflicts
                .Where(c => c.ServerAId == s.Id || c.ServerBId == s.Id)
                .Select(c => c.Summary)
                .Distinct()
                .ToList();

            s.PortConflictMessages.Clear();
            foreach (var msg in serverConflicts)
                s.PortConflictMessages.Add(msg);

            s.HasPortConflict = serverConflicts.Count > 0;
            s.PortConflictSummary = string.Join(Environment.NewLine, serverConflicts);
        }

        PortConflictsCount = conflicts.Count;
    }

    [RelayCommand]
    public async Task ResolveAllPortConflictsAsync()
    {
        var profiles = Servers.Select(s => s.Profile).ToList();
        var plan = PortConflictService.PlanConflictFreePortsForAll(
            profiles,
            id => Registry.GetById(id),
            checkSystemLocalPorts: true);

        if (plan.Count == 0)
        {
            RefreshPortConflicts();
            ShowToast("Keine automatisch lösbaren Port-Konflikte gefunden.");
            return;
        }

        var previewLines = string.Join(Environment.NewLine, plan.Select(item =>
            $"• \"{item.Profile.Name}\": {item.Suggested.FormatChangeSummary(item.Profile)}"));

        var runningCards = plan
            .Select(item => Servers.FirstOrDefault(s => s.Id == item.Profile.Id))
            .Where(c => c is not null && c.IsRunningOrStarting)
            .Cast<ServerCardViewModel>()
            .ToList();

        bool stopAndRestartRunning = false;
        if (runningCards.Count > 0)
        {
            var runningNames = string.Join(", ", runningCards.Select(c => c.Name));
            var choice = DarkMessageDialog.Show(
                $"Folgende Ports werden angepasst (der erste Server behält seine Ports):\n\n{previewLines}\n\n" +
                $"Betroffene Server laufen aktuell: {runningNames}\n\n" +
                "Ja = Laufende Server stoppen, Ports & Configs (.bak) anpassen und neu starten (empfohlen)\n" +
                "Nein = Nur Ports & Configs speichern (Neustart erforderlich)\n" +
                "Abbrechen = Nichts ändern",
                "Alle Port-Konflikte lösen",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            if (choice == MessageBoxResult.Cancel)
                return;

            stopAndRestartRunning = choice == MessageBoxResult.Yes;
        }
        else
        {
            var confirm = DarkMessageDialog.Show(
                $"Folgende Ports werden angepasst (der erste Server behält seine Ports) und synchron in die Config-Dateien (.bak) geschrieben:\n\n{previewLines}",
                "Alle Port-Konflikte lösen",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
                return;
        }

        var cardsToRestart = new List<ServerCardViewModel>();
        if (stopAndRestartRunning)
        {
            foreach (var card in runningCards)
            {
                await card.StopAsync();
                cardsToRestart.Add(card);
            }
        }

        foreach (var (profile, suggested) in plan)
        {
            var card = Servers.FirstOrDefault(s => s.Id == profile.Id);
            card?.ApplySuggestedPortsAndSync(suggested);
        }

        foreach (var card in cardsToRestart)
            await card.StartAsync();

        RefreshPortConflicts();
        ShowToast($"{plan.Count} Server-Port-Konfiguration(en) angepasst.");
    }

    [RelayCommand]
    public void SelectDashboardTab(string? gameId)
    {
        var target = string.IsNullOrWhiteSpace(gameId) ? "ALL" : gameId;
        if (!DashboardGameTabs.Any(t => string.Equals(t.GameId, target, StringComparison.OrdinalIgnoreCase)))
            target = "ALL";

        SelectedDashboardGameTab = target;
        Settings.SelectedDashboardGameTab = target;
        DataStore.SaveSettings(Settings);

        foreach (var tab in DashboardGameTabs)
            tab.IsSelected = string.Equals(tab.GameId, target, StringComparison.OrdinalIgnoreCase);

        ApplyDashboardTabFilter();
    }

    public void RebuildDashboardTabs()
    {
        DashboardGameTabs.Clear();

        if (Servers.Count == 0)
        {
            FilteredDashboardServers.Clear();
            OnPropertyChanged(nameof(HasBulkActionsForCurrentTab));
            OnPropertyChanged(nameof(CanBulkUpdateCurrentTab));
            OnPropertyChanged(nameof(BulkUpdateButtonLabel));
            return;
        }

        var selected = string.IsNullOrWhiteSpace(SelectedDashboardGameTab) ? "ALL" : SelectedDashboardGameTab;
        var hasSteamCmdServer = Servers.Any(s => s.SupportsSteamCmd && s.Game.SteamAppId > 0);
        var anyOnlineAll = Servers.Any(s => s.Status == ServerStatus.Online);

        var distinctGames = Servers
            .GroupBy(s => s.Game.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.First().Game.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!string.Equals(selected, "ALL", StringComparison.OrdinalIgnoreCase) &&
            !distinctGames.Any(g => string.Equals(g.Key, selected, StringComparison.OrdinalIgnoreCase)))
        {
            selected = "ALL";
            SelectedDashboardGameTab = "ALL";
        }

        DashboardGameTabs.Add(new DashboardGameTabViewModel(
            gameId: "ALL",
            displayName: Loc.Get("Common_All"),
            shortName: "Steam",
            accentHex: "#3B82F6",
            usesSteamCmd: hasSteamCmdServer,
            serverCount: Servers.Count,
            hasOnlineServer: anyOnlineAll,
            isSelected: string.Equals(selected, "ALL", StringComparison.OrdinalIgnoreCase)));

        foreach (var group in distinctGames)
        {
            var first = group.First();
            DashboardGameTabs.Add(new DashboardGameTabViewModel(
                gameId: first.Game.Id,
                displayName: first.Game.DisplayName,
                shortName: first.Game.ShortName,
                accentHex: first.Game.AccentHex,
                usesSteamCmd: first.SupportsSteamCmd && first.Game.SteamAppId > 0,
                serverCount: group.Count(),
                hasOnlineServer: group.Any(s => s.Status == ServerStatus.Online),
                isSelected: string.Equals(selected, first.Game.Id, StringComparison.OrdinalIgnoreCase)));
        }

        ApplyDashboardTabFilter();
    }

    partial void OnDashboardSearchTextChanged(string value) => ApplyDashboardTabFilter();

    partial void OnSelectedDashboardSortModeChanged(string value)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? "OnlineFirst" : value;
        if (!string.Equals(Settings.DashboardSortMode, normalized, StringComparison.Ordinal))
        {
            Settings.DashboardSortMode = normalized;
            DataStore.SaveSettings(Settings);
        }

        ApplyDashboardTabFilter();
    }

    [RelayCommand]
    public void SetDashboardCardsView()
    {
        IsDashboardTableView = false;
        Settings.DashboardViewMode = "Cards";
        DataStore.SaveSettings(Settings);
    }

    [RelayCommand]
    public void SetDashboardTableView()
    {
        IsDashboardTableView = true;
        Settings.DashboardViewMode = "Table";
        DataStore.SaveSettings(Settings);
    }

    private void ApplyDashboardTabFilter()
    {
        FilteredDashboardServers.Clear();

        IEnumerable<ServerCardViewModel> matching = string.Equals(SelectedDashboardGameTab, "ALL", StringComparison.OrdinalIgnoreCase)
            ? Servers
            : Servers.Where(s => string.Equals(s.Game.Id, SelectedDashboardGameTab, StringComparison.OrdinalIgnoreCase));

        var ordered = matching.OrderByDescending(s => s.IsPinned);
        matching = SelectedDashboardSortMode switch
        {
            "NameAsc" => ordered.ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
            "GameAsc" => ordered.ThenBy(s => s.Game.DisplayName, StringComparer.OrdinalIgnoreCase)
                                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
            "PlayersDesc" => ordered.ThenByDescending(s => s.PlayerCount ?? -1)
                                    .ThenByDescending(s => s.Status == ServerStatus.Online)
                                    .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
            _ => ordered.ThenByDescending(s => s.Status == ServerStatus.Online)
                        .ThenByDescending(s => s.Status == ServerStatus.Starting)
                        .ThenBy(s => s.Game.DisplayName, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
        };

        var query = DashboardSearchText?.Trim();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var clusters = ClusterService.GetAll();
            var matchingClusterServerIds = clusters
                .Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            c.ClusterId.Contains(query, StringComparison.OrdinalIgnoreCase))
                .SelectMany(c => c.ServerIds)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            matching = matching.Where(s =>
                s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.GameDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.GameShortName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.Profile.MapName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.Profile.ClusterId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                matchingClusterServerIds.Contains(s.Id));
        }

        foreach (var s in matching)
            FilteredDashboardServers.Add(s);

        OnPropertyChanged(nameof(HasBulkActionsForCurrentTab));
        OnPropertyChanged(nameof(CanBulkUpdateCurrentTab));
        OnPropertyChanged(nameof(BulkUpdateButtonLabel));
    }

    private void RefreshDashboardTabStates()
    {
        foreach (var tab in DashboardGameTabs)
        {
            if (string.Equals(tab.GameId, "ALL", StringComparison.OrdinalIgnoreCase))
            {
                tab.ServerCount = Servers.Count;
                tab.HasOnlineServer = Servers.Any(s => s.Status == ServerStatus.Online);
            }
            else
            {
                var matching = Servers.Where(s => string.Equals(s.Game.Id, tab.GameId, StringComparison.OrdinalIgnoreCase)).ToList();
                tab.ServerCount = matching.Count;
                tab.HasOnlineServer = matching.Any(s => s.Status == ServerStatus.Online);
            }
        }
    }

    private string GetCurrentTabDisplayShortName()
    {
        if (string.Equals(SelectedDashboardGameTab, "ALL", StringComparison.OrdinalIgnoreCase))
            return "Alle";

        return DashboardGameTabs.FirstOrDefault(t => string.Equals(t.GameId, SelectedDashboardGameTab, StringComparison.OrdinalIgnoreCase))?.ShortName ?? "Server";
    }

    partial void OnSidebarFilterChanged(SidebarServerFilter value) => RebuildServerGroups();
    partial void OnSidebarSearchTextChanged(string value) => RebuildServerGroups();

    [RelayCommand]
    public void ClearSidebarSearch() => SidebarSearchText = string.Empty;

    [RelayCommand]
    public void SetSidebarFilterAll() => SidebarFilter = SidebarServerFilter.All;

    [RelayCommand]
    public void SetSidebarFilterOnline() => SidebarFilter = SidebarServerFilter.Online;

    [RelayCommand]
    public void SetSidebarFilterOffline() => SidebarFilter = SidebarServerFilter.Offline;

    private static bool IsOnlineForFilter(ServerCardViewModel s)
        => s.Status is ServerStatus.Online or ServerStatus.Starting;

    private IEnumerable<ServerCardViewModel> GetFilteredServers()
    {
        IEnumerable<ServerCardViewModel> query = SidebarFilter switch
        {
            SidebarServerFilter.Online => Servers.Where(IsOnlineForFilter),
            SidebarServerFilter.Offline => Servers.Where(s => !IsOnlineForFilter(s)),
            _ => Servers
        };

        if (!string.IsNullOrWhiteSpace(SidebarSearchText))
            query = query.Where(s => SidebarFilterHelper.Matches(s.Name, s.GameDisplayName, s.GameShortName, SidebarSearchText));

        return query;
    }

    private void RebuildServerGroups()
    {
        ServerGroups.Clear();
        var collapsed = Settings.CollapsedSidebarGames ?? [];
        var grouped = GetFilteredServers().GroupBy(s => s.Game.DisplayName, StringComparer.OrdinalIgnoreCase);
        foreach (var g in grouped.OrderBy(x => x.Key))
        {
            var first = g.First();
            var gameKey = string.IsNullOrWhiteSpace(first.Game.Id) ? g.Key : first.Game.Id;
            var isExpanded = !string.IsNullOrWhiteSpace(SidebarSearchText) ||
                             !collapsed.Contains(gameKey, StringComparer.OrdinalIgnoreCase);
            var group = new ServerGameGroup(
                gameKey,
                first.Game.Id,
                first.Game.SteamClientAppId,
                g.Key,
                first.GameAccentHex,
                isExpanded,
                OnSidebarGroupExpandedChanged);
            foreach (var s in g.OrderBy(x => x.Name))
                group.Servers.Add(s);

            group.RefreshIconSource(ArtworkService);
            ServerGroups.Add(group);
        }

        OnPropertyChanged(nameof(HasNoFilteredServers));
        OnPropertyChanged(nameof(HasServers));
        OnPropertyChanged(nameof(FilterAllLabel));
        OnPropertyChanged(nameof(FilterOnlineLabel));
        OnPropertyChanged(nameof(FilterOfflineLabel));
        RefreshDashboardTabStates();
    }

    private void OnSidebarGroupExpandedChanged(string gameKey, bool isExpanded)
    {
        Settings.CollapsedSidebarGames ??= [];
        Settings.CollapsedSidebarGames.RemoveAll(x => string.Equals(x, gameKey, StringComparison.OrdinalIgnoreCase));
        if (!isExpanded)
            Settings.CollapsedSidebarGames.Add(gameKey);

        DataStore.SaveSettings(Settings);
    }

    private void RefreshServerGroupsIfFilterMembershipChanged()
    {
        if (SidebarFilter == SidebarServerFilter.All)
            return;

        var expectedIds = GetFilteredServers()
            .OrderBy(s => s.Game.DisplayName)
            .ThenBy(s => s.Name)
            .Select(s => s.Id)
            .ToList();

        var currentIds = ServerGroups
            .SelectMany(g => g.Servers)
            .Select(s => s.Id)
            .ToList();

        if (!expectedIds.SequenceEqual(currentIds, StringComparer.Ordinal))
            RebuildServerGroups();
    }

    private void ReloadRegisteredGames()
    {
        RegisteredGames.Clear();
        foreach (var g in Registry.GetAll())
            RegisteredGames.Add(g);
    }

    private void RefreshDashboardStats()
    {
        TotalServersCount = Servers.Count;
        OnlineServersCount = Servers.Count(s => s.Status == ServerStatus.Online);
        TotalPlayersCount = Servers.Sum(s => s.PlayerCount ?? 0);
        OnPropertyChanged(nameof(HasNoFilteredServers));
        OnPropertyChanged(nameof(HasServers));
        OnPropertyChanged(nameof(FilterAllLabel));
        OnPropertyChanged(nameof(FilterOnlineLabel));
        OnPropertyChanged(nameof(FilterOfflineLabel));
        RefreshDashboardTabStates();
    }

    private void RefreshArtworkFallbacks()
    {
        var descriptors = new List<GameIconDescriptor>(Servers.Count);
        foreach (var s in Servers)
        {
            descriptors.Add(new GameIconDescriptor(
                s.GameId,
                s.SteamClientAppId,
                s.InstallDirectory,
                s.ExecutableRelativePath,
                s.FallbackExecutableRelativePath,
                s.CustomIconPath));
        }

        foreach (var t in TrashService.GetAll())
        {
            var game = Registry.GetById(t.Profile.GameId);
            descriptors.Add(new GameIconDescriptor(
                t.Profile.GameId,
                game?.SteamClientAppId ?? 0,
                t.Profile.InstallDirectory,
                !string.IsNullOrWhiteSpace(t.Profile.ExecutableOverride)
                    ? t.Profile.ExecutableOverride
                    : game?.ServerExecutableRelativePath,
                game?.FallbackExecutableRelativePath,
                t.Profile.CustomIconPath));
        }

        ArtworkService.RefreshGameIconFallbacks(descriptors);
    }

    private void OnArtworkUpdated(string key)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            foreach (var group in ServerGroups)
                group.RefreshIconSource(ArtworkService);
            foreach (var row in AllBackups)
                row.NotifyIconChanged();
        });
    }
}

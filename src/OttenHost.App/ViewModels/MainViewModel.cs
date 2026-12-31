using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OttenHost.Controls;
using OttenHost.Core;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Localization;
using OttenHost.Services;
using OttenHost.Services.Archive;
using OttenHost.Services.Artwork;
using OttenHost.Services.Automation;
using OttenHost.Services.Backup;
using OttenHost.Services.Blueprints;
using OttenHost.Services.Clusters;
using OttenHost.Services.Config;
using OttenHost.Services.Diagnostics;
using OttenHost.Services.Discord;
using OttenHost.Services.Firewall;
using OttenHost.Services.Import;
using OttenHost.Services.Java;
using OttenHost.Services.Mods;
using OttenHost.Services.Process;
using OttenHost.Services.RemoteAdmin;
using OttenHost.Services.SteamCmd;
using OttenHost.Services.Storage;
using OttenHost.Services.Tasks;
using OttenHost.Services.Telemetry;
using OttenHost.Services.Updates;
using OttenHost.Services.Validation;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public enum NavSection
{
    Dashboard,
    ServerDetail,
    Backups,
    Clusters,
    Trash,
    Blueprints,
    Settings
}

public enum SidebarServerFilter
{
    All,
    Online,
    Offline
}

public sealed partial class ServerGameGroup : ObservableObject
{
    private readonly Action<string, bool>? _onExpandedChanged;

    public string GameKey { get; }
    public string GameId { get; }
    public int SteamClientAppId { get; }
    public string GameDisplayName { get; }
    public string SidebarGroupTitle => GameId?.Trim().ToLowerInvariant() switch
    {
        "minecraft" => "Minecraft",
        "palworld" => "Palworld",
        "satisfactory" => "Satisfactory",
        "asa" => "ARK: Survival Ascended",
        "7dtd" => "7 Days to Die",
        _ => GameDisplayName
    };
    public string AccentHex { get; }
    public ObservableCollection<ServerCardViewModel> Servers { get; } = [];

    [ObservableProperty] private bool _isExpanded = true;
    [ObservableProperty] private string _installDirectory = string.Empty;
    [ObservableProperty] private string _executableRelativePath = string.Empty;
    [ObservableProperty] private string _fallbackExecutableRelativePath = string.Empty;
    [ObservableProperty] private string _customIconPath = string.Empty;

    public string CountDisplay => $"{Servers.Count}";

    public ServerGameGroup(
        string gameKey,
        string gameId,
        int steamClientAppId,
        string gameDisplayName,
        string accentHex,
        bool isExpanded,
        Action<string, bool>? onExpandedChanged = null)
    {
        GameKey = gameKey;
        GameId = gameId;
        SteamClientAppId = steamClientAppId;
        GameDisplayName = gameDisplayName;
        AccentHex = accentHex;
        _isExpanded = isExpanded;
        _onExpandedChanged = onExpandedChanged;
    }

    public void RefreshIconSource(GameArtworkService? artwork)
    {
        if (Servers.Count == 0)
            return;

        if (artwork is not null)
        {
            var descriptors = Servers
                .Select(s => new GameIconDescriptor(
                    s.GameId,
                    s.SteamClientAppId,
                    s.InstallDirectory,
                    s.ExecutableRelativePath,
                    s.FallbackExecutableRelativePath,
                    s.CustomIconPath))
                .ToList();

            var bestDesc = artwork.SelectBestRepresentative(descriptors);
            if (bestDesc is not null)
            {
                InstallDirectory = bestDesc.InstallDirectory ?? string.Empty;
                ExecutableRelativePath = bestDesc.ExecutableRelativePath ?? string.Empty;
                FallbackExecutableRelativePath = bestDesc.FallbackExecutableRelativePath ?? string.Empty;
                CustomIconPath = bestDesc.CustomIconPath ?? string.Empty;
                return;
            }
        }

        var first = Servers[0];
        InstallDirectory = first.InstallDirectory;
        ExecutableRelativePath = first.ExecutableRelativePath;
        FallbackExecutableRelativePath = first.FallbackExecutableRelativePath;
        CustomIconPath = first.CustomIconPath;
    }

    partial void OnIsExpandedChanged(bool value) => _onExpandedChanged?.Invoke(GameKey, value);

    [RelayCommand]
    public void ToggleExpanded() => IsExpanded = !IsExpanded;
}

public sealed class GlobalBackupRow : ObservableObject
{
    public required ServerCardViewModel Server { get; init; }
    public required BackupEntry Entry { get; init; }
    public string ServerName => Server.Name;
    public string GameShortName => Server.GameShortName;
    public string GameId => Server.GameId;
    public int SteamClientAppId => Server.SteamClientAppId;
    public string InstallDirectory => Server.InstallDirectory;
    public string ExecutableRelativePath => Server.ExecutableRelativePath;
    public string FallbackExecutableRelativePath => Server.FallbackExecutableRelativePath;
    public string CustomIconPath => Server.CustomIconPath;

    public void NotifyIconChanged()
    {
        OnPropertyChanged(nameof(InstallDirectory));
        OnPropertyChanged(nameof(ExecutableRelativePath));
        OnPropertyChanged(nameof(FallbackExecutableRelativePath));
        OnPropertyChanged(nameof(CustomIconPath));
    }
}

public sealed partial class BackgroundJobItemViewModel : ObservableObject
{
    private readonly BackgroundTaskService _service;

    public string Id { get; }
    [ObservableProperty] private string _title;
    [ObservableProperty] private string _category;
    [ObservableProperty] private string _statusText;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private bool _isIndeterminate;
    [ObservableProperty] private bool _isCancellable;

    public string ProgressDisplay => IsIndeterminate ? "…" : SteamCmdService.FormatPercent(ProgressPercent);

    public BackgroundJobItemViewModel(BackgroundJobInfo info, BackgroundTaskService service)
    {
        _service = service;
        Id = info.Id;
        _title = info.Title;
        _category = info.Category;
        _statusText = info.StatusText;
        _progressPercent = info.ProgressPercent;
        _isIndeterminate = info.IsIndeterminate;
        _isCancellable = info.IsCancellable;
    }

    public void Update(BackgroundJobInfo info)
    {
        Title = info.Title;
        StatusText = info.StatusText;
        ProgressPercent = info.ProgressPercent;
        IsIndeterminate = info.IsIndeterminate;
        IsCancellable = info.IsCancellable;
        OnPropertyChanged(nameof(ProgressDisplay));
    }

    [RelayCommand]
    public void Cancel()
    {
        var res = DarkMessageDialog.Show(
            $"Laufenden Vorgang \"{Title}\" wirklich abbrechen?",
            "Vorgang abbrechen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (res == MessageBoxResult.Yes)
            _service.CancelJob(Id);
    }
}

public sealed partial class MainViewModel : ObservableObject, IDiscordCommandHandler, IDisposable
{
    public AppPaths Paths { get; }
    public GameDefinitionRegistry Registry { get; }
    public JsonDataStore DataStore { get; }
    public SteamCmdService SteamCmd { get; }
    public SteamCmdStagingService SteamStaging { get; }
    public ConfigFileService ConfigService { get; }
    public ProfileConfigSyncService ProfileConfigSync { get; }
    public BlueprintService BlueprintService { get; }
    public BlueprintsViewModel Blueprints { get; }
    public ClusterService ClusterService { get; }
    public ClustersViewModel Clusters { get; }
    public ModManagerService ModManager { get; }
    public TelemetryHistoryService TelemetryHistory { get; }
    public PlayerAdminService PlayerAdmin { get; }
    public RemoteAdminRouter RemoteAdmin { get; }
    public BackupService BackupService { get; }
    public ServerImportService ServerImportService { get; }
    public ServerDuplicateService DuplicateService { get; }
    public AppUpdateService AppUpdateService { get; }
    public PortConflictService PortConflictService { get; }
    public DiscordWebhookService DiscordWebhook { get; }
    public DiscordBotService DiscordBot { get; }
    public ServerProcessManager ProcessManager { get; }
    public TrashService TrashService { get; }
    public GameArtworkService ArtworkService { get; }
    public ServerArchiveService ArchiveService { get; }
    public ArchivesViewModel Archives { get; }
    public AutomationSchedulerService Scheduler { get; }
    public HangWatchdogService HangWatchdog { get; }
    public BackgroundTaskService BackgroundTasks { get; } = new();
    public AppLogService AppLog { get; }
    public DiagnosticsExportService DiagnosticsExport { get; }
    public WindowsFirewallService FirewallService { get; }
    public WindowsAutostartService AutostartService { get; } = new();
    public DiskSpacePreflightService DiskSpacePreflight { get; } = new();
    public JavaRuntimeService JavaRuntime { get; }
    public MinecraftMigrationService MinecraftMigration { get; }
    public WorldImportService WorldImport { get; }
    public MinecraftLoaderInstallerService MinecraftLoaderInstaller { get; }
    public MinecraftAccessListService MinecraftAccessList { get; }

    private readonly Dispatcher _dispatcher;
    private readonly bool _recoveredSettingsFromBackup;
    private bool _recoveredProfilesFromBackup;
    private bool _shownSecretReentryNotice;
    private CancellationTokenSource? _toastCts;
    private CancellationTokenSource? _trashSizeCts;
    private readonly ConcurrentDictionary<string, ServerCardViewModel> _serverIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (ServerStatus Status, int? Players)> _lastStateSnapshot = new(StringComparer.OrdinalIgnoreCase);

    public sealed record DashboardSortOption(string Key, string Label);
    public IReadOnlyList<DashboardSortOption> DashboardSortOptions =>
    [
        new("OnlineFirst", Loc.Get("Dash_Sort_OnlineFirst")),
        new("NameAsc", Loc.Get("Dash_Sort_NameAsc")),
        new("GameAsc", Loc.Get("Dash_Sort_GameAsc")),
        new("PlayersDesc", Loc.Get("Dash_Sort_PlayersDesc"))
    ];

    [ObservableProperty] private AppSettings _settings;
    [ObservableProperty] private NavSection _currentSection = NavSection.Dashboard;
    [ObservableProperty] private ServerCardViewModel? _selectedServer;

    [ObservableProperty] private bool _isToastVisible;
    [ObservableProperty] private string _toastMessage = string.Empty;
    [ObservableProperty] private bool _isSteamCmdInstalled;
    [ObservableProperty] private string _discordBotStatus = Loc.Get("Common_Disabled");

    public ObservableCollection<BackgroundJobItemViewModel> ActiveBackgroundJobs { get; } = [];
    public bool HasActiveBackgroundJobs => ActiveBackgroundJobs.Count > 0;
    private readonly ConcurrentDictionary<string, BackgroundJobInfo> _pendingJobUpdates = new(StringComparer.OrdinalIgnoreCase);
    private int _jobUpdateFlushScheduled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasServers))]
    private int _totalServersCount;
    [ObservableProperty] private int _onlineServersCount;
    [ObservableProperty] private int _totalPlayersCount;
    [ObservableProperty] private int _portConflictsCount;
    public bool HasServers => TotalServersCount > 0;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsFilterOnline))]
    [NotifyPropertyChangedFor(nameof(IsFilterOffline))]
    private SidebarServerFilter _sidebarFilter = SidebarServerFilter.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSidebarSearchText))]
    private string _sidebarSearchText = string.Empty;
    public bool HasSidebarSearchText => !string.IsNullOrWhiteSpace(SidebarSearchText);

    public bool IsFilterAll => SidebarFilter == SidebarServerFilter.All;
    public bool IsFilterOnline => SidebarFilter == SidebarServerFilter.Online;
    public bool IsFilterOffline => SidebarFilter == SidebarServerFilter.Offline;
    public string FilterAllLabel => Loc.Format("Nav_FilterAll", Servers.Count);
    public string FilterOnlineLabel => Loc.Format("Nav_FilterOnline", Servers.Count(IsOnlineForFilter));
    public string FilterOfflineLabel => Loc.Format("Nav_FilterOffline", Servers.Count(s => !IsOnlineForFilter(s)));
    public bool HasNoFilteredServers => TotalServersCount > 0 && ServerGroups.Count == 0;

    public bool HasPortConflicts => PortConflictsCount > 0;
    partial void OnPortConflictsCountChanged(int value) => OnPropertyChanged(nameof(HasPortConflicts));

    [ObservableProperty] private string _backupFilterServerId = "ALL";

    public ObservableCollection<ServerCardViewModel> Servers { get; } = [];
    public ObservableCollection<ServerCardViewModel> FilteredDashboardServers { get; } = [];
    public ObservableCollection<DashboardGameTabViewModel> DashboardGameTabs { get; } = [];
    public ObservableCollection<TrashedServerItemViewModel> TrashedServers { get; } = [];
    public ObservableCollection<ServerGameGroup> ServerGroups { get; } = [];
    public ObservableCollection<PortConflict> PortConflicts { get; } = [];
    public ObservableCollection<GlobalBackupRow> AllBackups { get; } = [];
    public ObservableCollection<IGameDefinition> RegisteredGames { get; } = [];

    [ObservableProperty] private string _selectedDashboardGameTab = "ALL";
    [ObservableProperty] private string _selectedDashboardSortMode = "OnlineFirst";
    [ObservableProperty] private bool _dashboardBulkValidate;
    [ObservableProperty] private string _dashboardSearchText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDashboardCardView))]
    private bool _isDashboardTableView;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarExpandToolTip))]
    private bool _isSidebarCollapsed;
    [ObservableProperty] private double _sidebarWidth = 264;
    public string SidebarExpandToolTip => IsSidebarCollapsed ? Loc.Get("Nav_ExpandSidebar") : Loc.Get("Nav_CollapseSidebar");

    [ObservableProperty] private bool _isAppUpdateAvailable;
    [ObservableProperty] private string _availableUpdateBannerText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableUpdateNotes))]
    private string _availableUpdateNotesPreview = string.Empty;
    [ObservableProperty] private string _appUpdateStatusText = Loc.Get("Main_UpdateSource");
    public AppUpdateInfo? AvailableUpdateInfo { get; private set; }
    public bool HasAvailableUpdateNotes => !string.IsNullOrWhiteSpace(AvailableUpdateNotesPreview);
    public bool IsDashboardCardView => !IsDashboardTableView;

    public bool IsDashboardActive => CurrentSection == NavSection.Dashboard;
    public bool IsServerDetailActive => CurrentSection == NavSection.ServerDetail && SelectedServer is not null;
    public bool IsBackupsActive => CurrentSection == NavSection.Backups;
    public bool IsClustersActive => CurrentSection == NavSection.Clusters;
    public bool IsTrashActive => CurrentSection == NavSection.Trash;
    public bool IsBlueprintsActive => CurrentSection == NavSection.Blueprints;
    public bool IsSettingsActive => CurrentSection == NavSection.Settings;
    public int TrashCount => TrashedServers.Count;
    public bool HasTrashedServers => TrashedServers.Count > 0;
    public string TrashNavLabel => TrashCount > 0 ? Loc.Format("Nav_Trash_Count", TrashCount) : Loc.Get("Nav_Trash");
    public bool HasBulkActionsForCurrentTab => FilteredDashboardServers.Count > 0;
    public bool CanBulkUpdateCurrentTab
    {
        get
        {
            if (string.Equals(SelectedDashboardGameTab, "ALL", StringComparison.OrdinalIgnoreCase))
                return Servers.Any(s => s.SupportsSteamCmd && s.Game.SteamAppId > 0);

            var activeTab = DashboardGameTabs.FirstOrDefault(t => string.Equals(t.GameId, SelectedDashboardGameTab, StringComparison.OrdinalIgnoreCase));
            return activeTab?.UsesSteamCmd == true;
        }
    }
    public string BulkUpdateButtonLabel
    {
        get
        {
            if (string.Equals(SelectedDashboardGameTab, "ALL", StringComparison.OrdinalIgnoreCase))
                return Loc.Get("Dash_Bulk_UpdateAllSteamStaging");

            var activeTab = DashboardGameTabs.FirstOrDefault(t => string.Equals(t.GameId, SelectedDashboardGameTab, StringComparison.OrdinalIgnoreCase));
            var shortName = string.IsNullOrWhiteSpace(activeTab?.ShortName) ? "Steam" : activeTab.ShortName;
            return Loc.Format("Dash_Bulk_UpdateGameStaging", shortName);
        }
    }
    public string DataModeBadge => Paths.IsPortable ? Loc.Get("Nav_DataModePortable") : Loc.Get("Nav_DataModeLocal");
    public string SteamCmdStatusText => IsSteamCmdInstalled ? Loc.Get("Nav_SteamCmdReady") : Loc.Get("Nav_SteamCmdMissing");
    public string AppVersion => $"v{AppUpdateService.GetCurrentAppVersion(typeof(MainViewModel).Assembly)}";

    public IRelayCommand OpenNewServerWizardCommand => RequestNewServerCommand;
    public IRelayCommand ShowSettingsCommand => NavigateSettingsCommand;

    public event Action? OpenNewServerRequested;
    public event Action? OpenServerImportRequested;

    public MainViewModel(string[]? startupArgs = null, AppLogService? appLog = null)
    {
        _dispatcher = Application.Current.Dispatcher;

        Paths = new AppPaths(args: startupArgs);
        Paths.EnsureDirectoriesExist();

        AppLog = appLog ?? new AppLogService(Paths);
        DiagnosticsExport = new DiagnosticsExportService(Paths, AppLog);
        FirewallService = new WindowsFirewallService();
        JavaRuntime = new JavaRuntimeService(Paths);
        ConfigService = new ConfigFileService();
        ProfileConfigSync = new ProfileConfigSyncService(ConfigService);
        MinecraftMigration = new MinecraftMigrationService(ConfigService, ProfileConfigSync);
        WorldImport = new WorldImportService(MinecraftMigration, ConfigService, ProfileConfigSync);
        MinecraftLoaderInstaller = new MinecraftLoaderInstallerService(JavaRuntime);
        MinecraftAccessList = new MinecraftAccessListService();

        Registry = new GameDefinitionRegistry(
            Paths.CustomGamesDir,
            Path.Combine(Paths.BaseDirectory, "games"));

        DataStore = new JsonDataStore(Paths);
        TrashService = new TrashService(Paths, DataStore);
        _settings = DataStore.LoadSettings(out _recoveredSettingsFromBackup);
        _settings.CustomTheme ??= new CustomThemeColors();
        ArtworkService = new GameArtworkService(Paths);
        ArtworkService.ArtworkUpdated += OnArtworkUpdated;
        GameIconBadge.ArtworkService = ArtworkService;
        ArchiveService = new ServerArchiveService(Paths, () => Settings, TrashService);
        Archives = new ArchivesViewModel(this, ArchiveService);
        Loc.ApplyLanguage(_settings.UiLanguage);
        ThemeService.ApplyTheme(_settings.ThemePreset, _settings.CustomTheme);
        SyncCustomThemeFieldsFromSettings();
        if (_recoveredSettingsFromBackup)
            AppLog.Warn("Storage", "settings.json war beschädigt und wurde aus einer automatischen .bak-Sicherung wiederhergestellt.");

        if (string.IsNullOrWhiteSpace(_settings.DefaultServersDirectory))
            _settings.DefaultServersDirectory = Paths.DefaultServersDir;
        if (string.IsNullOrWhiteSpace(_settings.DefaultBackupsDirectory))
            _settings.DefaultBackupsDirectory = Paths.DefaultBackupsDir;
        if (string.IsNullOrWhiteSpace(_settings.DefaultArchivesDirectory))
            _settings.DefaultArchivesDirectory = Paths.DefaultArchivesDir;

        _selectedDashboardGameTab = string.IsNullOrWhiteSpace(_settings.SelectedDashboardGameTab)
            ? "ALL"
            : _settings.SelectedDashboardGameTab;
        _selectedDashboardSortMode = string.IsNullOrWhiteSpace(_settings.DashboardSortMode)
            ? "OnlineFirst"
            : _settings.DashboardSortMode;
        _dashboardBulkValidate = _settings.DefaultValidateOnUpdate;
        _isDashboardTableView = string.Equals(_settings.DashboardViewMode, "Table", StringComparison.OrdinalIgnoreCase);
        _isSidebarCollapsed = _settings.SidebarCollapsed;
        _sidebarWidth = Math.Clamp(_settings.SidebarWidth, 210, 420);

        SteamCmd = new SteamCmdService(Paths, getMaxDownloadSpeedMbPerSec: () => Settings.SteamCmdMaxDownloadSpeedMbPerSec);
        SteamStaging = new SteamCmdStagingService(Paths, SteamCmd);
        BlueprintService = new BlueprintService(Paths, ConfigService, ProfileConfigSync);
        ModManager = new ModManagerService(Paths);
        TelemetryHistory = new TelemetryHistoryService(Paths);
        TelemetryHistory.RotateOldFiles();
        RemoteAdmin = new RemoteAdminRouter();
        ServerProcessManager? processManagerRef = null;
        Task<bool> TrySendConsoleCommandAsync(string serverId, string command, CancellationToken ct)
            => processManagerRef is not null
                ? processManagerRef.TrySendConsoleCommandAsync(serverId, command, ct)
                : Task.FromResult(false);

        PlayerAdmin = new PlayerAdminService(RemoteAdmin, TrySendConsoleCommandAsync);
        BackupService = new BackupService(Paths, () => Settings, RemoteAdmin, TrySendConsoleCommandAsync);
        ServerImportService = new ServerImportService();
        PortConflictService = new PortConflictService();
        DuplicateService = new ServerDuplicateService(Paths, PortConflictService, ProfileConfigSync, () => Settings);
        AppUpdateService = new AppUpdateService();
        DiscordWebhook = new DiscordWebhookService();
        DiscordBot = new DiscordBotService();
        Blueprints = new BlueprintsViewModel(BlueprintService, Registry, () => Servers.ToList(), ShowToast);
        ClusterService = new ClusterService(DataStore, ProfileConfigSync, BlueprintService, TrashService);

        ProcessManager = new ServerProcessManager(
            Registry,
            RemoteAdmin,
            SteamCmd,
            DiscordWebhook,
            () => Settings,
            BackupService,
            DataStore,
            AppLog,
            JavaRuntime,
            BackgroundTasks,
            TelemetryHistory);
        processManagerRef = ProcessManager;

        Clusters = new ClustersViewModel(
            Paths,
            ClusterService,
            BlueprintService,
            Registry,
            ProcessManager,
            SteamCmd,
            BackupService,
            BackgroundTasks,
            PortConflictService,
            AppLog,
            _dispatcher,
            () => Servers.ToList(),
            SaveProfiles,
            ShowToast,
            DiskSpacePreflight);

        ProcessManager.TelemetrySampled += OnProcessTelemetrySampled;

        ProcessManager.BackupCreated += serverId =>
        {
            _dispatcher.InvokeAsync(() =>
            {
                Servers.FirstOrDefault(s => s.Id == serverId)?.RefreshBackups();
                RefreshAllBackups();
            });
        };

        Scheduler = new AutomationSchedulerService(
            () => Servers.Select(s => s.Profile).ToList(),
            () => Settings,
            Registry,
            ProcessManager,
            BackupService,
            RemoteAdmin,
            SteamCmd,
            DiscordWebhook,
            getServerState: p => ProcessManager.GetState(p));

        HangWatchdog = new HangWatchdogService(
            () => Servers.Select(s => s.Profile).ToList(),
            ProcessManager,
            Registry,
            RemoteAdmin,
            BackupService);

        ProcessManager.StateChanged += OnProcessStateChanged;
        ProcessManager.LogAppended += OnProcessLogAppended;
        ProcessManager.CrashLoopPaused += (_, msg) => _dispatcher.InvokeAsync(() => ShowToast(msg));
        BackgroundTasks.JobUpdated += OnBackgroundJobUpdated;
        BackgroundTasks.JobCompleted += OnBackgroundJobCompleted;
        DiscordBot.StatusChanged += status => _dispatcher.InvokeAsync(() => DiscordBotStatus = status);
        Scheduler.UpdateCheckCompleted += (serverId, latestBuild) =>
        {
            var card = Servers.FirstOrDefault(s => s.Id == serverId);
            if (card is not null)
            {
                _dispatcher.InvokeAsync(() =>
                {
                    card.UpdateAvailable = true;
                    card.LatestBuildId = latestBuild;
                });
            }
        };
        Scheduler.BackupCreated += serverId =>
        {
            _dispatcher.InvokeAsync(() =>
            {
                Servers.FirstOrDefault(s => s.Id == serverId)?.RefreshBackups();
                RefreshAllBackups();
            });
        };
        Scheduler.BackupFailed += (serverId, error) =>
        {
            AppLog.Warn("Backup", $"Geplantes Backup fehlgeschlagen ({serverId}): {error}");
            _dispatcher.InvokeAsync(() =>
            {
                Servers.FirstOrDefault(s => s.Id == serverId)?.RefreshBackupStatus();
            });
        };

        IsSteamCmdInstalled = SteamCmd.IsInstalled;
        Loc.LanguageChanged += OnLocalizationLanguageChanged;
        ReloadRegisteredGames();
        LoadSavedProfiles();
        ReloadTrashEntries(calculateSizes: false);
    }

    public async Task InitializeAsync()
    {
        var profilesSnapshot = Servers.Select(s => s.Profile).ToList();
        var reattached = await Task.Run(() => ProcessManager.ReattachRunningServers(profilesSnapshot));

        if (reattached > 0)
        {
            foreach (var card in Servers)
                card.ApplyRuntimeState(ProcessManager.GetState(card.Profile));
            RefreshDashboardStats();
            RebuildServerGroups();
            ApplyDashboardTabFilter();
            ShowToast($"{reattached} laufende(r) Server automatisch wieder eingebunden.");
        }
        else if (_recoveredSettingsFromBackup || _recoveredProfilesFromBackup)
        {
            ShowToast("Beschädigte Konfigurationsdatei wurde aus Backup wiederhergestellt.");
        }

        if (!_shownSecretReentryNotice)
        {
            var affectedServers = Servers.Where(s => s.Profile.SecretNeedsReentry).Select(s => s.Name).ToList();
            if (Settings.SecretNeedsReentry || affectedServers.Count > 0)
            {
                _shownSecretReentryNotice = true;
                var lines = new List<string>
                {
                    "Einige gespeicherte Zugangsdaten konnten unter diesem Windows-Benutzer bzw. PC nicht entschlüsselt werden und wurden aus Sicherheitsgründen geleert. Bitte trage sie erneut ein:"
                };
                if (Settings.SecretNeedsReentry)
                    lines.Add("• Globale Einstellungen (API-Key / Discord Webhook / Bot-Token)");
                foreach (var name in affectedServers)
                    lines.Add($"• Server: {name}");

                DarkMessageDialog.Show(
                    string.Join("\n", lines),
                    "Zugangsdaten neu eingeben",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        _ = RefreshAllBackupsAsync();
        Scheduler.Start();
        HangWatchdog.Start();

        if (Settings.DiscordBot.Enabled)
            DiscordBot.Start(Settings.DiscordBot, this);

        if (!SteamCmd.IsInstalled)
        {
            var tcs = new TaskCompletionSource();
            BackgroundTasks.StartJob("SteamCMD Ersteinrichtung", "SteamCMD", isCancellable: true, async (reporter, ct) =>
            {
                try
                {
                    reporter.Report(5, "SteamCMD wird heruntergeladen...", isIndeterminate: false);
                    var prog = new Progress<SteamCmdProgress>(p => reporter.Report(p.Percent, p.Message));
                    await SteamCmd.EnsureSteamCmdAsync(prog, null, ct);
                    await _dispatcher.InvokeAsync(() =>
                    {
                        IsSteamCmdInstalled = SteamCmd.IsInstalled;
                        ShowToast("SteamCMD wurde erfolgreich eingerichtet.");
                    });
                }
                catch (OperationCanceledException)
                {
                    await _dispatcher.InvokeAsync(() => ShowToast("SteamCMD-Einrichtung abgebrochen."));
                }
                catch (Exception ex)
                {
                    await _dispatcher.InvokeAsync(() => DarkMessageDialog.Show(
                        $"SteamCMD konnte nicht automatisch heruntergeladen werden:\n{ex.Message}\n\nDu kannst dies später unter 'Globale Einstellungen' wiederholen.",
                        "OttenHost",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning));
                }
                finally
                {
                    tcs.TrySetResult();
                }
            });
            await tcs.Task;
        }
        else
        {
            IsSteamCmdInstalled = true;
        }

        _ = StartAutoStartServersAsync();
        if (Settings.AutoCheckAppUpdates && AppUpdateService.ShouldRunAutoUpdateCheck(Settings.LastUpdateCheckUtc, DateTimeOffset.UtcNow))
            _ = CheckAppUpdatesAsync(showUpToDateToast: false);
    }

    private async Task StartAutoStartServersAsync()
    {
        var toStart = Servers.Where(s => s.Profile.AutoStartWithApp && s.CanStart).ToList();
        if (toStart.Count == 0)
            return;

        var staggerSeconds = Math.Max(0, Settings.AutoStartStaggerSeconds);
        AppLog.Info("AutoStart", $"Starte {toStart.Count} Server automatisch (Staffelung: {staggerSeconds}s).");

        for (int i = 0; i < toStart.Count; i++)
        {
            if (i > 0 && staggerSeconds > 0)
                await Task.Delay(TimeSpan.FromSeconds(staggerSeconds));

            var card = toStart[i];
            if (!card.CanStart)
                continue;

            await _dispatcher.InvokeAsync(async () => await card.StartAsync());
        }
    }

    partial void OnCurrentSectionChanged(NavSection value)
    {
        OnPropertyChanged(nameof(IsDashboardActive));
        OnPropertyChanged(nameof(IsServerDetailActive));
        OnPropertyChanged(nameof(IsBackupsActive));
        OnPropertyChanged(nameof(IsClustersActive));
        OnPropertyChanged(nameof(IsTrashActive));
        OnPropertyChanged(nameof(IsBlueprintsActive));
        OnPropertyChanged(nameof(IsSettingsActive));
        if (value == NavSection.Settings)
            _ = RefreshStagingCacheSizeAsync();
    }

    partial void OnSelectedServerChanged(ServerCardViewModel? value)
    {
        foreach (var srv in Servers)
            srv.IsSelected = ReferenceEquals(srv, value);
        OnPropertyChanged(nameof(IsServerDetailActive));
    }

    partial void OnIsSteamCmdInstalledChanged(bool value) => OnPropertyChanged(nameof(SteamCmdStatusText));

    [RelayCommand]
    public void NavigateDashboard() => CurrentSection = NavSection.Dashboard;

    [RelayCommand]
    public void NavigateBackups()
    {
        RefreshAllBackups();
        Archives.Refresh();
        CurrentSection = NavSection.Backups;
    }

    [RelayCommand]
    public void NavigateClusters()
    {
        Clusters.Refresh();
        CurrentSection = NavSection.Clusters;
    }

    [RelayCommand]
    public void NavigateTrash()
    {
        ReloadTrashEntries(calculateSizes: true);
        CurrentSection = NavSection.Trash;
    }

    [RelayCommand]
    public void NavigateBlueprints()
    {
        Blueprints.Refresh();
        CurrentSection = NavSection.Blueprints;
    }

    [RelayCommand]
    public void NavigateSettings() => CurrentSection = NavSection.Settings;

    [RelayCommand]
    public void ToggleSidebar()
    {
        IsSidebarCollapsed = !IsSidebarCollapsed;
        Settings.SidebarCollapsed = IsSidebarCollapsed;
        DataStore.SaveSettings(Settings);
    }

    public void UpdateSidebarWidth(double width)
    {
        if (IsSidebarCollapsed)
            return;

        var clamped = Math.Clamp(width, 210, 420);
        SidebarWidth = clamped;
        Settings.SidebarWidth = clamped;
        DataStore.SaveSettings(Settings);
    }

    [RelayCommand]
    public void SelectServer(ServerCardViewModel? server)
    {
        if (server is null || ReferenceEquals(SelectedServer, server))
        {
            if (server is not null)
                CurrentSection = NavSection.ServerDetail;
            return;
        }

        if (SelectedServer is { ConfigEditor.HasUnsavedChanges: true } current)
        {
            var res = DarkMessageDialog.Show(
                $"In \"{current.Name}\" liegen ungespeicherte Konfigurationsänderungen vor.\n\nVor dem Wechsel zu \"{server.Name}\" speichern?",
                "Ungespeicherte Änderungen",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            if (res == MessageBoxResult.Cancel)
                return;

            if (res == MessageBoxResult.Yes)
            {
                if (!current.ConfigEditor.TrySaveConfigDirect())
                    return;
            }
            else
            {
                current.ConfigEditor.LoadSelectedFile();
            }
        }

        SelectedServer = server;
        CurrentSection = NavSection.ServerDetail;
    }

    [RelayCommand]
    public void RequestNewServer() => OpenNewServerRequested?.Invoke();

    [RelayCommand]
    public void RequestServerImport() => OpenServerImportRequested?.Invoke();

    [RelayCommand]
    public async Task RefreshAllViewsAsync()
    {
        var refreshedToast = Loc.Get("Shortcut_RefreshedToast");
        if (string.Equals(refreshedToast, "Shortcut_RefreshedToast", StringComparison.Ordinal))
            refreshedToast = "Ansicht aktualisiert (F5).";

        RefreshPortConflicts();
        RefreshDashboardStats();
        RebuildServerGroups();
        ApplyDashboardTabFilter();
        Archives.Refresh();
        Clusters.Refresh();
        Blueprints.Refresh();
        ReloadTrashEntries(calculateSizes: IsTrashActive);

        if (SelectedServer is { } server && server.SupportsJavaRuntime)
        {
            server.RefreshMinecraftMods();
            server.RefreshAccessLists();
        }

        OnRefreshStagingCacheSize();
        await RefreshAllBackupsAsync();
        ShowToast(refreshedToast);
    }

    partial void OnRefreshStagingCacheSize();

    private void OnProcessStateChanged(string serverId, ServerRuntimeState state)
    {
        if (!_serverIndex.TryGetValue(serverId, out var card))
            return;

        card.ApplyRuntimeState(state);

        var nextSnapshot = (state.Status, state.PlayerCount);
        var changedSignificant = true;
        if (_lastStateSnapshot.TryGetValue(serverId, out var prev) && prev == nextSnapshot)
            changedSignificant = false;
        _lastStateSnapshot[serverId] = nextSnapshot;

        if (!changedSignificant)
            return;

        _dispatcher.InvokeAsync(() =>
        {
            RefreshDashboardStats();
            RefreshServerGroupsIfFilterMembershipChanged();
            if (SelectedDashboardSortMode is "OnlineFirst" or "PlayersDesc")
                ApplyDashboardTabFilter();
        });
    }

    private void OnProcessLogAppended(string serverId, LogLine line)
    {
        if (_serverIndex.TryGetValue(serverId, out var card))
            card.AppendLog(line);
    }

    private void OnProcessTelemetrySampled(string serverId, TelemetrySample sample)
    {
        if (!_serverIndex.TryGetValue(serverId, out var card))
            return;
        _dispatcher.InvokeAsync(() => card.AppendTelemetrySample(sample));
    }

    private void OnBackgroundJobUpdated(BackgroundJobInfo info)
    {
        _pendingJobUpdates[info.Id] = info;
        if (Interlocked.CompareExchange(ref _jobUpdateFlushScheduled, 1, 0) != 0)
            return;

        _ = _dispatcher.InvokeAsync(() =>
        {
            try
            {
                while (!_pendingJobUpdates.IsEmpty)
                {
                    foreach (var key in _pendingJobUpdates.Keys.ToList())
                    {
                        if (!_pendingJobUpdates.TryRemove(key, out var latest))
                            continue;

                        var existing = ActiveBackgroundJobs.FirstOrDefault(j => j.Id == latest.Id);
                        if (latest.Status is BackgroundJobStatus.Completed or BackgroundJobStatus.Cancelled or BackgroundJobStatus.Failed)
                        {
                            if (existing is not null)
                            {
                                ActiveBackgroundJobs.Remove(existing);
                                OnPropertyChanged(nameof(HasActiveBackgroundJobs));
                            }
                            continue;
                        }

                        if (existing is null)
                        {
                            ActiveBackgroundJobs.Add(new BackgroundJobItemViewModel(latest, BackgroundTasks));
                            OnPropertyChanged(nameof(HasActiveBackgroundJobs));
                        }
                        else
                        {
                            existing.Update(latest);
                        }
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _jobUpdateFlushScheduled, 0);
                if (!_pendingJobUpdates.IsEmpty && _pendingJobUpdates.Values.FirstOrDefault() is { } pending)
                    OnBackgroundJobUpdated(pending);
            }
        }, DispatcherPriority.DataBind);
    }

    private void OnBackgroundJobCompleted(BackgroundJobInfo info)
    {
        _dispatcher.InvokeAsync(() =>
        {
            var existing = ActiveBackgroundJobs.FirstOrDefault(j => j.Id == info.Id);
            if (existing is not null)
            {
                ActiveBackgroundJobs.Remove(existing);
                OnPropertyChanged(nameof(HasActiveBackgroundJobs));
            }
        });
    }

    public void ShowToast(string message)
    {
        _dispatcher.InvokeAsync(async () =>
        {
            _toastCts?.Cancel();
            _toastCts = new CancellationTokenSource();
            var ct = _toastCts.Token;

            ToastMessage = message;
            IsToastVisible = true;

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(6), ct);
                IsToastVisible = false;
            }
            catch (OperationCanceledException)
            {
                // Replaced by newer toast or dismissed manually
            }
        });
    }

    [RelayCommand]
    public void DismissToast()
    {
        _toastCts?.Cancel();
        IsToastVisible = false;
    }

    public void Dispose()
    {
        Loc.LanguageChanged -= OnLocalizationLanguageChanged;
        _stagingCacheCts?.Cancel();
        _stagingCacheCts?.Dispose();
        _trashSizeCts?.Cancel();
        _trashSizeCts?.Dispose();
        Scheduler.Dispose();
        HangWatchdog.Dispose();
        DiscordBot.Dispose();
        ProcessManager.Dispose();
        MinecraftLoaderInstaller.Dispose();
        MinecraftAccessList.Dispose();
        ArtworkService.ArtworkUpdated -= OnArtworkUpdated;
        ArtworkService.Dispose();
    }
}

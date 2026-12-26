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
using OttenHost.Core.Localization;
using OttenHost.Core.Models;
using OttenHost.Core.Search;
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
                return Servers.Any(s => s.IsSteamCmdGame && s.Game.SteamAppId > 0);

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
    public sealed record UiLanguageOption(string Code, string Label);
    public sealed record ThemePresetOption(AppThemePreset Preset, string Label);
    public sealed record StagingSyncModeOption(SteamStagingSyncMode Mode, string Label);

    public IReadOnlyList<StagingSyncModeOption> StagingSyncModeOptions =>
    [
        new(SteamStagingSyncMode.DeltaCopy, Loc.Get("Settings_StagingMode_DeltaCopy")),
        new(SteamStagingSyncMode.Hardlink, Loc.Get("Settings_StagingMode_Hardlink"))
    ];

    public SteamStagingSyncMode SelectedStagingSyncMode
    {
        get => Settings.SteamStagingSyncMode;
        set
        {
            if (Settings.SteamStagingSyncMode == value)
                return;

            Settings.SteamStagingSyncMode = value;
            DataStore.SaveSettings(Settings);
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<ThemePresetOption> ThemePresetOptions =>
    [
        new(AppThemePreset.Midnight, Loc.Get("Theme_Midnight")),
        new(AppThemePreset.ObsidianCarbon, Loc.Get("Theme_ObsidianCarbon")),
        new(AppThemePreset.EmeraldModpack, Loc.Get("Theme_EmeraldModpack")),
        new(AppThemePreset.CrimsonForge, Loc.Get("Theme_CrimsonForge")),
        new(AppThemePreset.AmethystDusk, Loc.Get("Theme_AmethystDusk")),
        new(AppThemePreset.NordicFrost, Loc.Get("Theme_NordicFrost")),
        new(AppThemePreset.Custom, Loc.Get("Theme_Custom"))
    ];

    public IReadOnlyList<string> AccentSwatches => ThemePaletteEngine.AccentSwatches;
    public IReadOnlyList<string> CanvasSwatches => ThemePaletteEngine.CanvasSwatches;
    public IReadOnlyList<string> SurfaceSwatches => ThemePaletteEngine.SurfaceSwatches;
    public IReadOnlyList<string> SidebarSwatches => ThemePaletteEngine.SidebarSwatches;

    public AppThemePreset SelectedThemePreset
    {
        get => Settings.ThemePreset;
        set
        {
            if (Settings.ThemePreset == value)
                return;

            Settings.ThemePreset = value;
            Settings.CustomTheme ??= new CustomThemeColors();
            DataStore.SaveSettings(Settings);
            ThemeService.ApplyTheme(value, Settings.CustomTheme);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCustomThemeSelected));
        }
    }

    public bool IsCustomThemeSelected => Settings.ThemePreset == AppThemePreset.Custom;

    [ObservableProperty] private string _customAccentHex = "#3B82F6";
    [ObservableProperty] private string _customCanvasHex = "#0B0F19";
    [ObservableProperty] private string _customSurfaceHex = "#161F33";
    [ObservableProperty] private string _customSidebarHex = "#111827";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomThemeHexError))]
    private string _customThemeHexError = string.Empty;
    public bool HasCustomThemeHexError => !string.IsNullOrWhiteSpace(CustomThemeHexError);
    private bool _suppressCustomThemeApply;

    partial void OnCustomAccentHexChanged(string value) => ApplyCustomThemeInput();
    partial void OnCustomCanvasHexChanged(string value) => ApplyCustomThemeInput();
    partial void OnCustomSurfaceHexChanged(string value) => ApplyCustomThemeInput();
    partial void OnCustomSidebarHexChanged(string value) => ApplyCustomThemeInput();

    private void SyncCustomThemeFieldsFromSettings()
    {
        _suppressCustomThemeApply = true;
        try
        {
            Settings.CustomTheme ??= new CustomThemeColors();
            CustomAccentHex = Settings.CustomTheme.AccentHex;
            CustomCanvasHex = Settings.CustomTheme.CanvasHex;
            CustomSurfaceHex = Settings.CustomTheme.SurfaceHex;
            CustomSidebarHex = Settings.CustomTheme.SidebarHex;
            CustomThemeHexError = string.Empty;
        }
        finally
        {
            _suppressCustomThemeApply = false;
        }
    }

    private void ApplyCustomThemeInput()
    {
        if (_suppressCustomThemeApply)
            return;

        if (!ThemePaletteEngine.TryNormalizeHex(CustomAccentHex, out var accent) ||
            !ThemePaletteEngine.TryNormalizeHex(CustomCanvasHex, out var canvas) ||
            !ThemePaletteEngine.TryNormalizeHex(CustomSurfaceHex, out var surface) ||
            !ThemePaletteEngine.TryNormalizeHex(CustomSidebarHex, out var sidebar))
        {
            CustomThemeHexError = Loc.Get("Theme_InvalidHexError");
            return;
        }

        CustomThemeHexError = string.Empty;
        Settings.CustomTheme ??= new CustomThemeColors();
        Settings.CustomTheme.AccentHex = accent;
        Settings.CustomTheme.CanvasHex = canvas;
        Settings.CustomTheme.SurfaceHex = surface;
        Settings.CustomTheme.SidebarHex = sidebar;
        Settings.ThemePreset = AppThemePreset.Custom;
        DataStore.SaveSettings(Settings);
        ThemeService.ApplyTheme(AppThemePreset.Custom, Settings.CustomTheme);
        OnPropertyChanged(nameof(SelectedThemePreset));
        OnPropertyChanged(nameof(IsCustomThemeSelected));
    }

    [RelayCommand]
    public void PickCustomColor(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
            return;

        var parts = spec.Split('|');
        if (parts.Length != 2 || !ThemePaletteEngine.TryNormalizeHex(parts[1], out var hex))
            return;

        switch (parts[0])
        {
            case "Accent": CustomAccentHex = hex; break;
            case "Canvas": CustomCanvasHex = hex; break;
            case "Surface": CustomSurfaceHex = hex; break;
            case "Sidebar": CustomSidebarHex = hex; break;
        }
    }

    [RelayCommand]
    public void ResetCustomTheme()
    {
        Settings.CustomTheme = new CustomThemeColors();
        Settings.ThemePreset = AppThemePreset.Midnight;
        SyncCustomThemeFieldsFromSettings();
        DataStore.SaveSettings(Settings);
        ThemeService.ApplyTheme(AppThemePreset.Midnight, Settings.CustomTheme);
        OnPropertyChanged(nameof(SelectedThemePreset));
        OnPropertyChanged(nameof(IsCustomThemeSelected));
        ShowToast(Loc.Get("Theme_ResetToast"));
    }

    public IReadOnlyList<UiLanguageOption> UiLanguageOptions { get; } =
    [
        new(LanguageResolver.Auto, "Auto (System)"),
        new(LanguageResolver.German, "Deutsch"),
        new(LanguageResolver.English, "English")
    ];

    public string SelectedUiLanguage
    {
        get => LanguageResolver.NormalizeSetting(Settings.UiLanguage);
        set
        {
            var normalized = LanguageResolver.NormalizeSetting(value);
            if (string.Equals(Settings.UiLanguage, normalized, StringComparison.OrdinalIgnoreCase))
                return;

            Settings.UiLanguage = normalized;
            DataStore.SaveSettings(Settings);
            Loc.ApplyLanguage(normalized);
            OnPropertyChanged();
            OnPropertyChanged(nameof(FilterAllLabel));
            OnPropertyChanged(nameof(FilterOnlineLabel));
            OnPropertyChanged(nameof(FilterOfflineLabel));
            OnPropertyChanged(nameof(SteamCmdStatusText));
            OnPropertyChanged(nameof(DataModeBadge));
            OnPropertyChanged(nameof(BulkUpdateButtonLabel));
            OnPropertyChanged(nameof(TrashNavLabel));
            OnPropertyChanged(nameof(SidebarExpandToolTip));
            OnPropertyChanged(nameof(DashboardSortOptions));
            OnPropertyChanged(nameof(ThemePresetOptions));
            OnPropertyChanged(nameof(StagingSyncModeOptions));
            if (!IsAppUpdateAvailable && AvailableUpdateInfo is null)
                AppUpdateStatusText = Loc.Get("Main_UpdateSource");
            if (!Settings.DiscordBot.Enabled)
                DiscordBotStatus = Loc.Get("Common_Disabled");

            var allTab = DashboardGameTabs.FirstOrDefault(t => string.Equals(t.GameId, "ALL", StringComparison.OrdinalIgnoreCase));
            allTab?.SetDisplayName(Loc.Get("Common_All"));

            foreach (var srv in Servers)
                srv.NotifyStatusLocalized();
            foreach (var item in TrashedServers)
                item.NotifyLocalized();
            Archives.NotifyLocalized();
        }
    }

    public string AppVersion => $"v{AppUpdateService.GetCurrentAppVersion(typeof(MainViewModel).Assembly)}";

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
            ShowToast);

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
    }

    partial void OnSelectedServerChanged(ServerCardViewModel? value)
    {
        foreach (var srv in Servers)
            srv.IsSelected = ReferenceEquals(srv, value);
        OnPropertyChanged(nameof(IsServerDetailActive));
    }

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
    public Task EnsureOrRepairSteamCmdAsync()
    {
        var tcs = new TaskCompletionSource();
        BackgroundTasks.StartJob("SteamCMD prüfen / laden", "SteamCMD", isCancellable: true, async (reporter, ct) =>
        {
            try
            {
                reporter.Report(5, "Prüfe / lade SteamCMD...");
                var prog = new Progress<SteamCmdProgress>(p => reporter.Report(p.Percent, p.Message));
                await SteamCmd.EnsureSteamCmdAsync(prog, null, ct);
                await _dispatcher.InvokeAsync(() =>
                {
                    IsSteamCmdInstalled = SteamCmd.IsInstalled;
                    ShowToast("SteamCMD ist bereit.");
                });
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() => ShowToast("SteamCMD-Prüfung abgebrochen."));
            }
            catch (Exception ex)
            {
                await _dispatcher.InvokeAsync(() =>
                    DarkMessageDialog.Show($"SteamCMD-Fehler:\n{ex.Message}", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error));
            }
            finally
            {
                tcs.TrySetResult();
            }
        });
        return tcs.Task;
    }

    [RelayCommand]
    public void SaveGlobalSettings()
    {
        DataStore.SaveSettings(Settings);
        try
        {
            AutostartService.Apply(Settings.StartWithWindows, Settings.StartMinimizedToTray, Paths.IsPortable);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Autostart", $"Windows-Autostart konnte nicht aktualisiert werden: {ex.Message}");
        }

        if (Settings.DiscordBot.Enabled)
            DiscordBot.Start(Settings.DiscordBot, this);
        else
            DiscordBot.Stop();

        DarkMessageDialog.Show("Globale Einstellungen gespeichert.", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Information);
    }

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
    public void OpenLogsFolder()
    {
        Directory.CreateDirectory(Paths.LogsDir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = Paths.LogsDir,
            UseShellExecute = true
        });
    }

    [RelayCommand]
    public void ExportDiagnostics()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Diagnose-ZIP speichern (ohne Passwörter)",
            Filter = "ZIP-Archiv (*.zip)|*.zip",
            FileName = $"OttenHost-Diagnose-{DateTime.Now:yyyy-MM-dd_HH-mm}.zip",
            DefaultExt = ".zip"
        };

        if (dlg.ShowDialog() != true)
            return;

        try
        {
            DiagnosticsExport.CreateDiagnosticsZip(
                dlg.FileName,
                Settings,
                Servers.Select(s => s.Profile),
                PortConflicts.ToList(),
                IsSteamCmdInstalled,
                AppVersion);

            ShowToast($"Diagnose-ZIP gespeichert: {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            AppLog.Error("Diagnostics", "Diagnose-Export fehlgeschlagen.", ex);
            DarkMessageDialog.Show($"Diagnose-ZIP konnte nicht erstellt werden:\n{ex.Message}", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    public async Task TestDiscordWebhookAsync()
    {
        if (string.IsNullOrWhiteSpace(Settings.DiscordWebhook.WebhookUrl))
        {
            DarkMessageDialog.Show("Bitte gib zuerst eine Discord-Webhook-URL ein.", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await DiscordWebhook.SendTestMessageAsync(Settings.DiscordWebhook.WebhookUrl);
        DarkMessageDialog.Show("Test-Webhook wurde gesendet (prüfe deinen Discord-Kanal).", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    [RelayCommand]
    public void ReloadCustomGames()
    {
        Registry.ReloadCustomManifests();
        ReloadRegisteredGames();
        if (Registry.LoadErrors.Count > 0)
        {
            DarkMessageDialog.Show("Hinweise beim Laden von Game-Manifesten:\n" + string.Join('\n', Registry.LoadErrors),
                "OttenHost", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    [RelayCommand]
    public void OpenCustomGamesFolder()
    {
        Directory.CreateDirectory(Paths.CustomGamesDir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = Paths.CustomGamesDir,
            UseShellExecute = true
        });
    }

    [RelayCommand]
    public void OpenDataFolder()
    {
        Paths.EnsureDirectoriesExist();
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = Paths.DataRoot,
            UseShellExecute = true
        });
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
            recordManualBackup: (id, createdAt) => Scheduler.RecordManualBackup(id, createdAt));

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
        var hasSteamCmdServer = Servers.Any(s => s.IsSteamCmdGame && s.Game.SteamAppId > 0);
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
                usesSteamCmd: first.IsSteamCmdGame && first.Game.SteamAppId > 0,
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

    [RelayCommand]
    public void ArchiveSelectedServer()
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

    [RelayCommand]
    public async Task BackupTabServersAsync()
    {
        var targets = FilteredDashboardServers.ToList();
        if (targets.Count == 0)
        {
            ShowToast("Keine Server im aktuellen Tab zum Sichern vorhanden.");
            return;
        }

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
    public Task CheckAppUpdatesManualAsync() => CheckAppUpdatesAsync(showUpToDateToast: true);

    public async Task CheckAppUpdatesAsync(bool showUpToDateToast)
    {
        var repo = AppUpdateService.ResolveRepository(Settings.GitHubUpdateRepository);

        try
        {
            AppUpdateStatusText = $"Prüfe {repo}...";
            var info = await AppUpdateService.CheckForUpdateAsync(repo, AppVersion).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                Settings.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
                DataStore.SaveSettings(Settings);

                AvailableUpdateInfo = info;
                if (info.IsUpdateAvailable)
                {
                    if (!showUpToDateToast && !AppUpdateService.ShouldNotifyUpdate(info, Settings.SkippedUpdateVersion))
                    {
                        IsAppUpdateAvailable = false;
                        AppUpdateStatusText = $"Update {info.TagName} übersprungen (manuelle Prüfung möglich).";
                        return;
                    }

                    if (showUpToDateToast &&
                        !string.IsNullOrWhiteSpace(Settings.SkippedUpdateVersion) &&
                        !AppUpdateService.ShouldNotifyUpdate(info, Settings.SkippedUpdateVersion))
                    {
                        Settings.SkippedUpdateVersion = string.Empty;
                        DataStore.SaveSettings(Settings);
                    }

                    IsAppUpdateAvailable = true;
                    AvailableUpdateBannerText = Loc.Format("Update_BannerAvailable", info.TagName, AppVersion);
                    var localizedNotes = ReleaseNotesLocalizer.ExtractForLanguage(info.ReleaseNotes, Loc.CurrentLanguageCode);
                    var cleanedPreview = AppUpdateService.FormatReleaseNotesForPlainText(localizedNotes, maxLines: 2);
                    AvailableUpdateNotesPreview = cleanedPreview.Length > 240
                        ? cleanedPreview[..237].TrimEnd() + "..."
                        : cleanedPreview;
                    AppUpdateStatusText = AvailableUpdateBannerText;
                }
                else
                {
                    IsAppUpdateAvailable = false;
                    AvailableUpdateNotesPreview = string.Empty;
                    AppUpdateStatusText = $"Aktuell ({AppVersion}, letztes Release: {info.TagName} über {repo})";
                    if (showUpToDateToast)
                        ShowToast($"OttenHost ist auf dem neuesten Stand ({AppVersion}).");
                }
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("AppUpdate", $"Update-Check gegen '{repo}' fehlgeschlagen: {ex.Message}");
            await _dispatcher.InvokeAsync(() =>
            {
                AppUpdateStatusText = $"Update-Prüfung fehlgeschlagen: {ex.Message}";
                if (showUpToDateToast)
                    ShowToast(AppUpdateStatusText);
            });
        }
    }

    [RelayCommand]
    public void DismissUpdateBanner() => IsAppUpdateAvailable = false;

    [RelayCommand]
    public void SkipAvailableUpdate()
    {
        if (AvailableUpdateInfo is null)
            return;

        Settings.SkippedUpdateVersion = !string.IsNullOrWhiteSpace(AvailableUpdateInfo.TagName)
            ? AvailableUpdateInfo.TagName
            : AvailableUpdateInfo.LatestVersion;
        DataStore.SaveSettings(Settings);
        IsAppUpdateAvailable = false;
        ShowToast($"Update {Settings.SkippedUpdateVersion} wird bei automatischen Prüfungen übersprungen.");
    }

    [RelayCommand]
    public void OpenUpdateReleaseNotes()
    {
        var info = AvailableUpdateInfo;
        if (info is null)
            return;

        var localizedNotes = ReleaseNotesLocalizer.ExtractForLanguage(info.ReleaseNotes, Loc.CurrentLanguageCode);
        var notes = string.IsNullOrWhiteSpace(localizedNotes)
            ? Loc.Get("Update_ReleaseNotesEmpty")
            : AppUpdateService.FormatReleaseNotesForPlainText(localizedNotes);

        var res = DarkMessageDialog.Show(
            $"{notes}\n\n{Loc.Get("Update_OpenInBrowserQuestion")}",
            Loc.Format("Update_ReleaseNotesTitle", info.TagName),
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (res == MessageBoxResult.Yes && !string.IsNullOrWhiteSpace(info.ReleaseUrl))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = info.ReleaseUrl,
                UseShellExecute = true
            });
        }
    }

    [RelayCommand]
    public async Task ApplyAppUpdateAsync()
    {
        if (AvailableUpdateInfo is null || !AvailableUpdateInfo.IsUpdateAvailable)
            return;

        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            DarkMessageDialog.Show(Loc.Get("Update_SelfUpdateExeOnly"), Loc.Get("Update_Title"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (string.Equals(Path.GetFileNameWithoutExtension(currentExe), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            DarkMessageDialog.Show(Loc.Get("Update_SelfUpdateDevSkipped"), Loc.Get("Update_Title"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var info = AvailableUpdateInfo;
        var stagingDir = Path.Combine(Paths.DataRoot, "updates");
        var tcs = new TaskCompletionSource();
        AppUpdateDownloadResult? downloadResult = null;

        BackgroundTasks.StartJob(Loc.Format("Update_JobTitle", info.TagName), Loc.Get("Update_Title"), isCancellable: true, async (reporter, ct) =>
        {
            try
            {
                var prog = new Progress<(double Percent, string Status)>(p => reporter.Report(p.Percent, p.Status));
                downloadResult = await AppUpdateService.DownloadAndVerifyUpdateAsync(info, stagingDir, prog, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() => ShowToast(Loc.Get("Update_DownloadCancelled")));
            }
            catch (Exception ex)
            {
                AppLog.Error("AppUpdate", "App update download/verification failed.", ex);
                await _dispatcher.InvokeAsync(() =>
                    DarkMessageDialog.Show(Loc.Format("Update_FailedMsg", ex.Message), Loc.Get("Update_Title"), MessageBoxButton.OK, MessageBoxImage.Error));
            }
            finally
            {
                tcs.TrySetResult();
            }
        });

        await tcs.Task;
        if (downloadResult is not { Verified: true })
            return;

        var localizedNotes = ReleaseNotesLocalizer.ExtractForLanguage(info.ReleaseNotes, Loc.CurrentLanguageCode);
        var compactNotes = AppUpdateService.FormatReleaseNotesForPlainText(localizedNotes, maxLines: 8);
        var notesSection = string.IsNullOrWhiteSpace(compactNotes)
            ? string.Empty
            : $"\n\n{Loc.Format("Update_SummaryHeader", info.TagName)}\n{compactNotes}";

        var runningNote = ProcessManager.HasAnyRunningServer()
            ? $"\n\n{Loc.Get("Update_RunningServersNote")}"
            : string.Empty;

        var (confirmed, _) = ConfirmActionDialog.Show(
            Application.Current.MainWindow,
            title: Loc.Get("Update_ReadyTitle"),
            header: Loc.Format("Update_ReadyHeader", info.TagName),
            message: Loc.Format("Update_ReadyMessage", downloadResult.ActualSha256, notesSection, runningNote),
            confirmButtonText: Loc.Get("Update_RestartInstallBtn"),
            isDanger: false);

        if (!confirmed)
            return;

        AppUpdateService.LaunchSelfUpdateHelper(currentExe, downloadResult.StagedExePath, Environment.ProcessId);
        Application.Current.Shutdown();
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
            .Where(s => s.IsSteamCmdGame && s.Game.SteamAppId > 0)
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

                    if (groupCards.Count >= 2)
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

    public void Dispose()
    {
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

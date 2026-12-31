using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OttenHost.Controls;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services;
using OttenHost.Services.Automation;
using OttenHost.Services.Backup;
using OttenHost.Services.Config;
using OttenHost.Services.Firewall;
using OttenHost.Services.Java;
using OttenHost.Services.Process;
using OttenHost.Services.RemoteAdmin;
using OttenHost.Services.SteamCmd;
using OttenHost.Services.Storage;
using OttenHost.Services.Tasks;
using OttenHost.Services.Validation;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public enum ConsoleLogFilterMode
{
    All,
    WarningsAndErrors,
    RconAndSystem
}

public sealed partial class ServerCardViewModel : ObservableObject
{
    private readonly Dispatcher _dispatcher;
    private readonly ServerProcessManager _processManager;
    private readonly BackupService _backupService;
    private readonly RemoteAdminRouter _remoteAdmin;
    private readonly SteamCmdService _steamCmd;
    private readonly Action _saveProfiles;
    private readonly BackgroundTaskService _backgroundTasks;
    private readonly ProfileConfigSyncService _syncService;
    private readonly Action<string> _showToast;
    private readonly Action _refreshPortConflicts;
    private readonly Action<ServerCardViewModel>? _openSaveAsBlueprint;
    private readonly PortConflictService _portConflicts;
    private readonly Func<IReadOnlyList<ServerProfile>> _getAllProfiles;
    private readonly Func<string, IGameDefinition?> _resolveGame;
    private readonly WindowsFirewallService? _firewallService;
    private readonly JavaRuntimeService? _javaRuntime;
    private readonly Action<ServerCardViewModel>? _openMinecraftMigration;
    private readonly Action<ServerCardViewModel>? _openMinecraftLoaderInstall;
    private readonly Action? _onPinChanged;
    private readonly Func<ServerProfile, BackupScheduleStatus>? _getBackupStatus;
    private readonly Action<string, DateTimeOffset?>? _recordManualBackup;
    private readonly DiskSpacePreflightService _diskSpacePreflight;
    private readonly ConcurrentQueue<LogLine> _pendingLogs = new();
    private int _logFlushScheduled;
    private SteamCmdProgress? _pendingSteamCmdProgress;
    private int _steamCmdProgressFlushScheduled;
    private int _steamCmdSessionVersion;
    private bool _isStartInProgress;

    public sealed record JavaOptionItem(int MajorVersion, string Label);
    public IReadOnlyList<JavaOptionItem> JavaVersionOptions =>
    [
        new(0, Loc.Get("Mc_JavaOpt_Auto")),
        new(17, Loc.Get("Mc_JavaOpt_17")),
        new(21, Loc.Get("Mc_JavaOpt_21")),
        new(25, Loc.Get("Mc_JavaOpt_25"))
    ];
    public IReadOnlyList<MinecraftJvmPresetOption> JvmPresetOptions =>
    [
        new(MinecraftJvmPresets.Default, Loc.Get("Mc_JvmPreset_Default_Label"), Loc.Get("Mc_JvmPreset_Default_Desc")),
        new(MinecraftJvmPresets.AikarsFlags, Loc.Get("Mc_JvmPreset_AikarsFlags_Label"), Loc.Get("Mc_JvmPreset_AikarsFlags_Desc")),
        new(MinecraftJvmPresets.GenerationalZgc, Loc.Get("Mc_JvmPreset_GenerationalZgc_Label"), Loc.Get("Mc_JvmPreset_GenerationalZgc_Desc")),
        new(MinecraftJvmPresets.Java25Compact, Loc.Get("Mc_JvmPreset_Java25Compact_Label"), Loc.Get("Mc_JvmPreset_Java25Compact_Desc"))
    ];
    public IReadOnlyList<string> SteamBranchOptions { get; } = ["", "experimental"];

    public string SelectedJvmPreset
    {
        get => MinecraftJvmPresets.Normalize(Profile.JvmPreset);
        set
        {
            var normalized = MinecraftJvmPresets.Normalize(value);
            if (!string.Equals(Profile.JvmPreset, normalized, StringComparison.Ordinal))
            {
                Profile.JvmPreset = normalized;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SelectedJvmPresetDescription));
                MarkProfileDirty();
            }
        }
    }

    public string SelectedJvmPresetDescription =>
        JvmPresetOptions.FirstOrDefault(p => string.Equals(p.Key, SelectedJvmPreset, StringComparison.OrdinalIgnoreCase))?.Description
        ?? JvmPresetOptions[0].Description;

    public ServerProfile Profile { get; }
    public IGameDefinition Game { get; }
    public IReadOnlyList<string> AvailableMaps => Game.AvailableMaps;
    public ObservableCollection<string> PortConflictMessages { get; } = [];

    [ObservableProperty] private ServerStatus _status = ServerStatus.Offline;
    [ObservableProperty] private int? _processId;
    [ObservableProperty] private double _cpuPercent;
    [ObservableProperty] private double _memoryMb;
    [ObservableProperty] private int? _playerCount;
    [ObservableProperty] private bool _updateAvailable;
    [ObservableProperty] private string? _latestBuildId;
    [ObservableProperty] private string? _lastError;
    [ObservableProperty] private DateTimeOffset? _startedAt;
    [ObservableProperty] private bool _hasPortConflict;
    [ObservableProperty] private string _portConflictSummary = string.Empty;
    [ObservableProperty] private bool _isSteamCmdBusy;
    [ObservableProperty] private bool _isInstalling;
    [ObservableProperty] private bool _isArchiving;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private double _steamCmdProgressPercent;
    [ObservableProperty] private bool _isSteamCmdIndeterminate;
    [ObservableProperty] private string _steamCmdStage = string.Empty;
    [ObservableProperty] private string _steamCmdStatusText = string.Empty;
    [ObservableProperty] private string? _activeSteamCmdJobId;

    public string SteamCmdPercentDisplay => IsSteamCmdIndeterminate ? "…" : SteamCmdService.FormatPercent(SteamCmdProgressPercent);
    public string SteamCmdBannerTitle => IsInstalling ? Loc.Get("Detail_Banner_Installing") : Loc.Get("Detail_Banner_Updating");
    public bool CanCancelSteamCmdJob => IsSteamCmdBusy && !string.IsNullOrWhiteSpace(ActiveSteamCmdJobId);
    public bool SecretNeedsReentry => Profile.SecretNeedsReentry;

    [ObservableProperty] private string _lastBackupDisplay = Loc.Get("Backup_Status_None");
    [ObservableProperty] private string _nextBackupDisplay = Loc.Get("Backup_Status_Disabled");
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastBackupError))]
    private string _lastBackupError = string.Empty;
    public bool HasLastBackupError => !string.IsNullOrWhiteSpace(LastBackupError);
    public bool HasBackups => Backups.Count > 0;
    public bool HasNoBackups => Backups.Count == 0;

    public void RefreshBackupStatus()
    {
        var status = _getBackupStatus?.Invoke(Profile);
        var lastUtc = status?.LastBackupUtc ?? Backups.FirstOrDefault()?.CreatedAt.ToUniversalTime();

        LastBackupDisplay = lastUtc.HasValue
            ? lastUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
            : Loc.Get("Backup_Status_None");

        if (!Profile.BackupSchedule.Enabled)
        {
            NextBackupDisplay = Loc.Get("Backup_Status_Disabled");
        }
        else if (status?.NextBackupUtc is { } nextUtc)
        {
            NextBackupDisplay = nextUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        }
        else if (Profile.BackupSchedule.OnlyWhenRunning && Status != ServerStatus.Online)
        {
            NextBackupDisplay = Loc.Get("Backup_Status_WhenRunning");
        }
        else
        {
            NextBackupDisplay = Loc.Get("Backup_Status_NotScheduled");
        }

        LastBackupError = status?.LastError ?? string.Empty;
        OnPropertyChanged(nameof(HasBackups));
        OnPropertyChanged(nameof(HasNoBackups));
    }

    public void NotifyStatusLocalized()
    {
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(WhitelistTabHeader));
        OnPropertyChanged(nameof(OpsTabHeader));
        OnPropertyChanged(nameof(BansTabHeader));
        OnPropertyChanged(nameof(JvmPresetOptions));
        OnPropertyChanged(nameof(SelectedJvmPreset));
        OnPropertyChanged(nameof(SelectedJvmPresetDescription));
        OnPropertyChanged(nameof(JavaVersionOptions));
        OnPropertyChanged(nameof(BackupIntervalPresets));
        OnPropertyChanged(nameof(SelectedBackupIntervalPreset));
        OnPropertyChanged(nameof(RecommendedJavaDisplay));
        OnPropertyChanged(nameof(MinecraftLoaderInfoDisplay));
        OnPropertyChanged(nameof(PinButtonToolTip));
        OnPropertyChanged(nameof(SteamCmdBannerTitle));
        ProfileSaveStatus = HasUnsavedProfileChanges ? Loc.Get("Detail_SaveStatus_Unsaved") : Loc.Get("Detail_SaveStatus_Saved");
        if (SupportsMods)
            ModStatusMessage = Loc.Format("Mods_AsaCountStatus", AsaModItems.Count, AsaModItems.Count(m => m.Enabled));
        else if (SupportsJavaRuntime)
            ModStatusMessage = Loc.Format("Mods_McCountStatus", MinecraftMods.Count(m => m.IsEnabled), MinecraftMods.Count(m => !m.IsEnabled));
        if (!HasOnlinePlayers && !IsRefreshingPlayers)
            LastPlayerRefreshDisplay = IsRunningOrStarting ? Loc.Get("Mon_PlayersNotQueried") : Loc.Get("Mon_PlayersOffline");
        RefreshBackupStatus();
        ConfigEditor.NotifyLanguageChanged();
    }

    [ObservableProperty] private string _logFilter = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLogFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsLogFilterWarningsAndErrors))]
    [NotifyPropertyChangedFor(nameof(IsLogFilterRconAndSystem))]
    private ConsoleLogFilterMode _logFilterMode = ConsoleLogFilterMode.All;
    [ObservableProperty] private bool _autoScrollLogs = true;

    public bool IsLogFilterAll => LogFilterMode == ConsoleLogFilterMode.All;
    public bool IsLogFilterWarningsAndErrors => LogFilterMode == ConsoleLogFilterMode.WarningsAndErrors;
    public bool IsLogFilterRconAndSystem => LogFilterMode == ConsoleLogFilterMode.RconAndSystem;
    [ObservableProperty] private string _consoleInput = string.Empty;
    [ObservableProperty] private bool _validateNextUpdate;
    [ObservableProperty] private string _quickCommandArg = string.Empty;
    [ObservableProperty] private string _newBackupNote = string.Empty;
    [ObservableProperty] private bool _hasUnsavedProfileChanges;
    [ObservableProperty] private string _profileSaveStatus = Loc.Get("Detail_SaveStatus_Saved");

    public sealed record BackupIntervalPreset(string Label, int Minutes);
    public IReadOnlyList<BackupIntervalPreset> BackupIntervalPresets =>
    [
        new(Loc.Get("Backup_Preset_15m"), 15),
        new(Loc.Get("Backup_Preset_30m"), 30),
        new(Loc.Get("Backup_Preset_1h"), 60),
        new(Loc.Get("Backup_Preset_6h"), 360),
        new(Loc.Get("Backup_Preset_24h"), 1440),
        new(Loc.Get("Backup_Preset_Custom"), -1)
    ];

    public BackupIntervalPreset SelectedBackupIntervalPreset
    {
        get => BackupIntervalPresets.FirstOrDefault(p => p.Minutes == Profile.BackupSchedule.IntervalMinutes)
               ?? BackupIntervalPresets[^1];
        set
        {
            if (value is not null && value.Minutes > 0 && Profile.BackupSchedule.IntervalMinutes != value.Minutes)
            {
                Profile.BackupSchedule.IntervalMinutes = value.Minutes;
                OnPropertyChanged();
                OnPropertyChanged(nameof(BackupIntervalMinutes));
                _saveProfiles();
                RefreshBackupStatus();
            }
        }
    }

    public int BackupIntervalMinutes
    {
        get => Profile.BackupSchedule.IntervalMinutes;
        set
        {
            if (Profile.BackupSchedule.IntervalMinutes != value)
            {
                Profile.BackupSchedule.IntervalMinutes = Math.Max(1, value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(SelectedBackupIntervalPreset));
                _saveProfiles();
                RefreshBackupStatus();
            }
        }
    }

    public string EffectiveBackupDirectory => _backupService.GetBackupDirectory(Profile);

    public ObservableCollection<LogLine> AllLogs { get; } = [];
    public ObservableCollection<LogLine> FilteredLogs { get; } = [];
    public ObservableCollection<BackupEntry> Backups { get; } = [];
    public ConsoleCommandHistory ConsoleHistory { get; } = new();

    public ConfigEditorViewModel ConfigEditor { get; }

    public string Id => Profile.Id;
    public string Name
    {
        get => Profile.Name;
        set
        {
            if (Profile.Name != value)
            {
                Profile.Name = value;
                OnPropertyChanged();
                _saveProfiles();
            }
        }
    }

    public bool IsPinned
    {
        get => Profile.IsPinned;
        set
        {
            if (Profile.IsPinned != value)
            {
                Profile.IsPinned = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PinButtonToolTip));
                _saveProfiles();
                _onPinChanged?.Invoke();
            }
        }
    }

    public string PinButtonToolTip => IsPinned ? Loc.Get("Dash_PinRemove") : Loc.Get("Dash_PinAdd");

    [RelayCommand]
    public void TogglePin() => IsPinned = !IsPinned;

    public string GameDisplayName => Game.DisplayName;
    public string GameShortName => Game.ShortName;
    public string GameId => Game.Id;
    public int SteamClientAppId => Game.SteamClientAppId;
    public string InstallDirectory => Profile.InstallDirectory;
    public string ExecutableRelativePath => !string.IsNullOrWhiteSpace(Profile.ExecutableOverride)
        ? Profile.ExecutableOverride
        : Game.ServerExecutableRelativePath;
    public string FallbackExecutableRelativePath => Game.FallbackExecutableRelativePath ?? string.Empty;
    public string CustomIconPath => Profile.CustomIconPath;
    public bool HasCustomIcon => !string.IsNullOrWhiteSpace(Profile.CustomIconPath);
    public bool HasCustomOrWorldIcon =>
        GameIconBadge.ArtworkService?.ResolveIconPath(GameId, SteamClientAppId, InstallDirectory, CustomIconPath) is not null;
    public string GameAccentHex => Game.AccentHex;
    public string GameIconGlyph => Game.IconGlyph;

    [RelayCommand]
    public void ChangeCustomIcon()
    {
        var service = GameIconBadge.ArtworkService;
        if (service is null)
            return;

        var dialog = new OpenFileDialog
        {
            Title = Loc.Get("Icon_PickDialogTitle"),
            Filter = Loc.Get("Icon_PickDialogFilter")
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var cachedPath = service.ImportCustomServerIcon(Profile.Id, dialog.FileName);
            Profile.CustomIconPath = cachedPath;
            _saveProfiles();
            OnPropertyChanged(nameof(CustomIconPath));
            OnPropertyChanged(nameof(HasCustomIcon));
            OnPropertyChanged(nameof(HasCustomOrWorldIcon));
            _showToast(Loc.Format("Icon_UpdatedToast", Profile.Name));
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show(
                Loc.Format("Icon_UpdateError", ex.Message),
                Loc.Get("Icon_PickDialogTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    public void ResetCustomIcon()
    {
        if (string.IsNullOrWhiteSpace(Profile.CustomIconPath))
            return;

        GameIconBadge.ArtworkService?.RemoveCustomServerIcon(Profile.CustomIconPath);
        Profile.CustomIconPath = string.Empty;
        _saveProfiles();
        OnPropertyChanged(nameof(CustomIconPath));
        OnPropertyChanged(nameof(HasCustomIcon));
        OnPropertyChanged(nameof(HasCustomOrWorldIcon));
        _showToast(Loc.Format("Icon_ResetToast", Profile.Name));
    }
    public bool SupportsSteamCmd => Game.Capabilities.SupportsSteamCmd;
    public bool UsesSteamCmd => SupportsSteamCmd;
    public bool IsSteamCmdGame => SupportsSteamCmd;
    public bool SupportsSteamStaging => Game.Capabilities.SupportsSteamStaging;
    public bool SupportsRcon => Game.Capabilities.SupportsRcon;
    public bool SupportsHttpStatusApi => Game.Capabilities.SupportsHttpStatusApi;
    public bool SupportsModLoaders => Game.Capabilities.SupportsModLoaders;
    public bool SupportsClusters => Game.Capabilities.SupportsClusters;
    public bool SupportsWorldSelection => Game.Capabilities.SupportsWorldSelection;
    public bool RequiresExternalDatabaseOptional => Game.Capabilities.RequiresExternalDatabaseOptional;
    public bool HasEditableConfigFiles => Game.ConfigFiles.Count > 0;
    public bool ShowHttpStatusPort => Game.Capabilities.SupportsHttpStatusApi && Game.DefaultHttpStatusPort > 0;
    public bool ShowServerTokenField => Game.GetProfileConfigBindings().Any(b => b.ProfileField == ProfileMirroredField.ServerToken);

    public int HttpStatusPort
    {
        get => Profile.HttpStatusPort;
        set
        {
            var clamped = Math.Clamp(value, 0, 65535);
            if (Profile.HttpStatusPort != clamped)
            {
                Profile.HttpStatusPort = clamped;
                OnPropertyChanged();
                MarkProfileDirty();
            }
        }
    }

    public string ServerToken
    {
        get => Profile.ServerToken;
        set
        {
            var normalized = value ?? string.Empty;
            if (!string.Equals(Profile.ServerToken, normalized, StringComparison.Ordinal))
            {
                Profile.ServerToken = normalized;
                OnPropertyChanged();
                MarkProfileDirty();
            }
        }
    }

    public bool SupportsMods => Game.SupportsMods;
    public bool SupportsCluster => SupportsClusters;
    public bool SupportsWebAdmin => Game.SupportsWebAdmin;
    public bool SupportsRestApi => Game.SupportsRestApi;
    public bool SupportsJavaRuntime => Game.SupportsJavaRuntime;
    public bool SupportsJavaOrModLoaders => SupportsJavaRuntime || SupportsModLoaders;
    public bool HasMaintenanceActions => SupportsSteamCmd || SupportsJavaOrModLoaders;
    public bool SupportsBetaBranch => SupportsSteamCmd && Game.SupportsBetaBranch;
    public bool SupportsSatisfactoryApi => Game.SupportsSatisfactoryApi;
    public bool IsTelnetGame => SupportsRcon && Game.PrimaryRemoteAdmin == RemoteAdminProtocol.Telnet;
    public bool IsRconSupported => SupportsRcon && (Game.PrimaryRemoteAdmin == RemoteAdminProtocol.SourceRcon || Game.SecondaryRemoteAdmin == RemoteAdminProtocol.SourceRcon);

    public string RecommendedJavaDisplay
    {
        get
        {
            var recommended = JavaRuntimeService.RecommendJavaMajorVersion(
                Profile.MinecraftVersion,
                Profile.MinecraftLoader,
                Profile.InstallDirectory,
                Profile.Name);

            var reason = MinecraftLoaderInspector.RequiresJava25FromDirectory(Profile.InstallDirectory)
                ? "(UseCompactObjectHeaders / 26.1+)"
                : string.IsNullOrWhiteSpace(Profile.MinecraftVersion)
                    ? Loc.Get("Mc_JavaReasonDefault")
                    : Loc.Format("Mc_JavaReasonForVersion", Profile.MinecraftVersion);

            return Loc.Format("Mc_JavaRecommended", recommended, reason);
        }
    }

    public string MinecraftLoaderInfoDisplay =>
        string.IsNullOrWhiteSpace(Profile.MinecraftLoader)
            ? Loc.Get("Mc_LoaderAutoDetect")
            : $"{Profile.MinecraftLoader}" + (string.IsNullOrWhiteSpace(Profile.MinecraftVersion) ? string.Empty : $" · MC {Profile.MinecraftVersion}");

    public string PlayerCountDisplay => PlayerCount.HasValue ? $"{PlayerCount}/{Profile.MaxPlayers}" : $"-/{Profile.MaxPlayers}";
    public string LivePlayerPillDisplay => PlayerCount.HasValue ? $"{PlayerCount}/{Profile.MaxPlayers}" : $"0/{Profile.MaxPlayers}";
    public string MemoryDisplay => MemoryMb > 0 ? $"{MemoryMb:F0} MB" : (IsRunningOrStarting ? "0 MB" : "-");
    public string CpuDisplay => CpuPercent > 0 ? $"{CpuPercent:F1} %" : (IsRunningOrStarting ? "0.0 %" : "-");
    public string UptimeDisplay => IsRunningOrStarting && StartedAt.HasValue
        ? ServerRuntimeState.FormatUptime(DateTimeOffset.UtcNow - StartedAt.Value)
        : "-";
    public bool IsRunningOrStarting => Status is ServerStatus.Online or ServerStatus.Starting;
    public bool CanStart => !IsArchiving && Status is ServerStatus.Offline or ServerStatus.Error;
    public bool CanStop => Status is ServerStatus.Online or ServerStatus.Starting or ServerStatus.Stopping;
    public bool CanModifyOrArchive => !IsArchiving;
    public string WebAdminUrl => $"http://127.0.0.1:{Profile.WebAdminPort}";

    public IReadOnlyList<QuickCommandDefinition> QuickCommands => Game.GetQuickCommands();

    public ServerCardViewModel(
        ServerProfile profile,
        IGameDefinition game,
        Dispatcher dispatcher,
        ServerProcessManager processManager,
        BackupService backupService,
        RemoteAdminRouter remoteAdmin,
        SteamCmdService steamCmd,
        BackgroundTaskService backgroundTasks,
        ProfileConfigSyncService syncService,
        ConfigEditorViewModel configEditor,
        PortConflictService portConflicts,
        Func<IReadOnlyList<ServerProfile>> getAllProfiles,
        Func<string, IGameDefinition?> resolveGame,
        Action saveProfiles,
        Action<string> showToast,
        Action refreshPortConflicts,
        Action<ServerCardViewModel>? openSaveAsBlueprint = null,
        WindowsFirewallService? firewallService = null,
        JavaRuntimeService? javaRuntime = null,
        Action<ServerCardViewModel>? openMinecraftMigration = null,
        Services.Mods.ModManagerService? modManager = null,
        Services.Telemetry.TelemetryHistoryService? telemetryHistory = null,
        PlayerAdminService? playerAdmin = null,
        Func<AppSettings>? getSettings = null,
        bool skipInitialBackupLoad = false,
        Action? onPinChanged = null,
        Action<ServerCardViewModel>? openMinecraftLoaderInstall = null,
        MinecraftAccessListService? minecraftAccessList = null,
        Func<ServerProfile, BackupScheduleStatus>? getBackupStatus = null,
        Action<string, DateTimeOffset?>? recordManualBackup = null,
        DiskSpacePreflightService? diskSpacePreflight = null)
    {
        Profile = profile;
        Game = game;
        _dispatcher = dispatcher;
        _processManager = processManager;
        _backupService = backupService;
        _remoteAdmin = remoteAdmin;
        _steamCmd = steamCmd;
        _backgroundTasks = backgroundTasks;
        _syncService = syncService;
        ConfigEditor = configEditor;
        _portConflicts = portConflicts;
        _getAllProfiles = getAllProfiles;
        _resolveGame = resolveGame;
        _saveProfiles = saveProfiles;
        _showToast = showToast;
        _refreshPortConflicts = refreshPortConflicts;
        _openSaveAsBlueprint = openSaveAsBlueprint;
        _firewallService = firewallService;
        _javaRuntime = javaRuntime;
        _openMinecraftMigration = openMinecraftMigration;
        _openMinecraftLoaderInstall = openMinecraftLoaderInstall;
        _onPinChanged = onPinChanged;
        _getBackupStatus = getBackupStatus;
        _recordManualBackup = recordManualBackup;
        _diskSpacePreflight = diskSpacePreflight ?? new DiskSpacePreflightService();

        _validateNextUpdate = profile.ValidateOnUpdate;
        if (!skipInitialBackupLoad)
            RefreshBackups();
        else
            RefreshBackupStatus();
        ApplyRuntimeState(_processManager.GetState(profile));

        foreach (var existing in _processManager.GetLogs(profile.Id))
            AddLogInternal(existing);

        InitializeModsAndTelemetryServices(modManager, telemetryHistory, playerAdmin, getSettings, minecraftAccessList);
    }

    partial void OnLogFilterChanged(string value) => RebuildFilteredLogs();
    partial void OnLogFilterModeChanged(ConsoleLogFilterMode value) => RebuildFilteredLogs();

    [RelayCommand]
    public void SetLogFilterAll() => LogFilterMode = ConsoleLogFilterMode.All;

    [RelayCommand]
    public void SetLogFilterWarningsAndErrors() => LogFilterMode = ConsoleLogFilterMode.WarningsAndErrors;

    [RelayCommand]
    public void SetLogFilterRconAndSystem() => LogFilterMode = ConsoleLogFilterMode.RconAndSystem;

    partial void OnStartedAtChanged(DateTimeOffset? value) => OnPropertyChanged(nameof(UptimeDisplay));

    partial void OnStatusChanged(ServerStatus value)
    {
        OnPropertyChanged(nameof(IsRunningOrStarting));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(MemoryDisplay));
        OnPropertyChanged(nameof(CpuDisplay));
        OnPropertyChanged(nameof(UptimeDisplay));
        ConfigEditor.NotifyServerStateChanged();
        RefreshBackupStatus();
    }

    partial void OnPlayerCountChanged(int? value)
    {
        OnPropertyChanged(nameof(PlayerCountDisplay));
        OnPropertyChanged(nameof(LivePlayerPillDisplay));
    }
    partial void OnMemoryMbChanged(double value) => OnPropertyChanged(nameof(MemoryDisplay));
    partial void OnCpuPercentChanged(double value) => OnPropertyChanged(nameof(CpuDisplay));
    partial void OnSteamCmdProgressPercentChanged(double value) => OnPropertyChanged(nameof(SteamCmdPercentDisplay));
    partial void OnIsSteamCmdIndeterminateChanged(bool value) => OnPropertyChanged(nameof(SteamCmdPercentDisplay));
    partial void OnIsInstallingChanged(bool value) => OnPropertyChanged(nameof(SteamCmdBannerTitle));
    partial void OnIsArchivingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanModifyOrArchive));
    }
    partial void OnIsSteamCmdBusyChanged(bool value) => OnPropertyChanged(nameof(CanCancelSteamCmdJob));
    partial void OnActiveSteamCmdJobIdChanged(string? value) => OnPropertyChanged(nameof(CanCancelSteamCmdJob));

    public void BeginSteamCmdProgress(bool isInitialInstall, string initialMessage, string? jobId = null)
    {
        Interlocked.Increment(ref _steamCmdSessionVersion);
        Volatile.Write(ref _pendingSteamCmdProgress, null);
        _dispatcher.InvokeAsync(() =>
        {
            IsSteamCmdBusy = true;
            IsInstalling = isInitialInstall;
            ActiveSteamCmdJobId = jobId;
            SteamCmdProgressPercent = 0;
            IsSteamCmdIndeterminate = true;
            SteamCmdStage = isInitialInstall ? "Installation" : "Update";
            SteamCmdStatusText = initialMessage;
        });
    }

    public void ReportSteamCmdProgress(SteamCmdProgress p)
    {
        var session = Volatile.Read(ref _steamCmdSessionVersion);
        Volatile.Write(ref _pendingSteamCmdProgress, p);

        if (Interlocked.CompareExchange(ref _steamCmdProgressFlushScheduled, 1, 0) != 0)
            return;

        _ = _dispatcher.InvokeAsync(() =>
        {
            try
            {
                while (true)
                {
                    var latest = Interlocked.Exchange(ref _pendingSteamCmdProgress, null);
                    if (latest is null)
                        break;

                    if (session != Volatile.Read(ref _steamCmdSessionVersion))
                        continue;

                    if (!IsSteamCmdBusy)
                        IsSteamCmdBusy = true;

                    SteamCmdProgressPercent = Math.Clamp(latest.Percent, 0, 100);
                    IsSteamCmdIndeterminate = latest.IsIndeterminate;
                    SteamCmdStage = latest.Stage;
                    SteamCmdStatusText = latest.Message;
                }
            }
            finally
            {
                Interlocked.Exchange(ref _steamCmdProgressFlushScheduled, 0);
                if (Volatile.Read(ref _pendingSteamCmdProgress) is not null &&
                    session == Volatile.Read(ref _steamCmdSessionVersion))
                {
                    var retry = Interlocked.Exchange(ref _pendingSteamCmdProgress, null);
                    if (retry is not null)
                        ReportSteamCmdProgress(retry);
                }
            }
        }, DispatcherPriority.DataBind);
    }

    public void EndSteamCmdProgress()
    {
        Interlocked.Increment(ref _steamCmdSessionVersion);
        Volatile.Write(ref _pendingSteamCmdProgress, null);
        _dispatcher.InvokeAsync(() =>
        {
            IsSteamCmdBusy = false;
            IsInstalling = false;
            IsSteamCmdIndeterminate = false;
            SteamCmdProgressPercent = 0;
            SteamCmdStage = string.Empty;
            SteamCmdStatusText = string.Empty;
            ActiveSteamCmdJobId = null;
        });
    }

    [RelayCommand]
    public void CancelSteamCmdJob()
    {
        if (string.IsNullOrWhiteSpace(ActiveSteamCmdJobId))
            return;

        var res = DarkMessageDialog.Show(
            $"Laufenden SteamCMD-Vorgang für \"{Profile.Name}\" wirklich abbrechen?",
            "Vorgang abbrechen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (res == MessageBoxResult.Yes)
            _backgroundTasks.CancelJob(ActiveSteamCmdJobId);
    }

    public void ApplyRuntimeState(ServerRuntimeState state)
    {
        _dispatcher.InvokeAsync(() =>
        {
            Status = state.Status;
            ProcessId = state.ProcessId;
            CpuPercent = state.CpuPercent;
            MemoryMb = state.MemoryMb;
            PlayerCount = state.PlayerCount;
            if (state.UpdateAvailable)
                UpdateAvailable = true;
            if (!string.IsNullOrWhiteSpace(state.LatestBuildId))
                LatestBuildId = state.LatestBuildId;
            LastError = state.LastError;
            StartedAt = state.StartedAt;
            OnPropertyChanged(nameof(PlayerCountDisplay));
            OnPropertyChanged(nameof(UptimeDisplay));
        });
    }

    public void AppendLog(LogLine line)
    {
        _pendingLogs.Enqueue(line);
        while (_pendingLogs.Count > 4000)
            _pendingLogs.TryDequeue(out _);

        ScheduleLogFlush();
    }

    private void ScheduleLogFlush()
    {
        if (Interlocked.CompareExchange(ref _logFlushScheduled, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            await Task.Delay(100).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(FlushPendingLogs, DispatcherPriority.Background);
        });
    }

    private void FlushPendingLogs()
    {
        const int maxPerTick = 250;
        var count = 0;
        while (count < maxPerTick && _pendingLogs.TryDequeue(out var line))
        {
            AddLogInternal(line);
            count++;
        }

        Interlocked.Exchange(ref _logFlushScheduled, 0);
        if (!_pendingLogs.IsEmpty)
            ScheduleLogFlush();
    }

    private void AddLogInternal(LogLine line)
    {
        AllLogs.Add(line);
        while (AllLogs.Count > 2000)
            AllLogs.RemoveAt(0);

        if (MatchesFilter(line))
        {
            FilteredLogs.Add(line);
            while (FilteredLogs.Count > 2000)
                FilteredLogs.RemoveAt(0);
        }
    }

    private void RebuildFilteredLogs()
    {
        FilteredLogs.Clear();
        foreach (var line in AllLogs)
        {
            if (MatchesFilter(line))
                FilteredLogs.Add(line);
        }
    }

    private bool MatchesFilter(LogLine line)
        => MatchesLogFilter(line, LogFilterMode, LogFilter);

    public static bool MatchesLogFilter(LogLine line, ConsoleLogFilterMode mode, string? textFilter)
    {
        var modeMatch = mode switch
        {
            ConsoleLogFilterMode.WarningsAndErrors =>
                line.Level is LogLevel.Warning or LogLevel.Error || line.Source == LogSource.Stderr,
            ConsoleLogFilterMode.RconAndSystem =>
                line.Source is LogSource.Rcon or LogSource.System or LogSource.SteamCmd || line.Level == LogLevel.Command,
            _ => true
        };

        if (!modeMatch)
            return false;

        return string.IsNullOrWhiteSpace(textFilter)
               || line.Message.Contains(textFilter, StringComparison.OrdinalIgnoreCase)
               || line.Source.ToString().Contains(textFilter, StringComparison.OrdinalIgnoreCase);
    }

    public void NotifyLogLinesCopied(int count)
    {
        if (count <= 0)
            return;

        var template = Loc.Get("Con_CopiedToast");
        var message = string.Equals(template, "Con_CopiedToast", StringComparison.Ordinal)
            ? $"Copied {count} log line(s) to clipboard."
            : Loc.Format("Con_CopiedToast", count);
        _showToast(message);
    }

    [RelayCommand]
    public async Task StartAsync()
    {
        if (_isStartInProgress || IsArchiving)
            return;

        _isStartInProgress = true;
        try
        {
            PersistProfileOnly();
            await _processManager.StartServerAsync(Profile);
        }
        catch (OperationCanceledException)
        {
            _showToast($"Start von \"{Profile.Name}\" abgebrochen.");
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show($"Server konnte nicht gestartet werden:\n{ex.Message}", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isStartInProgress = false;
        }
    }

    [RelayCommand]
    public async Task StopAsync()
    {
        try
        {
            await _processManager.StopServerAsync(Profile, force: false);
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show($"Fehler beim Stoppen:\n{ex.Message}", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    public async Task ForceStopAsync()
    {
        try
        {
            await _processManager.StopServerAsync(Profile, force: true);
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show($"Fehler beim Beenden:\n{ex.Message}", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    public async Task RestartAsync()
    {
        if (IsArchiving)
            return;

        try
        {
            await _processManager.RestartServerAsync(Profile);
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show($"Fehler beim Neustart:\n{ex.Message}", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    public async Task UpdateViaSteamCmdAsync()
    {
        if (IsArchiving || !SupportsSteamCmd || Game.SteamAppId <= 0)
            return;

        if (IsRunningOrStarting)
        {
            DarkMessageDialog.Show("Bitte stoppe den Server vor dem SteamCMD-Update.", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!Profile.AllowSteamCmdUpdates)
        {
            var overrideConfirm = DarkMessageDialog.Show(
                "Für diese verknüpfte Server-Installation sind SteamCMD-Updates deaktiviert (z. B. um Konflikte mit dem Steam-Client zu vermeiden).\n\nTrotzdem einmalig per SteamCMD aktualisieren?",
                "SteamCMD-Updates deaktiviert",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (overrideConfirm != MessageBoxResult.Yes)
                return;
        }

        if (!await DiskSpacePreflightUi.ConfirmSteamCmdInstallOrUpdateSpaceAsync(
                _diskSpacePreflight,
                Profile.InstallDirectory,
                Game.Id))
        {
            return;
        }

        var tcs = new TaskCompletionSource();
        string? jobId = null;
        var job = _backgroundTasks.StartJob($"Update: {Profile.Name}", "Update", isCancellable: true, async (reporter, ct) =>
        {
            try
            {
                if (Profile.BackupSchedule.BackupBeforeUpdate)
                {
                    try
                    {
                        reporter.Report(0, $"Sicherheits-Backup vor Update für {Profile.Name}...", isIndeterminate: true);
                        await _backupService.CreateBackupAsync(Profile, Game, trigger: "Vor Update", note: "Automatisches Backup vor SteamCMD-Update", isServerRunning: false, cancellationToken: ct);
                        await _dispatcher.InvokeAsync(RefreshBackups);
                    }
                    catch (Exception backupEx)
                    {
                        _processManager.AppendSystemLog(Profile.Id, $"Backup vor Update übersprungen: {backupEx.Message}", LogSource.System, LogLevel.Warning);
                    }
                }

                await _dispatcher.InvokeAsync(() => _processManager.SetStatus(Profile.Id, ServerStatus.Updating));
                BeginSteamCmdProgress(isInitialInstall: false, $"Starte SteamCMD für {Profile.Name}...", jobId);
                reporter.Report(0, $"Starte SteamCMD für {Profile.Name}...", isIndeterminate: true);

                var progress = new DirectProgress<SteamCmdProgress>(p =>
                {
                    reporter.Report(p.Percent, $"{p.Stage}: {p.Message}", p.IsIndeterminate);
                    ReportSteamCmdProgress(p);
                });

                var ok = await _steamCmd.InstallOrUpdateServerAsync(
                    Profile,
                    Game,
                    ValidateNextUpdate,
                    progress,
                    line => _processManager.AppendSystemLog(Profile.Id, line, LogSource.SteamCmd),
                    ct);

                await _dispatcher.InvokeAsync(() =>
                {
                    UpdateAvailable = false;
                    _saveProfiles();
                    _processManager.SetStatus(Profile.Id, ServerStatus.Offline);
                    if (ok)
                        _showToast($"Update für \"{Profile.Name}\" abgeschlossen.");
                    else
                        DarkMessageDialog.Show("SteamCMD-Update wurde mit Fehlern beendet. Prüfe die Konsole.", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Warning);
                });
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    _processManager.SetStatus(Profile.Id, ServerStatus.Offline);
                    _showToast($"Update für \"{Profile.Name}\" abgebrochen.");
                });
            }
            catch (Exception ex)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    _processManager.SetStatus(Profile.Id, ServerStatus.Error, ex.Message);
                    DarkMessageDialog.Show($"Update fehlgeschlagen:\n{ex.Message}", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error);
                });
            }
            finally
            {
                EndSteamCmdProgress();
                tcs.TrySetResult();
            }
        });
        jobId = job.Id;
        if (IsSteamCmdBusy && string.IsNullOrWhiteSpace(ActiveSteamCmdJobId))
            ActiveSteamCmdJobId = jobId;

        await tcs.Task;
    }

    [RelayCommand]
    public void OpenInstallFolder()
    {
        if (!Directory.Exists(Profile.InstallDirectory))
        {
            DarkMessageDialog.Show($"Ordner existiert noch nicht:\n{Profile.InstallDirectory}", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = Profile.InstallDirectory,
            UseShellExecute = true
        });
    }

    [RelayCommand]
    public void OpenWebAdmin()
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = WebAdminUrl,
            UseShellExecute = true
        });
    }

    [RelayCommand]
    public async Task CreateBackupNowAsync()
    {
        if (!await DiskSpacePreflightUi.ConfirmBackupSpaceAsync(
                _diskSpacePreflight,
                Profile,
                Game,
                EffectiveBackupDirectory))
        {
            return;
        }

        var wasRunning = IsRunningOrStarting;
        var note = string.IsNullOrWhiteSpace(NewBackupNote) ? null : NewBackupNote;

        var tcs = new TaskCompletionSource();
        _backgroundTasks.StartJob($"Backup: {Profile.Name}", "Backup", isCancellable: true, async (reporter, ct) =>
        {
            try
            {
                reporter.Report(0, wasRunning
                    ? "Sende Save-Befehl & packe Savegames/Configs..."
                    : "Packe Savegames & Configs als ZIP...", isIndeterminate: true);

                var prog = new Progress<double>(pct => reporter.Report(pct, $"ZIP-Archiv wird erstellt ({pct:F0}%)..."));
                var entry = await _backupService.CreateBackupAsync(Profile, Game, "Manuell", note, wasRunning, prog, ct);
                _recordManualBackup?.Invoke(Profile.Id, entry.CreatedAt);

                await _dispatcher.InvokeAsync(() =>
                {
                    NewBackupNote = string.Empty;
                    RefreshBackups();
                    _processManager.AppendSystemLog(Profile.Id, $"Backup erstellt: {entry.FileName}");
                    _showToast($"Backup erstellt: {entry.FileName}");
                });
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() => _showToast($"Backup für \"{Profile.Name}\" abgebrochen."));
            }
            catch (Exception ex)
            {
                await _dispatcher.InvokeAsync(() =>
                    DarkMessageDialog.Show($"Backup fehlgeschlagen:\n{ex.Message}", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error));
            }
            finally
            {
                tcs.TrySetResult();
            }
        });

        await tcs.Task;
    }

    [RelayCommand]
    public void SaveBackupNote(BackupEntry? entry)
    {
        if (entry is null) return;
        _backupService.UpdateBackupNote(Profile, entry, entry.Note);
    }

    [RelayCommand]
    public async Task RestoreBackupAsync(BackupEntry? entry)
    {
        if (entry is null) return;

        var check = _backupService.ValidateBackupForTarget(entry, Profile, Game);
        var detectedMapText = string.IsNullOrWhiteSpace(check.DetectedMapName) ? "Unbekannt" : check.DetectedMapName;
        var sourceServerText = !string.IsNullOrWhiteSpace(check.DetectedServerId)
            ? $"{check.DetectedServerName ?? "Unbekannt"} (ID: {check.DetectedServerId})"
            : "Legacy-Backup ohne Server-ID";

        var infoBody =
            $"Backup-Datei: {entry.FileName}\n" +
            $"Erkannte Map im Backup: {detectedMapText}\n" +
            $"Erkannte Quelle: {sourceServerText}\n" +
            $"Zielserver: {Profile.Name} (Map: {(string.IsNullOrWhiteSpace(Profile.MapName) ? "-" : Profile.MapName)}, ID: {Profile.Id})\n\n" +
            (IsRunningOrStarting
                ? "Der Server läuft aktuell und wird vorher sauber gestoppt. Anschließend legt OttenHost automatisch ein Sicherheits-Backup des aktuellen Stands an."
                : "Vor dem Entpacken legt OttenHost automatisch ein Sicherheits-Backup des aktuellen Stands an.");

        var (confirmed, _) = ConfirmActionDialog.Show(
            Application.Current.MainWindow,
            title: check.IsMismatch ? "Backup-Warnung – Abweichendes Ziel" : "Backup wiederherstellen",
            header: check.IsMismatch ? "Backup passt eventuell nicht zu diesem Server!" : $"Backup auf \"{Profile.Name}\" wiederherstellen?",
            message: infoBody,
            confirmButtonText: check.IsMismatch ? "Trotzdem wiederherstellen" : (IsRunningOrStarting ? "Stoppen & Wiederherstellen" : "Wiederherstellen"),
            isDanger: check.IsMismatch || IsRunningOrStarting,
            cancelButtonText: "Abbrechen",
            warningText: check.IsMismatch ? check.MismatchReason : null);

        if (!confirmed)
            return;

        if (IsRunningOrStarting)
            await StopAsync();

        var tcs = new TaskCompletionSource();
        _backgroundTasks.StartJob($"Restore: {Profile.Name}", "Restore", isCancellable: true, async (reporter, ct) =>
        {
            try
            {
                reporter.Report(0, $"Stelle {entry.FileName} wieder her...", isIndeterminate: true);
                var prog = new Progress<double>(pct => reporter.Report(pct, $"Entpacke Archiv ({pct:F0}%)..."));
                await _backupService.RestoreBackupAsync(Profile, Game, entry, IsRunningOrStarting, prog, ct);

                await _dispatcher.InvokeAsync(() =>
                {
                    RefreshBackups();
                    _processManager.AppendSystemLog(Profile.Id, $"Backup wiederhergestellt: {entry.FileName}");
                    _showToast($"Backup \"{entry.FileName}\" wiederhergestellt.");
                });
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() => _showToast("Wiederherstellung abgebrochen."));
            }
            catch (Exception ex)
            {
                await _dispatcher.InvokeAsync(() =>
                    DarkMessageDialog.Show($"Wiederherstellung fehlgeschlagen:\n{ex.Message}", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error));
            }
            finally
            {
                tcs.TrySetResult();
            }
        });

        await tcs.Task;
    }

    [RelayCommand]
    public void DeleteBackup(BackupEntry? entry)
    {
        if (entry is null) return;
        _backupService.DeleteBackup(Profile, entry);
        RefreshBackups();
    }

    [RelayCommand]
    public void OpenBackupFolder()
    {
        var dir = EffectiveBackupDirectory;
        Directory.CreateDirectory(dir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = dir,
            UseShellExecute = true
        });
    }

    public void RefreshBackups()
    {
        var allProfiles = _getAllProfiles();
        ApplyBackupsList(_backupService.ListBackups(Profile, allProfiles));
    }

    public void ApplyBackupsList(IReadOnlyList<BackupEntry> entries)
    {
        Backups.Clear();
        foreach (var b in entries)
            Backups.Add(b);
        RefreshBackupStatus();
    }

    [RelayCommand]
    public async Task SendConsoleCommandAsync()
    {
        var cmd = ConsoleInput.Trim();
        if (string.IsNullOrWhiteSpace(cmd))
            return;

        ConsoleInput = string.Empty;
        ConsoleHistory.Record(cmd);

        await ExecuteRemoteCommandAsync(cmd);
    }

    [RelayCommand]
    public async Task RunQuickCommandAsync(QuickCommandDefinition? quick)
    {
        if (quick is null) return;

        var cmd = quick.CommandTemplate;
        if (quick.RequiresArgument)
        {
            var arg = QuickCommandArg.Trim();
            if (string.IsNullOrWhiteSpace(arg))
            {
                DarkMessageDialog.Show($"Bitte gib zuerst einen Parameter ein ({quick.ArgumentPrompt ?? "Argument"}).", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            cmd = cmd.Replace("{arg}", arg, StringComparison.OrdinalIgnoreCase);
            QuickCommandArg = string.Empty;
        }

        if (quick.IsDestructive)
        {
            var res = DarkMessageDialog.Show($"Befehl \"{cmd}\" wirklich an {Profile.Name} senden?", "Befehl bestätigen", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (res != MessageBoxResult.Yes) return;
        }

        ConsoleHistory.Record(cmd);
        await ExecuteRemoteCommandAsync(cmd);
    }

    private async Task ExecuteRemoteCommandAsync(string cmd)
    {
        _processManager.AppendSystemLog(Profile.Id, $"> {cmd}", LogSource.Rcon, LogLevel.Command);
        try
        {
            var response = await _remoteAdmin.ExecuteCommandAsync(Profile, Game, cmd);
            if (!string.IsNullOrWhiteSpace(response))
            {
                foreach (var line in response.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                    _processManager.AppendSystemLog(Profile.Id, line, LogSource.Rcon, LogLevel.Info);
            }
        }
        catch (Exception ex)
        {
            _processManager.AppendSystemLog(Profile.Id, $"Remote-Admin Fehler: {ex.Message}", LogSource.Rcon, LogLevel.Error);
        }
    }

    [RelayCommand]
    public void ClearConsole()
    {
        while (_pendingLogs.TryDequeue(out _)) { }
        _processManager.ClearLogs(Profile.Id);
        AllLogs.Clear();
        FilteredLogs.Clear();
    }

    [RelayCommand]
    public void ExportConsoleLog()
    {
        if (AllLogs.Count == 0 && FilteredLogs.Count == 0)
        {
            _showToast("Keine Logzeilen zum Exportieren vorhanden.");
            return;
        }

        var useFiltered = false;
        if ((!string.IsNullOrWhiteSpace(LogFilter) || LogFilterMode != ConsoleLogFilterMode.All) && FilteredLogs.Count != AllLogs.Count)
        {
            var (ok, filteredOnly) = ConfirmActionDialog.Show(
                Application.Current.MainWindow,
                title: "Log exportieren",
                header: "Welcher Log-Umfang soll exportiert werden?",
                message: $"Aktuell ist ein Filter aktiv ({FilteredLogs.Count} von {AllLogs.Count} Zeilen sichtbar).",
                confirmButtonText: "Speicherort wählen",
                isDanger: false,
                cancelButtonText: "Abbrechen",
                checkBoxLabel: $"Nur aktuell gefilterte Ansicht exportieren ({FilteredLogs.Count} Zeilen)",
                defaultCheckBoxValue: true);

            if (!ok)
                return;

            useFiltered = filteredOnly;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var safeName = new string(Profile.Name.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray()).Trim('_');
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "Server";

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Konsolen-Log exportieren (.txt)",
            Filter = "Textdatei (*.txt)|*.txt|Logdatei (*.log)|*.log",
            FileName = $"{safeName}_ConsoleLog_{DateTime.Now:yyyy-MM-dd_HH-mm}.txt",
            DefaultExt = ".txt"
        };

        if (dlg.ShowDialog() != true)
            return;

        var linesToWrite = (useFiltered ? FilteredLogs : AllLogs).Select(l => l.Formatted).ToList();
        File.WriteAllLines(dlg.FileName, linesToWrite, new System.Text.UTF8Encoding(false));
        _showToast($"Log exportiert ({linesToWrite.Count} Zeilen): {Path.GetFileName(dlg.FileName)}");
    }

    public void MarkProfileDirty()
    {
        if (!HasUnsavedProfileChanges)
        {
            HasUnsavedProfileChanges = true;
            ProfileSaveStatus = Loc.Get("Detail_SaveStatus_Unsaved");
        }
    }

    [RelayCommand]
    public async Task RunMinecraftBootstrapAsync()
    {
        if (IsRunningOrStarting)
        {
            DarkMessageDialog.Show("Bitte stoppe den Minecraft-Server zuerst, bevor das Bootstrap-Skript ausgeführt wird.", "FTB-Erstinstallation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var refreshed = await _processManager.RunMinecraftBootstrapAsync(Profile);
            PersistProfileOnly();
            OnPropertyChanged(nameof(Profile));
            OnPropertyChanged(nameof(MinecraftLoaderInfoDisplay));
            OnPropertyChanged(nameof(RecommendedJavaDisplay));
            _showToast($"FTB-Erstinstallation abgeschlossen: {refreshed.Loader} {refreshed.MinecraftVersion}".Trim());
        }
        catch (OperationCanceledException)
        {
            _showToast("FTB-Erstinstallation abgebrochen.");
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show($"Erstinstallation fehlgeschlagen:\n{ex.Message}", "FTB-Erstinstallation", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    public void OpenMinecraftMigration()
    {
        _openMinecraftMigration?.Invoke(this);
    }

    [RelayCommand]
    public void OpenMinecraftLoaderInstall()
    {
        _openMinecraftLoaderInstall?.Invoke(this);
    }

    public void NotifyMinecraftInfoChanged()
    {
        OnPropertyChanged(nameof(Profile));
        OnPropertyChanged(nameof(MinecraftLoaderInfoDisplay));
        OnPropertyChanged(nameof(RecommendedJavaDisplay));
        OnPropertyChanged(nameof(SelectedJvmPreset));
        OnPropertyChanged(nameof(SelectedJvmPresetDescription));
        RefreshMinecraftMods();
        RefreshAccessLists();
    }

    [RelayCommand]
    public Task EnsureJavaRuntimeAsync()
    {
        if (_javaRuntime is null)
            return Task.CompletedTask;

        var targetMajor = Profile.JavaMajorVersion > 0
            ? Profile.JavaMajorVersion
            : JavaRuntimeService.RecommendJavaMajorVersion(Profile.MinecraftVersion, Profile.MinecraftLoader);

        var tcs = new TaskCompletionSource();
        _backgroundTasks.StartJob($"Java {targetMajor} einrichten", "Java", isCancellable: true, async (reporter, ct) =>
        {
            try
            {
                var prog = new Progress<(double Percent, string Message)>(p => reporter.Report(p.Percent, p.Message));
                var exe = await _javaRuntime.EnsureJavaRuntimeAsync(targetMajor, prog, line => _processManager.AppendSystemLog(Profile.Id, line), ct);
                await _dispatcher.InvokeAsync(() => _showToast($"Java {targetMajor} bereit: {exe}"));
            }
            catch (OperationCanceledException)
            {
                await _dispatcher.InvokeAsync(() => _showToast($"Java-{targetMajor}-Download abgebrochen."));
            }
            catch (Exception ex)
            {
                await _dispatcher.InvokeAsync(() => DarkMessageDialog.Show($"Java {targetMajor} konnte nicht geladen werden:\n{ex.Message}", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error));
            }
            finally
            {
                tcs.TrySetResult();
            }
        });

        return tcs.Task;
    }

    [RelayCommand]
    public async Task ConfigureFirewallAsync()
    {
        var service = _firewallService ?? new WindowsFirewallService();
        var rules = service.GetRequiredRules(Profile, Game);
        if (rules.Count == 0)
        {
            DarkMessageDialog.Show("Für diesen Server sind aktuell keine aktiven Firewall-Ports konfiguriert.", "Windows-Firewall", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var ruleSummary = string.Join(Environment.NewLine, rules.Select(r => $"• {r.Protocol} Port {r.Port} ({r.Label})"));
        var confirm = DarkMessageDialog.Show(
            $"Folgende eingehende Windows-Firewall-Regeln (UDP/TCP getrennt) werden für \"{Profile.Name}\" angelegt bzw. aktualisiert (erfordert Administrator-Bestätigung per UAC):\n\n{ruleSummary}",
            "Windows-Firewall-Regeln anlegen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        var result = await service.ApplyRulesElevatedAsync(Profile, Game);
        if (result.Success)
        {
            _showToast(result.Message);
        }
        else if (result.Cancelled)
        {
            _showToast("Firewall-Einrichtung abgebrochen.");
        }
        else
        {
            DarkMessageDialog.Show($"Firewall-Regeln konnten nicht angelegt werden:\n{result.Message}", "Windows-Firewall", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    [RelayCommand]
    public void SaveAsBlueprint()
    {
        _openSaveAsBlueprint?.Invoke(this);
    }

    public void RefreshFromSyncedProfile()
    {
        PersistProfileOnly();
        ReloadAsaModItemsFromProfile();
        NotifyAllWeekdayProperties();
        OnPropertyChanged(nameof(HttpStatusPort));
        OnPropertyChanged(nameof(ServerToken));
        OnPropertyChanged(nameof(Profile));
    }

    public void PersistProfileOnly()
    {
        _processManager.SyncProfile(Profile);
        _saveProfiles();
        _refreshPortConflicts();
        HasUnsavedProfileChanges = false;
        ProfileSaveStatus = Loc.Format("Detail_SaveStatus_SyncedAt", DateTime.Now.ToString("HH:mm:ss"));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(HttpStatusPort));
        OnPropertyChanged(nameof(ServerToken));
        OnPropertyChanged(nameof(PlayerCountDisplay));
        OnPropertyChanged(nameof(WebAdminUrl));
        OnPropertyChanged(nameof(EffectiveBackupDirectory));
        OnPropertyChanged(nameof(SecretNeedsReentry));
        RefreshBackupStatus();
    }

    [RelayCommand]
    public async Task SaveProfileSettingsAsync()
    {
        if (IsArchiving)
            return;

        if (IsRunningOrStarting)
        {
            var dlg = new OnlineSaveConfirmDialog(
                Profile.Name,
                "Der Server läuft aktuell. Beim Speichern werden auch zugehörige Config-Dateien aktualisiert (.bak wird erstellt). Änderungen greifen erst nach einem Neustart und können beim Beenden vom Spiel überschrieben werden.")
            {
                Owner = Application.Current.MainWindow
            };
            dlg.ShowDialog();

            if (dlg.SelectedAction == OnlineSaveAction.Cancel)
                return;

            if (dlg.SelectedAction == OnlineSaveAction.StopSaveRestart)
            {
                await StopAsync();
                CommitProfileAndSyncToConfigs();
                await StartAsync();
                return;
            }
        }

        CommitProfileAndSyncToConfigs();
    }

    [RelayCommand]
    public async Task AutoResolvePortsAsync()
    {
        var allProfiles = _getAllProfiles();
        var suggested = _portConflicts.SuggestFreePorts(
            Profile,
            allProfiles,
            Game,
            checkSystemLocalPorts: true,
            resolveGame: _resolveGame);

        if (!suggested.DiffersFrom(Profile))
        {
            _showToast($"Keine abweichenden freien Ports für \"{Profile.Name}\" ermittelt.");
            return;
        }

        var summary = suggested.FormatChangeSummary(Profile);

        if (IsRunningOrStarting)
        {
            var dlg = new OnlineSaveConfirmDialog(
                Profile.Name,
                $"Der Server läuft aktuell. Vorgeschlagene Port-Anpassung:\n{summary}\n\n" +
                "Empfohlen: Server sauber stoppen, Ports im Profil & Configs (.bak) aktualisieren und neu starten.")
            {
                Owner = Application.Current.MainWindow
            };
            dlg.ShowDialog();

            if (dlg.SelectedAction == OnlineSaveAction.Cancel)
                return;

            if (dlg.SelectedAction == OnlineSaveAction.StopSaveRestart)
            {
                await StopAsync();
                ApplySuggestedPortsAndSync(suggested);
                await StartAsync();
                _showToast($"Ports für \"{Profile.Name}\" angepasst & Server neu gestartet: {summary}");
                return;
            }

            ApplySuggestedPortsAndSync(suggested);
            _showToast($"Ports gespeichert (Neustart erforderlich): {summary}");
            return;
        }

        var confirm = DarkMessageDialog.Show(
            $"Folgende freie Ports werden für \"{Profile.Name}\" übernommen und synchron in die Config-Datei geschrieben (.bak):\n\n{summary}",
            "Ports automatisch lösen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        ApplySuggestedPortsAndSync(suggested);
        _showToast($"Ports für \"{Profile.Name}\" angepasst: {summary}");
    }

    public void ApplySuggestedPortsAndSync(SuggestedPortSet suggested)
    {
        Profile.GamePort = suggested.GamePort;
        Profile.QueryPort = suggested.QueryPort;
        Profile.RconPort = suggested.RconPort;
        Profile.WebAdminPort = suggested.WebAdminPort;
        Profile.RestApiPort = suggested.RestApiPort;
        if (suggested.ReliablePort > 0)
            Profile.ReliablePort = suggested.ReliablePort;

        CommitProfileAndSyncToConfigs();
        OnPropertyChanged(nameof(Profile));
    }

    private void CommitProfileAndSyncToConfigs()
    {
        if (Game.SupportsJavaRuntime && Profile.EulaAccepted && !string.IsNullOrWhiteSpace(Profile.InstallDirectory))
        {
            try
            {
                Directory.CreateDirectory(Profile.InstallDirectory);
                File.WriteAllText(Path.Combine(Profile.InstallDirectory, "eula.txt"), "# Akzeptiert über OttenHost\neula=true\n");
            }
            catch
            {
                // Ignore read-only disk failure on profile save
            }
        }

        PersistProfileOnly();
        var syncedFiles = _syncService.SyncProfileToConfigs(Profile, Game, createIfMissing: false);
        if (syncedFiles.Count > 0)
        {
            ConfigEditor.LoadSelectedFile();
            ProfileSaveStatus = Loc.Format("Detail_SaveStatus_SavedSynced", string.Join(", ", syncedFiles));
        }
        else
        {
            ProfileSaveStatus = Loc.Format("Detail_SaveStatus_SavedAt", DateTime.Now.ToString("HH:mm:ss"));
        }
    }
}

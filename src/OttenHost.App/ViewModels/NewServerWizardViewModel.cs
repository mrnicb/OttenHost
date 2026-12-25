using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services.Java;
using OttenHost.Services.SteamCmd;
using OttenHost.Services.Validation;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public sealed partial class NewServerWizardViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly ConcurrentQueue<string> _pendingInstallLogs = new();
    private int _installLogFlushScheduled;
    private SteamCmdProgress? _pendingInstallProgress;
    private int _installProgressFlushScheduled;
    private string? _activeInstallJobId;
    private CancellationTokenSource? _mcVersionsCts;
    private CancellationTokenSource? _mcBuildsCts;

    public IReadOnlyList<IGameDefinition> AvailableGames { get; }
    public IReadOnlyList<MinecraftJvmPresetOption> JvmPresetOptions =>
    [
        new(MinecraftJvmPresets.Default, Loc.Get("Mc_JvmPreset_Default_Label"), Loc.Get("Mc_JvmPreset_Default_Desc")),
        new(MinecraftJvmPresets.AikarsFlags, Loc.Get("Mc_JvmPreset_AikarsFlags_Label"), Loc.Get("Mc_JvmPreset_AikarsFlags_Desc")),
        new(MinecraftJvmPresets.GenerationalZgc, Loc.Get("Mc_JvmPreset_GenerationalZgc_Label"), Loc.Get("Mc_JvmPreset_GenerationalZgc_Desc")),
        new(MinecraftJvmPresets.Java25Compact, Loc.Get("Mc_JvmPreset_Java25Compact_Label"), Loc.Get("Mc_JvmPreset_Java25Compact_Desc"))
    ];
    public IReadOnlyList<MinecraftLoaderType> AvailableMinecraftLoaders { get; } = Enum.GetValues<MinecraftLoaderType>();
    public ObservableCollection<string> AvailableMaps { get; } = [];
    public ObservableCollection<string> AvailableMinecraftVersions { get; } = [];
    public ObservableCollection<string> AvailableLoaderVersions { get; } = [];
    public ObservableCollection<ServerBlueprint> AvailableBlueprints { get; } = [];
    public ObservableCollection<string> InstallLogs { get; } = [];

    private readonly ServerBlueprint _noBlueprintSentinel = new() { Id = string.Empty, Name = Loc.Get("Wizard_NoBlueprint") };

    [ObservableProperty] private IGameDefinition _selectedGame;
    [ObservableProperty] private ServerBlueprint? _selectedBlueprint;
    [ObservableProperty] private string _serverName = "Mein Server";
    [ObservableProperty] private string _installDirectory = string.Empty;
    [ObservableProperty] private string _mapName = string.Empty;
    [ObservableProperty] private int _maxPlayers = 32;
    [ObservableProperty] private int _gamePort = 7777;
    [ObservableProperty] private int _queryPort = 27015;
    [ObservableProperty] private int _rconPort = 27020;
    [ObservableProperty] private int _webAdminPort = 8080;
    [ObservableProperty] private int _restApiPort = 8212;
    [ObservableProperty] private int _reliablePort = 8888;
    [ObservableProperty] private string _steamBetaBranch = string.Empty;
    [ObservableProperty] private int _javaMajorVersion = 0;
    [ObservableProperty] private string _jvmPreset = MinecraftJvmPresets.Default;
    [ObservableProperty] private bool _installMinecraftLoaderNow;
    [ObservableProperty] private MinecraftLoaderType _selectedMinecraftLoader = MinecraftLoaderType.Paper;
    [ObservableProperty] private bool _includeMinecraftSnapshots;
    [ObservableProperty] private string _selectedMinecraftVersion = string.Empty;
    [ObservableProperty] private string _selectedLoaderVersion = string.Empty;
    [ObservableProperty] private bool _isLoadingMinecraftVersions;
    [ObservableProperty] private string _minecraftLoaderError = string.Empty;
    [ObservableProperty] private int _minRamMb = 2048;
    [ObservableProperty] private int _maxRamMb = 6144;
    [ObservableProperty] private bool _eulaAccepted = false;
    [ObservableProperty] private string _adminPassword = string.Empty;
    [ObservableProperty] private string _serverPassword = string.Empty;
    [ObservableProperty] private string _mods = string.Empty;
    [ObservableProperty] private string _clusterId = string.Empty;
    [ObservableProperty] private string _clusterDirectory = string.Empty;
    [ObservableProperty] private bool _installViaSteamCmdNow = true;
    [ObservableProperty] private bool _validateFiles;
    [ObservableProperty] private bool _isInstalling;
    [ObservableProperty] private bool _isInstallIndeterminate;
    [ObservableProperty] private double _installProgress;
    [ObservableProperty] private string _installPercentDisplay = "…";
    [ObservableProperty] private string _installStatusText = string.Empty;

    public event Action<ServerCardViewModel?>? Completed;
    public event Action? SwitchToAsamImportRequested;

    public NewServerWizardViewModel(MainViewModel main)
    {
        _main = main;
        AvailableGames = main.Registry.GetAll();
        _selectedGame = AvailableGames.First();
        ApplyGameDefaults(_selectedGame);
    }

    partial void OnSelectedGameChanged(IGameDefinition value)
    {
        ApplyGameDefaults(value);
    }

    partial void OnSelectedBlueprintChanged(ServerBlueprint? value)
    {
        if (value is null || string.IsNullOrEmpty(value.Id))
        {
            BlueprintSummary = string.Empty;
            return;
        }

        if (SelectedGame.SupportsMods && !string.IsNullOrWhiteSpace(value.ModIds))
            Mods = value.ModIds;

        if (value.ProfileOverrides.MaxPlayers is > 0)
            MaxPlayers = value.ProfileOverrides.MaxPlayers.Value;

        var cfgCount = value.ConfigOverrides.Values.Sum(d => d.Count);
        BlueprintSummary = $"Enthält: {(string.IsNullOrWhiteSpace(value.ModIds) ? "0 Mods" : value.ModIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Length + " Mod(s)")}, {cfgCount} Config-Setting(s).";
    }

    [ObservableProperty] private string _blueprintSummary = string.Empty;

    partial void OnServerNameChanged(string value)
    {
        var baseDir = _main.Settings.DefaultServersDirectory ?? _main.Paths.DefaultServersDir;
        InstallDirectory = Path.Combine(baseDir, SanitizeFolder(value));
    }

    private void ApplyGameDefaults(IGameDefinition game)
    {
        var existing = _main.Servers.Select(s => s.Profile).ToList();
        var nextIndex = _main.Servers.Count + 1;

        ServerName = $"{game.ShortName} Server #{nextIndex}";
        var baseDir = _main.Settings.DefaultServersDirectory ?? _main.Paths.DefaultServersDir;
        InstallDirectory = Path.Combine(baseDir, SanitizeFolder(ServerName));

        AvailableMaps.Clear();
        foreach (var map in game.AvailableMaps)
            AvailableMaps.Add(map);

        MapName = game.DefaultMap;
        MaxPlayers = game.DefaultMaxPlayers;
        AssignFreePorts(game, fromCurrentValues: false);

        InstallViaSteamCmdNow = game.UsesSteamCmd;

        OnPropertyChanged(nameof(SupportsMods));
        OnPropertyChanged(nameof(SupportsCluster));
        OnPropertyChanged(nameof(SupportsWebAdmin));
        OnPropertyChanged(nameof(SupportsRestApi));
        OnPropertyChanged(nameof(IsSteamCmdGame));
        OnPropertyChanged(nameof(SupportsJavaRuntime));
        OnPropertyChanged(nameof(SupportsBetaBranch));
        OnPropertyChanged(nameof(SupportsSatisfactoryApi));

        AvailableBlueprints.Clear();
        AvailableBlueprints.Add(_noBlueprintSentinel);
        foreach (var bp in _main.BlueprintService.ListBlueprints(game.Id))
            AvailableBlueprints.Add(bp);
        SelectedBlueprint = _noBlueprintSentinel;
    }

    public bool SupportsMods => SelectedGame.SupportsMods;
    public bool SupportsCluster => SelectedGame.SupportsCluster;
    public bool SupportsWebAdmin => SelectedGame.SupportsWebAdmin;
    public bool SupportsRestApi => SelectedGame.SupportsRestApi;
    public bool IsSteamCmdGame => SelectedGame.UsesSteamCmd;
    public bool SupportsJavaRuntime => SelectedGame.SupportsJavaRuntime;
    public bool SupportsBetaBranch => SelectedGame.SupportsBetaBranch;
    public bool SupportsSatisfactoryApi => SelectedGame.SupportsSatisfactoryApi;

    public string SelectedJvmPresetDescription =>
        JvmPresetOptions.FirstOrDefault(p => string.Equals(p.Key, JvmPreset, StringComparison.OrdinalIgnoreCase))?.Description
        ?? JvmPresetOptions[0].Description;

    public bool IsLoaderBuildSelectionEnabled => SelectedMinecraftLoader != MinecraftLoaderType.Vanilla;
    public bool HasMinecraftLoaderError => !string.IsNullOrWhiteSpace(MinecraftLoaderError);
    public string MinecraftLoaderJavaHint =>
        string.IsNullOrWhiteSpace(SelectedMinecraftVersion)
            ? string.Empty
            : Loc.Format("Mc_LoaderJavaHint", SelectedMinecraftLoader, SelectedMinecraftVersion,
                MinecraftLoaderInspector.RecommendJavaMajorVersion(SelectedMinecraftVersion, SelectedMinecraftLoader.ToString()));

    partial void OnJvmPresetChanged(string value) => OnPropertyChanged(nameof(SelectedJvmPresetDescription));
    partial void OnMinecraftLoaderErrorChanged(string value) => OnPropertyChanged(nameof(HasMinecraftLoaderError));

    partial void OnInstallMinecraftLoaderNowChanged(bool value)
    {
        if (value && SupportsJavaRuntime && AvailableMinecraftVersions.Count == 0)
            _ = LoadMinecraftVersionsAsync();
    }

    partial void OnSelectedMinecraftLoaderChanged(MinecraftLoaderType value)
    {
        OnPropertyChanged(nameof(IsLoaderBuildSelectionEnabled));
        OnPropertyChanged(nameof(MinecraftLoaderJavaHint));
        if (InstallMinecraftLoaderNow && SupportsJavaRuntime)
            _ = LoadMinecraftVersionsAsync();
    }

    partial void OnIncludeMinecraftSnapshotsChanged(bool value)
    {
        if (InstallMinecraftLoaderNow && SupportsJavaRuntime)
            _ = LoadMinecraftVersionsAsync();
    }

    partial void OnSelectedMinecraftVersionChanged(string value)
    {
        OnPropertyChanged(nameof(MinecraftLoaderJavaHint));
        if (InstallMinecraftLoaderNow && SupportsJavaRuntime)
            _ = LoadMinecraftLoaderBuildsAsync();
    }

    [RelayCommand]
    public async Task LoadMinecraftVersionsAsync()
    {
        if (!SupportsJavaRuntime)
            return;

        _mcVersionsCts?.Cancel();
        _mcVersionsCts?.Dispose();
        _mcVersionsCts = new CancellationTokenSource();
        var ct = _mcVersionsCts.Token;

        IsLoadingMinecraftVersions = true;
        MinecraftLoaderError = string.Empty;
        AvailableMinecraftVersions.Clear();
        AvailableLoaderVersions.Clear();
        SelectedLoaderVersion = string.Empty;

        try
        {
            var versions = await _main.MinecraftLoaderInstaller.GetMinecraftVersionsAsync(
                SelectedMinecraftLoader, IncludeMinecraftSnapshots, ct);
            if (ct.IsCancellationRequested)
                return;

            foreach (var v in versions)
                AvailableMinecraftVersions.Add(v);

            if (AvailableMinecraftVersions.Count > 0)
                SelectedMinecraftVersion = AvailableMinecraftVersions[0];
        }
        catch (OperationCanceledException)
        {
            // Superseded
        }
        catch (Exception ex)
        {
            MinecraftLoaderError = Loc.Format("Mc_LoaderOfflineError", ex.Message);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsLoadingMinecraftVersions = false;
        }
    }

    private async Task LoadMinecraftLoaderBuildsAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedMinecraftVersion))
        {
            AvailableLoaderVersions.Clear();
            SelectedLoaderVersion = string.Empty;
            return;
        }

        _mcBuildsCts?.Cancel();
        _mcBuildsCts?.Dispose();
        _mcBuildsCts = new CancellationTokenSource();
        var ct = _mcBuildsCts.Token;

        IsLoadingMinecraftVersions = true;
        MinecraftLoaderError = string.Empty;
        AvailableLoaderVersions.Clear();

        try
        {
            var builds = await _main.MinecraftLoaderInstaller.GetLoaderVersionsAsync(
                SelectedMinecraftLoader, SelectedMinecraftVersion, ct);
            if (ct.IsCancellationRequested)
                return;

            foreach (var b in builds)
                AvailableLoaderVersions.Add(b);

            SelectedLoaderVersion = AvailableLoaderVersions.Count > 0 ? AvailableLoaderVersions[0] : string.Empty;
        }
        catch (OperationCanceledException)
        {
            // Superseded
        }
        catch (Exception ex)
        {
            MinecraftLoaderError = Loc.Format("Mc_LoaderOfflineError", ex.Message);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsLoadingMinecraftVersions = false;
        }
    }

    public IReadOnlyList<ServerCardViewModel.JavaOptionItem> JavaVersionOptions =>
    [
        new(0, Loc.Get("Mc_JavaOpt_Auto")),
        new(17, Loc.Get("Mc_JavaOpt_17")),
        new(21, Loc.Get("Mc_JavaOpt_21")),
        new(25, Loc.Get("Mc_JavaOpt_25"))
    ];
    public IReadOnlyList<string> SteamBranchOptions { get; } = ["", "experimental"];

    [RelayCommand]
    public void SuggestFreePorts()
    {
        AssignFreePorts(SelectedGame, fromCurrentValues: true);
    }

    private void AssignFreePorts(IGameDefinition game, bool fromCurrentValues)
    {
        var existing = _main.Servers.Select(s => s.Profile).ToList();
        var probe = new ServerProfile
        {
            GameId = game.Id,
            GamePort = fromCurrentValues && GamePort > 0 ? GamePort : game.DefaultGamePort,
            QueryPort = fromCurrentValues && QueryPort > 0 ? QueryPort : game.DefaultQueryPort,
            RconPort = fromCurrentValues && RconPort > 0 ? RconPort : game.DefaultRconPort,
            WebAdminPort = fromCurrentValues && WebAdminPort > 0 ? WebAdminPort : game.DefaultWebAdminPort,
            RestApiPort = fromCurrentValues && RestApiPort > 0 ? RestApiPort : game.DefaultRestApiPort,
            ReliablePort = fromCurrentValues && ReliablePort > 0 ? ReliablePort : game.DefaultReliablePort,
            RconEnabled = game.PrimaryRemoteAdmin == RemoteAdminProtocol.SourceRcon || game.SecondaryRemoteAdmin == RemoteAdminProtocol.SourceRcon,
            TelnetEnabled = game.PrimaryRemoteAdmin == RemoteAdminProtocol.Telnet,
            RestApiEnabled = game.SupportsRestApi
        };

        var suggested = _main.PortConflictService.SuggestFreePorts(
            probe,
            existing,
            game,
            checkSystemLocalPorts: true,
            resolveGame: id => _main.Registry.GetById(id));

        GamePort = suggested.GamePort;
        QueryPort = suggested.QueryPort;
        RconPort = suggested.RconPort;
        WebAdminPort = suggested.WebAdminPort;
        RestApiPort = suggested.RestApiPort;
        ReliablePort = suggested.ReliablePort;
    }

    [RelayCommand]
    public void OpenAsamWizardInstead()
    {
        SwitchToAsamImportRequested?.Invoke();
    }

    [RelayCommand]
    public async Task CreateServerAsync()
    {
        var validation = ServerPathGuard.ValidateNewServer(
            ServerName,
            InstallDirectory,
            _main.Servers.Select(s => s.Profile),
            _main.TrashService.GetAll());

        switch (validation.Status)
        {
            case NewServerValidationStatus.EmptyName:
            case NewServerValidationStatus.EmptyInstallDirectory:
                DarkMessageDialog.Show(
                    Loc.Get("Wizard_Err_MissingFields"),
                    "OttenHost",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;

            case NewServerValidationStatus.DuplicateName:
                DarkMessageDialog.Show(
                    Loc.Format("Wizard_Err_DuplicateName", validation.ConflictingServerName ?? ServerName.Trim()),
                    Loc.Get("Wizard_Header"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;

            case NewServerValidationStatus.InstallPathUsedByActiveProfile:
                DarkMessageDialog.Show(
                    Loc.Format("Wizard_Err_PathUsedActive", InstallDirectory.Trim(), validation.ConflictingServerName ?? string.Empty, validation.SuggestedUniqueDirectory ?? string.Empty),
                    Loc.Get("Wizard_Header"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;

            case NewServerValidationStatus.InstallPathUsedByTrash:
                DarkMessageDialog.Show(
                    Loc.Format("Wizard_Err_PathUsedTrash", InstallDirectory.Trim(), validation.ConflictingServerName ?? string.Empty, validation.SuggestedUniqueDirectory ?? string.Empty),
                    Loc.Get("Wizard_Header"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;

            case NewServerValidationStatus.ExistingNonEmptyDirectory:
                {
                    var suggested = validation.SuggestedUniqueDirectory ?? InstallDirectory.Trim() + "_2";
                    var choice = DarkMessageDialog.Show(
                        Loc.Format("Wizard_Warn_NonEmptyDir", InstallDirectory.Trim(), suggested),
                        Loc.Get("Wizard_Header"),
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Warning);

                    if (choice == MessageBoxResult.Yes)
                    {
                        InstallDirectory = suggested;
                    }
                    else if (choice == MessageBoxResult.No)
                    {
                        SwitchToAsamImportRequested?.Invoke();
                        return;
                    }
                    else
                    {
                        return;
                    }

                    break;
                }
        }

        var profile = new ServerProfile
        {
            Name = ServerName.Trim(),
            GameId = SelectedGame.Id,
            InstallDirectory = InstallDirectory.Trim(),
            MapName = MapName.Trim(),
            MaxPlayers = Math.Max(1, MaxPlayers),
            GamePort = GamePort,
            QueryPort = QueryPort,
            RconPort = RconPort,
            WebAdminPort = WebAdminPort,
            RestApiPort = RestApiPort,
            ReliablePort = ReliablePort,
            SteamBetaBranch = SteamBetaBranch.Trim(),
            JavaMajorVersion = JavaMajorVersion,
            JvmPreset = MinecraftJvmPresets.Normalize(JvmPreset),
            MinRamMb = Math.Clamp(MinRamMb, 512, 131072),
            MaxRamMb = Math.Max(MinRamMb, Math.Clamp(MaxRamMb, 512, 131072)),
            EulaAccepted = EulaAccepted,
            AdminPassword = AdminPassword,
            ServerPassword = ServerPassword,
            RconEnabled = SelectedGame.PrimaryRemoteAdmin == RemoteAdminProtocol.SourceRcon || SelectedGame.SecondaryRemoteAdmin == RemoteAdminProtocol.SourceRcon,
            TelnetEnabled = SelectedGame.PrimaryRemoteAdmin == RemoteAdminProtocol.Telnet,
            RestApiEnabled = SelectedGame.SupportsRestApi,
            Mods = Mods.Trim(),
            ClusterId = ClusterId.Trim(),
            ClusterDirectory = ClusterDirectory.Trim(),
            ValidateOnUpdate = ValidateFiles,
            HangWatchdogGracePeriodMinutes = string.Equals(SelectedGame.Id, "asa", StringComparison.OrdinalIgnoreCase) ? 10 : 5
        };

        var selectedGame = SelectedGame;
        var selectedBlueprint = SelectedBlueprint is not null && !string.IsNullOrEmpty(SelectedBlueprint.Id)
            ? SelectedBlueprint
            : null;
        var validateFiles = ValidateFiles;

        if (selectedBlueprint is not null && selectedGame.SupportsMods && !string.IsNullOrWhiteSpace(selectedBlueprint.ModIds))
            profile.Mods = selectedBlueprint.ModIds;

        if (selectedGame.SupportsJavaRuntime && InstallMinecraftLoaderNow)
        {
            if (string.IsNullOrWhiteSpace(SelectedMinecraftVersion))
            {
                DarkMessageDialog.Show(
                    string.IsNullOrWhiteSpace(MinecraftLoaderError)
                        ? Loc.Get("Mc_LoaderLoadingVersions")
                        : MinecraftLoaderError,
                    Loc.Get("Mc_LoaderDialog_Header"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            await StartMinecraftLoaderBackgroundInstallAsync(profile, selectedGame, selectedBlueprint);
            return;
        }

        if (!InstallViaSteamCmdNow || !selectedGame.UsesSteamCmd)
        {
            if (selectedBlueprint is not null)
                _main.BlueprintService.ApplyBlueprintToServer(selectedBlueprint, profile, selectedGame, createConfigFilesIfMissing: true);
            else
                _main.ProfileConfigSync.SyncProfileToConfigs(profile, selectedGame, createIfMissing: false);

            var instantCard = _main.AddProfile(profile);
            _main.SelectServer(instantCard);
            Completed?.Invoke(instantCard);
            return;
        }

        // Immediately create, save and display the new server so it stays visible even if the wizard is closed.
        var card = _main.AddProfile(profile);
        _main.SelectServer(card);

        IsInstalling = true;
        IsInstallIndeterminate = true;
        InstallProgress = 0;
        InstallPercentDisplay = "…";
        InstallStatusText = "Starte SteamCMD-Installation...";
        InstallLogs.Clear();

        var uiDispatcher = Application.Current.Dispatcher;
        string? jobId = null;
        var job = _main.BackgroundTasks.StartJob($"Installiere {profile.Name}", "Installation", isCancellable: true, async (reporter, ct) =>
        {
            try
            {
                await uiDispatcher.InvokeAsync(() =>
                {
                    _main.ProcessManager.SetStatus(profile.Id, ServerStatus.Installing);
                    card.BeginSteamCmdProgress(isInitialInstall: true, $"Starte SteamCMD für {profile.Name}...", jobId);
                });

                reporter.Report(0, $"Verbinde mit Steam für {profile.Name}...", isIndeterminate: true);

                var prog = new DirectProgress<SteamCmdProgress>(p =>
                {
                    reporter.Report(p.Percent, $"{p.Stage}: {p.Message}", p.IsIndeterminate);
                    card.ReportSteamCmdProgress(p);
                    QueueWizardProgressUpdate(uiDispatcher, p);
                });

                var ok = await _main.SteamCmd.InstallOrUpdateServerAsync(
                    profile,
                    selectedGame,
                    validateFiles,
                    prog,
                    line =>
                    {
                        _main.ProcessManager.AppendSystemLog(profile.Id, line, LogSource.SteamCmd);
                        QueueWizardInstallLog(uiDispatcher, line);
                    },
                    ct);

                if (ok)
                {
                    if (selectedBlueprint is not null)
                        _main.BlueprintService.ApplyBlueprintToServer(selectedBlueprint, profile, selectedGame, createConfigFilesIfMissing: true);
                    else
                        _main.ProfileConfigSync.SyncProfileToConfigs(profile, selectedGame, createIfMissing: false);

                    await uiDispatcher.InvokeAsync(() =>
                    {
                        card.ConfigEditor.LoadSelectedFile();
                        _main.SaveProfiles();
                        _main.ProcessManager.SetStatus(profile.Id, ServerStatus.Offline);
                        card.EndSteamCmdProgress();
                        IsInstalling = false;
                        _main.ShowToast($"\"{profile.Name}\" erfolgreich installiert und bereit.");
                        Completed?.Invoke(card);
                    });
                }
                else
                {
                    await uiDispatcher.InvokeAsync(() =>
                    {
                        _main.ProcessManager.SetStatus(profile.Id, ServerStatus.Error, "SteamCMD-Installation mit Fehlern beendet");
                        card.EndSteamCmdProgress();
                        IsInstalling = false;
                        _main.ShowToast($"Installation von \"{profile.Name}\" mit Fehlern beendet – Details in der Konsole.");
                    });
                }
            }
            catch (OperationCanceledException)
            {
                await uiDispatcher.InvokeAsync(() =>
                {
                    _main.ProcessManager.SetStatus(profile.Id, ServerStatus.Offline);
                    card.EndSteamCmdProgress();
                    IsInstalling = false;
                    _main.ShowToast($"Installation von \"{profile.Name}\" abgebrochen (Profil bleibt erhalten).");
                });
            }
            catch (Exception ex)
            {
                await uiDispatcher.InvokeAsync(() =>
                {
                    _main.ProcessManager.SetStatus(profile.Id, ServerStatus.Error, ex.Message);
                    card.EndSteamCmdProgress();
                    IsInstalling = false;
                    _main.ShowToast($"Installation fehlgeschlagen: {ex.Message}");
                });
            }
            finally
            {
                _activeInstallJobId = null;
            }
        });

        jobId = job.Id;
        _activeInstallJobId = job.Id;
        if (card.IsSteamCmdBusy && string.IsNullOrWhiteSpace(card.ActiveSteamCmdJobId))
            card.ActiveSteamCmdJobId = job.Id;

        await Task.CompletedTask;
    }

    private Task StartMinecraftLoaderBackgroundInstallAsync(
        ServerProfile profile,
        IGameDefinition selectedGame,
        ServerBlueprint? selectedBlueprint)
    {
        var loader = SelectedMinecraftLoader;
        var mcVersion = SelectedMinecraftVersion.Trim();
        var loaderVersion = loader == MinecraftLoaderType.Vanilla ? "release" : SelectedLoaderVersion.Trim();

        profile.MinecraftLoader = loader.ToString();
        profile.MinecraftVersion = mcVersion;

        var card = _main.AddProfile(profile);
        _main.SelectServer(card);

        IsInstalling = true;
        IsInstallIndeterminate = true;
        InstallProgress = 0;
        InstallPercentDisplay = "…";
        InstallStatusText = $"{loader} {mcVersion}...";
        InstallLogs.Clear();

        var uiDispatcher = Application.Current.Dispatcher;
        string? jobId = null;
        var job = _main.BackgroundTasks.StartJob($"Installiere {loader} {mcVersion} ({profile.Name})", "Minecraft", isCancellable: true, async (reporter, ct) =>
        {
            try
            {
                await uiDispatcher.InvokeAsync(() =>
                {
                    _main.ProcessManager.SetStatus(profile.Id, ServerStatus.Installing);
                    card.BeginSteamCmdProgress(isInitialInstall: true, $"Installiere {loader} {mcVersion}...", jobId);
                });

                var progress = new DirectProgress<MinecraftInstallProgress>(p =>
                {
                    reporter.Report(p.Percent, $"{p.Stage}: {p.Message}", p.IsIndeterminate);
                    var steamProgress = new SteamCmdProgress(p.Percent, p.Stage, p.Message, p.IsIndeterminate);
                    card.ReportSteamCmdProgress(steamProgress);
                    QueueWizardProgressUpdate(uiDispatcher, steamProgress);
                });

                var result = await _main.MinecraftLoaderInstaller.InstallLoaderAsync(
                    profile.InstallDirectory,
                    loader,
                    mcVersion,
                    loaderVersion,
                    progress,
                    line =>
                    {
                        _main.ProcessManager.AppendSystemLog(profile.Id, line, LogSource.System);
                        QueueWizardInstallLog(uiDispatcher, line);
                    },
                    ct);

                if (result.Success)
                {
                    profile.MinecraftLoader = result.Loader.ToString();
                    profile.MinecraftVersion = result.MinecraftVersion;
                    if (selectedBlueprint is not null)
                        _main.BlueprintService.ApplyBlueprintToServer(selectedBlueprint, profile, selectedGame, createConfigFilesIfMissing: true);
                    else
                        _main.ProfileConfigSync.SyncProfileToConfigs(profile, selectedGame, createIfMissing: false);

                    await uiDispatcher.InvokeAsync(() =>
                    {
                        card.NotifyMinecraftInfoChanged();
                        card.ConfigEditor.LoadSelectedFile();
                        _main.SaveProfiles();
                        _main.ProcessManager.SetStatus(profile.Id, ServerStatus.Offline);
                        card.EndSteamCmdProgress();
                        IsInstalling = false;
                        _main.ShowToast(Loc.Format("Mc_LoaderCompleteToast", result.Loader, result.MinecraftVersion, result.RecommendedJavaMajor));
                        Completed?.Invoke(card);
                    });
                }
                else
                {
                    await uiDispatcher.InvokeAsync(() =>
                    {
                        _main.ProcessManager.SetStatus(profile.Id, ServerStatus.Error, result.Message);
                        card.EndSteamCmdProgress();
                        IsInstalling = false;
                        _main.ShowToast(result.Message);
                    });
                }
            }
            catch (OperationCanceledException)
            {
                await uiDispatcher.InvokeAsync(() =>
                {
                    _main.ProcessManager.SetStatus(profile.Id, ServerStatus.Offline);
                    card.EndSteamCmdProgress();
                    IsInstalling = false;
                    _main.ShowToast($"Installation von \"{profile.Name}\" abgebrochen (Profil bleibt erhalten).");
                });
            }
            catch (Exception ex)
            {
                await uiDispatcher.InvokeAsync(() =>
                {
                    _main.ProcessManager.SetStatus(profile.Id, ServerStatus.Error, ex.Message);
                    card.EndSteamCmdProgress();
                    IsInstalling = false;
                    _main.ShowToast($"Installation fehlgeschlagen: {ex.Message}");
                });
            }
            finally
            {
                _activeInstallJobId = null;
            }
        });

        jobId = job.Id;
        _activeInstallJobId = job.Id;
        if (card.IsSteamCmdBusy && string.IsNullOrWhiteSpace(card.ActiveSteamCmdJobId))
            card.ActiveSteamCmdJobId = job.Id;

        return Task.CompletedTask;
    }

    private void QueueWizardProgressUpdate(Dispatcher uiDispatcher, SteamCmdProgress progress)
    {
        Volatile.Write(ref _pendingInstallProgress, progress);
        if (Interlocked.CompareExchange(ref _installProgressFlushScheduled, 1, 0) != 0)
            return;

        _ = uiDispatcher.InvokeAsync(() =>
        {
            try
            {
                while (Interlocked.Exchange(ref _pendingInstallProgress, null) is { } latest)
                {
                    InstallProgress = Math.Clamp(latest.Percent, 0, 100);
                    IsInstallIndeterminate = latest.IsIndeterminate;
                    InstallPercentDisplay = latest.IsIndeterminate ? "…" : SteamCmdService.FormatPercent(latest.Percent);
                    InstallStatusText = $"{latest.Stage}: {latest.Message}";
                }
            }
            finally
            {
                Interlocked.Exchange(ref _installProgressFlushScheduled, 0);
                if (Volatile.Read(ref _pendingInstallProgress) is { } retry)
                    QueueWizardProgressUpdate(uiDispatcher, retry);
            }
        }, DispatcherPriority.DataBind);
    }

    private void QueueWizardInstallLog(Dispatcher uiDispatcher, string line)
    {
        _pendingInstallLogs.Enqueue(line);
        while (_pendingInstallLogs.Count > 600)
            _pendingInstallLogs.TryDequeue(out _);

        if (Interlocked.CompareExchange(ref _installLogFlushScheduled, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            await Task.Delay(100).ConfigureAwait(false);
            await uiDispatcher.InvokeAsync(() =>
            {
                var added = 0;
                while (added < 150 && _pendingInstallLogs.TryDequeue(out var entry))
                {
                    InstallLogs.Add(entry);
                    while (InstallLogs.Count > 300)
                        InstallLogs.RemoveAt(0);
                    added++;
                }

                Interlocked.Exchange(ref _installLogFlushScheduled, 0);
                if (!_pendingInstallLogs.IsEmpty &&
                    Interlocked.CompareExchange(ref _installLogFlushScheduled, 1, 0) == 0)
                {
                    _ = uiDispatcher.InvokeAsync(() =>
                    {
                        while (_pendingInstallLogs.TryDequeue(out var rest))
                        {
                            InstallLogs.Add(rest);
                            while (InstallLogs.Count > 300)
                                InstallLogs.RemoveAt(0);
                        }
                        Interlocked.Exchange(ref _installLogFlushScheduled, 0);
                    }, DispatcherPriority.Background);
                }
            }, DispatcherPriority.Background);
        });
    }

    [RelayCommand]
    public void CancelInstall()
    {
        if (!string.IsNullOrWhiteSpace(_activeInstallJobId))
            _main.BackgroundTasks.CancelJob(_activeInstallJobId);
    }

    private static string SanitizeFolder(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Server" : cleaned;
    }
}

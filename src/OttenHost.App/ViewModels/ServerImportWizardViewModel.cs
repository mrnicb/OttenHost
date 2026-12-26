using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services.Import;
using OttenHost.Services.Validation;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public sealed record ZipWorldBackupOption(string DisplayLabel, string FullPath, string ServerName);

public sealed partial class ServerImportItemViewModel : ObservableObject
{
    public ServerImportCandidate Candidate { get; }
    public IReadOnlyList<string> AvailableMaps { get; }
    public int SteamClientAppId { get; }
    public string ExecutableRelativePath { get; }
    public string FallbackExecutableRelativePath { get; }

    [ObservableProperty] private bool _isSelected = true;
    [ObservableProperty] private string _sessionName;
    [ObservableProperty] private string _mapName;
    [ObservableProperty] private int _gamePort;
    [ObservableProperty] private int _queryPort;
    [ObservableProperty] private int _rconPort;
    [ObservableProperty] private int _webAdminPort;
    [ObservableProperty] private int _restApiPort;
    [ObservableProperty] private int _reliablePort;
    [ObservableProperty] private string _steamBetaBranch;
    [ObservableProperty] private int _javaMajorVersion;
    [ObservableProperty] private int _minRamMb;
    [ObservableProperty] private int _maxRamMb;
    [ObservableProperty] private bool _eulaAccepted;
    [ObservableProperty] private string _minecraftVersion;
    [ObservableProperty] private string _minecraftLoader;
    [ObservableProperty] private bool _rconEnabled;
    [ObservableProperty] private bool _telnetEnabled;
    [ObservableProperty] private bool _restApiEnabled;
    [ObservableProperty] private int _maxPlayers;
    [ObservableProperty] private string _adminPassword;
    [ObservableProperty] private string _mods;
    [ObservableProperty] private string _clusterId;
    [ObservableProperty] private string _clusterDirectory;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPortsAutoAdjustedNote))]
    private string _portsAutoAdjustedNote = string.Empty;

    public bool HasPortsAutoAdjustedNote => !string.IsNullOrWhiteSpace(PortsAutoAdjustedNote);

    public string GameId => Candidate.GameId;
    public string GameDisplayName => Candidate.GameDisplayName;
    public string OriginType => Candidate.OriginType;
    public bool IsSteamClientInstall => Candidate.IsSteamClientInstall;
    public string SourceDirectory => Candidate.SourceDirectory;
    public bool IsAsa => Candidate.GameId == "asa";

    public string ExecutableStatus => Candidate.HasExecutable
        ? $"Executable erkannt: {Path.GetFileName(Candidate.DetectedExecutablePath)}"
        : "Server-Executable fehlt (optional per SteamCMD nachladen)";

    public string ConfigStatus => Candidate.ConfigPaths.Count > 0
        ? (Candidate.UsedDefaultConfigTemplate
            ? $"Vorlage erkannt: {string.Join(", ", Candidate.ConfigPaths.Select(Path.GetFileName))}"
            : $"Configs erkannt: {string.Join(", ", Candidate.ConfigPaths.Select(Path.GetFileName))}")
        : "Keine Konfigurationsdatei gefunden";

    public string SaveStatus => Candidate.DetectedSaveMaps.Count > 0
        ? $"Savegames: {string.Join(", ", Candidate.DetectedSaveMaps)}"
        : (Candidate.DetectedSaveDirectory is not null
            ? $"Savegame-Ordner: {Candidate.DetectedSaveDirectory}"
            : "Keine Savegames gefunden");

    public string BackupStatus => Candidate.DetectedBackupDirectory is not null
        ? $"Backup-Ordner: {Candidate.DetectedBackupDirectory}"
        : "Kein bestehender Backup-Ordner";

    public ServerImportItemViewModel(
        ServerImportCandidate candidate,
        IReadOnlyList<string>? availableMaps = null,
        IGameDefinition? game = null)
    {
        Candidate = candidate;
        AvailableMaps = availableMaps ?? game?.AvailableMaps ?? [];
        SteamClientAppId = game?.SteamClientAppId ?? 0;
        ExecutableRelativePath = !string.IsNullOrWhiteSpace(candidate.DetectedExecutablePath)
            ? candidate.DetectedExecutablePath
            : (game?.ServerExecutableRelativePath ?? string.Empty);
        FallbackExecutableRelativePath = game?.FallbackExecutableRelativePath ?? string.Empty;
        _sessionName = candidate.SessionName;
        _mapName = candidate.MapName;
        _gamePort = candidate.GamePort;
        _queryPort = candidate.QueryPort;
        _rconPort = candidate.RconPort;
        _webAdminPort = candidate.WebAdminPort;
        _restApiPort = candidate.RestApiPort;
        _reliablePort = candidate.ReliablePort;
        _steamBetaBranch = candidate.SteamBetaBranch;
        _javaMajorVersion = candidate.JavaMajorVersion;
        _minRamMb = candidate.MinRamMb;
        _maxRamMb = candidate.MaxRamMb;
        _eulaAccepted = candidate.EulaAccepted;
        _minecraftVersion = candidate.MinecraftVersion;
        _minecraftLoader = candidate.MinecraftLoader;
        _rconEnabled = candidate.RconEnabled;
        _telnetEnabled = candidate.TelnetEnabled;
        _restApiEnabled = candidate.RestApiEnabled;
        _maxPlayers = candidate.MaxPlayers;
        _adminPassword = candidate.AdminPassword;
        _mods = candidate.Mods;
        _clusterId = candidate.ClusterId;
        _clusterDirectory = candidate.ClusterDirectory;
    }

    public ServerProfile BuildOverrides() => new()
    {
        GameId = Candidate.GameId,
        Name = SessionName,
        MapName = MapName,
        GamePort = GamePort,
        QueryPort = QueryPort,
        RconPort = RconPort,
        WebAdminPort = WebAdminPort,
        RestApiPort = RestApiPort,
        ReliablePort = ReliablePort,
        SteamBetaBranch = SteamBetaBranch,
        JavaMajorVersion = JavaMajorVersion,
        MinRamMb = MinRamMb,
        MaxRamMb = MaxRamMb,
        EulaAccepted = EulaAccepted,
        MinecraftVersion = MinecraftVersion,
        MinecraftLoader = MinecraftLoader,
        RconEnabled = RconEnabled,
        TelnetEnabled = TelnetEnabled,
        RestApiEnabled = RestApiEnabled,
        MaxPlayers = MaxPlayers,
        AdminPassword = AdminPassword,
        Mods = Mods,
        ClusterId = ClusterId,
        ClusterDirectory = ClusterDirectory
    };
}

public sealed partial class ServerImportWizardViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public ObservableCollection<ServerImportItemViewModel> Candidates { get; } = [];
    public ObservableCollection<ZipWorldBackupOption> AvailableWorldBackups { get; } = [];

    [ObservableProperty] private string _selectedFolder = string.Empty;
    [ObservableProperty] private bool _isCopyMode;
    [ObservableProperty] private bool _copyOnlySavesAndConfigs;
    [ObservableProperty] private string _copyDestinationRoot = string.Empty;
    [ObservableProperty] private bool _allowSteamCmdUpdatesInPlace = true;
    [ObservableProperty] private bool _hasAnySteamClientCandidate;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExecuteImport))]
    [NotifyPropertyChangedFor(nameof(CanExecuteZipImport))]
    private bool _isBusy;
    [ObservableProperty] private bool _isImportingCopy;
    [ObservableProperty] private string _statusText = "Wähle einen ASAM-, Steam- oder beliebigen Server-Ordner oder durchsuche automatisch deine Steam-Bibliotheken.";
    [ObservableProperty] private double _copyProgress;

    // ZIP import + optional world selection step
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedZip))]
    [NotifyPropertyChangedFor(nameof(SelectedZipFileName))]
    [NotifyPropertyChangedFor(nameof(CanExecuteZipImport))]
    private string _selectedZipPath = string.Empty;
    [ObservableProperty] private string _zipServerName = string.Empty;
    [ObservableProperty] private WorldImportSourceKind _selectedWorldSourceKind = WorldImportSourceKind.None;
    [ObservableProperty] private ServerCardViewModel? _selectedMigrationSourceServer;
    [ObservableProperty] private string _selectedWorldFolderPath = string.Empty;
    [ObservableProperty] private string _selectedWorldZipPath = string.Empty;
    [ObservableProperty] private string _selectedBackupZipPath = string.Empty;
    [ObservableProperty] private ZipWorldBackupOption? _selectedBackupOption;
    [ObservableProperty] private bool _includeConfigsFromExistingServer = true;

    public IReadOnlyList<ServerCardViewModel> AvailableMinecraftServers { get; }
    public bool HasExistingMinecraftServers => AvailableMinecraftServers.Count > 0;
    public bool HasAvailableWorldBackups => AvailableWorldBackups.Count > 0;
    public bool HasSelectedZip => !string.IsNullOrWhiteSpace(SelectedZipPath);
    public string SelectedZipFileName => string.IsNullOrWhiteSpace(SelectedZipPath) ? string.Empty : Path.GetFileName(SelectedZipPath);
    public bool CanExecuteZipImport => HasSelectedZip && !IsBusy;

    public bool IsWorldNone
    {
        get => SelectedWorldSourceKind == WorldImportSourceKind.None;
        set { if (value) SelectedWorldSourceKind = WorldImportSourceKind.None; }
    }

    public bool IsWorldExistingServer
    {
        get => SelectedWorldSourceKind == WorldImportSourceKind.ExistingServer;
        set { if (value) SelectedWorldSourceKind = WorldImportSourceKind.ExistingServer; }
    }

    public bool IsWorldFolder
    {
        get => SelectedWorldSourceKind == WorldImportSourceKind.WorldFolder;
        set { if (value) SelectedWorldSourceKind = WorldImportSourceKind.WorldFolder; }
    }

    public bool IsWorldZip
    {
        get => SelectedWorldSourceKind == WorldImportSourceKind.WorldZip;
        set { if (value) SelectedWorldSourceKind = WorldImportSourceKind.WorldZip; }
    }

    public bool IsWorldBackupZip
    {
        get => SelectedWorldSourceKind == WorldImportSourceKind.BackupZip;
        set { if (value) SelectedWorldSourceKind = WorldImportSourceKind.BackupZip; }
    }

    private string? _activeCopyJobId;

    public bool HasCandidates => Candidates.Count > 0;
    public bool CanExecuteImport => HasCandidates && !IsBusy;

    public bool IsInPlaceMode
    {
        get => !IsCopyMode;
        set => IsCopyMode = !value;
    }

    public bool CopyFullServer
    {
        get => !CopyOnlySavesAndConfigs;
        set => CopyOnlySavesAndConfigs = !value;
    }

    public event Action? Completed;

    public ServerImportWizardViewModel(MainViewModel main)
    {
        _main = main;
        _copyDestinationRoot = Path.Combine(main.Settings.DefaultServersDirectory ?? main.Paths.DefaultServersDir, "Imported");
        AvailableMinecraftServers = main.Servers
            .Where(s => string.Equals(s.Game.Id, "minecraft", StringComparison.OrdinalIgnoreCase))
            .ToList();
        _selectedMigrationSourceServer = AvailableMinecraftServers.FirstOrDefault();
        RefreshAvailableWorldBackups();
    }

    partial void OnIsCopyModeChanged(bool value) => OnPropertyChanged(nameof(IsInPlaceMode));
    partial void OnCopyOnlySavesAndConfigsChanged(bool value) => OnPropertyChanged(nameof(CopyFullServer));

    partial void OnSelectedWorldSourceKindChanged(WorldImportSourceKind value)
    {
        OnPropertyChanged(nameof(IsWorldNone));
        OnPropertyChanged(nameof(IsWorldExistingServer));
        OnPropertyChanged(nameof(IsWorldFolder));
        OnPropertyChanged(nameof(IsWorldZip));
        OnPropertyChanged(nameof(IsWorldBackupZip));
    }

    partial void OnSelectedBackupOptionChanged(ZipWorldBackupOption? value)
    {
        if (value is not null && !string.IsNullOrWhiteSpace(value.FullPath))
            SelectedBackupZipPath = value.FullPath;
    }

    private void RefreshAvailableWorldBackups()
    {
        AvailableWorldBackups.Clear();
        foreach (var server in AvailableMinecraftServers)
        {
            foreach (var backup in server.Backups.OrderByDescending(b => b.CreatedAt))
            {
                if (string.IsNullOrWhiteSpace(backup.FullPath) || !File.Exists(backup.FullPath))
                    continue;

                var label = $"{server.Name} — {backup.CreatedAt.LocalDateTime:dd.MM.yyyy HH:mm} ({backup.FileName})";
                AvailableWorldBackups.Add(new ZipWorldBackupOption(label, backup.FullPath, server.Name));
            }
        }

        SelectedBackupOption = AvailableWorldBackups.FirstOrDefault();
        OnPropertyChanged(nameof(HasAvailableWorldBackups));
    }

    [RelayCommand]
    public async Task ScanFolderAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedFolder) || !Directory.Exists(SelectedFolder))
        {
            DarkMessageDialog.Show("Bitte wähle einen gültigen Ordner aus.", "Server importieren", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ClearSelectedZip();
        IsBusy = true;
        StatusText = "Analysiere Ordner (streng nur lesend, keine Dateien werden verändert)...";
        Candidates.Clear();
        OnPropertyChanged(nameof(HasCandidates));
        OnPropertyChanged(nameof(CanExecuteImport));

        try
        {
            var found = await _main.ServerImportService.InspectFolderAsync(SelectedFolder);
            PopulateCandidates(found, "Im gewählten Ordner");
        }
        catch (Exception ex)
        {
            StatusText = $"Analyse fehlgeschlagen: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void ImportCurseForgeZip()
    {
        var dlg = new OpenFileDialog
        {
            Title = "CurseForge Server-Pack ZIP auswählen",
            Filter = "ZIP-Archiv (*.zip)|*.zip"
        };

        if (dlg.ShowDialog() != true)
            return;

        Candidates.Clear();
        OnPropertyChanged(nameof(HasCandidates));
        OnPropertyChanged(nameof(CanExecuteImport));

        SelectedZipPath = dlg.FileName;
        ZipServerName = ServerPathGuard.EnsureUniqueServerName(
            Path.GetFileNameWithoutExtension(dlg.FileName),
            _main.Servers.Select(s => s.Profile),
            fallbackBaseName: "Minecraft",
            preferImportSuffixOnCollision: true);
        SelectedWorldSourceKind = WorldImportSourceKind.None;
        SelectedWorldFolderPath = string.Empty;
        SelectedWorldZipPath = string.Empty;
        RefreshAvailableWorldBackups();
        StatusText = Loc.Format("Import_ZipReadyStatus", SelectedZipFileName);
    }

    [RelayCommand]
    public void ClearSelectedZip()
    {
        SelectedZipPath = string.Empty;
        ZipServerName = string.Empty;
        SelectedWorldSourceKind = WorldImportSourceKind.None;
        SelectedWorldFolderPath = string.Empty;
        SelectedWorldZipPath = string.Empty;
        SelectedBackupZipPath = string.Empty;
    }

    [RelayCommand]
    public void BrowseWorldFolder()
    {
        var dlg = new OpenFolderDialog
        {
            Title = Loc.Get("Import_WorldBrowseFolder")
        };

        if (dlg.ShowDialog() == true)
        {
            SelectedWorldFolderPath = dlg.FolderName;
            SelectedWorldSourceKind = WorldImportSourceKind.WorldFolder;
        }
    }

    [RelayCommand]
    public void BrowseWorldZip()
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.Get("Import_WorldBrowseZip"),
            Filter = "ZIP-Archiv (*.zip)|*.zip"
        };

        if (dlg.ShowDialog() == true)
        {
            SelectedWorldZipPath = dlg.FileName;
            SelectedWorldSourceKind = WorldImportSourceKind.WorldZip;
        }
    }

    [RelayCommand]
    public void BrowseBackupZip()
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.Get("Import_WorldBrowseZip"),
            Filter = "Backup ZIP (*.zip)|*.zip"
        };

        if (dlg.ShowDialog() == true)
        {
            SelectedBackupZipPath = dlg.FileName;
            SelectedWorldSourceKind = WorldImportSourceKind.BackupZip;
        }
    }

    [RelayCommand]
    public Task ExecuteZipImportAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedZipPath) || !File.Exists(SelectedZipPath))
        {
            DarkMessageDialog.Show(
                Loc.Format("Import_WorldMissingPathErr", SelectedZipPath),
                Loc.Get("Import_ZipCardTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return Task.CompletedTask;
        }

        var worldRequest = new WorldImportRequest
        {
            SourceKind = SelectedWorldSourceKind,
            IncludeConfigsFromExistingServer = IncludeConfigsFromExistingServer
        };

        ServerCardViewModel? existingSourceCard = null;
        switch (SelectedWorldSourceKind)
        {
            case WorldImportSourceKind.ExistingServer:
                existingSourceCard = SelectedMigrationSourceServer;
                if (existingSourceCard is null)
                {
                    DarkMessageDialog.Show(
                        Loc.Format("Import_WorldMissingPathErr", "-"),
                        Loc.Get("Import_ZipCardTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return Task.CompletedTask;
                }

                if (existingSourceCard.IsRunningOrStarting)
                {
                    DarkMessageDialog.Show(
                        Loc.Format("Import_WorldRunningSourceErr", existingSourceCard.Name),
                        Loc.Get("Import_ZipCardTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return Task.CompletedTask;
                }

                worldRequest.SourcePath = existingSourceCard.Profile.InstallDirectory;
                break;

            case WorldImportSourceKind.WorldFolder:
                if (string.IsNullOrWhiteSpace(SelectedWorldFolderPath) || !Directory.Exists(SelectedWorldFolderPath))
                {
                    DarkMessageDialog.Show(
                        Loc.Format("Import_WorldMissingPathErr", SelectedWorldFolderPath),
                        Loc.Get("Import_ZipCardTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return Task.CompletedTask;
                }

                worldRequest.SourcePath = SelectedWorldFolderPath.Trim();
                break;

            case WorldImportSourceKind.WorldZip:
                if (string.IsNullOrWhiteSpace(SelectedWorldZipPath) || !File.Exists(SelectedWorldZipPath))
                {
                    DarkMessageDialog.Show(
                        Loc.Format("Import_WorldMissingPathErr", SelectedWorldZipPath),
                        Loc.Get("Import_ZipCardTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return Task.CompletedTask;
                }

                worldRequest.SourcePath = SelectedWorldZipPath.Trim();
                break;

            case WorldImportSourceKind.BackupZip:
                var backupPath = !string.IsNullOrWhiteSpace(SelectedBackupZipPath)
                    ? SelectedBackupZipPath.Trim()
                    : SelectedBackupOption?.FullPath ?? string.Empty;
                if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
                {
                    DarkMessageDialog.Show(
                        Loc.Format("Import_WorldMissingPathErr", backupPath),
                        Loc.Get("Import_ZipCardTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return Task.CompletedTask;
                }

                worldRequest.SourcePath = backupPath;
                break;
        }

        var zipPath = SelectedZipPath;
        var baseServersDir = _main.Settings.DefaultServersDirectory ?? _main.Paths.DefaultServersDir;
        var fallbackStem = Path.GetFileNameWithoutExtension(zipPath);
        var finalName = ServerPathGuard.EnsureUniqueServerName(
            ZipServerName,
            _main.Servers.Select(s => s.Profile),
            fallbackBaseName: fallbackStem,
            preferImportSuffixOnCollision: true);

        var safeFolder = SanitizeFolder(finalName);
        var destDir = Path.Combine(baseServersDir, safeFolder);
        var usedPaths = _main.Servers.Select(s => s.Profile.InstallDirectory)
            .Concat(_main.TrashService.GetAll().Select(t => t.Profile.InstallDirectory))
            .ToList();
        if (usedPaths.Any(p => ServerPathGuard.PathsOverlap(destDir, p)) ||
            (Directory.Exists(destDir) && Directory.EnumerateFileSystemEntries(destDir).Any()))
        {
            destDir = ServerPathGuard.SuggestUniqueDirectory(destDir, usedPaths);
        }

        IsBusy = true;
        IsImportingCopy = true;
        CopyProgress = 0;
        StatusText = $"Entpacke CurseForge Server-Pack \"{Path.GetFileName(zipPath)}\"...";

        var mainDispatcher = Application.Current.Dispatcher;
        var jobInfo = _main.BackgroundTasks.StartJob($"CurseForge ZIP: {finalName}", "Import", isCancellable: true, async (reporter, ct) =>
        {
            try
            {
                var prog = new Progress<(int Done, int Total, string CurrentFile)>(p =>
                {
                    var pct = p.Total > 0 ? p.Done * 100.0 / p.Total : 0;
                    reporter.Report(pct, $"{p.Done}/{p.Total}: {p.CurrentFile}");
                    _ = mainDispatcher.InvokeAsync(() =>
                    {
                        CopyProgress = pct;
                        StatusText = $"Entpacke {p.Done}/{p.Total}: {p.CurrentFile}";
                    });
                });

                var candidate = await _main.ServerImportService.ExtractAndInspectCurseForgeZipAsync(zipPath, destDir, prog, ct);
                var game = _main.Registry.GetById("minecraft");
                // Always keep the user-chosen server name instead of overwriting it with ZIP's server.properties motd.
                var profile = _main.ServerImportService.ImportInPlace(
                    candidate,
                    overrides: new ServerProfile { Name = finalName },
                    allowSteamCmdUpdates: false);

                string worldNote = string.Empty;
                if (worldRequest.SourceKind != WorldImportSourceKind.None && game is not null)
                {
                    var worldProg = new Progress<(int Done, int Total, string CurrentItem)>(p =>
                    {
                        var pct = p.Total > 0 ? p.Done * 100.0 / p.Total : 0;
                        reporter.Report(pct, $"Welt: {p.Done}/{p.Total} {p.CurrentItem}");
                        _ = mainDispatcher.InvokeAsync(() =>
                        {
                            CopyProgress = pct;
                            StatusText = $"Übernehme Welt: {p.CurrentItem}";
                        });
                    });

                    var worldResult = await _main.WorldImport.ApplyWorldAsync(
                        worldRequest,
                        profile,
                        game,
                        _main.BackupService.GetBackupDirectory(profile),
                        worldProg,
                        ct).ConfigureAwait(false);

                    if (worldResult.Applied)
                        worldNote = $" · Welt: {worldResult.Summary}";
                }

                // Double guard: preserve target server name even after world/config import.
                profile.Name = finalName;

                await mainDispatcher.InvokeAsync(() =>
                {
                    if (game is not null)
                    {
                        _main.PortConflictService.EnsureRconAndConflictFreePorts(
                            profile,
                            _main.Servers.Select(s => s.Profile),
                            game,
                            checkSystemLocalPorts: true,
                            resolveGame: id => _main.Registry.GetById(id));

                        _main.ProfileConfigSync.SyncProfileToConfigs(profile, game, createIfMissing: true);
                    }

                    var added = _main.AddProfile(profile);
                    _main.SelectServer(added);
                    _main.ShowToast($"CurseForge-Server \"{profile.Name}\" ({profile.MinecraftLoader} {profile.MinecraftVersion}) angelegt{worldNote}.");
                    IsImportingCopy = false;
                    IsBusy = false;
                    Completed?.Invoke();
                });
            }
            catch (OperationCanceledException)
            {
                await mainDispatcher.InvokeAsync(() =>
                {
                    IsImportingCopy = false;
                    IsBusy = false;
                    StatusText = "CurseForge-ZIP-Import abgebrochen.";
                });
            }
            catch (Exception ex)
            {
                await mainDispatcher.InvokeAsync(() =>
                {
                    IsImportingCopy = false;
                    IsBusy = false;
                    StatusText = $"CurseForge-ZIP-Import fehlgeschlagen: {ex.Message}";
                    DarkMessageDialog.Show($"CurseForge ZIP konnte nicht entpackt werden:\n{ex.Message}", "Server importieren", MessageBoxButton.OK, MessageBoxImage.Error);
                });
            }
        });

        _activeCopyJobId = jobInfo.Id;
        return Task.CompletedTask;
    }

    [RelayCommand]
    public async Task ScanSteamLibrariesAsync()
    {
        ClearSelectedZip();
        IsBusy = true;
        StatusText = "Durchsuche installierte Steam-Bibliotheken (steamapps\\common)...";
        Candidates.Clear();
        OnPropertyChanged(nameof(HasCandidates));
        OnPropertyChanged(nameof(CanExecuteImport));

        try
        {
            var extraRoots = GetSteamPathsFromWindowsRegistry();
            var found = await _main.ServerImportService.DiscoverSteamServersAsync(extraRoots);
            PopulateCandidates(found, "In deinen Steam-Bibliotheken");
        }
        catch (Exception ex)
        {
            StatusText = $"Steam-Suche fehlgeschlagen: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void PopulateCandidates(List<ServerImportCandidate> found, string sourceLabel)
    {
        var occupiedProfiles = _main.Servers.Select(s => s.Profile).ToList();

        foreach (var c in found)
        {
            var game = _main.Registry.GetById(c.GameId);
            var item = new ServerImportItemViewModel(c, game?.AvailableMaps, game);
            item.SessionName = ServerPathGuard.EnsureUniqueServerName(
                item.SessionName,
                occupiedProfiles,
                fallbackBaseName: game?.ShortName ?? "Server",
                preferImportSuffixOnCollision: true);

            if (game is not null)
            {
                if (PortConflictService.SupportsRcon(game))
                    item.RconEnabled = true;
                if (PortConflictService.SupportsTelnet(game))
                    item.TelnetEnabled = true;

                if (item.RconEnabled || item.TelnetEnabled)
                {
                    if (item.RconPort <= 0 && game.DefaultRconPort > 0)
                        item.RconPort = game.DefaultRconPort;
                    if (string.IsNullOrWhiteSpace(item.AdminPassword))
                        item.AdminPassword = PortConflictService.GenerateSecurePassword();
                }
            }

            TryAssignFreePorts(item, occupiedProfiles, checkSystemPorts: false, markAutoNote: true);
            occupiedProfiles.Add(item.BuildOverrides());
            Candidates.Add(item);
        }

        HasAnySteamClientCandidate = Candidates.Any(c => c.IsSteamClientInstall);
        if (HasAnySteamClientCandidate)
            AllowSteamCmdUpdatesInPlace = false;

        OnPropertyChanged(nameof(HasCandidates));
        OnPropertyChanged(nameof(CanExecuteImport));

        StatusText = Candidates.Count switch
        {
            0 => $"{sourceLabel} wurden keine unterstützten Server (ASA / Palworld / 7DTD / Minecraft / Satisfactory) erkannt.",
            1 => "1 Server-Installation erkannt. Prüfe die Werte, wähle den Import-Modus und klicke auf Importieren.",
            _ => $"{Candidates.Count} Server-Installationen erkannt. Wähle die gewünschten Server aus (kollidierende Ports wurden automatisch getrennt)."
        };
    }

    [RelayCommand]
    public void SuggestFreePortsForItem(ServerImportItemViewModel? item)
    {
        if (item is null) return;
        var others = _main.Servers.Select(s => s.Profile)
            .Concat(Candidates.Where(x => !ReferenceEquals(x, item)).Select(x => x.BuildOverrides()));
        TryAssignFreePorts(item, others, checkSystemPorts: true, markAutoNote: true);
    }

    private void TryAssignFreePorts(
        ServerImportItemViewModel item,
        IEnumerable<ServerProfile> occupiedProfiles,
        bool checkSystemPorts,
        bool markAutoNote)
    {
        var game = _main.Registry.GetById(item.GameId);
        if (game is null) return;

        var current = item.BuildOverrides();
        var suggested = _main.PortConflictService.SuggestFreePorts(
            current,
            occupiedProfiles,
            game,
            checkSystemLocalPorts: checkSystemPorts,
            resolveGame: id => _main.Registry.GetById(id));

        if (!suggested.DiffersFrom(current))
        {
            item.PortsAutoAdjustedNote = string.Empty;
            return;
        }

        var summary = suggested.FormatChangeSummary(current);
        item.GamePort = suggested.GamePort;
        item.QueryPort = suggested.QueryPort;
        item.RconPort = suggested.RconPort;
        item.WebAdminPort = suggested.WebAdminPort;
        item.RestApiPort = suggested.RestApiPort;
        item.ReliablePort = suggested.ReliablePort;

        if (markAutoNote)
            item.PortsAutoAdjustedNote = $"Freie Ports gewählt: {summary}";
    }

    [RelayCommand]
    public Task ExecuteImportAsync()
    {
        var selected = Candidates.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0)
        {
            DarkMessageDialog.Show("Bitte wähle mindestens einen Server zum Importieren aus.", "Server importieren", MessageBoxButton.OK, MessageBoxImage.Information);
            return Task.CompletedTask;
        }

        if (IsCopyMode)
        {
            var mainDispatcher = Application.Current.Dispatcher;
            var scope = CopyOnlySavesAndConfigs
                ? ServerImportCopyScope.SavegamesAndConfigsOnly
                : ServerImportCopyScope.FullServer;
            var destRoot = CopyDestinationRoot;
            var occupiedSnapshot = _main.Servers.Select(s => s.Profile).ToList();

            var title = selected.Count == 1
                ? $"Kopiere {selected[0].SessionName}"
                : $"Kopiere {selected.Count} Server";

            IsBusy = true;
            IsImportingCopy = true;
            CopyProgress = 0;

            var jobInfo = _main.BackgroundTasks.StartJob(title, "Import", isCancellable: true, async (reporter, ct) =>
            {
                try
                {
                    var importedNames = new List<string>();

                    for (var idx = 0; idx < selected.Count; idx++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var item = selected[idx];
                        var overrides = item.BuildOverrides();
                        var game = _main.Registry.GetById(item.GameId)
                            ?? throw new InvalidOperationException($"Unbekanntes Spiel: {item.GameId}");

                        overrides.Name = ServerPathGuard.EnsureUniqueServerName(
                            overrides.Name,
                            occupiedSnapshot,
                            fallbackBaseName: game.ShortName,
                            preferImportSuffixOnCollision: true);

                        var dest = selected.Count == 1
                            ? destRoot
                            : Path.Combine(destRoot, SanitizeFolder(overrides.Name));

                        var prog = new Progress<(int Done, int Total, string CurrentFile)>(p =>
                        {
                            var itemPct = p.Total > 0 ? p.Done * 100.0 / p.Total : 0;
                            var overallPct = ((idx * 100.0) + itemPct) / selected.Count;
                            var msg = $"{overrides.Name}: {p.Done}/{p.Total} ({p.CurrentFile})";
                            reporter.Report(overallPct, msg);

                            _ = mainDispatcher.InvokeAsync(() =>
                            {
                                CopyProgress = overallPct;
                                StatusText = $"Kopiere {msg}";
                            });
                        });

                        var profile = await _main.ServerImportService.ImportAsCopyAsync(item.Candidate, game, dest, scope, overrides, prog, ct);
                        _main.PortConflictService.EnsureRconAndConflictFreePorts(
                            profile,
                            occupiedSnapshot,
                            game,
                            checkSystemLocalPorts: true,
                            resolveGame: id => _main.Registry.GetById(id));
                        _main.ProfileConfigSync.SyncProfileToConfigs(profile, game, createIfMissing: false);

                        occupiedSnapshot.Add(profile);
                        importedNames.Add(profile.Name);

                        await mainDispatcher.InvokeAsync(() =>
                        {
                            var added = _main.AddProfile(profile);
                            if (idx == selected.Count - 1)
                                _main.SelectServer(added);
                        });
                    }

                    await mainDispatcher.InvokeAsync(() =>
                    {
                        IsBusy = false;
                        IsImportingCopy = false;
                        _main.ShowToast(importedNames.Count == 1
                            ? $"Server \"{importedNames[0]}\" erfolgreich kopiert und importiert."
                            : $"{importedNames.Count} Server erfolgreich kopiert und importiert.");
                        Completed?.Invoke();
                    });
                }
                catch (OperationCanceledException)
                {
                    await mainDispatcher.InvokeAsync(() =>
                    {
                        IsBusy = false;
                        IsImportingCopy = false;
                        StatusText = "Kopiervorgang abgebrochen.";
                        _main.ShowToast("Server-Import abgebrochen.");
                    });
                }
                catch (Exception ex)
                {
                    await mainDispatcher.InvokeAsync(() =>
                    {
                        IsBusy = false;
                        IsImportingCopy = false;
                        StatusText = $"Import fehlgeschlagen: {ex.Message}";
                        DarkMessageDialog.Show($"Import fehlgeschlagen:\n{ex.Message}", "Server importieren", MessageBoxButton.OK, MessageBoxImage.Error);
                    });
                }
            });

            _activeCopyJobId = jobInfo.Id;
            return Task.CompletedTask;
        }

        IsBusy = true;
        ServerCardViewModel? lastAdded = null;

        try
        {
            var occupiedProfiles = _main.Servers.Select(s => s.Profile).ToList();
            foreach (var item in selected)
            {
                var game = _main.Registry.GetById(item.GameId);
                var overrides = item.BuildOverrides();
                overrides.Name = ServerPathGuard.EnsureUniqueServerName(
                    overrides.Name,
                    occupiedProfiles,
                    fallbackBaseName: game?.ShortName ?? "Server",
                    preferImportSuffixOnCollision: true);

                StatusText = $"Verknüpfe \"{overrides.Name}\" In-Place (keine Dateien werden verändert)...";
                var profile = _main.ServerImportService.ImportInPlace(item.Candidate, overrides, AllowSteamCmdUpdatesInPlace);
                if (game is not null)
                {
                    _main.PortConflictService.EnsureRconAndConflictFreePorts(
                        profile,
                        occupiedProfiles,
                        game,
                        checkSystemLocalPorts: true,
                        resolveGame: id => _main.Registry.GetById(id));
                }

                occupiedProfiles.Add(profile);
                lastAdded = _main.AddProfile(profile);
            }

            if (lastAdded is not null)
                _main.SelectServer(lastAdded);

            _main.ShowToast(selected.Count == 1
                ? $"Server \"{lastAdded?.Name ?? selected[0].SessionName}\" verknüpft."
                : $"{selected.Count} Server verknüpft.");
            Completed?.Invoke();
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show($"Import fehlgeschlagen:\n{ex.Message}", "Server importieren", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }

        return Task.CompletedTask;
    }

    [RelayCommand]
    public void ContinueInBackground()
    {
        Completed?.Invoke();
    }

    private static IEnumerable<string> GetSteamPathsFromWindowsRegistry()
    {
        var paths = new List<string>();
        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (hkcu?.GetValue("SteamPath") is string p1 && !string.IsNullOrWhiteSpace(p1))
                paths.Add(p1.Replace('/', '\\'));

            using var hklm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            if (hklm?.GetValue("InstallPath") is string p2 && !string.IsNullOrWhiteSpace(p2))
                paths.Add(p2);
        }
        catch
        {
            // Ignore registry permission issues
        }
        return paths;
    }

    private static string SanitizeFolder(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Server" : cleaned;
    }
}

using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OttenHost.Core.Models;
using OttenHost.Services.Java;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public sealed partial class ServerImportItemViewModel : ObservableObject
{
    public ServerImportCandidate Candidate { get; }
    public IReadOnlyList<string> AvailableMaps { get; }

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

    public ServerImportItemViewModel(ServerImportCandidate candidate, IReadOnlyList<string>? availableMaps = null)
    {
        Candidate = candidate;
        AvailableMaps = availableMaps ?? [];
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

    [ObservableProperty] private string _selectedFolder = string.Empty;
    [ObservableProperty] private bool _isCopyMode;
    [ObservableProperty] private bool _copyOnlySavesAndConfigs;
    [ObservableProperty] private string _copyDestinationRoot = string.Empty;
    [ObservableProperty] private bool _allowSteamCmdUpdatesInPlace = true;
    [ObservableProperty] private bool _hasAnySteamClientCandidate;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExecuteImport))]
    private bool _isBusy;
    [ObservableProperty] private bool _isImportingCopy;
    [ObservableProperty] private string _statusText = "Wähle einen ASAM-, Steam- oder beliebigen Server-Ordner oder durchsuche automatisch deine Steam-Bibliotheken.";
    [ObservableProperty] private double _copyProgress;
    [ObservableProperty] private bool _migrateAfterZipImport;
    [ObservableProperty] private ServerCardViewModel? _selectedMigrationSourceServer;

    public IReadOnlyList<ServerCardViewModel> AvailableMinecraftServers { get; }
    public bool HasExistingMinecraftServers => AvailableMinecraftServers.Count > 0;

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
    }

    partial void OnIsCopyModeChanged(bool value) => OnPropertyChanged(nameof(IsInPlaceMode));
    partial void OnCopyOnlySavesAndConfigsChanged(bool value) => OnPropertyChanged(nameof(CopyFullServer));

    [RelayCommand]
    public async Task ScanFolderAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedFolder) || !Directory.Exists(SelectedFolder))
        {
            DarkMessageDialog.Show("Bitte wähle einen gültigen Ordner aus.", "Server importieren", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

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
    public async Task ImportCurseForgeZipAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "CurseForge Server-Pack ZIP auswählen",
            Filter = "ZIP-Archiv (*.zip)|*.zip"
        };

        if (dlg.ShowDialog() != true)
            return;

        var migrateSource = MigrateAfterZipImport ? SelectedMigrationSourceServer : null;
        if (migrateSource is not null && migrateSource.IsRunningOrStarting)
        {
            DarkMessageDialog.Show(
                $"Der ausgewählte Quellserver \"{migrateSource.Name}\" läuft aktuell. Bitte stoppe ihn zuerst, bevor Daten übernommen werden.",
                "Minecraft-Migration",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var zipPath = dlg.FileName;
        var baseServersDir = _main.Settings.DefaultServersDirectory ?? _main.Paths.DefaultServersDir;
        var safeFolder = string.Join("_", Path.GetFileNameWithoutExtension(zipPath).Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (string.IsNullOrWhiteSpace(safeFolder))
            safeFolder = $"Minecraft-{DateTime.Now:yyyyMMdd-HHmm}";

        var destDir = Path.Combine(baseServersDir, safeFolder);
        if (Directory.Exists(destDir) && Directory.EnumerateFileSystemEntries(destDir).Any())
            destDir = Path.Combine(baseServersDir, $"{safeFolder}-{DateTime.Now:HHmmss}");

        IsBusy = true;
        IsImportingCopy = true;
        CopyProgress = 0;
        StatusText = $"Entpacke CurseForge Server-Pack \"{Path.GetFileName(zipPath)}\"...";

        var mainDispatcher = Application.Current.Dispatcher;
        var jobInfo = _main.BackgroundTasks.StartJob($"CurseForge ZIP: {safeFolder}", "Import", isCancellable: true, async (reporter, ct) =>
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
                var profile = _main.ServerImportService.ImportInPlace(candidate, allowSteamCmdUpdates: false);

                string migrationNote = string.Empty;
                if (migrateSource is not null && game is not null)
                {
                    var migProg = new Progress<(int Done, int Total, string CurrentItem)>(p =>
                    {
                        var pct = p.Total > 0 ? p.Done * 100.0 / p.Total : 0;
                        reporter.Report(pct, $"Migriere: {p.Done}/{p.Total} {p.CurrentItem}");
                        _ = mainDispatcher.InvokeAsync(() =>
                        {
                            CopyProgress = pct;
                            StatusText = $"Übernehme Welt & Config: {p.CurrentItem}";
                        });
                    });

                    var migResult = await _main.MinecraftMigration.MigrateAsync(
                        migrateSource.Profile.InstallDirectory,
                        profile,
                        game,
                        new MinecraftMigrationOptions(),
                        _main.BackupService.GetBackupDirectory(profile),
                        migProg,
                        ct).ConfigureAwait(false);

                    migrationNote = $" · Migration: {migResult.CopiedFilesCount} Dateien";
                }

                await mainDispatcher.InvokeAsync(() =>
                {
                    if (game is not null)
                    {
                        var suggested = _main.PortConflictService.SuggestFreePorts(
                            profile,
                            _main.Servers.Select(s => s.Profile),
                            game,
                            checkSystemLocalPorts: true,
                            resolveGame: id => _main.Registry.GetById(id));
                        profile.GamePort = suggested.GamePort;
                        profile.QueryPort = suggested.QueryPort;
                        profile.RconPort = suggested.RconPort;

                        if (File.Exists(Path.Combine(profile.InstallDirectory, "server.properties")))
                            _main.ProfileConfigSync.SyncProfileToConfigs(profile, game, createIfMissing: false);
                    }

                    _main.AddProfile(profile);
                    _main.ShowToast($"CurseForge-Server \"{profile.Name}\" ({profile.MinecraftLoader} {profile.MinecraftVersion}) angelegt{migrationNote}.");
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
    }

    [RelayCommand]
    public async Task ScanSteamLibrariesAsync()
    {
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
        var existingProfiles = _main.Servers.Select(s => s.Profile).ToList();

        foreach (var c in found)
        {
            var game = _main.Registry.GetById(c.GameId);
            var item = new ServerImportItemViewModel(c, game?.AvailableMaps);
            TryAssignFreePorts(item, existingProfiles.Concat(Candidates.Select(x => x.BuildOverrides())), checkSystemPorts: false, markAutoNote: true);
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
    public async Task ExecuteImportAsync()
    {
        var selected = Candidates.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0)
        {
            DarkMessageDialog.Show("Bitte wähle mindestens einen Server zum Importieren aus.", "Server importieren", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (IsCopyMode)
        {
            var mainDispatcher = Application.Current.Dispatcher;
            var scope = CopyOnlySavesAndConfigs
                ? ServerImportCopyScope.SavegamesAndConfigsOnly
                : ServerImportCopyScope.FullServer;
            var destRoot = CopyDestinationRoot;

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
                    ServerProfile? lastProfile = null;

                    for (var idx = 0; idx < selected.Count; idx++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var item = selected[idx];
                        var overrides = item.BuildOverrides();
                        var game = _main.Registry.GetById(item.GameId)
                            ?? throw new InvalidOperationException($"Unbekanntes Spiel: {item.GameId}");

                        var dest = selected.Count == 1
                            ? destRoot
                            : Path.Combine(destRoot, SanitizeFolder(item.SessionName));

                        var prog = new Progress<(int Done, int Total, string CurrentFile)>(p =>
                        {
                            var itemPct = p.Total > 0 ? p.Done * 100.0 / p.Total : 0;
                            var overallPct = ((idx * 100.0) + itemPct) / selected.Count;
                            var msg = $"{item.SessionName}: {p.Done}/{p.Total} ({p.CurrentFile})";
                            reporter.Report(overallPct, msg);

                            _ = mainDispatcher.InvokeAsync(() =>
                            {
                                CopyProgress = overallPct;
                                StatusText = $"Kopiere {msg}";
                            });
                        });

                        var profile = await _main.ServerImportService.ImportAsCopyAsync(item.Candidate, game, dest, scope, overrides, prog, ct);
                        lastProfile = profile;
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
            return;
        }

        IsBusy = true;
        ServerCardViewModel? lastAdded = null;

        try
        {
            foreach (var item in selected)
            {
                var overrides = item.BuildOverrides();
                StatusText = $"Verknüpfe \"{item.SessionName}\" In-Place (keine Dateien werden verändert)...";
                var profile = _main.ServerImportService.ImportInPlace(item.Candidate, overrides, AllowSteamCmdUpdatesInPlace);
                lastAdded = _main.AddProfile(profile);
            }

            if (lastAdded is not null)
                _main.SelectServer(lastAdded);

            _main.ShowToast(selected.Count == 1
                ? $"Server \"{selected[0].SessionName}\" verknüpft."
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

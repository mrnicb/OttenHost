using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Services.SteamCmd;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public sealed partial class NewServerWizardViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private CancellationTokenSource? _installCts;

    public IReadOnlyList<IGameDefinition> AvailableGames { get; }
    public ObservableCollection<string> AvailableMaps { get; } = [];
    public ObservableCollection<ServerBlueprint> AvailableBlueprints { get; } = [];
    public ObservableCollection<string> InstallLogs { get; } = [];

    private static readonly ServerBlueprint NoBlueprintSentinel = new() { Id = string.Empty, Name = "— Kein Blueprint (Standardwerte) —" };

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
    [ObservableProperty] private double _installProgress;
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
        AvailableBlueprints.Add(NoBlueprintSentinel);
        foreach (var bp in _main.BlueprintService.ListBlueprints(game.Id))
            AvailableBlueprints.Add(bp);
        SelectedBlueprint = NoBlueprintSentinel;
    }

    public bool SupportsMods => SelectedGame.SupportsMods;
    public bool SupportsCluster => SelectedGame.SupportsCluster;
    public bool SupportsWebAdmin => SelectedGame.SupportsWebAdmin;
    public bool SupportsRestApi => SelectedGame.SupportsRestApi;
    public bool IsSteamCmdGame => SelectedGame.UsesSteamCmd;
    public bool SupportsJavaRuntime => SelectedGame.SupportsJavaRuntime;
    public bool SupportsBetaBranch => SelectedGame.SupportsBetaBranch;
    public bool SupportsSatisfactoryApi => SelectedGame.SupportsSatisfactoryApi;

    public IReadOnlyList<ServerCardViewModel.JavaOptionItem> JavaVersionOptions { get; } =
    [
        new(0, "Auto (17 / 21 / 25 je nach MC-Version)"),
        new(17, "Java 17 LTS (MC 1.18 – 1.20.4)"),
        new(21, "Java 21 LTS (MC 1.20.5 – 1.21.11)"),
        new(25, "Java 25 LTS (MC 26.1+ / ATM11)")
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
        if (string.IsNullOrWhiteSpace(ServerName) || string.IsNullOrWhiteSpace(InstallDirectory))
        {
            DarkMessageDialog.Show("Bitte Server-Name und Installationsordner angeben.", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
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
            ValidateOnUpdate = ValidateFiles
        };

        if (InstallViaSteamCmdNow && SelectedGame.UsesSteamCmd)
        {
            IsInstalling = true;
            InstallLogs.Clear();
            _installCts = new CancellationTokenSource();

            try
            {
                var prog = new Progress<SteamCmdProgress>(p =>
                {
                    InstallProgress = p.Percent;
                    InstallStatusText = $"{p.Stage}: {p.Message}";
                });

                var ok = await _main.SteamCmd.InstallOrUpdateServerAsync(
                    profile,
                    SelectedGame,
                    ValidateFiles,
                    prog,
                    line => Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        InstallLogs.Add(line);
                        if (InstallLogs.Count > 300) InstallLogs.RemoveAt(0);
                    }),
                    _installCts.Token);

                if (!ok)
                {
                    var cont = DarkMessageDialog.Show(
                        "SteamCMD meldete einen Fehler. Serverprofil trotzdem anlegen?",
                        "OttenHost",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    if (cont != MessageBoxResult.Yes)
                    {
                        IsInstalling = false;
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                IsInstalling = false;
                return;
            }
            catch (Exception ex)
            {
                IsInstalling = false;
                DarkMessageDialog.Show($"Installation fehlgeschlagen:\n{ex.Message}", "OttenHost", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            finally
            {
                IsInstalling = false;
            }
        }

        if (SelectedBlueprint is not null && !string.IsNullOrEmpty(SelectedBlueprint.Id))
        {
            _main.BlueprintService.ApplyBlueprintToServer(SelectedBlueprint, profile, SelectedGame, createConfigFilesIfMissing: true);
        }
        else
        {
            // Keep mirrored fields synced if config files already exist
            _main.ProfileConfigSync.SyncProfileToConfigs(profile, SelectedGame, createIfMissing: false);
        }

        var card = _main.AddProfile(profile);
        _main.SelectServer(card);
        Completed?.Invoke(card);
    }

    [RelayCommand]
    public void CancelInstall()
    {
        _installCts?.Cancel();
    }

    private static string SanitizeFolder(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "Server" : cleaned;
    }
}

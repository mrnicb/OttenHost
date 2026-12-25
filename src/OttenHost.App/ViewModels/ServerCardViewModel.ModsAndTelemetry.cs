using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services.Java;
using OttenHost.Services.Mods;
using OttenHost.Services.RemoteAdmin;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public sealed partial class AsaModEntryViewModel : ObservableObject
{
    public AsaModEntry Model { get; }

    public string ModId => Model.ModId;

    public string Name
    {
        get => Model.Name;
        set
        {
            if (Model.Name != value)
            {
                Model.Name = value;
                OnPropertyChanged();
                _onChanged?.Invoke();
            }
        }
    }

    public string Note
    {
        get => Model.Note;
        set
        {
            if (Model.Note != value)
            {
                Model.Note = value;
                OnPropertyChanged();
                _onChanged?.Invoke();
            }
        }
    }

    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (Model.Enabled != value)
            {
                Model.Enabled = value;
                OnPropertyChanged();
                _onChanged?.Invoke();
            }
        }
    }

    public string IconUrl => Model.IconUrl;

    private readonly Action? _onChanged;

    public AsaModEntryViewModel(AsaModEntry model, Action? onChanged = null)
    {
        Model = model;
        _onChanged = onChanged;
    }

    public void NotifyMetadataRefreshed()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(IconUrl));
    }
}

public sealed partial class ServerCardViewModel
{
    private ModManagerService? _modManager;
    private Services.Telemetry.TelemetryHistoryService? _telemetryHistory;
    private PlayerAdminService? _playerAdmin;
    private MinecraftAccessListService? _accessListService;
    private Func<AppSettings>? _getSettings;

    // Hybrid Mod-Manager state
    public ObservableCollection<AsaModEntryViewModel> AsaModItems { get; } = [];
    public ObservableCollection<AsaModEntryViewModel> FilteredAsaMods { get; } = [];
    public ObservableCollection<MinecraftModFile> MinecraftMods { get; } = [];
    public ObservableCollection<MinecraftModFile> FilteredMinecraftMods { get; } = [];

    [ObservableProperty] private string _bulkModIdsInput = string.Empty;
    [ObservableProperty] private string _asaModSearch = string.Empty;
    [ObservableProperty] private string _minecraftModSearch = string.Empty;
    [ObservableProperty] private bool _hasUnsavedModChanges;
    [ObservableProperty] private string _modStatusMessage = string.Empty;

    partial void OnAsaModSearchChanged(string value) => RebuildFilteredAsaMods();

    // Telemetry Charts state (latest 240 samples = 60 min @ 15s)
    [ObservableProperty] private IReadOnlyList<double> _cpuHistoryValues = [];
    [ObservableProperty] private IReadOnlyList<double> _memoryHistoryValues = [];
    [ObservableProperty] private IReadOnlyList<double> _playerHistoryValues = [];

    // Online Players & Admin
    public ObservableCollection<OnlinePlayerInfo> OnlinePlayers { get; } = [];
    [ObservableProperty] private string _playerBroadcastMessage = string.Empty;
    [ObservableProperty] private bool _isRefreshingPlayers;
    [ObservableProperty] private string _lastPlayerRefreshDisplay = Loc.Get("Mon_PlayersNotQueried");
    [ObservableProperty] private bool _hasOnlinePlayers;

    // Minecraft Access Lists (whitelist.json, ops.json, banned-players.json)
    public ObservableCollection<MinecraftWhitelistEntry> WhitelistEntries { get; } = [];
    public ObservableCollection<MinecraftOpEntry> OpEntries { get; } = [];
    public ObservableCollection<MinecraftBannedPlayerEntry> BannedEntries { get; } = [];
    public IReadOnlyList<int> OpLevelOptions { get; } = [1, 2, 3, 4];

    [ObservableProperty] private string _newWhitelistPlayer = string.Empty;
    [ObservableProperty] private string _newOpPlayer = string.Empty;
    [ObservableProperty] private int _newOpLevel = 4;
    [ObservableProperty] private string _newBanPlayer = string.Empty;
    [ObservableProperty] private string _newBanReason = string.Empty;
    [ObservableProperty] private string _accessListStatusMessage = string.Empty;
    [ObservableProperty] private bool _isAccessListBusy;

    public bool HasWhitelistEntries => WhitelistEntries.Count > 0;
    public bool HasOpEntries => OpEntries.Count > 0;
    public bool HasBannedEntries => BannedEntries.Count > 0;
    public string WhitelistTabHeader => Loc.Format("Mc_AccessLists_TabWhitelist", WhitelistEntries.Count);
    public string OpsTabHeader => Loc.Format("Mc_AccessLists_TabOps", OpEntries.Count);
    public string BansTabHeader => Loc.Format("Mc_AccessLists_TabBans", BannedEntries.Count);

    public bool ShowModsTab => SupportsMods || SupportsJavaRuntime;

    // Weekday toggles for Restart Schedule (empty AllowedDays = all days enabled in UI)
    public bool RestartMon { get => IsDaySelected(Profile.RestartSchedule.AllowedDays, DayOfWeek.Monday); set => SetAllowedDay(Profile.RestartSchedule.AllowedDays, DayOfWeek.Monday, value, nameof(RestartMon)); }
    public bool RestartTue { get => IsDaySelected(Profile.RestartSchedule.AllowedDays, DayOfWeek.Tuesday); set => SetAllowedDay(Profile.RestartSchedule.AllowedDays, DayOfWeek.Tuesday, value, nameof(RestartTue)); }
    public bool RestartWed { get => IsDaySelected(Profile.RestartSchedule.AllowedDays, DayOfWeek.Wednesday); set => SetAllowedDay(Profile.RestartSchedule.AllowedDays, DayOfWeek.Wednesday, value, nameof(RestartWed)); }
    public bool RestartThu { get => IsDaySelected(Profile.RestartSchedule.AllowedDays, DayOfWeek.Thursday); set => SetAllowedDay(Profile.RestartSchedule.AllowedDays, DayOfWeek.Thursday, value, nameof(RestartThu)); }
    public bool RestartFri { get => IsDaySelected(Profile.RestartSchedule.AllowedDays, DayOfWeek.Friday); set => SetAllowedDay(Profile.RestartSchedule.AllowedDays, DayOfWeek.Friday, value, nameof(RestartFri)); }
    public bool RestartSat { get => IsDaySelected(Profile.RestartSchedule.AllowedDays, DayOfWeek.Saturday); set => SetAllowedDay(Profile.RestartSchedule.AllowedDays, DayOfWeek.Saturday, value, nameof(RestartSat)); }
    public bool RestartSun { get => IsDaySelected(Profile.RestartSchedule.AllowedDays, DayOfWeek.Sunday); set => SetAllowedDay(Profile.RestartSchedule.AllowedDays, DayOfWeek.Sunday, value, nameof(RestartSun)); }

    // Weekday toggles for Backup Schedule
    public bool BackupMon { get => IsDaySelected(Profile.BackupSchedule.AllowedDays, DayOfWeek.Monday); set => SetAllowedDay(Profile.BackupSchedule.AllowedDays, DayOfWeek.Monday, value, nameof(BackupMon)); }
    public bool BackupTue { get => IsDaySelected(Profile.BackupSchedule.AllowedDays, DayOfWeek.Tuesday); set => SetAllowedDay(Profile.BackupSchedule.AllowedDays, DayOfWeek.Tuesday, value, nameof(BackupTue)); }
    public bool BackupWed { get => IsDaySelected(Profile.BackupSchedule.AllowedDays, DayOfWeek.Wednesday); set => SetAllowedDay(Profile.BackupSchedule.AllowedDays, DayOfWeek.Wednesday, value, nameof(BackupWed)); }
    public bool BackupThu { get => IsDaySelected(Profile.BackupSchedule.AllowedDays, DayOfWeek.Thursday); set => SetAllowedDay(Profile.BackupSchedule.AllowedDays, DayOfWeek.Thursday, value, nameof(BackupThu)); }
    public bool BackupFri { get => IsDaySelected(Profile.BackupSchedule.AllowedDays, DayOfWeek.Friday); set => SetAllowedDay(Profile.BackupSchedule.AllowedDays, DayOfWeek.Friday, value, nameof(BackupFri)); }
    public bool BackupSat { get => IsDaySelected(Profile.BackupSchedule.AllowedDays, DayOfWeek.Saturday); set => SetAllowedDay(Profile.BackupSchedule.AllowedDays, DayOfWeek.Saturday, value, nameof(BackupSat)); }
    public bool BackupSun { get => IsDaySelected(Profile.BackupSchedule.AllowedDays, DayOfWeek.Sunday); set => SetAllowedDay(Profile.BackupSchedule.AllowedDays, DayOfWeek.Sunday, value, nameof(BackupSun)); }

    internal void InitializeModsAndTelemetryServices(
        ModManagerService? modManager,
        Services.Telemetry.TelemetryHistoryService? telemetryHistory,
        PlayerAdminService? playerAdmin,
        Func<AppSettings>? getSettings,
        MinecraftAccessListService? accessListService = null)
    {
        _modManager = modManager;
        _telemetryHistory = telemetryHistory;
        _playerAdmin = playerAdmin;
        _getSettings = getSettings;
        _accessListService = accessListService;

        if (SupportsMods)
            ReloadAsaModItemsFromProfile();
        if (SupportsJavaRuntime)
        {
            RefreshMinecraftMods();
            RefreshAccessLists();
        }

        RefreshTelemetryHistoryDisplay();
    }

    partial void OnMinecraftModSearchChanged(string value) => RebuildFilteredMinecraftMods();

    private static bool IsDaySelected(List<DayOfWeek> list, DayOfWeek day)
        => list.Count == 0 || list.Contains(day);

    private void SetAllowedDay(List<DayOfWeek> list, DayOfWeek day, bool isChecked, string propName)
    {
        // When empty (= all days), materialize all 7 days first before unchecking one specific day
        if (list.Count == 0)
        {
            list.AddRange(Enum.GetValues<DayOfWeek>());
        }

        if (isChecked)
        {
            if (!list.Contains(day))
                list.Add(day);
        }
        else
        {
            list.Remove(day);
        }

        // Normalize: if all 7 days are active, represent as empty list ("jeden Tag")
        if (list.Count == 7)
            list.Clear();

        OnPropertyChanged(propName);
        MarkProfileDirty();
    }

    private void NotifyAllWeekdayProperties()
    {
        OnPropertyChanged(nameof(RestartMon));
        OnPropertyChanged(nameof(RestartTue));
        OnPropertyChanged(nameof(RestartWed));
        OnPropertyChanged(nameof(RestartThu));
        OnPropertyChanged(nameof(RestartFri));
        OnPropertyChanged(nameof(RestartSat));
        OnPropertyChanged(nameof(RestartSun));
        OnPropertyChanged(nameof(BackupMon));
        OnPropertyChanged(nameof(BackupTue));
        OnPropertyChanged(nameof(BackupWed));
        OnPropertyChanged(nameof(BackupThu));
        OnPropertyChanged(nameof(BackupFri));
        OnPropertyChanged(nameof(BackupSat));
        OnPropertyChanged(nameof(BackupSun));
    }

    public void AppendTelemetrySample(TelemetrySample sample)
    {
        RefreshTelemetryHistoryDisplay();
    }

    public void RefreshTelemetryHistoryDisplay()
    {
        if (_telemetryHistory is null)
            return;

        var history = _telemetryHistory.GetHistory(Profile.Id);
        CpuHistoryValues = history.Select(h => h.CpuPercent).ToList();
        MemoryHistoryValues = history.Select(h => h.MemoryMb).ToList();
        PlayerHistoryValues = history.Select(h => (double)h.PlayerCount).ToList();
    }

    public void ReloadAsaModItemsFromProfile()
    {
        AsaModItems.Clear();
        if (_modManager is null || !SupportsMods)
            return;

        var synced = _modManager.SyncAsaModsFromProfile(Profile);
        foreach (var entry in synced)
        {
            AsaModItems.Add(new AsaModEntryViewModel(entry, () => HasUnsavedModChanges = true));
        }

        HasUnsavedModChanges = false;
        RebuildFilteredAsaMods();
        ModStatusMessage = Loc.Format("Mods_AsaCountStatus", AsaModItems.Count, AsaModItems.Count(m => m.Enabled));
    }

    private void RebuildFilteredAsaMods()
    {
        FilteredAsaMods.Clear();
        var q = AsaModSearch?.Trim();
        var matching = string.IsNullOrWhiteSpace(q)
            ? AsaModItems
            : AsaModItems.Where(m =>
                m.ModId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Note.Contains(q, StringComparison.OrdinalIgnoreCase));

        foreach (var item in matching)
            FilteredAsaMods.Add(item);
    }

    [RelayCommand]
    public void EnableAllAsaMods()
    {
        foreach (var item in AsaModItems)
            item.Enabled = true;
        HasUnsavedModChanges = true;
    }

    [RelayCommand]
    public void DisableAllAsaMods()
    {
        foreach (var item in AsaModItems)
            item.Enabled = false;
        HasUnsavedModChanges = true;
    }

    [RelayCommand]
    public void CopyAsaModIds()
    {
        var ids = string.Join(",", AsaModItems.Where(m => m.Enabled).Select(m => m.ModId));
        if (string.IsNullOrWhiteSpace(ids))
        {
            _showToast("Keine aktiven ASA Mod-IDs zum Kopieren.");
            return;
        }

        Clipboard.SetText(ids);
        _showToast($"{AsaModItems.Count(m => m.Enabled)} aktive Mod-ID(s) in Zwischenablage kopiert.");
    }

    [RelayCommand]
    public void AddBulkAsaMods()
    {
        if (_modManager is null || string.IsNullOrWhiteSpace(BulkModIdsInput))
            return;

        var ids = ModManagerService.ParseBulkModIds(BulkModIdsInput);
        if (ids.Count == 0)
        {
            _showToast("Keine gültigen numerischen Mod-IDs gefunden.");
            return;
        }

        var cache = _modManager.LoadMetadataCache();
        var catalog = ModManagerService.GetBuiltInCatalog();
        var added = 0;

        foreach (var id in ids)
        {
            if (AsaModItems.Any(m => string.Equals(m.ModId, id, StringComparison.OrdinalIgnoreCase)))
                continue;

            var name = cache.TryGetValue(id, out var cached)
                ? cached.Name
                : (catalog.TryGetValue(id, out var builtIn) ? builtIn.Name : $"Mod {id}");

            var summary = cache.TryGetValue(id, out var cachedSum)
                ? cachedSum.Summary
                : (catalog.TryGetValue(id, out var builtInSum) ? builtInSum.Summary : string.Empty);

            var entry = new AsaModEntry
            {
                ModId = id,
                Name = name,
                Note = summary,
                IconUrl = cached?.IconUrl ?? string.Empty,
                Enabled = true
            };

            AsaModItems.Add(new AsaModEntryViewModel(entry, () => HasUnsavedModChanges = true));
            added++;
        }

        BulkModIdsInput = string.Empty;
        if (added > 0)
        {
            RebuildFilteredAsaMods();
            HasUnsavedModChanges = true;
            ModStatusMessage = $"{added} Mod(s) hinzugefügt – Speichern nicht vergessen.";
            _showToast($"{added} Mod-ID(s) hinzugefügt.");
        }
        else
        {
            _showToast("Alle eingegebenen Mod-IDs sind bereits in der Liste.");
        }
    }

    [RelayCommand]
    public void MoveAsaModUp(AsaModEntryViewModel? item)
    {
        if (item is null) return;
        var idx = AsaModItems.IndexOf(item);
        if (idx <= 0) return;

        AsaModItems.Move(idx, idx - 1);
        RebuildFilteredAsaMods();
        HasUnsavedModChanges = true;
    }

    [RelayCommand]
    public void MoveAsaModDown(AsaModEntryViewModel? item)
    {
        if (item is null) return;
        var idx = AsaModItems.IndexOf(item);
        if (idx < 0 || idx >= AsaModItems.Count - 1) return;

        AsaModItems.Move(idx, idx + 1);
        RebuildFilteredAsaMods();
        HasUnsavedModChanges = true;
    }

    [RelayCommand]
    public void RemoveAsaMod(AsaModEntryViewModel? item)
    {
        if (item is null) return;
        if (AsaModItems.Remove(item))
        {
            RebuildFilteredAsaMods();
            HasUnsavedModChanges = true;
        }
    }

    [RelayCommand]
    public async Task RefreshAsaModMetadataAsync()
    {
        if (_modManager is null || AsaModItems.Count == 0)
            return;

        try
        {
            var apiKey = _getSettings?.Invoke().CurseForgeApiKey;
            var models = AsaModItems.Select(x => x.Model).ToList();
            var updated = await _modManager.RefreshAsaMetadataAsync(models, apiKey).ConfigureAwait(false);

            await _dispatcher.InvokeAsync(() =>
            {
                foreach (var vm in AsaModItems)
                    vm.NotifyMetadataRefreshed();

                HasUnsavedModChanges = true;
                var modeNote = string.IsNullOrWhiteSpace(apiKey)
                    ? "Offline-Katalog genutzt (für volle CurseForge-Infos API-Key in Globalen Einstellungen hinterlegen)"
                    : "CurseForge-Metadaten aktualisiert & gecacht";
                ModStatusMessage = $"{updated} Mod-Metadaten aktualisiert ({modeNote}).";
                _showToast($"{updated} Mod-Name(n)/Infos aktualisiert.");
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() =>
                DarkMessageDialog.Show($"CurseForge-Metadaten konnten nicht geladen werden:\n{ex.Message}", "Mod-Manager", MessageBoxButton.OK, MessageBoxImage.Warning));
        }
    }

    [RelayCommand]
    public async Task SaveAsaModsAsync()
    {
        ModManagerService.ApplyAsaModsToProfile(Profile, AsaModItems.Select(a => a.Model));
        await SaveProfileSettingsAsync();
        HasUnsavedModChanges = false;
        ModStatusMessage = $"{AsaModItems.Count(m => m.Enabled)} aktive Mod(s) gespeichert & synchronisiert.";
    }

    [RelayCommand]
    public void RefreshMinecraftMods()
    {
        MinecraftMods.Clear();
        if (!SupportsJavaRuntime || string.IsNullOrWhiteSpace(Profile.InstallDirectory))
        {
            RebuildFilteredMinecraftMods();
            return;
        }

        foreach (var mod in ModManagerService.ListMinecraftMods(Profile.InstallDirectory))
            MinecraftMods.Add(mod);

        RebuildFilteredMinecraftMods();
        ModStatusMessage = Loc.Format("Mods_McCountStatus", MinecraftMods.Count(m => m.IsEnabled), MinecraftMods.Count(m => !m.IsEnabled));
    }

    private void RebuildFilteredMinecraftMods()
    {
        FilteredMinecraftMods.Clear();
        var q = MinecraftModSearch?.Trim();
        var matching = string.IsNullOrWhiteSpace(q)
            ? MinecraftMods
            : MinecraftMods.Where(m => m.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) || m.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase));

        foreach (var m in matching)
            FilteredMinecraftMods.Add(m);
    }

    [RelayCommand]
    public void ToggleMinecraftMod(MinecraftModFile? mod)
    {
        if (mod is null)
            return;

        if (IsRunningOrStarting)
        {
            var (ok, _) = ConfirmActionDialog.Show(
                Application.Current.MainWindow,
                title: "Mod umschalten",
                header: "Minecraft-Server läuft",
                message: $"Die Mod \"{mod.DisplayName}\" wird auf der Festplatte umbenannt (.jar ↔ .jar.disabled). Bei laufendem Java-Server können Dateien gesperrt sein; Änderungen greifen erst nach Neustart.",
                confirmButtonText: "Trotzdem umschalten",
                isDanger: false);

            if (!ok)
                return;
        }

        try
        {
            var updated = ModManagerService.ToggleMinecraftMod(mod);
            RefreshMinecraftMods();
            _showToast($"{updated.DisplayName} ist jetzt {(updated.IsEnabled ? "aktiviert" : "deaktiviert")}.");
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show($"Mod konnte nicht umgeschaltet werden:\n{ex.Message}", "Minecraft-Mods", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    [RelayCommand]
    public void AddMinecraftMods()
    {
        if (string.IsNullOrWhiteSpace(Profile.InstallDirectory))
            return;

        var dlg = new OpenFileDialog
        {
            Title = "Minecraft-Mods (.jar) auswählen",
            Filter = "Minecraft Mod-Dateien (*.jar;*.jar.disabled)|*.jar;*.jar.disabled|Alle Dateien (*.*)|*.*",
            Multiselect = true
        };

        if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0)
            return;

        try
        {
            AddMinecraftModFilesFromPaths(dlg.FileNames);
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show($"Mod-Dateien konnten nicht kopiert werden:\n{ex.Message}", "Minecraft-Mods", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public void AddMinecraftModFilesFromPaths(IEnumerable<string> paths)
    {
        if (string.IsNullOrWhiteSpace(Profile.InstallDirectory))
            return;

        var copied = ModManagerService.AddMinecraftModFiles(Profile.InstallDirectory, paths);
        RefreshMinecraftMods();
        if (copied > 0)
            _showToast($"{copied} Mod-Datei(en) in mods/ kopiert.");
        else
            _showToast("Keine gültigen .jar-Dateien gefunden.");
    }

    [RelayCommand]
    public void DeleteMinecraftMod(MinecraftModFile? mod)
    {
        if (mod is null)
            return;

        var confirm = DarkMessageDialog.Show(
            $"Mod-Datei \"{mod.FileName}\" wirklich endgültig aus mods/ löschen?",
            "Minecraft-Mod entfernen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            ModManagerService.DeleteMinecraftMod(mod);
            RefreshMinecraftMods();
            _showToast($"\"{mod.FileName}\" entfernt.");
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show($"Mod konnte nicht gelöscht werden:\n{ex.Message}", "Minecraft-Mods", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    public void OpenMinecraftModsFolder()
    {
        var dir = ModManagerService.GetMinecraftModsDirectory(Profile.InstallDirectory);
        if (string.IsNullOrWhiteSpace(dir))
            return;

        Directory.CreateDirectory(dir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = dir,
            UseShellExecute = true
        });
    }

    [RelayCommand]
    public async Task RefreshOnlinePlayersAsync()
    {
        if (_playerAdmin is null)
            return;

        if (!IsRunningOrStarting)
        {
            OnlinePlayers.Clear();
            HasOnlinePlayers = false;
            LastPlayerRefreshDisplay = Loc.Get("Mon_PlayersOffline");
            return;
        }

        IsRefreshingPlayers = true;
        try
        {
            var players = await _playerAdmin.GetOnlinePlayersAsync(Profile, Game).ConfigureAwait(false);
            var usedConsoleFallback = false;

            if (players.Count == 0 && SupportsJavaRuntime && IsRunningOrStarting)
            {
                var consolePlayers = _processManager.GetTrackedConsolePlayers(Profile.Id);
                if (consolePlayers.Count > 0)
                {
                    players = consolePlayers.ToList();
                    usedConsoleFallback = true;
                }
            }

            await _dispatcher.InvokeAsync(() =>
            {
                OnlinePlayers.Clear();
                foreach (var p in players)
                    OnlinePlayers.Add(p);

                HasOnlinePlayers = OnlinePlayers.Count > 0;
                PlayerCount = OnlinePlayers.Count;
                LastPlayerRefreshDisplay = usedConsoleFallback
                    ? Loc.Format("Mc_Players_ConsoleFallback", DateTime.Now.ToString("HH:mm:ss"), OnlinePlayers.Count)
                    : Loc.Format("Mon_PlayersUpdated", DateTime.Now.ToString("HH:mm:ss"), OnlinePlayers.Count);
            });
        }
        catch (Exception ex)
        {
            if (SupportsJavaRuntime && IsRunningOrStarting)
            {
                var consolePlayers = _processManager.GetTrackedConsolePlayers(Profile.Id);
                if (consolePlayers.Count > 0)
                {
                    await _dispatcher.InvokeAsync(() =>
                    {
                        OnlinePlayers.Clear();
                        foreach (var p in consolePlayers)
                            OnlinePlayers.Add(p);

                        HasOnlinePlayers = true;
                        PlayerCount = OnlinePlayers.Count;
                        LastPlayerRefreshDisplay = Loc.Format("Mc_Players_ConsoleFallback", DateTime.Now.ToString("HH:mm:ss"), OnlinePlayers.Count);
                    });
                    return;
                }
            }

            await _dispatcher.InvokeAsync(() =>
            {
                LastPlayerRefreshDisplay = Loc.Format("Mon_PlayersFailed", ex.Message);
            });
        }
        finally
        {
            await _dispatcher.InvokeAsync(() => IsRefreshingPlayers = false);
        }
    }

    [RelayCommand]
    public async Task KickPlayerAsync(OnlinePlayerInfo? player)
    {
        if (player is null || _playerAdmin is null)
            return;

        var (ok, _) = ConfirmActionDialog.Show(
            Application.Current.MainWindow,
            title: "Spieler kicken",
            header: $"\"{player.Name}\" kicken?",
            message: $"Möchtest du \"{player.Name}\" ({player.PlayerId}) jetzt vom Server trennen?",
            confirmButtonText: "Spieler kicken",
            isDanger: true);

        if (!ok)
            return;

        try
        {
            var resp = await _playerAdmin.KickPlayerAsync(Profile, Game, player, "Gekickt über OttenHost").ConfigureAwait(false);
            _processManager.AppendSystemLog(Profile.Id, $"Kick '{player.Name}': {resp}", LogSource.Rcon);
            await _dispatcher.InvokeAsync(() => _showToast($"\"{player.Name}\" wurde gekickt."));
            await RefreshOnlinePlayersAsync();
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() => DarkMessageDialog.Show($"Kick fehlgeschlagen:\n{ex.Message}", "Spieler-Verwaltung", MessageBoxButton.OK, MessageBoxImage.Error));
        }
    }

    [RelayCommand]
    public async Task BanPlayerAsync(OnlinePlayerInfo? player)
    {
        if (player is null || _playerAdmin is null)
            return;

        var (ok, _) = ConfirmActionDialog.Show(
            Application.Current.MainWindow,
            title: "Spieler bannen",
            header: $"\"{player.Name}\" dauerhaft bannen?",
            message: $"Möchtest du \"{player.Name}\" ({player.PlayerId}) vom Server bannen?",
            confirmButtonText: "Spieler bannen",
            isDanger: true);

        if (!ok)
            return;

        try
        {
            var resp = await _playerAdmin.BanPlayerAsync(Profile, Game, player, "Gebannt über OttenHost").ConfigureAwait(false);
            _processManager.AppendSystemLog(Profile.Id, $"Ban '{player.Name}': {resp}", LogSource.Rcon);
            await _dispatcher.InvokeAsync(() => _showToast($"\"{player.Name}\" wurde gebannt."));
            await RefreshOnlinePlayersAsync();
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() => DarkMessageDialog.Show($"Ban fehlgeschlagen:\n{ex.Message}", "Spieler-Verwaltung", MessageBoxButton.OK, MessageBoxImage.Error));
        }
    }

    [RelayCommand]
    public async Task SendPlayerMessageAsync(OnlinePlayerInfo? player)
    {
        if (_playerAdmin is null)
            return;

        var text = string.IsNullOrWhiteSpace(PlayerBroadcastMessage) ? "Hallo vom Server-Admin!" : PlayerBroadcastMessage.Trim();
        try
        {
            await _playerAdmin.SendMessageAsync(Profile, Game, text, player).ConfigureAwait(false);
            _processManager.AppendSystemLog(Profile.Id, $"Nachricht an '{player?.Name ?? "Alle"}': {text}", LogSource.Rcon);
            await _dispatcher.InvokeAsync(() => _showToast($"Nachricht an {(player is null ? "alle Spieler" : player.Name)} gesendet."));
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() => DarkMessageDialog.Show($"Nachricht konnte nicht gesendet werden:\n{ex.Message}", "Spieler-Verwaltung", MessageBoxButton.OK, MessageBoxImage.Warning));
        }
    }

    [RelayCommand]
    public Task SendGlobalBroadcastAsync() => SendPlayerMessageAsync(null);

    // --- Minecraft Access Lists (whitelist.json / ops.json / banned-players.json) ---

    [RelayCommand]
    public void RefreshAccessLists()
    {
        if (!SupportsJavaRuntime || _accessListService is null || string.IsNullOrWhiteSpace(Profile.InstallDirectory))
            return;

        WhitelistEntries.Clear();
        foreach (var entry in _accessListService.ReadWhitelist(Profile.InstallDirectory))
            WhitelistEntries.Add(entry);

        OpEntries.Clear();
        foreach (var entry in _accessListService.ReadOps(Profile.InstallDirectory))
            OpEntries.Add(entry);

        BannedEntries.Clear();
        foreach (var entry in _accessListService.ReadBannedPlayers(Profile.InstallDirectory))
            BannedEntries.Add(entry);

        NotifyAccessListMetadata();
    }

    private void NotifyAccessListMetadata()
    {
        OnPropertyChanged(nameof(HasWhitelistEntries));
        OnPropertyChanged(nameof(HasOpEntries));
        OnPropertyChanged(nameof(HasBannedEntries));
        OnPropertyChanged(nameof(WhitelistTabHeader));
        OnPropertyChanged(nameof(OpsTabHeader));
        OnPropertyChanged(nameof(BansTabHeader));
    }

    [RelayCommand]
    public async Task AddWhitelistPlayerAsync()
    {
        if (_accessListService is null || string.IsNullOrWhiteSpace(NewWhitelistPlayer) || string.IsNullOrWhiteSpace(Profile.InstallDirectory))
            return;

        var name = NewWhitelistPlayer.Trim();
        IsAccessListBusy = true;
        try
        {
            await _accessListService.AddWhitelistAsync(Profile.InstallDirectory, name).ConfigureAwait(false);
            var syncMsg = await TrySyncAccessListLiveAsync("whitelist-add", name).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                NewWhitelistPlayer = string.Empty;
                RefreshAccessLists();
                AccessListStatusMessage = syncMsg;
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() =>
                DarkMessageDialog.Show($"Whitelist-Fehler:\n{ex.Message}", Loc.Get("Mc_AccessLists_Title"), MessageBoxButton.OK, MessageBoxImage.Error));
        }
        finally
        {
            await _dispatcher.InvokeAsync(() => IsAccessListBusy = false);
        }
    }

    [RelayCommand]
    public async Task RemoveWhitelistPlayerAsync(MinecraftWhitelistEntry? entry)
    {
        if (entry is null || _accessListService is null || string.IsNullOrWhiteSpace(Profile.InstallDirectory))
            return;

        try
        {
            _accessListService.RemoveWhitelist(Profile.InstallDirectory, entry.Name);
            var syncMsg = await TrySyncAccessListLiveAsync("whitelist-remove", entry.Name).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                RefreshAccessLists();
                AccessListStatusMessage = syncMsg;
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() =>
                DarkMessageDialog.Show($"Whitelist-Fehler:\n{ex.Message}", Loc.Get("Mc_AccessLists_Title"), MessageBoxButton.OK, MessageBoxImage.Error));
        }
    }

    [RelayCommand]
    public async Task AddOpPlayerAsync()
    {
        if (_accessListService is null || string.IsNullOrWhiteSpace(NewOpPlayer) || string.IsNullOrWhiteSpace(Profile.InstallDirectory))
            return;

        var name = NewOpPlayer.Trim();
        var level = Math.Clamp(NewOpLevel, 1, 4);
        IsAccessListBusy = true;
        try
        {
            await _accessListService.AddOpAsync(Profile.InstallDirectory, name, level).ConfigureAwait(false);
            var syncMsg = await TrySyncAccessListLiveAsync("op", name).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                NewOpPlayer = string.Empty;
                RefreshAccessLists();
                AccessListStatusMessage = syncMsg;
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() =>
                DarkMessageDialog.Show($"OP-Fehler:\n{ex.Message}", Loc.Get("Mc_AccessLists_Title"), MessageBoxButton.OK, MessageBoxImage.Error));
        }
        finally
        {
            await _dispatcher.InvokeAsync(() => IsAccessListBusy = false);
        }
    }

    [RelayCommand]
    public async Task RemoveOpPlayerAsync(MinecraftOpEntry? entry)
    {
        if (entry is null || _accessListService is null || string.IsNullOrWhiteSpace(Profile.InstallDirectory))
            return;

        try
        {
            _accessListService.RemoveOp(Profile.InstallDirectory, entry.Name);
            var syncMsg = await TrySyncAccessListLiveAsync("deop", entry.Name).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                RefreshAccessLists();
                AccessListStatusMessage = syncMsg;
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() =>
                DarkMessageDialog.Show($"OP-Fehler:\n{ex.Message}", Loc.Get("Mc_AccessLists_Title"), MessageBoxButton.OK, MessageBoxImage.Error));
        }
    }

    [RelayCommand]
    public async Task AddBannedPlayerAsync()
    {
        if (_accessListService is null || string.IsNullOrWhiteSpace(NewBanPlayer) || string.IsNullOrWhiteSpace(Profile.InstallDirectory))
            return;

        var name = NewBanPlayer.Trim();
        var reason = string.IsNullOrWhiteSpace(NewBanReason) ? "Banned by an operator." : NewBanReason.Trim();
        IsAccessListBusy = true;
        try
        {
            await _accessListService.AddBanAsync(Profile.InstallDirectory, name, reason).ConfigureAwait(false);
            var syncMsg = await TrySyncAccessListLiveAsync("ban", name, reason).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                NewBanPlayer = string.Empty;
                NewBanReason = string.Empty;
                RefreshAccessLists();
                AccessListStatusMessage = syncMsg;
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() =>
                DarkMessageDialog.Show($"Ban-Fehler:\n{ex.Message}", Loc.Get("Mc_AccessLists_Title"), MessageBoxButton.OK, MessageBoxImage.Error));
        }
        finally
        {
            await _dispatcher.InvokeAsync(() => IsAccessListBusy = false);
        }
    }

    [RelayCommand]
    public async Task RemoveBannedPlayerAsync(MinecraftBannedPlayerEntry? entry)
    {
        if (entry is null || _accessListService is null || string.IsNullOrWhiteSpace(Profile.InstallDirectory))
            return;

        try
        {
            _accessListService.RemoveBan(Profile.InstallDirectory, entry.Name);
            var syncMsg = await TrySyncAccessListLiveAsync("pardon", entry.Name).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                RefreshAccessLists();
                AccessListStatusMessage = syncMsg;
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.InvokeAsync(() =>
                DarkMessageDialog.Show($"Entbannen fehlgeschlagen:\n{ex.Message}", Loc.Get("Mc_AccessLists_Title"), MessageBoxButton.OK, MessageBoxImage.Error));
        }
    }

    private async Task<string> TrySyncAccessListLiveAsync(string action, string? playerName = null, string? reason = null)
    {
        if (!IsRunningOrStarting)
            return Loc.Get("Mc_AccessLists_SyncSaved");

        var cmd = MinecraftAccessListService.GetReloadCommand(action, playerName, reason);

        if (_playerAdmin is not null)
        {
            try
            {
                var response = await _playerAdmin.ExecuteMinecraftAdminCommandAsync(Profile, Game, cmd).ConfigureAwait(false);
                var viaStdIn = response.Contains("(StdIn)", StringComparison.OrdinalIgnoreCase);
                if (viaStdIn)
                {
                    _processManager.AppendSystemLog(Profile.Id, $"Live-Sync (StdIn): {cmd}", LogSource.System);
                    return Loc.Format("Mc_AccessLists_SyncStdIn", cmd);
                }

                _processManager.AppendSystemLog(Profile.Id, $"Live-Sync: {cmd}", LogSource.Rcon);
                return Loc.Format("Mc_AccessLists_SyncRcon", cmd);
            }
            catch
            {
                return Loc.Get("Mc_AccessLists_SyncPending");
            }
        }

        var sentViaStdIn = await _processManager.TrySendConsoleCommandAsync(Profile.Id, cmd).ConfigureAwait(false);
        if (sentViaStdIn)
        {
            _processManager.AppendSystemLog(Profile.Id, $"Live-Sync (StdIn): {cmd}", LogSource.System);
            return Loc.Format("Mc_AccessLists_SyncStdIn", cmd);
        }

        return Loc.Get("Mc_AccessLists_SyncPending");
    }
}

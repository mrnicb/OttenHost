using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OttenHost.Core.Localization;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services;
using OttenHost.Services.SteamCmd;
using OttenHost.Services.Storage;
using OttenHost.Services.Updates;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public sealed partial class MainViewModel
{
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

    private CancellationTokenSource? _stagingCacheCts;
    private int _stagingCacheRefreshVersion;
    private long _stagingCacheBytes;
    private int _stagingCacheFileCount;
    private bool _hasCalculatedStagingCache;
    private bool _isStagingCacheCalculating;
    private bool _isClearingStagingCache;

    [ObservableProperty] private string _stagingCacheSizeDisplay = Loc.Get("Settings_StagingCacheCalculating");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClearStagingCache))]
    private bool _isStagingCacheBusy;

    public bool CanClearStagingCache =>
        !IsStagingCacheBusy &&
        _hasCalculatedStagingCache &&
        (_stagingCacheBytes > 0 || _stagingCacheFileCount > 0);

    private void UpdateStagingCacheSizeDisplay()
    {
        if (_isStagingCacheCalculating || !_hasCalculatedStagingCache)
            StagingCacheSizeDisplay = Loc.Get("Settings_StagingCacheCalculating");
        else if (_stagingCacheBytes <= 0 && _stagingCacheFileCount <= 0)
            StagingCacheSizeDisplay = Loc.Get("Settings_StagingCacheEmpty");
        else
            StagingCacheSizeDisplay = DiskSpacePreflightService.FormatByteSize(_stagingCacheBytes);

        OnPropertyChanged(nameof(CanClearStagingCache));
    }

    private void OnLocalizationLanguageChanged()
    {
        if (_dispatcher.CheckAccess())
            UpdateStagingCacheSizeDisplay();
        else
            _ = _dispatcher.InvokeAsync(UpdateStagingCacheSizeDisplay);
    }

    partial void OnRefreshStagingCacheSize() => _ = RefreshStagingCacheSizeAsync();

    [RelayCommand]
    public async Task RefreshStagingCacheSizeAsync()
    {
        if (_isClearingStagingCache)
            return;

        _stagingCacheCts?.Cancel();
        _stagingCacheCts?.Dispose();
        var cts = new CancellationTokenSource();
        _stagingCacheCts = cts;
        var ct = cts.Token;
        var version = Interlocked.Increment(ref _stagingCacheRefreshVersion);

        _isStagingCacheCalculating = true;
        IsStagingCacheBusy = true;
        UpdateStagingCacheSizeDisplay();

        try
        {
            var (totalBytes, fileCount) = await DiskSpacePreflight
                .CalculateDirectorySizeAsync(Paths.SteamStagingDir, ct);

            if (ct.IsCancellationRequested || version != Volatile.Read(ref _stagingCacheRefreshVersion))
                return;

            _stagingCacheBytes = totalBytes;
            _stagingCacheFileCount = fileCount;
            _hasCalculatedStagingCache = true;
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer refresh or disposal
        }
        catch (Exception ex)
        {
            AppLog.Warn("SteamStaging", $"Staging-Cache-Größe konnte nicht berechnet werden: {ex.Message}");
        }
        finally
        {
            if (version == Volatile.Read(ref _stagingCacheRefreshVersion))
            {
                _isStagingCacheCalculating = false;
                if (!_isClearingStagingCache)
                    IsStagingCacheBusy = false;
                UpdateStagingCacheSizeDisplay();
            }
        }
    }

    private bool IsAnySteamOrStagingOperationActive()
    {
        if (Servers.Any(s => s.IsSteamCmdBusy ||
                             s.IsInstalling ||
                             s.Status is ServerStatus.Installing or ServerStatus.Updating))
        {
            return true;
        }

        return BackgroundTasks.GetActiveJobs()
            .Any(j => DiskSpacePreflightService.IsSteamOrStagingJob(j.Category, j.Title));
    }

    [RelayCommand]
    public async Task ClearStagingCacheAsync()
    {
        if (IsStagingCacheBusy || _isClearingStagingCache)
            return;

        if (IsAnySteamOrStagingOperationActive())
        {
            DarkMessageDialog.Show(
                Loc.Get("Settings_StagingCacheBusyMsg"),
                Loc.Get("Settings_StagingCacheClearTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var confirm = DarkMessageDialog.Show(
            Loc.Format("Settings_StagingCacheClearConfirm", StagingCacheSizeDisplay),
            Loc.Get("Settings_StagingCacheClearTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        if (IsAnySteamOrStagingOperationActive())
        {
            DarkMessageDialog.Show(
                Loc.Get("Settings_StagingCacheBusyMsg"),
                Loc.Get("Settings_StagingCacheClearTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        _stagingCacheCts?.Cancel();
        _isClearingStagingCache = true;
        IsStagingCacheBusy = true;

        long freedBytes = 0;
        var cleared = false;
        try
        {
            freedBytes = await DiskSpacePreflight.ClearDirectoryContentsAsync(Paths.SteamStagingDir);
            cleared = true;
        }
        catch (Exception ex)
        {
            AppLog.Error("SteamStaging", "Staging-Cache konnte nicht geleert werden.", ex);
            DarkMessageDialog.Show(
                ex.Message,
                Loc.Get("Settings_StagingCacheClearTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isClearingStagingCache = false;
            IsStagingCacheBusy = false;
        }

        await RefreshStagingCacheSizeAsync();
        if (cleared)
            ShowToast(Loc.Format("Settings_StagingCacheClearedToast", DiskSpacePreflightService.FormatByteSize(freedBytes)));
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
}

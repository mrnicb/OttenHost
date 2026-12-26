using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services.Archive;
using OttenHost.Services.Validation;
using OttenHost.Views;

namespace OttenHost.ViewModels;

public sealed partial class ArchivedServerItemViewModel : ObservableObject
{
    public ServerArchiveManifest Manifest { get; }
    public string FullPath { get; }
    public int SteamClientAppId { get; }
    public string InstallDirectory { get; }
    public string ExecutableRelativePath { get; }
    public string FallbackExecutableRelativePath { get; }
    public string CustomIconPath { get; }

    public string ArchiveId => Manifest.ArchiveId;
    public string ServerName => Manifest.ServerName;
    public string GameId => Manifest.GameId;
    public string GameDisplayName => string.IsNullOrWhiteSpace(Manifest.GameDisplayName) ? Manifest.GameId : Manifest.GameDisplayName;
    public string ArchivedAtDisplay => Manifest.ArchivedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
    public string ModeLabel => Manifest.Mode == ArchiveMode.Compact ? Loc.Get("Archive_Mode_Compact_Short") : Loc.Get("Archive_Mode_Full_Short");
    public string FormatLabel => Manifest.Format == ArchiveFormat.TarZst ? ".tar.zst" : ".zip";
    public string ModeFormatBadge => $"{ModeLabel} · {FormatLabel}";
    public string Note => Manifest.Note;
    public string SavingsDisplay => ServerArchiveService.FormatSavings(Manifest.OriginalSizeBytes, Manifest.ArchiveSizeBytes);

    public ArchivedServerItemViewModel(
        ServerArchiveManifest manifest,
        string fullPath,
        int steamClientAppId = 0,
        IGameDefinition? game = null)
    {
        Manifest = manifest;
        FullPath = fullPath;
        SteamClientAppId = steamClientAppId;
        InstallDirectory = manifest.ProfileSnapshot?.InstallDirectory ?? string.Empty;
        ExecutableRelativePath = !string.IsNullOrWhiteSpace(manifest.ProfileSnapshot?.ExecutableOverride)
            ? manifest.ProfileSnapshot.ExecutableOverride
            : (game?.ServerExecutableRelativePath ?? string.Empty);
        FallbackExecutableRelativePath = game?.FallbackExecutableRelativePath ?? string.Empty;
        CustomIconPath = manifest.ProfileSnapshot?.CustomIconPath ?? string.Empty;
    }

    public void NotifyLocalized()
    {
        OnPropertyChanged(nameof(ModeLabel));
        OnPropertyChanged(nameof(ModeFormatBadge));
        OnPropertyChanged(nameof(SavingsDisplay));
    }
}

public sealed partial class ActiveArchiveJobViewModel : ObservableObject
{
    private readonly Action<string> _cancelAction;

    public string JobId { get; }
    public string ServerId { get; }
    public string ServerName { get; }

    [ObservableProperty] private string _statusText;
    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private bool _isIndeterminate;

    public string ProgressDisplay => IsIndeterminate ? "…" : $"{Math.Round(ProgressPercent)} %";

    public ActiveArchiveJobViewModel(string jobId, string serverId, string serverName, string initialStatus, Action<string> cancelAction)
    {
        JobId = jobId;
        ServerId = serverId;
        ServerName = serverName;
        _statusText = initialStatus;
        _isIndeterminate = true;
        _cancelAction = cancelAction;
    }

    partial void OnProgressPercentChanged(double value) => OnPropertyChanged(nameof(ProgressDisplay));
    partial void OnIsIndeterminateChanged(bool value) => OnPropertyChanged(nameof(ProgressDisplay));

    [RelayCommand]
    public void Cancel() => _cancelAction(JobId);
}

public sealed partial class ArchivesViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly ServerArchiveService _archiveService;

    public ObservableCollection<ArchivedServerItemViewModel> Archives { get; } = [];
    public ObservableCollection<ActiveArchiveJobViewModel> ActiveArchiveJobs { get; } = [];

    [ObservableProperty]
    private bool _isBusy;

    public bool HasNoArchives => Archives.Count == 0;
    public bool HasActiveArchiveJobs => ActiveArchiveJobs.Count > 0;

    public ArchivesViewModel(MainViewModel main, ServerArchiveService archiveService)
    {
        _main = main;
        _archiveService = archiveService;
    }

    public bool IsServerArchiving(string? serverId)
        => !string.IsNullOrWhiteSpace(serverId) &&
           (ActiveArchiveJobs.Any(j => string.Equals(j.ServerId, serverId, StringComparison.OrdinalIgnoreCase)) ||
            _archiveService.IsArchiving(serverId));

    public void Refresh()
    {
        var dir = _archiveService.GetArchivesDirectory();
        var items = _archiveService.ListArchives();

        Archives.Clear();
        foreach (var manifest in items)
        {
            var fullPath = Path.Combine(dir, manifest.ArchiveFileName);
            var game = _main.Registry.GetById(manifest.GameId);
            var steamClientAppId = game?.SteamClientAppId ?? 0;
            Archives.Add(new ArchivedServerItemViewModel(manifest, fullPath, steamClientAppId, game));
        }

        OnPropertyChanged(nameof(HasNoArchives));
    }

    public void NotifyLocalized()
    {
        foreach (var item in Archives)
            item.NotifyLocalized();
    }

    public void StartBackgroundArchive(
        ServerCardViewModel server,
        IGameDefinition game,
        ArchiveMode mode,
        ArchiveFormat format,
        ArchiveCompressionPreset preset,
        string? note)
    {
        if (server.IsArchiving || IsServerArchiving(server.Id))
        {
            _main.ShowToast(Loc.Format("Archive_Err_AlreadyArchiving", server.Name));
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

        var profile = server.Profile;
        var activeProfilesSnapshot = _main.Servers.Select(s => s.Profile).ToList();
        var trashedSnapshot = _main.TrashService.GetAll();
        var jobTitle = Loc.Format("Archive_JobTitle", profile.Name);
        var category = Loc.Get("Archive_Category");
        var initialStatus = Loc.Get("Archive_Status_Preparing");

        server.IsArchiving = true;

        ActiveArchiveJobViewModel? jobVm = null;
        var job = _main.BackgroundTasks.StartJob(jobTitle, category, isCancellable: true, async (reporter, ct) =>
        {
            reporter.Report(0, initialStatus, isIndeterminate: true);

            try
            {
                var progress = new Progress<ArchiveProgress>(p =>
                {
                    var text = p.TotalFiles > 0
                        ? $"{p.Stage} ({p.ProcessedFiles}/{p.TotalFiles}): {Path.GetFileName(p.CurrentFile)}"
                        : $"{p.Stage}: {Path.GetFileName(p.CurrentFile)}";
                    reporter.Report(p.Percent, text, p.IsIndeterminate);

                    Application.Current?.Dispatcher.InvokeAsync(() =>
                    {
                        if (jobVm is null)
                            return;

                        jobVm.IsIndeterminate = p.IsIndeterminate;
                        jobVm.ProgressPercent = Math.Clamp(p.Percent, 0, 100);
                        jobVm.StatusText = text;
                    });
                });

                var result = await _archiveService.ArchiveServerAsync(
                    profile,
                    game,
                    mode,
                    format,
                    preset,
                    note,
                    isServerRunning: false,
                    allActiveProfiles: activeProfilesSnapshot,
                    trashedEntries: trashedSnapshot,
                    deleteSourceDirectory: true,
                    progress: progress,
                    cancellationToken: ct).ConfigureAwait(false);

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    server.IsArchiving = false;
                    RemoveActiveJob(jobVm);
                    _main.CompleteArchivedServerRemoval(server, result);
                });
            }
            catch (OperationCanceledException)
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    server.IsArchiving = false;
                    RemoveActiveJob(jobVm);
                    _main.ShowToast(Loc.Format("Archive_CancelledToast", profile.Name));
                });
            }
            catch (Exception ex)
            {
                _main.AppLog.Error("Archive", $"Archiving failed for '{profile.Name}'.", ex);
                var message = FormatArchiveError(ex);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    server.IsArchiving = false;
                    RemoveActiveJob(jobVm);
                    DarkMessageDialog.Show(
                        Loc.Format("Archive_ErrorMsg", message),
                        Loc.Get("Archive_DialogHeader"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                });
            }
        });

        jobVm = new ActiveArchiveJobViewModel(
            job.Id,
            server.Id,
            server.Name,
            initialStatus,
            id => _main.BackgroundTasks.CancelJob(id));

        // Guard against fast completion before StartJob returned.
        if (server.IsArchiving)
        {
            ActiveArchiveJobs.Add(jobVm);
            OnPropertyChanged(nameof(HasActiveArchiveJobs));
        }
    }

    private void RemoveActiveJob(ActiveArchiveJobViewModel? jobVm)
    {
        if (jobVm is null)
            return;

        if (ActiveArchiveJobs.Remove(jobVm))
            OnPropertyChanged(nameof(HasActiveArchiveJobs));
    }

    private static string FormatArchiveError(Exception ex)
    {
        if (ex is ServerArchiveException archiveEx)
        {
            var key = $"Archive_Err_{archiveEx.ErrorCode}";
            var template = Loc.Get(key);
            if (!string.Equals(template, key, StringComparison.Ordinal))
            {
                try
                {
                    return archiveEx.FormatArgs.Count > 0
                        ? Loc.Format(key, [.. archiveEx.FormatArgs])
                        : template;
                }
                catch (FormatException)
                {
                    return archiveEx.Message;
                }
            }

            return archiveEx.Message;
        }

        return ex.Message;
    }

    [RelayCommand]
    public void OpenArchiveFolder(ArchivedServerItemViewModel? item = null)
    {
        var dir = _archiveService.GetArchivesDirectory();
        Directory.CreateDirectory(dir);

        if (item is not null && File.Exists(item.FullPath))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.FullPath}\"") { UseShellExecute = true });
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    [RelayCommand]
    public void DeleteArchive(ArchivedServerItemViewModel? item)
    {
        if (item is null)
            return;

        var confirm = DarkMessageDialog.Show(
            Loc.Format("Archive_DeleteConfirmMsg", item.ServerName, item.Manifest.ArchiveFileName),
            Loc.Get("Archive_DeleteConfirmTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            _archiveService.DeleteArchive(item.ArchiveId);
            Refresh();
            _main.ShowToast(Loc.Format("Archive_DeletedToast", item.ServerName));
        }
        catch (Exception ex)
        {
            DarkMessageDialog.Show(
                Loc.Format("Archive_DeleteError", ex.Message),
                Loc.Get("Archive_DeleteConfirmTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    public async Task RestoreArchiveAsync(ArchivedServerItemViewModel? item)
    {
        if (item is null || IsBusy)
            return;

        var manifest = item.Manifest;
        var activeProfiles = _main.Servers.Select(s => s.Profile).ToList();
        var trashed = _main.TrashService.GetAll();

        var targetName = manifest.ServerName;
        var targetDir = !string.IsNullOrWhiteSpace(manifest.ProfileSnapshot.InstallDirectory)
            ? manifest.ProfileSnapshot.InstallDirectory
            : Path.Combine(_main.Paths.DefaultServersDir, targetName);

        var validation = ServerPathGuard.ValidateNewServer(targetName, targetDir, activeProfiles, trashed);
        if (validation.Status != NewServerValidationStatus.Ok)
        {
            var suggestedDir = validation.SuggestedUniqueDirectory ?? $"{targetDir}_2";
            var suggestedName = validation.Status == NewServerValidationStatus.DuplicateName
                ? BuildUniqueName(targetName, activeProfiles)
                : targetName;

            var choice = DarkMessageDialog.Show(
                Loc.Format("Archive_RestoreConflictMsg", targetName, targetDir, suggestedName, suggestedDir),
                Loc.Get("Archive_RestoreTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (choice != MessageBoxResult.Yes)
                return;

            targetName = suggestedName;
            targetDir = suggestedDir;
        }

        var deleteAfter = DarkMessageDialog.Show(
            Loc.Format("Archive_RestoreKeepQuestion", item.ServerName),
            Loc.Get("Archive_RestoreTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.No;

        IsBusy = true;
        var jobTitle = Loc.Format("Archive_RestoreJobTitle", targetName);
        _main.BackgroundTasks.StartJob(jobTitle, Loc.Get("Archive_Category"), isCancellable: true, async (reporter, ct) =>
        {
            try
            {
                var progress = new Progress<ArchiveProgress>(p =>
                {
                    reporter.Report(p.Percent, $"{p.Stage}: {p.CurrentFile}", p.IsIndeterminate);
                });

                var result = await _archiveService.RestoreArchiveAsync(
                    item.FullPath,
                    activeProfiles,
                    trashed,
                    gameId => _main.Registry.GetById(gameId),
                    targetNameOverride: targetName,
                    targetDirectoryOverride: targetDir,
                    deleteArchiveAfterRestore: deleteAfter,
                    progress: progress,
                    cancellationToken: ct).ConfigureAwait(false);

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    var card = _main.AddProfile(result.RestoredProfile);
                    Refresh();
                    _main.SelectServer(card);

                    if (result.Warnings.Count > 0)
                        _main.AppLog.Warn("Archive", string.Join(Environment.NewLine, result.Warnings));

                    if (result.RestoredProfile.SecretNeedsReentry)
                        _main.ShowToast(Loc.Format("Archive_RestoredSecretsWarn", result.RestoredProfile.Name));
                    else
                        _main.ShowToast(Loc.Format("Archive_RestoredToast", result.RestoredProfile.Name));

                    if (result.NeedsSteamCmdUpdate)
                    {
                        var updateNow = DarkMessageDialog.Show(
                            Loc.Format("Archive_CompactSteamPrompt", result.RestoredProfile.Name),
                            Loc.Get("Archive_RestoreTitle"),
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Information);

                        if (updateNow == MessageBoxResult.Yes)
                            _ = card.UpdateViaSteamCmdAsync();
                    }
                });
            }
            catch (OperationCanceledException)
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                    _main.ShowToast(Loc.Get("Archive_RestoreCancelled")));
            }
            catch (Exception ex)
            {
                _main.AppLog.Error("Archive", "Archive restore failed.", ex);
                var message = FormatArchiveError(ex);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                    DarkMessageDialog.Show(
                        Loc.Format("Archive_RestoreError", message),
                        Loc.Get("Archive_RestoreTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Error));
            }
            finally
            {
                await Application.Current.Dispatcher.InvokeAsync(() => IsBusy = false);
            }
        });

        await Task.CompletedTask;
    }

    private static string BuildUniqueName(string baseName, IReadOnlyCollection<ServerProfile> existing)
    {
        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{baseName} ({i})";
            if (!existing.Any(p => string.Equals(p.Name?.Trim(), candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }

        return $"{baseName} ({Guid.NewGuid().ToString("N")[..4]})";
    }
}

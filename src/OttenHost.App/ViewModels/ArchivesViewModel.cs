using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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

    public string ArchiveId => Manifest.ArchiveId;
    public string ServerName => Manifest.ServerName;
    public string GameDisplayName => string.IsNullOrWhiteSpace(Manifest.GameDisplayName) ? Manifest.GameId : Manifest.GameDisplayName;
    public string ArchivedAtDisplay => Manifest.ArchivedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
    public string ModeLabel => Manifest.Mode == ArchiveMode.Compact ? Loc.Get("Archive_Mode_Compact_Short") : Loc.Get("Archive_Mode_Full_Short");
    public string FormatLabel => Manifest.Format == ArchiveFormat.TarZst ? ".tar.zst" : ".zip";
    public string ModeFormatBadge => $"{ModeLabel} · {FormatLabel}";
    public string Note => Manifest.Note;
    public string SavingsDisplay => ServerArchiveService.FormatSavings(Manifest.OriginalSizeBytes, Manifest.ArchiveSizeBytes);

    public ArchivedServerItemViewModel(ServerArchiveManifest manifest, string fullPath)
    {
        Manifest = manifest;
        FullPath = fullPath;
    }

    public void NotifyLocalized()
    {
        OnPropertyChanged(nameof(ModeLabel));
        OnPropertyChanged(nameof(ModeFormatBadge));
        OnPropertyChanged(nameof(SavingsDisplay));
    }
}

public sealed partial class ArchivesViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly ServerArchiveService _archiveService;

    public ObservableCollection<ArchivedServerItemViewModel> Archives { get; } = [];

    [ObservableProperty]
    private bool _isBusy;

    public bool HasNoArchives => Archives.Count == 0;

    public ArchivesViewModel(MainViewModel main, ServerArchiveService archiveService)
    {
        _main = main;
        _archiveService = archiveService;
    }

    public void Refresh()
    {
        var dir = _archiveService.GetArchivesDirectory();
        var items = _archiveService.ListArchives();

        Archives.Clear();
        foreach (var manifest in items)
        {
            var fullPath = Path.Combine(dir, manifest.ArchiveFileName);
            Archives.Add(new ArchivedServerItemViewModel(manifest, fullPath));
        }

        OnPropertyChanged(nameof(HasNoArchives));
    }

    public void NotifyLocalized()
    {
        foreach (var item in Archives)
            item.NotifyLocalized();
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
                _main.AppLog.Error("Archive", "Archiv-Wiederherstellung fehlgeschlagen.", ex);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                    DarkMessageDialog.Show(
                        Loc.Format("Archive_RestoreError", ex.Message),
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

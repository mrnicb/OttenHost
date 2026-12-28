using System.IO;
using System.Windows;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services.Storage;
using OttenHost.Views;

namespace OttenHost.Services;

/// <summary>
/// Asynchronous UI preflight helper that evaluates required disk space off the UI thread
/// and asks the user via <see cref="DarkMessageDialog"/> only when free space is below the recommendation.
/// </summary>
public static class DiskSpacePreflightUi
{
    public static async Task<bool> ConfirmSufficientSpaceAsync(
        DiskSpacePreflightService preflight,
        string targetPath,
        long requiredBytes,
        Window? owner = null,
        CancellationToken ct = default)
    {
        var result = await preflight.CheckFreeSpaceAsync(targetPath, requiredBytes, ct);
        return ConfirmResult(result, owner);
    }

    public static async Task<bool> ConfirmGroupedSpaceAsync(
        DiskSpacePreflightService preflight,
        Func<CancellationToken, Task<IReadOnlyList<(string TargetPath, long RequiredBytes, bool IsAdditive)>>> buildRequirementsAsync,
        Window? owner = null,
        CancellationToken ct = default)
    {
        var requirements = await buildRequirementsAsync(ct);
        if (requirements.Count == 0)
            return true;

        var results = await Task.Run(() => preflight.CheckGroupedFreeSpace(requirements), ct);
        foreach (var result in results)
        {
            if (!ConfirmResult(result, owner))
                return false;
        }

        return true;
    }

    public static async Task<bool> ConfirmBackupSpaceAsync(
        DiskSpacePreflightService preflight,
        ServerProfile profile,
        IGameDefinition game,
        string backupTargetDir,
        Window? owner = null,
        CancellationToken ct = default)
    {
        var requiredBytes = await EstimateServerBackupBytesAsync(preflight, profile, game, ct);
        return await ConfirmSufficientSpaceAsync(preflight, backupTargetDir, requiredBytes, owner, ct);
    }

    public static async Task<bool> ConfirmArchiveSpaceAsync(
        DiskSpacePreflightService preflight,
        ServerProfile profile,
        IGameDefinition game,
        ArchiveMode mode,
        string archiveTargetDir,
        Window? owner = null,
        CancellationToken ct = default)
    {
        var requiredBytes = await preflight.EstimateArchiveRequiredBytesAsync(
            profile.InstallDirectory,
            game.GetSaveDirectories(profile),
            isFullMode: mode == ArchiveMode.Full,
            ct: ct);

        return await ConfirmSufficientSpaceAsync(preflight, archiveTargetDir, requiredBytes, owner, ct);
    }

    public static async Task<bool> ConfirmSteamCmdInstallOrUpdateSpaceAsync(
        DiskSpacePreflightService preflight,
        string targetDirectory,
        string gameId,
        bool forceFreshInstallEstimate = false,
        Window? owner = null,
        CancellationToken ct = default)
    {
        var requiredBytes = await Task.Run(() =>
        {
            var isExisting = !forceFreshInstallEstimate &&
                             DiskSpacePreflightService.HasExistingDirectoryContent(targetDirectory);
            return DiskSpacePreflightService.EstimateSteamCmdRequiredBytes(gameId, isExisting);
        }, ct);

        return await ConfirmSufficientSpaceAsync(preflight, targetDirectory, requiredBytes, owner, ct);
    }

    public static Task<long> EstimateServerBackupBytesAsync(
        DiskSpacePreflightService preflight,
        ServerProfile profile,
        IGameDefinition game,
        CancellationToken ct = default)
    {
        var saveDirs = game.GetSaveDirectories(profile);
        var configFiles = game.ConfigFiles
            .Select(cfg => Path.Combine(profile.InstallDirectory, cfg.RelativePath));
        return preflight.EstimateBackupRequiredBytesAsync(saveDirs, configFiles, ct: ct);
    }

    private static bool ConfirmResult(DiskSpaceCheckResult result, Window? owner)
    {
        if (result.IsSufficient)
            return true;

        var message = Loc.Format(
            "Disk_LowSpaceConfirm",
            result.DriveName,
            DiskSpacePreflightService.FormatByteSize(result.AvailableBytes),
            DiskSpacePreflightService.FormatByteSize(result.RequiredBytes));

        var answer = DarkMessageDialog.Show(
            message,
            Loc.Get("Disk_LowSpaceTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            owner);

        return answer == MessageBoxResult.Yes;
    }
}

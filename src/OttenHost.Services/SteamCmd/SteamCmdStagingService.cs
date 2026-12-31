using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using OttenHost.Core;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.Services.SteamCmd;

/// <summary>
/// Manages a central SteamCMD staging cache per AppID (and optional beta branch)
/// and performs local delta synchronization into server install directories while
/// strictly protecting user data (saves, configs, worlds, mods, INI/XML files).
/// </summary>
public sealed class SteamCmdStagingService
{
    public const string StateFileName = "staging-state.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> ProtectedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Saved",
        "SavedArks",
        "SaveGames",
        "savegame",
        "Config",
        "WindowsServer",
        "Saves",
        "world",
        "worlds",
        "Mods",
        "UserData",
        "Clusters",
        "Backups",
        "Logs",
        "data",
        "resources",
        "Zomboid",
        "cfg",
        "oxide"
    };

    private static readonly HashSet<string> ProtectedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "GameUserSettings.ini",
        "Game.ini",
        "Engine.ini",
        "PalWorldSettings.ini",
        "serverconfig.xml",
        "server.properties",
        "serveradmin.xml",
        "eula.txt",
        "user_jvm_args.txt",
        "whitelist.json",
        "ops.json",
        "banned-players.json",
        "banned-ips.json",
        "server.json",
        "hmp-mysql.json"
    };

    private static readonly HashSet<string> ProtectedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ark",
        ".arkprofile",
        ".arktribe",
        ".sav",
        ".bak",
        ".lock",
        ".lck"
    };

    private readonly AppPaths _paths;
    private readonly SteamCmdService _steamCmd;
    private readonly Func<ServerProfile, IGameDefinition, bool, IProgress<SteamCmdProgress>?, Action<string>?, CancellationToken, Task<bool>> _steamRunner;

    public SteamCmdStagingService(
        AppPaths paths,
        SteamCmdService steamCmd,
        Func<ServerProfile, IGameDefinition, bool, IProgress<SteamCmdProgress>?, Action<string>?, CancellationToken, Task<bool>>? steamRunnerOverride = null)
    {
        _paths = paths;
        _steamCmd = steamCmd;
        _steamRunner = steamRunnerOverride ?? steamCmd.InstallOrUpdateServerAsync;
    }

    public string GetStagingDirectory(int appId, string? betaBranch = null)
    {
        var branch = betaBranch?.Trim() ?? string.Empty;
        var folder = string.IsNullOrEmpty(branch)
            ? appId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : $"{appId}_{SanitizeSegment(branch)}";
        return Path.Combine(_paths.SteamStagingDir, folder);
    }

    public SteamStagingState? ReadStagingState(int appId, string? betaBranch = null)
    {
        var dir = GetStagingDirectory(appId, betaBranch);
        var statePath = Path.Combine(dir, StateFileName);
        if (!File.Exists(statePath))
            return null;

        try
        {
            var json = File.ReadAllText(statePath);
            return JsonSerializer.Deserialize<SteamStagingState>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void SaveStagingState(string stagingDir, SteamStagingState state)
    {
        Directory.CreateDirectory(stagingDir);
        var statePath = Path.Combine(stagingDir, StateFileName);
        var tmpPath = statePath + ".tmp";
        var json = JsonSerializer.Serialize(state, JsonOptions);
        File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
        File.Move(tmpPath, statePath, overwrite: true);
    }

    public async Task<(bool Success, SteamStagingState? State)> StageAppAsync(
        IGameDefinition game,
        string? betaBranch,
        bool validate,
        IProgress<SteamCmdProgress>? progress = null,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (!game.UsesSteamCmd || game.SteamAppId <= 0)
            return (false, null);

        var stagingDir = GetStagingDirectory(game.SteamAppId, betaBranch);
        Directory.CreateDirectory(stagingDir);

        var syntheticProfile = new ServerProfile
        {
            Id = $"staging-{game.SteamAppId}",
            Name = $"{game.ShortName} Staging",
            GameId = game.Id,
            InstallDirectory = stagingDir,
            SteamBetaBranch = betaBranch?.Trim() ?? string.Empty
        };

        var ok = await _steamRunner(syntheticProfile, game, validate, progress, onLog, cancellationToken)
            .ConfigureAwait(false);
        if (!ok)
            return (false, null);

        var buildId = _steamCmd.GetInstalledBuildId(stagingDir, game.SteamAppId) ?? syntheticProfile.InstalledBuildId;
        var state = new SteamStagingState
        {
            AppId = game.SteamAppId,
            BetaBranch = betaBranch?.Trim() ?? string.Empty,
            BuildId = buildId,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            SourcePath = stagingDir
        };
        SaveStagingState(stagingDir, state);
        return (true, state);
    }

    public static bool IsProtectedUserRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return false;

        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        // Always allow Steam appmanifest synchronization so InstalledBuildId matches the staged build.
        if (normalized.StartsWith("steamapps/", StringComparison.OrdinalIgnoreCase) &&
            normalized.EndsWith(".acf", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // Check directory segments (all except filename)
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (ProtectedDirectoryNames.Contains(parts[i]))
                return true;
        }

        var fileName = parts.Length > 0 ? parts[^1] : normalized;
        if (ProtectedFileNames.Contains(fileName))
            return true;

        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && ProtectedExtensions.Contains(ext);
    }

    public async Task<StagingSyncSummary> SyncToServerAsync(
        string stagingDir,
        ServerProfile targetProfile,
        IGameDefinition game,
        SteamStagingSyncMode mode,
        string? stagedBuildId,
        IProgress<StagingSyncProgress>? progress = null,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetProfile);
        ArgumentNullException.ThrowIfNull(game);

        if (!Directory.Exists(stagingDir))
            throw new DirectoryNotFoundException($"Staging directory not found: {stagingDir}");

        Directory.CreateDirectory(targetProfile.InstallDirectory);

        return await Task.Run(() =>
        {
            var enumOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            var sourceFiles = Directory.EnumerateFiles(stagingDir, "*", enumOptions)
                .Where(f =>
                {
                    var name = Path.GetFileName(f);
                    return !string.Equals(name, StateFileName, StringComparison.OrdinalIgnoreCase) &&
                           !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
                })
                .ToList();

            var total = sourceFiles.Count;
            var synced = 0;
            var skippedUnchanged = 0;
            var skippedProtected = 0;
            var hardlinked = 0;
            long bytesCopied = 0;

            for (var i = 0; i < total; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var srcPath = sourceFiles[i];
                var relPath = Path.GetRelativePath(stagingDir, srcPath);

                if (IsProtectedUserRelativePath(relPath))
                {
                    skippedProtected++;
                    ReportSyncProgress(progress, i + 1, total, relPath);
                    continue;
                }

                var dstPath = Path.Combine(targetProfile.InstallDirectory, relPath);
                var dstDir = Path.GetDirectoryName(dstPath);
                if (!string.IsNullOrEmpty(dstDir))
                    Directory.CreateDirectory(dstDir);

                var srcInfo = new FileInfo(srcPath);
                if (File.Exists(dstPath))
                {
                    var dstInfo = new FileInfo(dstPath);
                    var sameSize = srcInfo.Length == dstInfo.Length;
                    var sameTime = Math.Abs((srcInfo.LastWriteTimeUtc - dstInfo.LastWriteTimeUtc).TotalSeconds) <= 2.0;
                    if (sameSize && sameTime)
                    {
                        skippedUnchanged++;
                        ReportSyncProgress(progress, i + 1, total, relPath);
                        continue;
                    }
                }

                var linked = false;
                if (mode == SteamStagingSyncMode.Hardlink && OperatingSystem.IsWindows())
                    linked = TryReplaceWithHardlink(srcPath, dstPath);

                if (linked)
                {
                    hardlinked++;
                    synced++;
                }
                else
                {
                    CopyAtomicPreserveTimestamp(srcPath, dstPath, srcInfo.LastWriteTimeUtc);
                    bytesCopied += srcInfo.Length;
                    synced++;
                }

                ReportSyncProgress(progress, i + 1, total, relPath);
            }

            var resolvedBuild = stagedBuildId ?? _steamCmd.GetInstalledBuildId(targetProfile.InstallDirectory, game.SteamAppId);
            if (!string.IsNullOrWhiteSpace(resolvedBuild))
                targetProfile.InstalledBuildId = resolvedBuild;

            onLog?.Invoke(
                $"Staging-Sync abgeschlossen ({mode}): {synced} aktualisiert ({hardlinked} Hardlinks, {SteamCmdService.FormatBytes(bytesCopied)} kopiert), {skippedUnchanged} unverändert, {skippedProtected} geschützt übersprungen.");

            return new StagingSyncSummary(
                TotalFiles: total,
                SyncedFiles: synced,
                SkippedUnchangedFiles: skippedUnchanged,
                SkippedProtectedFiles: skippedProtected,
                HardlinkedFiles: hardlinked,
                BytesCopied: bytesCopied,
                BuildId: resolvedBuild);
        }, cancellationToken).ConfigureAwait(false);
    }

    public static void InvalidateUpdateFlags(
        IEnumerable<ServerProfile> profiles,
        string? buildId,
        Action<string, string?>? clearRuntimeUpdateFlag = null)
    {
        foreach (var profile in profiles)
        {
            if (!string.IsNullOrWhiteSpace(buildId))
                profile.InstalledBuildId = buildId;
            clearRuntimeUpdateFlag?.Invoke(profile.Id, buildId);
        }
    }

    private static void ReportSyncProgress(IProgress<StagingSyncProgress>? progress, int processed, int total, string currentFile)
    {
        if (progress is null)
            return;

        if (processed % 10 == 0 || processed == total)
        {
            var pct = total <= 0 ? 100 : processed * 100.0 / total;
            progress.Report(new StagingSyncProgress(processed, total, currentFile, pct));
        }
    }

    private static void CopyAtomicPreserveTimestamp(string srcPath, string dstPath, DateTime srcLastWriteUtc)
    {
        var tmpPath = dstPath + ".stgtmp";
        try
        {
            File.Copy(srcPath, tmpPath, overwrite: true);
            File.SetLastWriteTimeUtc(tmpPath, srcLastWriteUtc);
            File.Move(tmpPath, dstPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmpPath))
                    File.Delete(tmpPath);
            }
            catch
            {
                // Best-effort temp cleanup
            }
            throw;
        }
    }

    private static bool TryReplaceWithHardlink(string srcPath, string dstPath)
    {
        var tmpLink = dstPath + ".linktmp";
        try
        {
            if (File.Exists(tmpLink))
                File.Delete(tmpLink);

            if (!CreateHardLinkW(tmpLink, srcPath, IntPtr.Zero))
                return false;

            File.Move(tmpLink, dstPath, overwrite: true);
            return true;
        }
        catch
        {
            try
            {
                if (File.Exists(tmpLink))
                    File.Delete(tmpLink);
            }
            catch
            {
                // Best-effort cleanup
            }
            return false;
        }
    }

    private static string SanitizeSegment(string input)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
            sb.Append(invalid.Contains(ch) ? '_' : ch);
        return sb.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}

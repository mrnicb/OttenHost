using System.Globalization;

namespace OttenHost.Services.Storage;

public sealed record DiskSpaceCheckResult(
    bool IsSufficient,
    string DriveName,
    long AvailableBytes,
    long RequiredBytes);

/// <summary>
/// Provides safe disk free-space preflight checks, asynchronous directory size calculation,
/// guarded staging/cache content cleanup, and human-readable byte-size formatting.
/// </summary>
public sealed class DiskSpacePreflightService
{
    public const long OneMegabyte = 1024L * 1024L;
    public const long OneGigabyte = 1024L * 1024L * 1024L;
    public const long DefaultMinimumHeadroomBytes = 512L * OneMegabyte;
    public const long SteamCmdUpdateHeadroomBytes = 2L * OneGigabyte;

    public DiskSpaceCheckResult CheckFreeSpace(string targetPath, long requiredBytes)
    {
        var required = Math.Max(0L, requiredBytes);
        if (string.IsNullOrWhiteSpace(targetPath))
            return new DiskSpaceCheckResult(true, string.Empty, 0, required);

        var trimmed = targetPath.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return new DiskSpaceCheckResult(true, string.Empty, 0, required);
        }

        try
        {
            var fullPath = Path.GetFullPath(trimmed);
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(root) ||
                root.StartsWith(@"\\", StringComparison.Ordinal) ||
                root.StartsWith("//", StringComparison.Ordinal))
            {
                return new DiskSpaceCheckResult(true, string.Empty, 0, required);
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
                return new DiskSpaceCheckResult(true, drive.Name, 0, required);

            var available = drive.AvailableFreeSpace;
            return new DiskSpaceCheckResult(available >= required, drive.Name, available, required);
        }
        catch
        {
            return new DiskSpaceCheckResult(true, string.Empty, 0, required);
        }
    }

    public Task<(long TotalBytes, int FileCount)> CalculateDirectorySizeAsync(
        string directoryPath,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(directoryPath))
                return (0L, 0);

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(directoryPath.Trim());
            }
            catch
            {
                return (0L, 0);
            }

            if (!Directory.Exists(fullPath))
                return (0L, 0);

            long totalBytes = 0;
            int fileCount = 0;
            var pending = new Stack<string>();
            pending.Push(fullPath);

            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var currentDir = pending.Pop();

                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(currentDir);
                }
                catch
                {
                    continue;
                }

                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var info = new FileInfo(file);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                            continue;

                        totalBytes += info.Length;
                        fileCount++;
                    }
                    catch
                    {
                        // Ignore transiently locked or vanished files
                    }
                }

                IEnumerable<string> subDirs;
                try
                {
                    subDirs = Directory.EnumerateDirectories(currentDir);
                }
                catch
                {
                    continue;
                }

                foreach (var subDir in subDirs)
                {
                    try
                    {
                        var dirInfo = new DirectoryInfo(subDir);
                        if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                            continue;

                        pending.Push(subDir);
                    }
                    catch
                    {
                        // Ignore inaccessible subdirectories
                    }
                }
            }

            return (totalBytes, fileCount);
        }, ct);
    }

    public Task<long> ClearDirectoryContentsAsync(
        string directoryPath,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var fullPath = ValidateSafeClearTarget(directoryPath);
            if (!Directory.Exists(fullPath))
                return 0L;

            long freedBytes = 0;

            foreach (var file in SafeEnumerateFiles(fullPath))
            {
                ct.ThrowIfCancellationRequested();
                freedBytes += TryDeleteFile(file);
            }

            foreach (var subDir in SafeEnumerateDirectories(fullPath))
            {
                ct.ThrowIfCancellationRequested();
                freedBytes += DeleteSubdirectoryTree(subDir, ct);
            }

            return freedBytes;
        }, ct);
    }

    public Task<DiskSpaceCheckResult> CheckFreeSpaceAsync(
        string targetPath,
        long requiredBytes,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return CheckFreeSpace(targetPath, requiredBytes);
        }, ct);
    }

    public IReadOnlyList<DiskSpaceCheckResult> CheckGroupedFreeSpace(
        IEnumerable<(string TargetPath, long RequiredBytes, bool IsAdditive)> requirements)
    {
        ArgumentNullException.ThrowIfNull(requirements);

        var byDrive = new Dictionary<string, (string RepresentativePath, long AdditiveBytes, long HeadroomBytes)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var (targetPath, rawRequired, isAdditive) in requirements)
        {
            var required = Math.Max(0L, rawRequired);
            if (required == 0 || string.IsNullOrWhiteSpace(targetPath))
                continue;

            var trimmed = targetPath.Trim();
            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
                trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            string? root;
            try
            {
                var fullPath = Path.GetFullPath(trimmed);
                root = Path.GetPathRoot(fullPath);
            }
            catch
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(root) ||
                root.StartsWith(@"\\", StringComparison.Ordinal) ||
                root.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            if (!byDrive.TryGetValue(root, out var existing))
                existing = (trimmed, 0L, 0L);

            if (isAdditive)
            {
                var nextAdditive = long.MaxValue - existing.AdditiveBytes < required
                    ? long.MaxValue
                    : existing.AdditiveBytes + required;
                byDrive[root] = (existing.RepresentativePath, nextAdditive, existing.HeadroomBytes);
            }
            else
            {
                byDrive[root] = (existing.RepresentativePath, existing.AdditiveBytes, Math.Max(existing.HeadroomBytes, required));
            }
        }

        var results = new List<DiskSpaceCheckResult>(byDrive.Count);
        foreach (var entry in byDrive.Values)
        {
            var totalRequired = long.MaxValue - entry.AdditiveBytes < entry.HeadroomBytes
                ? long.MaxValue
                : entry.AdditiveBytes + entry.HeadroomBytes;
            results.Add(CheckFreeSpace(entry.RepresentativePath, totalRequired));
        }

        return results;
    }

    public async Task<long> EstimateBackupRequiredBytesAsync(
        IEnumerable<string> saveDirectories,
        IEnumerable<string>? configFilePaths = null,
        long minimumBytes = DefaultMinimumHeadroomBytes,
        CancellationToken ct = default)
    {
        var floor = Math.Max(0L, minimumBytes);
        long totalBytes = 0;

        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in saveDirectories)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(dir))
                continue;

            string normalized;
            try { normalized = Path.GetFullPath(dir.Trim()); }
            catch { continue; }

            if (!seenDirs.Add(normalized))
                continue;

            var (dirBytes, _) = await CalculateDirectorySizeAsync(normalized, ct).ConfigureAwait(false);
            totalBytes = SaturatingAdd(totalBytes, dirBytes);
        }

        if (configFilePaths is not null)
        {
            var fileBytes = await Task.Run(() =>
            {
                long sum = 0;
                var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in configFilePaths)
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(path))
                        continue;

                    try
                    {
                        var full = Path.GetFullPath(path.Trim());
                        if (!seenFiles.Add(full) || !File.Exists(full))
                            continue;

                        var info = new FileInfo(full);
                        if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
                            sum = SaturatingAdd(sum, info.Length);
                    }
                    catch
                    {
                        // Ignore inaccessible config files
                    }
                }
                return sum;
            }, ct).ConfigureAwait(false);

            totalBytes = SaturatingAdd(totalBytes, fileBytes);
        }

        return Math.Max(floor, totalBytes);
    }

    public async Task<long> EstimateArchiveRequiredBytesAsync(
        string? installDirectory,
        IEnumerable<string> saveDirectories,
        bool isFullMode,
        long minimumBytes = DefaultMinimumHeadroomBytes,
        CancellationToken ct = default)
    {
        var floor = Math.Max(0L, minimumBytes);
        if (isFullMode)
        {
            if (string.IsNullOrWhiteSpace(installDirectory))
                return floor;

            var (installBytes, _) = await CalculateDirectorySizeAsync(installDirectory, ct).ConfigureAwait(false);
            return Math.Max(floor, installBytes);
        }

        return await EstimateBackupRequiredBytesAsync(saveDirectories, minimumBytes: floor, ct: ct)
            .ConfigureAwait(false);
    }

    public static long EstimateSteamCmdFreshInstallBytes(string? gameId)
        => gameId?.Trim().ToLowerInvariant() switch
        {
            "asa" => 15L * OneGigabyte,
            "7dtd" => 15L * OneGigabyte,
            "satisfactory" => 12L * OneGigabyte,
            "palworld" => 6L * OneGigabyte,
            _ => 5L * OneGigabyte
        };

    public static long EstimateSteamCmdRequiredBytes(string? gameId, bool isExistingInstall)
        => isExistingInstall ? SteamCmdUpdateHeadroomBytes : EstimateSteamCmdFreshInstallBytes(gameId);

    public static bool HasExistingDirectoryContent(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return false;

        try
        {
            if (!Directory.Exists(directoryPath))
                return false;

            using var enumerator = Directory.EnumerateFileSystemEntries(directoryPath).GetEnumerator();
            return enumerator.MoveNext();
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSteamOrStagingJob(string? category, string? title)
    {
        var cat = category?.Trim() ?? string.Empty;
        var text = title?.Trim() ?? string.Empty;

        if (cat.Equals("SteamCMD", StringComparison.OrdinalIgnoreCase) ||
            cat.Equals("Bulk-Update", StringComparison.OrdinalIgnoreCase) ||
            cat.Equals("Update", StringComparison.OrdinalIgnoreCase) ||
            cat.Equals("Installation", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (cat.Contains("Steam", StringComparison.OrdinalIgnoreCase) ||
            cat.Contains("Staging", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("SteamCMD", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Staging", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (cat.Equals("Cluster", StringComparison.OrdinalIgnoreCase) &&
            text.Contains("Update", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static long SaturatingAdd(long a, long b)
        => long.MaxValue - a < b ? long.MaxValue : a + b;

    public static string FormatByteSize(long bytes)
    {
        var clamped = Math.Max(0L, bytes);
        if (clamped < 1024)
            return $"{clamped.ToString(CultureInfo.InvariantCulture)} B";

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = clamped;
        var unitIndex = 0;
        while (value >= 1024.0 && unitIndex < units.Length - 1)
        {
            value /= 1024.0;
            unitIndex++;
        }

        var format = unitIndex switch
        {
            1 => "0.#",
            2 => "0.0",
            _ => "0.00"
        };

        return $"{value.ToString(format, CultureInfo.InvariantCulture)} {units[unitIndex]}";
    }

    private static string ValidateSafeClearTarget(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            throw new ArgumentException("Directory path must not be null or empty.", nameof(directoryPath));

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(directoryPath.Trim());
        }
        catch (Exception ex)
        {
            throw new ArgumentException($"Invalid directory path: {directoryPath}", nameof(directoryPath), ex);
        }

        var trimmedFull = TrimTrailingSeparators(fullPath);
        var root = Path.GetPathRoot(fullPath);
        var trimmedRoot = root is null ? string.Empty : TrimTrailingSeparators(root);

        if (string.IsNullOrWhiteSpace(trimmedFull) ||
            string.Equals(trimmedFull, trimmedRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Refusing to clear drive or share root directory: {fullPath}", nameof(directoryPath));
        }

        var windowsDir = NormalizeOptionalPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (!string.IsNullOrWhiteSpace(windowsDir) && IsSameOrSubdirectory(trimmedFull, windowsDir))
            throw new ArgumentException($"Refusing to clear protected Windows system directory: {fullPath}", nameof(directoryPath));

        var protectedExactOrAncestorPaths = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.GetTempPath()
        };

        foreach (var protectedPath in protectedExactOrAncestorPaths)
        {
            var normalizedProtected = NormalizeOptionalPath(protectedPath);
            if (!string.IsNullOrWhiteSpace(normalizedProtected) &&
                IsSameOrAncestor(trimmedFull, normalizedProtected))
            {
                throw new ArgumentException($"Refusing to clear protected system or user root directory: {fullPath}", nameof(directoryPath));
            }
        }

        return fullPath;
    }

    private static long DeleteSubdirectoryTree(string directoryPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            var dirInfo = new DirectoryInfo(directoryPath);
            if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                // Remove symlink/junction itself without traversing into its target
                Directory.Delete(directoryPath, recursive: false);
                return 0L;
            }
        }
        catch
        {
            return 0L;
        }

        long freedBytes = 0;

        foreach (var file in SafeEnumerateFiles(directoryPath))
        {
            ct.ThrowIfCancellationRequested();
            freedBytes += TryDeleteFile(file);
        }

        foreach (var childDir in SafeEnumerateDirectories(directoryPath))
        {
            ct.ThrowIfCancellationRequested();
            freedBytes += DeleteSubdirectoryTree(childDir, ct);
        }

        try
        {
            var info = new DirectoryInfo(directoryPath);
            if ((info.Attributes & FileAttributes.ReadOnly) != 0)
                info.Attributes &= ~FileAttributes.ReadOnly;

            Directory.Delete(directoryPath, recursive: false);
        }
        catch
        {
            // Keep going if directory still holds a locked file
        }

        return freedBytes;
    }

    private static long TryDeleteFile(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
                return 0L;

            var length = (info.Attributes & FileAttributes.ReparsePoint) != 0 ? 0L : info.Length;
            if ((info.Attributes & FileAttributes.ReadOnly) != 0)
                info.Attributes &= ~FileAttributes.ReadOnly;

            info.Delete();
            return length;
        }
        catch
        {
            return 0L;
        }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string directoryPath)
    {
        try { return Directory.EnumerateFiles(directoryPath).ToList(); }
        catch { return []; }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string directoryPath)
    {
        try { return Directory.EnumerateDirectories(directoryPath).ToList(); }
        catch { return []; }
    }

    private static string? NormalizeOptionalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try { return TrimTrailingSeparators(Path.GetFullPath(path.Trim())); }
        catch { return null; }
    }

    private static string TrimTrailingSeparators(string path)
        => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsSameOrSubdirectory(string candidate, string root)
    {
        if (string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameOrAncestor(string candidate, string protectedPath)
    {
        if (string.Equals(candidate, protectedPath, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = candidate + Path.DirectorySeparatorChar;
        return protectedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}

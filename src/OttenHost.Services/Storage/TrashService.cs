using System.Globalization;
using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.Services.Validation;

namespace OttenHost.Services.Storage;

/// <summary>
/// Manages the soft-delete recycle bin (trash.json), asynchronous folder size calculations,
/// and guarded permanent disk deletions.
/// </summary>
public sealed class TrashService
{
    private readonly AppPaths _paths;
    private readonly JsonDataStore _dataStore;
    private readonly object _trashLock = new();

    public TrashService(AppPaths paths, JsonDataStore dataStore)
    {
        _paths = paths;
        _dataStore = dataStore;
    }

    public List<TrashedServerEntry> GetAll() => GetAll(out _);

    public List<TrashedServerEntry> GetAll(out bool recoveredFromBackup)
    {
        lock (_trashLock)
        {
            return _dataStore.LoadTrash(out recoveredFromBackup)
                .OrderByDescending(x => x.TrashedAtUtc)
                .ToList();
        }
    }

    public bool DetermineIsInPlaceLinked(ServerProfile profile, AppSettings? settings)
    {
        if (string.IsNullOrWhiteSpace(profile.InstallDirectory))
            return true;

        var normalizedInstall = NormalizePath(profile.InstallDirectory);
        if (normalizedInstall is null)
            return true;

        if (normalizedInstall.Contains(@"\steamapps\common", StringComparison.OrdinalIgnoreCase))
            return true;

        if (IsStrictSubdirectoryOf(normalizedInstall, _paths.DefaultServersDir))
            return false;

        if (!string.IsNullOrWhiteSpace(settings?.DefaultServersDirectory) &&
            IsStrictSubdirectoryOf(normalizedInstall, settings.DefaultServersDirectory))
        {
            return false;
        }

        return true;
    }

    public TrashedServerEntry MoveToTrash(ServerProfile profile, AppSettings? settings, string? backupDirectory)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var entry = new TrashedServerEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            Profile = profile,
            TrashedAtUtc = DateTimeOffset.UtcNow,
            IsInPlaceLinked = DetermineIsInPlaceLinked(profile, settings),
            PreviousClusterId = profile.ClusterId ?? string.Empty,
            BackupDirectory = backupDirectory?.Trim() ?? string.Empty
        };

        lock (_trashLock)
        {
            var entries = _dataStore.LoadTrash();
            entries.RemoveAll(e => string.Equals(e.Profile.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
            entries.Add(entry);
            _dataStore.SaveTrash(entries);
        }

        return entry;
    }

    public ServerProfile? Restore(string entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId))
            return null;

        lock (_trashLock)
        {
            var entries = _dataStore.LoadTrash();
            var idx = entries.FindIndex(e => string.Equals(e.Id, entryId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                return null;

            var profile = entries[idx].Profile;
            entries.RemoveAt(idx);
            _dataStore.SaveTrash(entries);
            return profile;
        }
    }

    public Task<long?> CalculateDirectorySizeAsync(string? directoryPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return Task.FromResult<long?>(null);

        return Task.Run<long?>(() =>
        {
            if (!Directory.Exists(directoryPath))
                return null;

            long total = 0;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (var file in Directory.EnumerateFiles(directoryPath, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(file);
                    total += info.Length;
                }
                catch
                {
                    // Skip transient or locked files
                }
            }

            return total;
        }, cancellationToken);
    }

    public static string FormatByteSize(long? bytes)
    {
        if (!bytes.HasValue)
            return "Nicht vorhanden";

        double len = bytes.Value;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var order = 0;
        while (len >= 1024 && order < units.Length - 1)
        {
            order++;
            len /= 1024;
        }

        var format = order == 0 ? "0" : (order >= 3 ? "0.00" : "0.0");
        return $"{len.ToString(format, CultureInfo.GetCultureInfo("de-DE"))} {units[order]}";
    }

    public bool IsPathSafeToDelete(string? path, out string? refusalReason)
    {
        refusalReason = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            refusalReason = "Der Pfad ist leer.";
            return false;
        }

        var full = NormalizePath(path);
        if (full is null)
        {
            refusalReason = "Der Pfad ist ungültig.";
            return false;
        }

        var root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.IsNullOrWhiteSpace(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            refusalReason = $"Laufwerks-Root darf nicht gelöscht werden ({full}).";
            return false;
        }

        var protectedRoots = new List<string>();
        AddSpecialFolder(protectedRoots, Environment.SpecialFolder.Windows);
        AddSpecialFolder(protectedRoots, Environment.SpecialFolder.System);
        AddSpecialFolder(protectedRoots, Environment.SpecialFolder.ProgramFiles);
        AddSpecialFolder(protectedRoots, Environment.SpecialFolder.ProgramFilesX86);
        AddSpecialFolder(protectedRoots, Environment.SpecialFolder.CommonProgramFiles);
        AddSpecialFolder(protectedRoots, Environment.SpecialFolder.CommonProgramFilesX86);
        AddSpecialFolder(protectedRoots, Environment.SpecialFolder.UserProfile);
        AddSpecialFolder(protectedRoots, Environment.SpecialFolder.LocalApplicationData);
        AddSpecialFolder(protectedRoots, Environment.SpecialFolder.ApplicationData);
        AddSpecialFolder(protectedRoots, Environment.SpecialFolder.DesktopDirectory);
        AddSpecialFolder(protectedRoots, Environment.SpecialFolder.MyDocuments);

        var windowsDir = NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (!string.IsNullOrWhiteSpace(windowsDir) && IsSameOrSubdirectory(full, windowsDir))
        {
            refusalReason = $"Systempfad unter Windows darf nicht gelöscht werden ({full}).";
            return false;
        }

        foreach (var protectedRoot in protectedRoots)
        {
            if (IsSameOrAncestor(full, protectedRoot))
            {
                refusalReason = $"Geschützter System- oder Benutzerpfad darf nicht gelöscht werden ({full}).";
                return false;
            }
        }

        var ottenProtected = new[]
        {
            _paths.DataRoot,
            _paths.DefaultServersDir,
            _paths.DefaultBackupsDir,
            _paths.ToolsDir,
            _paths.SteamCmdDir,
            _paths.JavaToolsDir,
            _paths.BlueprintsDir,
            _paths.CustomGamesDir,
            _paths.LogsDir,
            _paths.BaseDirectory
        };

        foreach (var p in ottenProtected)
        {
            var normP = NormalizePath(p);
            if (!string.IsNullOrWhiteSpace(normP) && IsSameOrAncestor(full, normP))
            {
                refusalReason = $"OttenHost-Stammverzeichnis darf nicht gelöscht werden ({full}).";
                return false;
            }
        }

        if (full.EndsWith(@"\steamapps", StringComparison.OrdinalIgnoreCase) ||
            full.EndsWith(@"\steamapps\common", StringComparison.OrdinalIgnoreCase))
        {
            refusalReason = $"Der Steam-Bibliotheksordner selbst darf nicht gelöscht werden ({full}).";
            return false;
        }

        return true;
    }

    public static bool HasRunningProcessFromPath(string? installDirectory, out string? processDescription)
    {
        processDescription = null;
        var normDir = NormalizePath(installDirectory);
        if (normDir is null)
            return false;

        var prefix = normDir + Path.DirectorySeparatorChar;
        foreach (var proc in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                var file = proc.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(file))
                    continue;

                if (file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    processDescription = $"{proc.ProcessName} (PID {proc.Id})";
                    return true;
                }
            }
            catch
            {
                // System processes or already exited processes
            }
            finally
            {
                proc.Dispose();
            }
        }

        return false;
    }

    public async Task<TrashDeleteResult> DeletePermanentlyAsync(
        string entryId,
        bool deleteInstallFolder,
        bool deleteBackups,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default,
        IEnumerable<ServerProfile>? activeProfiles = null)
    {
        TrashedServerEntry? entry;
        List<TrashedServerEntry> otherTrashed;
        lock (_trashLock)
        {
            var allTrash = _dataStore.LoadTrash();
            entry = allTrash.FirstOrDefault(e => string.Equals(e.Id, entryId, StringComparison.OrdinalIgnoreCase));
            otherTrashed = allTrash.Where(e => !string.Equals(e.Id, entryId, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (entry is null)
            return new TrashDeleteResult { ProfileRemoved = false };

        var warnings = new List<string>();
        var installDeleted = false;
        var backupDeleted = false;

        var installDir = entry.Profile.InstallDirectory;
        var backupDir = entry.BackupDirectory;

        if (deleteInstallFolder && !string.IsNullOrWhiteSpace(installDir))
        {
            var effectiveActiveProfiles = activeProfiles ?? _dataStore.LoadProfiles();
            if (!ServerPathGuard.CanDeleteInstallDirectory(installDir, entry.Profile.Id, effectiveActiveProfiles, otherTrashed, out var conflictName))
            {
                warnings.Add($"Installationsordner '{installDir}' wurde nicht gelöscht, da er noch von '{conflictName}' referenziert wird. Nur das Profil wurde entfernt.");
                deleteInstallFolder = false;
            }
            else if (!IsPathSafeToDelete(installDir, out var unsafeReason))
            {
                throw new InvalidOperationException(unsafeReason ?? "Unsicherer Installationspfad blockiert.");
            }
            else if (HasRunningProcessFromPath(installDir, out var procDesc))
            {
                warnings.Add($"Installationsordner '{installDir}' wurde nicht gelöscht, da noch ein Prozess läuft: {procDesc}. Nur das Profil wurde entfernt.");
                deleteInstallFolder = false;
            }
        }

        var targets = new List<(string Path, bool IsBackup)>();
        if (deleteInstallFolder && !string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
            targets.Add((installDir, false));

        if (deleteBackups && !string.IsNullOrWhiteSpace(backupDir) && Directory.Exists(backupDir))
        {
            if (IsPathSafeToDelete(backupDir, out var backupUnsafe))
            {
                targets.Add((backupDir, true));
            }
            else
            {
                warnings.Add(backupUnsafe ?? $"Backup-Ordner '{backupDir}' wurde aus Sicherheitsgründen übersprungen.");
            }
        }

        if (targets.Count > 0)
        {
            await Task.Run(() =>
            {
                var enumOptions = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };

                var allFiles = new List<(string FilePath, bool IsBackup)>();
                foreach (var (dir, isBackup) in targets)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (var f in Directory.EnumerateFiles(dir, "*", enumOptions))
                    {
                        allFiles.Add((f, isBackup));
                    }
                }

                var total = Math.Max(1, allFiles.Count);
                for (int i = 0; i < allFiles.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var file = allFiles[i].FilePath;
                    try
                    {
                        var attrs = File.GetAttributes(file);
                        if ((attrs & FileAttributes.ReadOnly) != 0)
                            File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);

                        File.Delete(file);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        warnings.Add($"Datei konnte nicht gelöscht werden ({Path.GetFileName(file)}): {ex.Message}");
                    }

                    if (i % 10 == 0 || i == allFiles.Count - 1)
                    {
                        var pct = (i + 1) * 100.0 / total;
                        progress?.Report((pct, $"Lösche {i + 1}/{allFiles.Count}: {Path.GetFileName(file)}"));
                    }
                }

                foreach (var (dir, isBackup) in targets)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DeleteDirectoryBottomUpSafe(dir, warnings);
                    if (!Directory.Exists(dir))
                    {
                        if (isBackup) backupDeleted = true;
                        else installDeleted = true;
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        }

        lock (_trashLock)
        {
            var entries = _dataStore.LoadTrash();
            var removed = entries.RemoveAll(e => string.Equals(e.Id, entryId, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
                _dataStore.SaveTrash(entries);
        }

        return new TrashDeleteResult
        {
            ProfileRemoved = true,
            InstallFolderDeleted = installDeleted,
            BackupFolderDeleted = backupDeleted,
            Warnings = warnings
        };
    }

    private static void DeleteDirectoryBottomUpSafe(string rootDir, List<string> warnings)
    {
        try
        {
            if (!Directory.Exists(rootDir))
                return;

            var dirs = Directory.EnumerateDirectories(rootDir, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            }).OrderByDescending(d => d.Length).ToList();

            foreach (var subDir in dirs)
            {
                try
                {
                    var info = new DirectoryInfo(subDir);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;

                    if ((info.Attributes & FileAttributes.ReadOnly) != 0)
                        info.Attributes &= ~FileAttributes.ReadOnly;

                    Directory.Delete(subDir, recursive: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings.Add($"Unterordner konnte nicht entfernt werden ({Path.GetFileName(subDir)}): {ex.Message}");
                }
            }

            Directory.Delete(rootDir, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Ordner '{rootDir}' konnte nicht vollständig entfernt werden: {ex.Message}");
        }
    }

    private static void AddSpecialFolder(List<string> list, Environment.SpecialFolder folder)
    {
        var raw = Environment.GetFolderPath(folder);
        var norm = NormalizePath(raw);
        if (!string.IsNullOrWhiteSpace(norm))
            list.Add(norm);
    }

    private static bool IsSameOrAncestor(string candidatePath, string protectedPath)
    {
        if (string.Equals(candidatePath, protectedPath, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = candidatePath + Path.DirectorySeparatorChar;
        return protectedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameOrSubdirectory(string candidatePath, string parentPath)
    {
        if (string.Equals(candidatePath, parentPath, StringComparison.OrdinalIgnoreCase))
            return true;

        return IsStrictSubdirectoryOf(candidatePath, parentPath);
    }

    private static bool IsStrictSubdirectoryOf(string candidatePath, string parentPath)
    {
        var normCandidate = NormalizePath(candidatePath);
        var normParent = NormalizePath(parentPath);
        if (normCandidate is null || normParent is null)
            return false;

        var prefix = normParent + Path.DirectorySeparatorChar;
        return normCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        try
        {
            var full = Path.GetFullPath(raw.Trim());
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return null;
        }
    }
}

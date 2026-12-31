using System.Collections.Concurrent;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OttenHost.Core;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Services.Storage;
using OttenHost.Services.Validation;
using ZstdSharp;

namespace OttenHost.Services.Archive;

/// <summary>
/// Archives offline game servers to atomic <c>.tar.zst</c> (Zstandard) or <c>.zip</c> archives
/// with DPAPI-safe manifests, Zip-Slip protection, progress reporting, and ServerPathGuard safety checks.
/// </summary>
public sealed class ServerArchiveService
{
    public const string ManifestEntryName = "archive-manifest.json";
    public const string IndexFileName = "archives-index.json";
    private const string FilesPrefix = "files/";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> ExcludedFullDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "logs",
        "crash-reports",
        "cache",
        ".cache",
        "temp",
        "tmp"
    };

    private static readonly HashSet<string> ExcludedLockFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "session.lock"
    };

    private static readonly string[] CompactRootFiles =
    [
        "server.properties",
        "whitelist.json",
        "ops.json",
        "banned-players.json",
        "banned-ips.json",
        "eula.txt",
        "user_jvm_args.txt",
        "serverconfig.xml",
        "variables.txt",
        "server.json",
        "hmp-mysql.json"
    ];

    private static readonly string[] CompactRelativeDirectories =
    [
        Path.Combine("Saved", "Config"),
        Path.Combine("ShooterGame", "Saved", "Config"),
        Path.Combine("Pal", "Saved", "Config"),
        Path.Combine("FactoryGame", "Saved", "Config"),
        "config",
        "defaultconfigs"
    ];

    private readonly AppPaths _paths;
    private readonly Func<AppSettings>? _getSettings;
    private readonly TrashService _trashService;
    private readonly object _indexLock = new();
    private readonly ConcurrentDictionary<string, byte> _activeArchiveServerIds = new(StringComparer.OrdinalIgnoreCase);

    public bool IsArchiving(string? serverId)
        => !string.IsNullOrWhiteSpace(serverId) && _activeArchiveServerIds.ContainsKey(serverId);

    public ServerArchiveService(
        AppPaths paths,
        Func<AppSettings>? getSettings = null,
        TrashService? trashService = null)
    {
        _paths = paths;
        _getSettings = getSettings;
        _trashService = trashService ?? new TrashService(paths, new JsonDataStore(paths));
    }

    public string GetArchivesDirectory()
    {
        var custom = _getSettings?.Invoke().DefaultArchivesDirectory;
        return !string.IsNullOrWhiteSpace(custom) ? custom.Trim() : _paths.DefaultArchivesDir;
    }

    public static string GetExtension(ArchiveFormat format)
        => format == ArchiveFormat.TarZst ? ".tar.zst" : ".zip";

    public static ArchiveFormat DetectFormat(string archivePath)
    {
        if (archivePath.EndsWith(".tar.zst", StringComparison.OrdinalIgnoreCase))
            return ArchiveFormat.TarZst;
        if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return ArchiveFormat.Zip;

        throw new ServerArchiveException(
            ArchiveErrorCode.UnsupportedFormat,
            $"Unsupported archive format: {Path.GetFileName(archivePath)} (expected .tar.zst or .zip).",
            Path.GetFileName(archivePath));
    }

    public static ArchiveMode GetDefaultModeForGame(IGameDefinition? game)
        => game is { UsesSteamCmd: true } ? ArchiveMode.Compact : ArchiveMode.Full;

    public static string FormatSavings(long originalBytes, long archiveBytes)
    {
        var origText = FormatBytes(originalBytes);
        var archText = FormatBytes(archiveBytes);
        if (originalBytes <= 0)
            return $"{origText} → {archText}";

        var savedPct = Math.Clamp((int)Math.Round((1.0 - (double)archiveBytes / originalBytes) * 100.0), -999, 100);
        return savedPct >= 0
            ? $"{origText} → {archText} (-{savedPct} %)"
            : $"{origText} → {archText} (+{Math.Abs(savedPct)} %)";
    }

    public List<ServerArchiveManifest> ListArchives()
    {
        var dir = GetArchivesDirectory();
        if (!Directory.Exists(dir))
            return [];

        lock (_indexLock)
        {
            var index = LoadIndex(dir);
            var byFile = new Dictionary<string, ServerArchiveManifest>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in index)
            {
                if (string.IsNullOrWhiteSpace(item.ArchiveFileName))
                    continue;

                var fullPath = Path.Combine(dir, item.ArchiveFileName);
                if (File.Exists(fullPath))
                {
                    item.ArchiveSizeBytes = new FileInfo(fullPath).Length;
                    byFile[item.ArchiveFileName] = item;
                }
            }

            var changed = byFile.Count != index.Count;

            // Discover any unindexed .tar.zst / .zip archives containing archive-manifest.json
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(file);
                if (byFile.ContainsKey(fileName))
                    continue;

                if (!fileName.EndsWith(".tar.zst", StringComparison.OrdinalIgnoreCase) &&
                    !fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    var manifest = ReadManifest(file);
                    if (manifest is null)
                        continue;

                    manifest.ArchiveFileName = fileName;
                    manifest.ArchiveSizeBytes = new FileInfo(file).Length;
                    byFile[fileName] = manifest;
                    changed = true;
                }
                catch
                {
                    // Skip unreadable or unrelated archives
                }
            }

            var result = byFile.Values
                .OrderByDescending(m => m.ArchivedAtUtc)
                .ToList();

            if (changed)
                SaveIndex(dir, result);

            return result;
        }
    }

    public ServerArchiveManifest? ReadManifest(string archivePath, ArchiveFormat? formatOverride = null)
    {
        if (!File.Exists(archivePath))
            return null;

        var format = formatOverride ?? DetectFormat(archivePath);
        if (format == ArchiveFormat.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            var entry = zip.GetEntry(ManifestEntryName);
            if (entry is null)
                return null;

            using var stream = entry.Open();
            return JsonSerializer.Deserialize<ServerArchiveManifest>(stream, JsonOptions);
        }

        using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zstd = new DecompressionStream(fs);
        using var tar = new TarReader(zstd, leaveOpen: false);
        while (tar.GetNextEntry(copyData: false) is { } entry)
        {
            var normName = entry.Name.Replace('\\', '/').TrimStart('/');
            if (string.Equals(normName, ManifestEntryName, StringComparison.OrdinalIgnoreCase) &&
                entry.DataStream is not null)
            {
                return JsonSerializer.Deserialize<ServerArchiveManifest>(entry.DataStream, JsonOptions);
            }
        }

        return null;
    }

    public async Task<ArchiveResult> ArchiveServerAsync(
        ServerProfile profile,
        IGameDefinition game,
        ArchiveMode mode,
        ArchiveFormat format,
        ArchiveCompressionPreset preset,
        string? note,
        bool isServerRunning,
        IEnumerable<ServerProfile> allActiveProfiles,
        IEnumerable<TrashedServerEntry>? trashedEntries = null,
        bool deleteSourceDirectory = true,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(game);

        if (isServerRunning)
            throw new ServerArchiveException(
                ArchiveErrorCode.ServerMustBeOffline,
                "The server must be offline before archiving.");

        if (!_activeArchiveServerIds.TryAdd(profile.Id, 0))
            throw new ServerArchiveException(
                ArchiveErrorCode.AlreadyArchiving,
                $"Server '{profile.Name}' is already being archived.",
                profile.Name);

        try
        {
            var installDir = ServerPathGuard.NormalizeDirectoryPath(profile.InstallDirectory);
            if (installDir is null || !Directory.Exists(installDir))
                throw new ServerArchiveException(
                    ArchiveErrorCode.InstallDirectoryNotFound,
                    $"Installation directory not found: {profile.InstallDirectory}",
                    profile.InstallDirectory);

            if (TrashService.HasRunningProcessFromPath(installDir, out var runningProc))
                throw new ServerArchiveException(
                    ArchiveErrorCode.ProcessRunningFromDirectory,
                    $"A process is still running from the installation directory ({runningProc}). Please stop it first.",
                    runningProc ?? string.Empty);

            var archiveDir = GetArchivesDirectory();
            Directory.CreateDirectory(archiveDir);

            var fileName = BuildUniqueArchiveFileName(archiveDir, profile, format);
            var finalPath = Path.Combine(archiveDir, fileName);
            var tmpPath = finalPath + ".tmp";
            var warnings = new List<string>();

            var files = CollectFilesForArchive(installDir, profile, game, mode);
            var originalBytes = files.Sum(f => f.SizeBytes);

            var sanitizedSnapshot = BuildSanitizedProfileSnapshot(profile, _paths.IsPortable);
            var manifest = new ServerArchiveManifest
            {
                ArchiveId = Guid.NewGuid().ToString("N"),
                ServerName = profile.Name,
                GameId = game.Id,
                GameDisplayName = game.DisplayName,
                ArchivedAtUtc = DateTimeOffset.UtcNow,
                Mode = mode,
                Format = format,
                CompressionPreset = preset,
                Note = note?.Trim() ?? string.Empty,
                OriginalSizeBytes = originalBytes,
                ArchiveFileName = fileName,
                IncludedFileCount = files.Count,
                ProfileSnapshot = sanitizedSnapshot
            };

            try
            {
                await Task.Run(() =>
                {
                    if (File.Exists(tmpPath))
                        File.Delete(tmpPath);

                    var manifestBytes = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(manifest, JsonOptions));

                    if (format == ArchiveFormat.TarZst)
                    {
                        var zstdLevel = preset == ArchiveCompressionPreset.Maximum ? 15 : 6;
                        WriteTarZstArchive(tmpPath, zstdLevel, manifestBytes, files, warnings, progress, cancellationToken);
                    }
                    else
                    {
                        var zipLevel = preset == ArchiveCompressionPreset.Maximum
                            ? CompressionLevel.SmallestSize
                            : CompressionLevel.Optimal;
                        WriteZipArchive(tmpPath, zipLevel, manifestBytes, files, warnings, progress, cancellationToken);
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new ArchiveProgress("Verify", fileName, files.Count, files.Count, 98, IsIndeterminate: true));

                    var verifiedManifest = ReadManifest(tmpPath, format);
                    if (verifiedManifest is null || !string.Equals(verifiedManifest.ArchiveId, manifest.ArchiveId, StringComparison.Ordinal))
                        throw new ServerArchiveException(
                            ArchiveErrorCode.ManifestVerificationFailed,
                            "Archive verification failed: archive-manifest.json is missing or corrupted.");

                    manifest.ArchiveSizeBytes = new FileInfo(tmpPath).Length;
                    File.Move(tmpPath, finalPath, overwrite: true);
                }, cancellationToken).ConfigureAwait(false);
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

            // Update lightweight index atomically
            lock (_indexLock)
            {
                var index = LoadIndex(archiveDir);
                index.RemoveAll(e => string.Equals(e.ArchiveId, manifest.ArchiveId, StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(e.ArchiveFileName, manifest.ArchiveFileName, StringComparison.OrdinalIgnoreCase));
                index.Add(manifest);
                SaveIndex(archiveDir, index.OrderByDescending(x => x.ArchivedAtUtc).ToList());
            }

            var sourceDeleted = false;
            if (deleteSourceDirectory)
            {
                if (!ServerPathGuard.CanDeleteInstallDirectory(installDir, profile.Id, allActiveProfiles, trashedEntries, out var conflictName))
                {
                    warnings.Add($"Source directory '{installDir}' was NOT deleted because it is still referenced by '{conflictName}'. Only the profile was archived/removed.");
                }
                else if (!_trashService.IsPathSafeToDelete(installDir, out var unsafeReason))
                {
                    warnings.Add(unsafeReason ?? $"Source directory '{installDir}' was not deleted for safety reasons.");
                }
                else if (TrashService.HasRunningProcessFromPath(installDir, out var procDesc))
                {
                    warnings.Add($"Source directory '{installDir}' was not deleted because a process is still running: {procDesc}.");
                }
                else
                {
                    progress?.Report(new ArchiveProgress("Cleanup", installDir, files.Count, files.Count, 99, IsIndeterminate: true));
                    await DeleteDirectorySafeAsync(installDir, warnings, cancellationToken).ConfigureAwait(false);
                    sourceDeleted = !Directory.Exists(installDir);
                }
            }

            progress?.Report(new ArchiveProgress("Done", fileName, files.Count, files.Count, 100));
            return new ArchiveResult(manifest, finalPath, sourceDeleted, warnings);
        }
        finally
        {
            _activeArchiveServerIds.TryRemove(profile.Id, out _);
        }
    }

    public async Task<RestoreArchiveResult> RestoreArchiveAsync(
        string archivePath,
        IEnumerable<ServerProfile> existingActiveProfiles,
        IEnumerable<TrashedServerEntry>? trashedEntries,
        Func<string, IGameDefinition?> resolveGame,
        string? targetNameOverride = null,
        string? targetDirectoryOverride = null,
        bool deleteArchiveAfterRestore = false,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(archivePath))
            throw new ServerArchiveException(
                ArchiveErrorCode.ArchiveFileNotFound,
                $"Archive file not found: {archivePath}",
                archivePath);

        var format = DetectFormat(archivePath);
        var manifest = ReadManifest(archivePath)
            ?? throw new ServerArchiveException(
                ArchiveErrorCode.ManifestMissingOrInvalid,
                "The archive does not contain a valid archive-manifest.json.");

        var desiredName = string.IsNullOrWhiteSpace(targetNameOverride)
            ? manifest.ServerName
            : targetNameOverride.Trim();
        var desiredDir = string.IsNullOrWhiteSpace(targetDirectoryOverride)
            ? manifest.ProfileSnapshot.InstallDirectory
            : targetDirectoryOverride.Trim();

        if (string.IsNullOrWhiteSpace(desiredDir))
            desiredDir = Path.Combine(_paths.DefaultServersDir, SanitizeFileName(desiredName));

        var validation = ServerPathGuard.ValidateNewServer(
            desiredName,
            desiredDir,
            existingActiveProfiles,
            trashedEntries);

        if (validation.Status != NewServerValidationStatus.Ok)
        {
            throw validation.Status switch
            {
                NewServerValidationStatus.DuplicateName => new ServerArchiveException(
                    ArchiveErrorCode.DuplicateName,
                    $"A server named '{validation.ConflictingServerName ?? desiredName}' already exists.",
                    validation.ConflictingServerName ?? desiredName),
                NewServerValidationStatus.InstallPathUsedByActiveProfile => new ServerArchiveException(
                    ArchiveErrorCode.InstallPathUsedByActiveProfile,
                    $"Target directory '{desiredDir}' is already used by '{validation.ConflictingServerName}' (suggested: '{validation.SuggestedUniqueDirectory}').",
                    desiredDir, validation.ConflictingServerName ?? string.Empty, validation.SuggestedUniqueDirectory ?? string.Empty),
                NewServerValidationStatus.InstallPathUsedByTrash => new ServerArchiveException(
                    ArchiveErrorCode.InstallPathUsedByTrash,
                    $"Target directory '{desiredDir}' is still referenced by '{validation.ConflictingServerName}' in Trash (suggested: '{validation.SuggestedUniqueDirectory}').",
                    desiredDir, validation.ConflictingServerName ?? string.Empty, validation.SuggestedUniqueDirectory ?? string.Empty),
                NewServerValidationStatus.ExistingNonEmptyDirectory => new ServerArchiveException(
                    ArchiveErrorCode.ExistingNonEmptyDirectory,
                    $"Target directory '{desiredDir}' already exists and is not empty (suggested: '{validation.SuggestedUniqueDirectory}').",
                    desiredDir, validation.SuggestedUniqueDirectory ?? string.Empty),
                _ => new ServerArchiveException(
                    ArchiveErrorCode.InvalidTargetPath,
                    "Invalid target name or directory for restore.")
            };
        }

        var normalizedDest = ServerPathGuard.NormalizeDirectoryPath(desiredDir)
            ?? throw new ServerArchiveException(ArchiveErrorCode.InvalidTargetPath, "Invalid target directory.");

        var warnings = new List<string>();
        Directory.CreateDirectory(normalizedDest);

        await Task.Run(() =>
        {
            if (format == ArchiveFormat.Zip)
            {
                ExtractZipArchive(archivePath, normalizedDest, manifest.IncludedFileCount, progress, cancellationToken);
            }
            else
            {
                ExtractTarZstArchive(archivePath, normalizedDest, manifest.IncludedFileCount, progress, cancellationToken);
            }
        }, cancellationToken).ConfigureAwait(false);

        var restored = CloneProfile(manifest.ProfileSnapshot);
        restored.Id = Guid.NewGuid().ToString("N");
        restored.Name = desiredName;
        restored.InstallDirectory = normalizedDest;
        RestoreProfileSecrets(restored);

        if (deleteArchiveAfterRestore)
        {
            try
            {
                DeleteArchiveByFileName(Path.GetFileName(archivePath), Path.GetDirectoryName(archivePath));
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not delete archive file after restore: {ex.Message}");
            }
        }

        var game = resolveGame(restored.GameId);
        var needsSteamCmdUpdate = manifest.Mode == ArchiveMode.Compact && (game?.UsesSteamCmd ?? false);

        progress?.Report(new ArchiveProgress("Done", desiredName, manifest.IncludedFileCount, manifest.IncludedFileCount, 100));
        return new RestoreArchiveResult(restored, manifest, normalizedDest, needsSteamCmdUpdate, warnings);
    }

    public bool DeleteArchive(string archiveId)
    {
        var dir = GetArchivesDirectory();
        if (!Directory.Exists(dir))
            return false;

        lock (_indexLock)
        {
            var index = LoadIndex(dir);
            var target = index.FirstOrDefault(m => string.Equals(m.ArchiveId, archiveId, StringComparison.OrdinalIgnoreCase));
            if (target is null)
                return false;

            var fullPath = Path.Combine(dir, target.ArchiveFileName);
            if (File.Exists(fullPath))
                File.Delete(fullPath);

            index.Remove(target);
            SaveIndex(dir, index);
            return true;
        }
    }

    public static string EnsureSafeExtractPath(string destinationRoot, string archiveEntryPath)
    {
        if (string.IsNullOrWhiteSpace(archiveEntryPath))
            throw new InvalidDataException("Archive entry has an empty path.");

        var normalizedEntry = archiveEntryPath.Replace('\\', '/');
        if (normalizedEntry.StartsWith('/') || normalizedEntry.Contains('\0'))
            throw new InvalidDataException($"Unsafe absolute archive path blocked (Zip-Slip protection): {archiveEntryPath}");

        if (normalizedEntry.Length >= 2 && char.IsLetter(normalizedEntry[0]) && normalizedEntry[1] == ':')
            throw new InvalidDataException($"Unsafe drive path blocked (Zip-Slip protection): {archiveEntryPath}");

        var segments = normalizedEntry.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s == ".."))
            throw new InvalidDataException($"Unsafe path traversal sequence blocked (Zip-Slip protection): {archiveEntryPath}");

        var fullRoot = Path.GetFullPath(destinationRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootWithSep = fullRoot + Path.DirectorySeparatorChar;
        var relativeOs = string.Join(Path.DirectorySeparatorChar, segments);
        var targetFull = Path.GetFullPath(Path.Combine(fullRoot, relativeOs));

        if (!targetFull.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Archive path points outside target directory (Zip-Slip protection): {archiveEntryPath}");

        return targetFull;
    }

    public static ServerProfile BuildSanitizedProfileSnapshot(ServerProfile source, bool isPortable)
    {
        var copy = CloneProfile(source);
        copy.SecretNeedsReentry = false;
        copy.ProtectedSecretShadows = new(StringComparer.OrdinalIgnoreCase);

        if (!isPortable && OperatingSystem.IsWindows())
        {
            copy.AdminPassword = ProtectIfSet(copy.AdminPassword);
            copy.ServerPassword = ProtectIfSet(copy.ServerPassword);
            copy.SatisfactoryApiToken = ProtectIfSet(copy.SatisfactoryApiToken);
            copy.ServerToken = ProtectIfSet(copy.ServerToken);
            copy.ExtraLaunchArgs = ProtectIfSet(copy.ExtraLaunchArgs);

            foreach (var key in copy.ExtraProperties.Keys.ToList())
            {
                if (SecretProtector.IsSecretPropertyKey(key))
                    copy.ExtraProperties[key] = ProtectIfSet(copy.ExtraProperties[key]);
            }
        }
        else
        {
            // Never write plaintext secrets into an archive manifest
            copy.AdminPassword = string.Empty;
            copy.ServerPassword = string.Empty;
            copy.SatisfactoryApiToken = string.Empty;
            copy.ServerToken = string.Empty;
            copy.ExtraLaunchArgs = string.Empty;

            foreach (var key in copy.ExtraProperties.Keys.ToList())
            {
                if (SecretProtector.IsSecretPropertyKey(key))
                    copy.ExtraProperties[key] = string.Empty;
            }
        }

        return copy;
    }

    private static string ProtectIfSet(string? value)
        => string.IsNullOrEmpty(value) ? string.Empty : SecretProtector.Protect(value);

    private static void RestoreProfileSecrets(ServerProfile profile)
    {
        var anyFailed = false;
        profile.ProtectedSecretShadows = new(StringComparer.OrdinalIgnoreCase);

        profile.AdminPassword = UnprotectField(nameof(ServerProfile.AdminPassword), profile.AdminPassword, profile.ProtectedSecretShadows, ref anyFailed);
        profile.ServerPassword = UnprotectField(nameof(ServerProfile.ServerPassword), profile.ServerPassword, profile.ProtectedSecretShadows, ref anyFailed);
        profile.SatisfactoryApiToken = UnprotectField(nameof(ServerProfile.SatisfactoryApiToken), profile.SatisfactoryApiToken, profile.ProtectedSecretShadows, ref anyFailed);
        profile.ServerToken = UnprotectField(nameof(ServerProfile.ServerToken), profile.ServerToken, profile.ProtectedSecretShadows, ref anyFailed);
        profile.ExtraLaunchArgs = UnprotectField(nameof(ServerProfile.ExtraLaunchArgs), profile.ExtraLaunchArgs, profile.ProtectedSecretShadows, ref anyFailed);

        foreach (var key in profile.ExtraProperties.Keys.ToList())
        {
            if (SecretProtector.IsSecretPropertyKey(key))
                profile.ExtraProperties[key] = UnprotectField($"Extra:{key}", profile.ExtraProperties[key], profile.ProtectedSecretShadows, ref anyFailed);
        }

        profile.SecretNeedsReentry = anyFailed;
    }

    private static string UnprotectField(
        string shadowKey,
        string? storedValue,
        Dictionary<string, string> shadows,
        ref bool anyFailed)
    {
        if (string.IsNullOrEmpty(storedValue))
            return string.Empty;

        if (SecretProtector.TryUnprotect(storedValue, out var plain))
            return plain;

        if (SecretProtector.IsProtected(storedValue))
            shadows[shadowKey] = storedValue;

        anyFailed = true;
        return string.Empty;
    }

    private static void WriteTarZstArchive(
        string tmpPath,
        int zstdLevel,
        byte[] manifestBytes,
        List<(string FullPath, string RelativePath, long SizeBytes)> files,
        List<string> warnings,
        IProgress<ArchiveProgress>? progress,
        CancellationToken ct)
    {
        using var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zstd = new CompressionStream(fs, level: zstdLevel, leaveOpen: false);
        using var tar = new TarWriter(zstd, TarEntryFormat.Pax, leaveOpen: false);

        var manifestEntry = new PaxTarEntry(TarEntryType.RegularFile, ManifestEntryName)
        {
            DataStream = new MemoryStream(manifestBytes, writable: false)
        };
        tar.WriteEntry(manifestEntry);

        var total = Math.Max(1, files.Count);
        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (fullPath, relPath, _) = files[i];
            var entryName = FilesPrefix + relPath.Replace('\\', '/');

            try
            {
                using var input = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var entry = new PaxTarEntry(TarEntryType.RegularFile, entryName)
                {
                    DataStream = input
                };
                tar.WriteEntry(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"File skipped ({relPath}): {ex.Message}");
            }

            if (i % 5 == 0 || i == files.Count - 1)
                progress?.Report(new ArchiveProgress("Packing", relPath, i + 1, files.Count, (i + 1) * 95.0 / total));
        }
    }

    private static void WriteZipArchive(
        string tmpPath,
        CompressionLevel zipLevel,
        byte[] manifestBytes,
        List<(string FullPath, string RelativePath, long SizeBytes)> files,
        List<string> warnings,
        IProgress<ArchiveProgress>? progress,
        CancellationToken ct)
    {
        using var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);

        var manifestEntry = zip.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
        using (var ms = manifestEntry.Open())
            ms.Write(manifestBytes, 0, manifestBytes.Length);

        var total = Math.Max(1, files.Count);
        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (fullPath, relPath, _) = files[i];
            var entryName = FilesPrefix + relPath.Replace('\\', '/');

            try
            {
                using var input = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var entry = zip.CreateEntry(entryName, zipLevel);
                using var output = entry.Open();
                input.CopyTo(output);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"File skipped ({relPath}): {ex.Message}");
            }

            if (i % 5 == 0 || i == files.Count - 1)
                progress?.Report(new ArchiveProgress("Packing", relPath, i + 1, files.Count, (i + 1) * 95.0 / total));
        }
    }

    private static void ExtractZipArchive(
        string archivePath,
        string destinationRoot,
        int expectedTotal,
        IProgress<ArchiveProgress>? progress,
        CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        var entries = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))
            .ToList();

        var total = Math.Max(1, expectedTotal > 0 ? expectedTotal : entries.Count);
        var processed = 0;

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var norm = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (string.Equals(norm, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
                continue;

            // Validate entry name even if it doesn't start with files/ to prevent traversal attacks
            if (!norm.StartsWith(FilesPrefix, StringComparison.OrdinalIgnoreCase))
            {
                _ = EnsureSafeExtractPath(destinationRoot, norm);
                continue;
            }

            var rel = norm[FilesPrefix.Length..];
            if (string.IsNullOrWhiteSpace(rel))
                continue;

            var targetPath = EnsureSafeExtractPath(destinationRoot, rel);
            var parent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            using var src = entry.Open();
            using var dst = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
            src.CopyTo(dst);

            processed++;
            if (processed % 5 == 0 || processed == total)
                progress?.Report(new ArchiveProgress("Extracting", rel, processed, total, Math.Min(99, processed * 100.0 / total)));
        }
    }

    private static void ExtractTarZstArchive(
        string archivePath,
        string destinationRoot,
        int expectedTotal,
        IProgress<ArchiveProgress>? progress,
        CancellationToken ct)
    {
        using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zstd = new DecompressionStream(fs);
        using var tar = new TarReader(zstd, leaveOpen: false);

        var total = Math.Max(1, expectedTotal);
        var processed = 0;

        while (tar.GetNextEntry(copyData: false) is { } entry)
        {
            ct.ThrowIfCancellationRequested();

            if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
                throw new InvalidDataException($"Unsafe link entry in archive blocked (Zip-Slip protection): {entry.Name}");

            if (entry.EntryType is not TarEntryType.RegularFile and not TarEntryType.V7RegularFile)
                continue;

            var norm = entry.Name.Replace('\\', '/');
            if (string.Equals(norm, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!norm.StartsWith(FilesPrefix, StringComparison.OrdinalIgnoreCase))
            {
                _ = EnsureSafeExtractPath(destinationRoot, norm);
                continue;
            }

            var rel = norm[FilesPrefix.Length..];
            if (string.IsNullOrWhiteSpace(rel))
                continue;

            var targetPath = EnsureSafeExtractPath(destinationRoot, rel);
            var parent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            if (entry.DataStream is not null)
            {
                using var dst = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
                entry.DataStream.CopyTo(dst);
            }

            processed++;
            if (processed % 5 == 0 || processed == total)
                progress?.Report(new ArchiveProgress("Extracting", rel, processed, total, Math.Min(99, processed * 100.0 / total)));
        }
    }

    private static List<(string FullPath, string RelativePath, long SizeBytes)> CollectFilesForArchive(
        string installDir,
        ServerProfile profile,
        IGameDefinition game,
        ArchiveMode mode)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<(string FullPath, string RelativePath, long SizeBytes)>();

        void TryAddFile(string fullPath)
        {
            if (!File.Exists(fullPath))
                return;

            var normalizedFull = Path.GetFullPath(fullPath);
            if (!seen.Add(normalizedFull))
                return;

            var rel = Path.GetRelativePath(installDir, normalizedFull);
            if (rel.StartsWith("..", StringComparison.Ordinal) || IsExcludedFile(rel))
                return;

            long size = 0;
            try { size = new FileInfo(normalizedFull).Length; } catch { }
            results.Add((normalizedFull, rel, size));
        }

        if (mode == ArchiveMode.Full)
        {
            var enumOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (var file in Directory.EnumerateFiles(installDir, "*", enumOptions))
            {
                var rel = Path.GetRelativePath(installDir, file);
                if (IsExcludedFullDirectory(rel) || IsExcludedFile(rel))
                    continue;

                TryAddFile(file);
            }

            return results;
        }

        // Compact mode: only saves, configs, mod configs and standard metadata files
        foreach (var saveDir in game.GetSaveDirectories(profile))
        {
            AddDirectoryRecursive(saveDir, installDir, TryAddFile);
        }

        foreach (var cfg in game.ConfigFiles)
        {
            TryAddFile(Path.Combine(installDir, cfg.RelativePath));
        }

        foreach (var relCfgDir in CompactRelativeDirectories)
        {
            AddDirectoryRecursive(Path.Combine(installDir, relCfgDir), installDir, TryAddFile);
        }

        foreach (var rootFile in CompactRootFiles)
        {
            TryAddFile(Path.Combine(installDir, rootFile));
        }

        return results;
    }

    private static void AddDirectoryRecursive(string dir, string installDir, Action<string> addFile)
    {
        if (!Directory.Exists(dir))
            return;

        var normDir = ServerPathGuard.NormalizeDirectoryPath(dir);
        if (normDir is null || !ServerPathGuard.PathsOverlap(normDir, installDir))
            return;

        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        foreach (var file in Directory.EnumerateFiles(normDir, "*", enumOptions))
        {
            var rel = Path.GetRelativePath(installDir, file);
            if (!IsExcludedFullDirectory(rel) && !IsExcludedFile(rel))
                addFile(file);
        }
    }

    private static bool IsExcludedFullDirectory(string relativePath)
    {
        var parts = relativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        // Check directory segments (exclude filename itself)
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (ExcludedFullDirNames.Contains(parts[i]))
                return true;
        }

        return false;
    }

    private static bool IsExcludedFile(string relativePath)
    {
        var fileName = Path.GetFileName(relativePath);
        if (ExcludedLockFileNames.Contains(fileName))
            return true;

        return fileName.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".lck", StringComparison.OrdinalIgnoreCase);
    }

    private static Task DeleteDirectorySafeAsync(string rootDir, List<string> warnings, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var enumOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (var file in Directory.EnumerateFiles(rootDir, "*", enumOptions))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);

                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings.Add($"Could not delete file ({Path.GetFileName(file)}): {ex.Message}");
                }
            }

            try
            {
                var dirs = Directory.EnumerateDirectories(rootDir, "*", enumOptions)
                    .OrderByDescending(d => d.Length)
                    .ToList();
                foreach (var sub in dirs)
                {
                    try { Directory.Delete(sub, recursive: false); } catch { }
                }

                Directory.Delete(rootDir, recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Could not completely remove source directory: {ex.Message}");
            }
        }, ct);
    }

    private void DeleteArchiveByFileName(string fileName, string? directory)
    {
        var dir = string.IsNullOrWhiteSpace(directory) ? GetArchivesDirectory() : directory;
        var fullPath = Path.Combine(dir, fileName);
        if (File.Exists(fullPath))
            File.Delete(fullPath);

        lock (_indexLock)
        {
            var index = LoadIndex(dir);
            if (index.RemoveAll(m => string.Equals(m.ArchiveFileName, fileName, StringComparison.OrdinalIgnoreCase)) > 0)
                SaveIndex(dir, index);
        }
    }

    private static List<ServerArchiveManifest> LoadIndex(string archiveDir)
    {
        var path = Path.Combine(archiveDir, IndexFileName);
        if (!File.Exists(path))
            return [];

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<List<ServerArchiveManifest>>(json, JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static void SaveIndex(string archiveDir, List<ServerArchiveManifest> entries)
    {
        Directory.CreateDirectory(archiveDir);
        var path = Path.Combine(archiveDir, IndexFileName);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(entries, JsonOptions), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    private static string BuildUniqueArchiveFileName(string archiveDir, ServerProfile profile, ArchiveFormat format)
    {
        var safeName = SanitizeFileName(profile.Name);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm", CultureInfo.InvariantCulture);
        var ext = GetExtension(format);
        var candidate = $"{safeName}_{stamp}{ext}";
        var full = Path.Combine(archiveDir, candidate);
        if (!File.Exists(full))
            return candidate;

        for (var i = 2; i < 1000; i++)
        {
            candidate = $"{safeName}_{stamp}_{i}{ext}";
            if (!File.Exists(Path.Combine(archiveDir, candidate)))
                return candidate;
        }

        return $"{safeName}_{stamp}_{Guid.NewGuid().ToString("N")[..6]}{ext}";
    }

    private static string SanitizeFileName(string? input)
    {
        var raw = string.IsNullOrWhiteSpace(input) ? "Server" : input.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
            sb.Append(invalid.Contains(ch) || ch == ' ' ? '_' : ch);

        var cleaned = sb.ToString().Trim('_');
        return string.IsNullOrEmpty(cleaned) ? "Server" : cleaned;
    }

    private static string FormatBytes(long bytes)
    {
        double len = Math.Max(0, bytes);
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var order = 0;
        while (len >= 1024 && order < units.Length - 1)
        {
            order++;
            len /= 1024;
        }

        var fmt = order == 0 ? "0" : (order >= 3 ? "0.0" : "0.0");
        return $"{len.ToString(fmt, CultureInfo.GetCultureInfo("de-DE"))} {units[order]}";
    }

    private static ServerProfile CloneProfile(ServerProfile p)
    {
        var json = JsonSerializer.Serialize(p, JsonOptions);
        return JsonSerializer.Deserialize<ServerProfile>(json, JsonOptions) ?? new ServerProfile();
    }
}

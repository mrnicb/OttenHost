using System.IO.Compression;
using System.Text.Json;
using OttenHost.Core.Config;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Services.Config;
using OttenHost.Services.Java;
using OttenHost.Services.Validation;

namespace OttenHost.Services.Import;

public enum WorldImportSourceKind
{
    None,
    ExistingServer,
    WorldFolder,
    WorldZip,
    BackupZip
}

public sealed class WorldImportRequest
{
    public WorldImportSourceKind SourceKind { get; set; } = WorldImportSourceKind.None;
    public string SourcePath { get; set; } = string.Empty;
    public bool IncludeConfigsFromExistingServer { get; set; } = true;
}

public sealed record WorldImportResult(
    bool Applied,
    string WorldName,
    int CopiedFilesCount,
    string Summary);

/// <summary>
/// Imports or extracts a world from an existing server, standalone world folder, world ZIP,
/// or OttenHost backup ZIP into a target server without overwriting the target server's display name.
/// </summary>
public sealed class WorldImportService
{
    private const string BackupManifestEntryName = "ottenhost-backup.json";

    private readonly MinecraftMigrationService _migrationService;
    private readonly ConfigFileService _configService;
    private readonly ProfileConfigSyncService _syncService;

    public WorldImportService(
        MinecraftMigrationService migrationService,
        ConfigFileService configService,
        ProfileConfigSyncService syncService)
    {
        _migrationService = migrationService;
        _configService = configService;
        _syncService = syncService;
    }

    public async Task<WorldImportResult> ApplyWorldAsync(
        WorldImportRequest request,
        ServerProfile targetProfile,
        IGameDefinition game,
        string? preMigrationBackupDir = null,
        IProgress<(int Done, int Total, string CurrentItem)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(targetProfile);
        ArgumentNullException.ThrowIfNull(game);

        var preservedName = targetProfile.Name;

        try
        {
            if (request.SourceKind == WorldImportSourceKind.None || string.IsNullOrWhiteSpace(request.SourcePath))
                return new WorldImportResult(false, targetProfile.MapName, 0, string.Empty);

            var result = request.SourceKind switch
            {
                WorldImportSourceKind.ExistingServer => await ApplyFromExistingServerAsync(
                    request, targetProfile, game, preMigrationBackupDir, progress, cancellationToken).ConfigureAwait(false),
                WorldImportSourceKind.WorldFolder => await ApplyFromWorldFolderAsync(
                    request.SourcePath, targetProfile, game, progress, cancellationToken).ConfigureAwait(false),
                WorldImportSourceKind.WorldZip or WorldImportSourceKind.BackupZip => await ApplyFromZipAsync(
                    request.SourcePath, request.SourceKind == WorldImportSourceKind.BackupZip, targetProfile, game, progress, cancellationToken).ConfigureAwait(false),
                _ => new WorldImportResult(false, targetProfile.MapName, 0, string.Empty)
            };

            return result;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(preservedName))
                targetProfile.Name = preservedName;
        }
    }

    private async Task<WorldImportResult> ApplyFromExistingServerAsync(
        WorldImportRequest request,
        ServerProfile targetProfile,
        IGameDefinition game,
        string? preMigrationBackupDir,
        IProgress<(int Done, int Total, string CurrentItem)>? progress,
        CancellationToken cancellationToken)
    {
        var includeConfigs = request.IncludeConfigsFromExistingServer;
        var migOptions = new MinecraftMigrationOptions
        {
            CopyWorld = true,
            PropertiesMode = includeConfigs
                ? ServerPropertiesMigrationMode.MergeImportantKeys
                : ServerPropertiesMigrationMode.Skip,
            CopyWhitelist = includeConfigs,
            CopyOps = includeConfigs,
            CopyBannedLists = includeConfigs,
            CopyEula = includeConfigs,
            CreatePreMigrationBackup = true,
            PreserveTargetServerName = true
        };

        var migResult = await _migrationService.MigrateAsync(
            request.SourcePath,
            targetProfile,
            game,
            migOptions,
            preMigrationBackupDir,
            progress,
            cancellationToken).ConfigureAwait(false);

        if (!includeConfigs && game.SupportsJavaRuntime)
            UpdateMinecraftLevelName(targetProfile, targetProfile.MapName);

        return new WorldImportResult(
            Applied: migResult.Success,
            WorldName: targetProfile.MapName,
            CopiedFilesCount: migResult.CopiedFilesCount,
            Summary: $"{targetProfile.MapName} ({migResult.CopiedFilesCount})");
    }

    private async Task<WorldImportResult> ApplyFromWorldFolderAsync(
        string sourcePath,
        ServerProfile targetProfile,
        IGameDefinition game,
        IProgress<(int Done, int Total, string CurrentItem)>? progress,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(sourcePath))
            throw new DirectoryNotFoundException($"Welt-Ordner nicht gefunden: {sourcePath}");

        var (resolvedDir, rawWorldName) = ResolveWorldFolder(sourcePath);
        var worldName = SanitizeWorldName(rawWorldName);
        var targetDir = ResolveTargetWorldDirectory(targetProfile, game, worldName);

        if (ServerPathGuard.PathsOverlap(resolvedDir, targetDir))
            throw new InvalidOperationException("Quell- und Ziel-Welt-Ordner dürfen nicht identisch oder verschachtelt sein.");

        var copiedCount = await Task.Run(() =>
        {
            var files = Directory.EnumerateFiles(resolvedDir, "*", SearchOption.AllDirectories)
                .Where(f => !IsTransientLockFile(Path.GetFileName(f)))
                .ToList();

            if (Directory.Exists(targetDir))
                Directory.Delete(targetDir, recursive: true);

            Directory.CreateDirectory(targetDir);
            var count = 0;
            for (var i = 0; i < files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var srcFile = files[i];
                var rel = Path.GetRelativePath(resolvedDir, srcFile);
                var dstFile = Path.Combine(targetDir, rel);
                var parent = Path.GetDirectoryName(dstFile);
                if (!string.IsNullOrWhiteSpace(parent))
                    Directory.CreateDirectory(parent);

                File.Copy(srcFile, dstFile, overwrite: true);
                count++;

                if (count % 10 == 0 || count == files.Count)
                    progress?.Report((count, Math.Max(1, files.Count), rel));
            }

            return count;
        }, cancellationToken).ConfigureAwait(false);

        ApplyWorldMetadata(targetProfile, game, worldName);
        return new WorldImportResult(true, worldName, copiedCount, $"{worldName} ({copiedCount})");
    }

    private async Task<WorldImportResult> ApplyFromZipAsync(
        string zipPath,
        bool isBackupZip,
        ServerProfile targetProfile,
        IGameDefinition game,
        IProgress<(int Done, int Total, string CurrentItem)>? progress,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(zipPath))
            throw new FileNotFoundException($"Welt-ZIP nicht gefunden: {zipPath}", zipPath);

        var (worldName, extractedCount) = await Task.Run(() =>
        {
            using var archive = ZipFile.OpenRead(zipPath);

            var manifestMapName = ReadBackupManifestMapName(archive);
            var allFileEntries = archive.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .Where(e => !string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'), BackupManifestEntryName, StringComparison.OrdinalIgnoreCase))
                .Where(e => !IsTransientLockFile(e.Name))
                .ToList();

            var hasSavesPrefix = allFileEntries.Any(e =>
                e.FullName.Replace('\\', '/').StartsWith("saves/", StringComparison.OrdinalIgnoreCase));

            List<(ZipArchiveEntry Entry, string RelativePath)> itemsToExtract;
            string resolvedWorldName;

            if (hasSavesPrefix)
            {
                // OttenHost backup layout: extract ONLY saves/, never configs/ (prevents leaking source name/ports).
                var saveEntries = allFileEntries
                    .Select(e => (Entry: e, Norm: e.FullName.Replace('\\', '/')))
                    .Where(x => x.Norm.StartsWith("saves/", StringComparison.OrdinalIgnoreCase))
                    .Select(x => (x.Entry, Rel: x.Norm["saves/".Length..]))
                    .Where(x => !string.IsNullOrWhiteSpace(x.Rel))
                    .ToList();

                var nestedWorldDir = DetectSingleWorldRootFromEntries(saveEntries.Select(x => x.Rel).ToList(), out var stripNestedPrefix);
                if (stripNestedPrefix is not null)
                {
                    itemsToExtract = saveEntries
                        .Select(x => (x.Entry, RelativePath: x.Rel[stripNestedPrefix.Length..]))
                        .Where(x => !string.IsNullOrWhiteSpace(x.RelativePath))
                        .ToList();
                }
                else
                {
                    itemsToExtract = saveEntries;
                }

                resolvedWorldName = SanitizeWorldName(
                    !string.IsNullOrWhiteSpace(manifestMapName)
                        ? manifestMapName
                        : nestedWorldDir ?? Path.GetFileNameWithoutExtension(zipPath));
            }
            else
            {
                var relList = allFileEntries.Select(e => e.FullName.Replace('\\', '/')).ToList();
                var detectedWorld = DetectSingleWorldRootFromEntries(relList, out var stripPrefix);

                itemsToExtract = allFileEntries
                    .Select(e =>
                    {
                        var norm = e.FullName.Replace('\\', '/');
                        var rel = stripPrefix is not null && norm.StartsWith(stripPrefix, StringComparison.OrdinalIgnoreCase)
                            ? norm[stripPrefix.Length..]
                            : norm;
                        return (Entry: e, RelativePath: rel);
                    })
                    .Where(x => !string.IsNullOrWhiteSpace(x.RelativePath))
                    .ToList();

                resolvedWorldName = SanitizeWorldName(
                    !string.IsNullOrWhiteSpace(manifestMapName) && isBackupZip
                        ? manifestMapName
                        : detectedWorld ?? Path.GetFileNameWithoutExtension(zipPath));
            }

            if (itemsToExtract.Count == 0)
                throw new InvalidDataException("Im gewählten ZIP-Archiv wurden keine Welt-/Savegame-Dateien gefunden.");

            var targetDir = ResolveTargetWorldDirectory(targetProfile, game, resolvedWorldName);
            var targetFull = Path.GetFullPath(targetDir);
            var targetPrefix = targetFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            // Validate every entry against Zip-Slip before touching the destination directory
            foreach (var (entry, rel) in itemsToExtract)
            {
                if (rel.StartsWith('/') || rel.StartsWith('\\') || Path.IsPathRooted(rel))
                    throw new InvalidDataException($"Unsicherer ZIP-Pfad blockiert: {entry.FullName}");

                var candidatePath = Path.GetFullPath(Path.Combine(targetFull, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!candidatePath.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Unsicherer ZIP-Pfad blockiert: {entry.FullName}");
            }

            if (Directory.Exists(targetFull))
                Directory.Delete(targetFull, recursive: true);

            Directory.CreateDirectory(targetFull);

            var count = 0;
            for (var i = 0; i < itemsToExtract.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (entry, rel) = itemsToExtract[i];
                var dstFile = Path.GetFullPath(Path.Combine(targetFull, rel.Replace('/', Path.DirectorySeparatorChar)));
                var parent = Path.GetDirectoryName(dstFile);
                if (!string.IsNullOrWhiteSpace(parent))
                    Directory.CreateDirectory(parent);

                entry.ExtractToFile(dstFile, overwrite: true);
                count++;

                if (count % 10 == 0 || count == itemsToExtract.Count)
                    progress?.Report((count, Math.Max(1, itemsToExtract.Count), rel));
            }

            return (resolvedWorldName, count);
        }, cancellationToken).ConfigureAwait(false);

        ApplyWorldMetadata(targetProfile, game, worldName);
        return new WorldImportResult(true, worldName, extractedCount, $"{worldName} ({extractedCount})");
    }

    private void ApplyWorldMetadata(ServerProfile targetProfile, IGameDefinition game, string worldName)
    {
        targetProfile.MapName = worldName;
        if (game.SupportsJavaRuntime)
            UpdateMinecraftLevelName(targetProfile, worldName);
        else
            _syncService.SyncProfileToConfigs(targetProfile, game, createIfMissing: false);
    }

    private void UpdateMinecraftLevelName(ServerProfile targetProfile, string worldName)
    {
        if (string.IsNullOrWhiteSpace(targetProfile.InstallDirectory))
            return;

        var propsPath = Path.Combine(targetProfile.InstallDirectory, "server.properties");
        var adapter = new JavaPropertiesConfigAdapter();
        var raw = File.Exists(propsPath) ? File.ReadAllText(propsPath) : string.Empty;
        var parsed = adapter.Parse(raw);

        var updates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["level-name"] = worldName
        };

        if ((!parsed.TryGetValue("motd", out var existingMotd) || string.IsNullOrWhiteSpace(existingMotd)) &&
            !string.IsNullOrWhiteSpace(targetProfile.Name))
        {
            updates["motd"] = targetProfile.Name.Trim();
        }

        var updatedRaw = adapter.ApplyChanges(raw, updates);
        _configService.SaveWithBackup(propsPath, updatedRaw, ConfigFormat.JavaProperties);
    }

    private static string ResolveTargetWorldDirectory(ServerProfile targetProfile, IGameDefinition game, string worldName)
    {
        if (game.SupportsJavaRuntime)
            return Path.Combine(targetProfile.InstallDirectory, worldName);

        var saveDirs = game.GetSaveDirectories(targetProfile);
        return saveDirs.Count > 0 ? saveDirs[0] : Path.Combine(targetProfile.InstallDirectory, worldName);
    }

    private static (string DirectoryPath, string WorldName) ResolveWorldFolder(string sourcePath)
    {
        var full = Path.GetFullPath(sourcePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dirName = new DirectoryInfo(full).Name;

        if (File.Exists(Path.Combine(full, "level.dat")) || Directory.Exists(Path.Combine(full, "region")))
            return (full, dirName);

        if (File.Exists(Path.Combine(full, "server.properties")))
        {
            var detectedName = MinecraftMigrationService.DetectSourceWorldName(full);
            var detectedDir = Path.Combine(full, detectedName);
            if (Directory.Exists(detectedDir))
                return (detectedDir, detectedName);
        }

        var childWorldDirs = Directory.EnumerateDirectories(full, "*", SearchOption.TopDirectoryOnly)
            .Where(d => File.Exists(Path.Combine(d, "level.dat")))
            .ToList();
        if (childWorldDirs.Count == 1)
            return (childWorldDirs[0], new DirectoryInfo(childWorldDirs[0]).Name);

        return (full, dirName);
    }

    private static string? DetectSingleWorldRootFromEntries(IReadOnlyList<string> relativePaths, out string? stripPrefix)
    {
        stripPrefix = null;
        if (relativePaths.Count == 0)
            return null;

        // Priority 1: <topDir>/level.dat when every entry sits inside <topDir>/
        var levelDatEntry = relativePaths.FirstOrDefault(p =>
            p.EndsWith("/level.dat", StringComparison.OrdinalIgnoreCase) &&
            p.Count(c => c == '/') == 1);

        if (levelDatEntry is not null)
        {
            var topDir = levelDatEntry[..levelDatEntry.IndexOf('/')];
            var prefix = topDir + "/";
            if (relativePaths.All(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                stripPrefix = prefix;
                return topDir;
            }
        }

        // Priority 2: single common top-level directory across all entries
        var firstSegments = relativePaths
            .Select(p => p.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault())
            .Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (firstSegments.Count == 1 && relativePaths.All(p => p.Contains('/')))
        {
            stripPrefix = firstSegments[0] + "/";
            return firstSegments[0];
        }

        return null;
    }

    private static string? ReadBackupManifestMapName(ZipArchive archive)
    {
        var manifestEntry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'), BackupManifestEntryName, StringComparison.OrdinalIgnoreCase));
        if (manifestEntry is null)
            return null;

        try
        {
            using var stream = manifestEntry.Open();
            using var doc = JsonDocument.Parse(stream);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(prop.Name, "MapName", StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == JsonValueKind.String)
                {
                    var map = prop.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(map))
                        return map.Trim();
                }
            }
        }
        catch
        {
            // Ignore malformed optional manifest
        }

        return null;
    }

    private static string SanitizeWorldName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return "world";

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(rawName.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
            return "world";

        return cleaned;
    }

    private static bool IsTransientLockFile(string fileName)
        => string.Equals(fileName, "session.lock", StringComparison.OrdinalIgnoreCase) ||
           fileName.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) ||
           fileName.EndsWith(".lck", StringComparison.OrdinalIgnoreCase);
}

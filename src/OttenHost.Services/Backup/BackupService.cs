using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OttenHost.Core;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Services.RemoteAdmin;

namespace OttenHost.Services.Backup;

public sealed partial class BackupService
{
    private const string MetadataFileName = "backups-meta.json";
    private const string ZipManifestEntryName = "ottenhost-backup.json";
    private static readonly JsonSerializerOptions MetaJsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private sealed class BackupMetadataRecord
    {
        public string ServerId { get; set; } = string.Empty;
        public string ServerName { get; set; } = string.Empty;
        public string GameId { get; set; } = string.Empty;
        public string MapName { get; set; } = string.Empty;
        public string Trigger { get; set; } = "Manuell";
        public string Note { get; set; } = string.Empty;
    }

    private sealed class ZipBackupManifest
    {
        public string ServerId { get; set; } = string.Empty;
        public string ServerName { get; set; } = string.Empty;
        public string GameId { get; set; } = string.Empty;
        public string MapName { get; set; } = string.Empty;
        public string Trigger { get; set; } = "Manuell";
        public string Note { get; set; } = string.Empty;
        public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    }

    private enum SaveCommandChannel
    {
        None,
        RemoteAdmin,
        ConsoleStdIn
    }

    private readonly AppPaths _paths;
    private readonly Func<AppSettings>? _getSettings;
    private readonly RemoteAdminRouter? _remoteAdmin;
    private readonly Func<string, string, CancellationToken, Task<bool>>? _trySendConsoleCommand;
    private readonly ConcurrentDictionary<string, int> _activeBackups = new(StringComparer.OrdinalIgnoreCase);

    public bool IsBackupRunning(string serverId)
        => !string.IsNullOrWhiteSpace(serverId) && _activeBackups.TryGetValue(serverId, out var count) && count > 0;

    public BackupService(
        AppPaths paths,
        Func<AppSettings>? getSettings = null,
        RemoteAdminRouter? remoteAdmin = null,
        Func<string, string, CancellationToken, Task<bool>>? trySendConsoleCommand = null)
    {
        _paths = paths;
        _getSettings = getSettings;
        _remoteAdmin = remoteAdmin;
        _trySendConsoleCommand = trySendConsoleCommand;
    }

    public string GetBackupDirectory(ServerProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.CustomBackupDirectory))
            return profile.CustomBackupDirectory;

        var globalBase = _getSettings?.Invoke().DefaultBackupsDirectory;
        var root = !string.IsNullOrWhiteSpace(globalBase) ? globalBase : _paths.DefaultBackupsDir;
        return Path.Combine(root, BuildServerFolderName(profile));
    }

    public static string BuildServerFolderName(ServerProfile profile)
    {
        var safeName = SanitizeFileName(profile.Name);
        var alnumId = new string((profile.Id ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());
        var shortId = alnumId.Length >= 8 ? alnumId[..8] : alnumId;
        return string.IsNullOrEmpty(shortId) ? safeName : $"{safeName}_{shortId}";
    }

    public async Task<BackupEntry> CreateBackupAsync(
        ServerProfile profile,
        IGameDefinition game,
        string trigger = "Manuell",
        string? note = null,
        bool isServerRunning = false,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _activeBackups.AddOrUpdate(profile.Id, 1, (_, count) => count + 1);
        try
        {
            return await CreateBackupInternalAsync(profile, game, trigger, note, isServerRunning, pruneOld: true, progress, cancellationToken);
        }
        finally
        {
            _activeBackups.AddOrUpdate(profile.Id, 0, (_, count) => Math.Max(0, count - 1));
        }
    }

    private async Task<BackupEntry> CreateBackupInternalAsync(
        ServerProfile profile,
        IGameDefinition game,
        string trigger,
        string? note,
        bool isServerRunning,
        bool pruneOld,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var isMinecraftLive = isServerRunning && string.Equals(game.Id, "minecraft", StringComparison.OrdinalIgnoreCase);
        var minecraftSaveDisabled = false;
        var minecraftSaveChannel = SaveCommandChannel.None;

        if (isMinecraftLive)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var saveOffChannel = await TrySendLiveCommandAsync(profile, game, "save-off", SaveCommandChannel.None, cancellationToken);
            if (saveOffChannel != SaveCommandChannel.None)
            {
                minecraftSaveDisabled = true;
                minecraftSaveChannel = saveOffChannel;
            }
        }

        string zipPath;
        string fileName;
        string normalizedTrigger;
        string normalizedNote;
        string backupDir;

        try
        {
            // Crash-safe pre-save when server is running.
            if (isMinecraftLive)
            {
                if (minecraftSaveDisabled)
                {
                    await TrySendLiveCommandAsync(profile, game, "save-all", minecraftSaveChannel, cancellationToken);
                    var waitSeconds = Math.Clamp(profile.BackupSchedule.SaveWaitSeconds, 0, 30);
                    if (waitSeconds > 0)
                        await Task.Delay(TimeSpan.FromSeconds(waitSeconds), cancellationToken);
                }
            }
            else if (isServerRunning &&
                     _remoteAdmin is not null &&
                     _remoteAdmin.IsConfigured(profile, game) &&
                     game.GetSaveWorldCommand() is { } saveCmd)
            {
                try
                {
                    await _remoteAdmin.ExecuteCommandAsync(profile, game, saveCmd, cancellationToken);
                    var waitSeconds = Math.Clamp(profile.BackupSchedule.SaveWaitSeconds, 0, 30);
                    if (waitSeconds > 0)
                        await Task.Delay(TimeSpan.FromSeconds(waitSeconds), cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Best-effort: proceed with FileShare.ReadWrite backup even if RCON/Telnet is busy
                }
            }

            var saveDirs = game.GetSaveDirectories(profile).Where(Directory.Exists).ToList();
            var configFiles = game.ConfigFiles
                .Select(cfg => (cfg.RelativePath, FullPath: Path.Combine(profile.InstallDirectory, cfg.RelativePath)))
                .Where(x => File.Exists(x.FullPath))
                .ToList();

            if (saveDirs.Count == 0 && configFiles.Count == 0)
                throw new DirectoryNotFoundException("Weder Savegame-Ordner noch Konfigurationsdateien für dieses Serverprofil gefunden.");

            backupDir = GetBackupDirectory(profile);
            Directory.CreateDirectory(backupDir);
            CleanupStaleTemporaryBackups(backupDir);

            zipPath = BuildUniqueBackupPath(backupDir, profile, game);
            var tmpZipPath = zipPath + ".tmp";
            normalizedTrigger = string.IsNullOrWhiteSpace(trigger) ? "Manuell" : trigger.Trim();
            normalizedNote = note?.Trim() ?? string.Empty;

            try
            {
                await Task.Run(() =>
                {
                    var allFiles = new List<(string SourceFile, string EntryName)>();
                    var skippedFiles = new List<string>();
                    long estimatedSourceBytes = 0;

                    foreach (var dir in saveDirs)
                    {
                        var rootLabel = saveDirs.Count > 1 ? new DirectoryInfo(dir).Name : string.Empty;
                        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                        {
                            if (IsLockFile(file))
                                continue;

                            var rel = Path.GetRelativePath(dir, file);
                            var subPath = string.IsNullOrEmpty(rootLabel) ? rel : Path.Combine(rootLabel, rel);
                            allFiles.Add((file, Path.Combine("saves", subPath).Replace('\\', '/')));
                            try { estimatedSourceBytes += new FileInfo(file).Length; } catch { }
                        }
                    }

                    foreach (var (relCfg, fullCfg) in configFiles)
                    {
                        allFiles.Add((fullCfg, Path.Combine("configs", relCfg).Replace('\\', '/')));
                        try { estimatedSourceBytes += new FileInfo(fullCfg).Length; } catch { }
                    }

                    EnsureSufficientDiskSpace(backupDir, estimatedSourceBytes);

                    if (File.Exists(tmpZipPath))
                        File.Delete(tmpZipPath);

                    using (var archive = ZipFile.Open(tmpZipPath, ZipArchiveMode.Create))
                    {
                        // Embed ownership manifest so ServerId/ServerName/MapName remain intact even if files are moved
                        var manifest = new ZipBackupManifest
                        {
                            ServerId = profile.Id,
                            ServerName = profile.Name,
                            GameId = game.Id,
                            MapName = profile.MapName,
                            Trigger = normalizedTrigger,
                            Note = normalizedNote,
                            CreatedAtUtc = DateTimeOffset.UtcNow
                        };
                        var manifestEntry = archive.CreateEntry(ZipManifestEntryName, CompressionLevel.Optimal);
                        using (var ms = manifestEntry.Open())
                        {
                            var manifestBytes = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(manifest, MetaJsonOptions));
                            ms.Write(manifestBytes, 0, manifestBytes.Length);
                        }

                        var total = Math.Max(1, allFiles.Count);
                        for (var i = 0; i < allFiles.Count; i++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var (sourceFile, entryName) = allFiles[i];
                            try
                            {
                                using var fs = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                                var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                                using var entryStream = entry.Open();
                                fs.CopyTo(entryStream);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                // Skip transiently locked/inaccessible files instead of aborting the entire backup
                                skippedFiles.Add(entryName);
                            }

                            progress?.Report((i + 1) * 100.0 / total);
                        }
                    }

                    File.Move(tmpZipPath, zipPath, overwrite: true);
                }, cancellationToken);
            }
            catch
            {
                try { if (File.Exists(tmpZipPath)) File.Delete(tmpZipPath); } catch { }
                throw;
            }
        }
        finally
        {
            if (minecraftSaveDisabled)
            {
                try
                {
                    using var saveOnCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await TrySendLiveCommandAsync(profile, game, "save-on", minecraftSaveChannel, saveOnCts.Token);
                }
                catch
                {
                    // Never mask the original exception or backup result if save-on itself fails
                }
            }
        }

        var meta = LoadMetadata(backupDir);
        fileName = Path.GetFileName(zipPath);
        meta[fileName] = new BackupMetadataRecord
        {
            ServerId = profile.Id,
            ServerName = profile.Name,
            GameId = game.Id,
            MapName = profile.MapName,
            Trigger = normalizedTrigger,
            Note = normalizedNote
        };

        if (pruneOld)
            PruneOldBackups(profile, backupDir, meta);

        SaveMetadata(backupDir, meta);

        var fi = new FileInfo(zipPath);
        return new BackupEntry
        {
            ServerId = profile.Id,
            ServerName = profile.Name,
            GameId = game.Id,
            MapName = profile.MapName,
            HasExplicitOwnership = true,
            FileName = fi.Name,
            FullPath = fi.FullName,
            CreatedAt = fi.CreationTimeUtc,
            SizeBytes = fi.Length,
            Trigger = meta[fileName].Trigger,
            Note = meta[fileName].Note
        };
    }

    public IReadOnlyList<BackupEntry> ListBackups(ServerProfile profile, IReadOnlyList<ServerProfile>? allProfiles = null)
    {
        var backupDir = GetBackupDirectory(profile);
        if (!Directory.Exists(backupDir))
            return [];

        var meta = LoadMetadata(backupDir);
        var normalizedDir = NormalizeDir(backupDir);
        var isSharedDirectory = allProfiles is not null &&
            allProfiles.Count(p => string.Equals(NormalizeDir(GetBackupDirectory(p)), normalizedDir, StringComparison.OrdinalIgnoreCase)) > 1;

        var results = new List<BackupEntry>();
        foreach (var fi in Directory.EnumerateFiles(backupDir, "*.zip", SearchOption.TopDirectoryOnly)
            .Select(path => new FileInfo(path))
            .OrderByDescending(fi => fi.LastWriteTimeUtc))
        {
            meta.TryGetValue(fi.Name, out var rec);
            var ownerId = rec?.ServerId;
            var ownerName = rec?.ServerName;
            var mapName = rec?.MapName;
            var gameId = rec?.GameId;
            var trigger = rec?.Trigger;
            var note = rec?.Note;

            if (string.IsNullOrWhiteSpace(ownerId))
            {
                var manifest = TryReadZipManifest(fi.FullName);
                if (manifest is not null && !string.IsNullOrWhiteSpace(manifest.ServerId))
                {
                    ownerId = manifest.ServerId;
                    ownerName = manifest.ServerName;
                    mapName = string.IsNullOrWhiteSpace(mapName) ? manifest.MapName : mapName;
                    gameId = string.IsNullOrWhiteSpace(gameId) ? manifest.GameId : gameId;
                    trigger ??= manifest.Trigger;
                    note ??= manifest.Note;
                }
            }

            if (!string.IsNullOrWhiteSpace(ownerId))
            {
                // Explicit ownership: NEVER attribute a ZIP owned by a different ServerId to this profile
                if (!string.Equals(ownerId, profile.Id, StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            else
            {
                // Legacy ZIP without ServerId metadata: guard against shared folders or conflicting maps
                var filenameTarget = ExtractMapOrNameFromFileName(fi.Name);
                mapName ??= filenameTarget;

                if (!string.IsNullOrWhiteSpace(filenameTarget))
                {
                    var profileMapToken = SanitizeFileName(profile.MapName);
                    var profileNameToken = SanitizeFileName(profile.Name);
                    var matchesProfile =
                        string.Equals(filenameTarget, profileMapToken, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(filenameTarget, profileNameToken, StringComparison.OrdinalIgnoreCase);

                    if (isSharedDirectory && !matchesProfile)
                        continue;

                    if (allProfiles is not null && !matchesProfile)
                    {
                        var belongsToAnotherKnownMap = allProfiles.Any(other =>
                            !string.Equals(other.Id, profile.Id, StringComparison.OrdinalIgnoreCase) &&
                            (string.Equals(filenameTarget, SanitizeFileName(other.MapName), StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(filenameTarget, SanitizeFileName(other.Name), StringComparison.OrdinalIgnoreCase)));

                        if (belongsToAnotherKnownMap)
                            continue;
                    }
                }
            }

            results.Add(new BackupEntry
            {
                ServerId = string.IsNullOrWhiteSpace(ownerId) ? profile.Id : ownerId,
                ServerName = string.IsNullOrWhiteSpace(ownerName) ? profile.Name : ownerName,
                GameId = string.IsNullOrWhiteSpace(gameId) ? profile.GameId : gameId,
                MapName = string.IsNullOrWhiteSpace(mapName) ? (ExtractMapOrNameFromFileName(fi.Name) ?? profile.MapName) : mapName,
                HasExplicitOwnership = !string.IsNullOrWhiteSpace(ownerId),
                FileName = fi.Name,
                FullPath = fi.FullName,
                CreatedAt = fi.LastWriteTimeUtc,
                SizeBytes = fi.Length,
                Trigger = !string.IsNullOrWhiteSpace(trigger) ? trigger : ExtractTriggerFallback(fi.Name),
                Note = note ?? string.Empty
            });
        }

        return results;
    }

    public BackupRestoreCheckResult ValidateBackupForTarget(
        BackupEntry backup,
        ServerProfile targetProfile,
        IGameDefinition targetGame)
    {
        var manifest = File.Exists(backup.FullPath) ? TryReadZipManifest(backup.FullPath) : null;
        var detectedServerId = manifest is not null && !string.IsNullOrWhiteSpace(manifest.ServerId)
            ? manifest.ServerId
            : (backup.HasExplicitOwnership ? backup.ServerId : null);

        var detectedServerName = manifest is not null && !string.IsNullOrWhiteSpace(manifest.ServerName)
            ? manifest.ServerName
            : (backup.HasExplicitOwnership && !string.IsNullOrWhiteSpace(backup.ServerName) ? backup.ServerName : null);

        var detectedMap = manifest is not null && !string.IsNullOrWhiteSpace(manifest.MapName)
            ? manifest.MapName
            : (!string.IsNullOrWhiteSpace(backup.MapName) ? backup.MapName : ExtractMapOrNameFromFileName(backup.FileName));

        if (!string.IsNullOrWhiteSpace(detectedServerId) &&
            !string.Equals(detectedServerId, targetProfile.Id, StringComparison.OrdinalIgnoreCase))
        {
            return new BackupRestoreCheckResult
            {
                BackupFileName = backup.FileName,
                DetectedServerId = detectedServerId,
                DetectedServerName = detectedServerName,
                DetectedMapName = detectedMap,
                IsMismatch = true,
                MismatchReason = $"Achtung: Dieses Backup gehört zu Server \"{detectedServerName ?? detectedServerId}\" (ID {detectedServerId}, Map: {detectedMap ?? "?"}), nicht zum Zielserver \"{targetProfile.Name}\"!"
            };
        }

        if (!string.IsNullOrWhiteSpace(detectedMap) &&
            !string.IsNullOrWhiteSpace(targetProfile.MapName) &&
            !string.Equals(SanitizeFileName(detectedMap), SanitizeFileName(targetProfile.MapName), StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(SanitizeFileName(detectedMap), SanitizeFileName(targetProfile.Name), StringComparison.OrdinalIgnoreCase))
        {
            return new BackupRestoreCheckResult
            {
                BackupFileName = backup.FileName,
                DetectedServerId = detectedServerId,
                DetectedServerName = detectedServerName,
                DetectedMapName = detectedMap,
                IsMismatch = true,
                MismatchReason = $"Warnung: Backup-Map ({detectedMap}) stimmt nicht mit der Map des Zielservers ({targetProfile.MapName}) überein!"
            };
        }

        return new BackupRestoreCheckResult
        {
            BackupFileName = backup.FileName,
            DetectedServerId = detectedServerId,
            DetectedServerName = detectedServerName,
            DetectedMapName = detectedMap,
            IsMismatch = false
        };
    }

    public void UpdateBackupNote(ServerProfile profile, BackupEntry entry, string note)
    {
        var backupDir = GetBackupDirectory(profile);
        if (!Directory.Exists(backupDir))
            return;

        var meta = LoadMetadata(backupDir);
        if (!meta.TryGetValue(entry.FileName, out var rec))
        {
            rec = new BackupMetadataRecord
            {
                ServerId = profile.Id,
                ServerName = profile.Name,
                GameId = profile.GameId,
                MapName = profile.MapName,
                Trigger = entry.Trigger
            };
        }

        rec.Note = note.Trim();
        meta[entry.FileName] = rec;
        entry.Note = rec.Note;
        SaveMetadata(backupDir, meta);
    }

    public async Task RestoreBackupAsync(
        ServerProfile profile,
        IGameDefinition game,
        BackupEntry backup,
        bool isServerRunning,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (isServerRunning)
            throw new InvalidOperationException("Bitte stoppe den Server, bevor ein Backup wiederhergestellt wird.");

        if (!File.Exists(backup.FullPath))
            throw new FileNotFoundException("Backup-Datei wurde nicht gefunden.", backup.FullPath);

        var saveDirs = game.GetSaveDirectories(profile);
        var primarySaveDir = saveDirs.FirstOrDefault()
            ?? throw new InvalidOperationException("Kein Ziel-Savegame-Verzeichnis definiert.");

        var hasSaveContent = Directory.Exists(primarySaveDir) && Directory.EnumerateFileSystemEntries(primarySaveDir).Any();
        var hasConfigContent = game.ConfigFiles.Any(c => File.Exists(Path.Combine(profile.InstallDirectory, c.RelativePath)));

        // Always take a safety snapshot before overwriting (never prune the archive being restored).
        if (hasSaveContent || hasConfigContent)
        {
            await CreateBackupInternalAsync(
                profile,
                game,
                trigger: "Vor Restore",
                note: $"Automatische Sicherung vor Restore von {backup.FileName}",
                isServerRunning: false,
                pruneOld: false,
                progress: null,
                cancellationToken: cancellationToken);
        }

        await Task.Run(() =>
        {
            using var archive = ZipFile.OpenRead(backup.FullPath);
            var entries = archive.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name) && !string.Equals(e.FullName, ZipManifestEntryName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var hasCategorizedLayout = entries.Any(e =>
                e.FullName.StartsWith("saves/", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.StartsWith("configs/", StringComparison.OrdinalIgnoreCase));

            var total = Math.Max(1, entries.Count);
            var saveRootFull = Path.GetFullPath(primarySaveDir);
            var installRootFull = Path.GetFullPath(profile.InstallDirectory);

            var saveDirLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (saveDirs.Count > 1)
            {
                foreach (var dir in saveDirs)
                {
                    var name = new DirectoryInfo(dir).Name;
                    if (!string.IsNullOrWhiteSpace(name))
                        saveDirLookup.TryAdd(name, Path.GetFullPath(dir));
                }
            }

            if (!hasCategorizedLayout || entries.Any(e => e.FullName.StartsWith("saves/", StringComparison.OrdinalIgnoreCase)))
            {
                if (saveDirLookup.Count > 1)
                {
                    var matchedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in entries)
                    {
                        if (!entry.FullName.StartsWith("saves/", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var rel = entry.FullName["saves/".Length..];
                        var slashIdx = rel.IndexOf('/');
                        if (slashIdx > 0 && saveDirLookup.TryGetValue(rel[..slashIdx], out var targetRoot))
                            matchedRoots.Add(targetRoot);
                    }

                    if (matchedRoots.Count > 0)
                    {
                        foreach (var root in matchedRoots)
                        {
                            if (Directory.Exists(root))
                                Directory.Delete(root, recursive: true);
                            Directory.CreateDirectory(root);
                        }
                    }
                    else
                    {
                        if (Directory.Exists(primarySaveDir))
                            Directory.Delete(primarySaveDir, recursive: true);
                        Directory.CreateDirectory(primarySaveDir);
                    }
                }
                else
                {
                    if (Directory.Exists(primarySaveDir))
                        Directory.Delete(primarySaveDir, recursive: true);
                    Directory.CreateDirectory(primarySaveDir);
                }
            }

            for (var i = 0; i < entries.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entries[i];

                string destPath;
                if (hasCategorizedLayout)
                {
                    if (entry.FullName.StartsWith("saves/", StringComparison.OrdinalIgnoreCase))
                    {
                        var rel = entry.FullName["saves/".Length..];
                        var targetRoot = saveRootFull;
                        if (saveDirLookup.Count > 1)
                        {
                            var slashIdx = rel.IndexOf('/');
                            if (slashIdx > 0 && saveDirLookup.TryGetValue(rel[..slashIdx], out var matchedRoot))
                            {
                                targetRoot = matchedRoot;
                                rel = rel[(slashIdx + 1)..];
                            }
                        }

                        destPath = Path.GetFullPath(Path.Combine(targetRoot, rel));
                        if (!destPath.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"Unsicherer ZIP-Pfad: {entry.FullName}");
                    }
                    else if (entry.FullName.StartsWith("configs/", StringComparison.OrdinalIgnoreCase))
                    {
                        var rel = entry.FullName["configs/".Length..];
                        destPath = Path.GetFullPath(Path.Combine(profile.InstallDirectory, rel));
                        if (!destPath.StartsWith(installRootFull, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"Unsicherer ZIP-Pfad: {entry.FullName}");
                    }
                    else
                    {
                        continue;
                    }
                }
                else
                {
                    destPath = Path.GetFullPath(Path.Combine(primarySaveDir, entry.FullName));
                    if (!destPath.StartsWith(saveRootFull, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Unsicherer ZIP-Pfad: {entry.FullName}");
                }

                var destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrWhiteSpace(destDir))
                    Directory.CreateDirectory(destDir);

                entry.ExtractToFile(destPath, overwrite: true);
                progress?.Report((i + 1) * 100.0 / total);
            }
        }, cancellationToken);
    }

    public void DeleteBackup(ServerProfile profile, BackupEntry backup)
    {
        if (File.Exists(backup.FullPath))
            File.Delete(backup.FullPath);

        var backupDir = GetBackupDirectory(profile);
        if (!Directory.Exists(backupDir))
            return;

        var meta = LoadMetadata(backupDir);
        if (meta.Remove(backup.FileName))
            SaveMetadata(backupDir, meta);
    }

    public void DeleteBackup(BackupEntry backup)
    {
        if (File.Exists(backup.FullPath))
            File.Delete(backup.FullPath);
    }

    private static string BuildUniqueBackupPath(string backupDir, ServerProfile profile, IGameDefinition game)
    {
        var gameTag = SanitizeFileName(game.ShortName);
        var mapOrName = SanitizeFileName(string.IsNullOrWhiteSpace(profile.MapName) ? profile.Name : profile.MapName);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm");
        var baseName = $"{gameTag}_{mapOrName}_{stamp}";
        var candidate = Path.Combine(backupDir, baseName + ".zip");

        if (!File.Exists(candidate))
            return candidate;

        var secStamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        candidate = Path.Combine(backupDir, $"{gameTag}_{mapOrName}_{secStamp}.zip");
        var counter = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(backupDir, $"{gameTag}_{mapOrName}_{secStamp}_{counter}.zip");
            counter++;
        }

        return candidate;
    }

    private static void PruneOldBackups(
        ServerProfile profile,
        string backupDir,
        Dictionary<string, BackupMetadataRecord> meta)
    {
        var ownedFiles = Directory.EnumerateFiles(backupDir, "*.zip", SearchOption.TopDirectoryOnly)
            .Select(p => new FileInfo(p))
            .Where(fi =>
            {
                if (meta.TryGetValue(fi.Name, out var rec) && !string.IsNullOrWhiteSpace(rec.ServerId))
                    return string.Equals(rec.ServerId, profile.Id, StringComparison.OrdinalIgnoreCase);

                var manifest = TryReadZipManifest(fi.FullName);
                if (manifest is not null && !string.IsNullOrWhiteSpace(manifest.ServerId))
                    return string.Equals(manifest.ServerId, profile.Id, StringComparison.OrdinalIgnoreCase);

                return true;
            })
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();

        var toDelete = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (profile.BackupSchedule.MaxAgeDays > 0)
        {
            var cutoffUtc = DateTime.UtcNow.AddDays(-profile.BackupSchedule.MaxAgeDays);
            foreach (var f in ownedFiles.Where(f => f.LastWriteTimeUtc < cutoffUtc))
                toDelete.Add(f.FullName);
        }

        var remaining = ownedFiles.Where(f => !toDelete.Contains(f.FullName)).ToList();
        if (profile.BackupSchedule.MaxBackups > 0 && remaining.Count > profile.BackupSchedule.MaxBackups)
        {
            foreach (var f in remaining.Skip(profile.BackupSchedule.MaxBackups))
                toDelete.Add(f.FullName);
        }

        foreach (var path in toDelete)
        {
            try
            {
                File.Delete(path);
                meta.Remove(Path.GetFileName(path));
            }
            catch
            {
                // Ignore locked file
            }
        }

        // Remove orphaned metadata entries only for files no longer on disk
        var existingNames = Directory.EnumerateFiles(backupDir, "*.zip").Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in meta.Keys.Where(k => !existingNames.Contains(k)).ToList())
            meta.Remove(key);
    }

    private static ZipBackupManifest? TryReadZipManifest(string zipPath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var entry = archive.GetEntry(ZipManifestEntryName);
            if (entry is null)
                return null;

            using var stream = entry.Open();
            return JsonSerializer.Deserialize<ZipBackupManifest>(stream, MetaJsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static string? ExtractMapOrNameFromFileName(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var match = BackupFileNameMapRegex().Match(stem);
        return match.Success ? match.Groups["target"].Value : null;
    }

    [GeneratedRegex(@"^[A-Za-z0-9]+_(?<target>.+?)_\d{4}-\d{2}-\d{2}")]
    private static partial Regex BackupFileNameMapRegex();

    private static Dictionary<string, BackupMetadataRecord> LoadMetadata(string backupDir)
    {
        var metaPath = Path.Combine(backupDir, MetadataFileName);
        if (!File.Exists(metaPath))
            return new Dictionary<string, BackupMetadataRecord>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var json = File.ReadAllText(metaPath);
            var dict = JsonSerializer.Deserialize<Dictionary<string, BackupMetadataRecord>>(json, MetaJsonOptions);
            return dict is not null
                ? new Dictionary<string, BackupMetadataRecord>(dict, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, BackupMetadataRecord>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, BackupMetadataRecord>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveMetadata(string backupDir, Dictionary<string, BackupMetadataRecord> meta)
    {
        try
        {
            var metaPath = Path.Combine(backupDir, MetadataFileName);
            var tmp = metaPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(meta, MetaJsonOptions));
            File.Move(tmp, metaPath, overwrite: true);
        }
        catch
        {
            // Non-fatal metadata write
        }
    }

    private static string ExtractTriggerFallback(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var idx = stem.LastIndexOf('_');
        if (idx > 0 && idx < stem.Length - 1)
        {
            var tail = stem[(idx + 1)..];
            if (tail is "Auto" or "Manuell" or "Manual" or "PreRestore" or "PreUpdate")
                return tail;
        }
        return "Manuell";
    }

    private static string NormalizeDir(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return path.Trim();
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray()).Trim('_');
        return string.IsNullOrWhiteSpace(cleaned) ? "Server" : cleaned;
    }

    public static void EnsureSufficientDiskSpace(
        string targetDirectory,
        long estimatedSourceBytes,
        Func<string, long?>? getAvailableFreeBytes = null)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory))
            return;

        long? freeBytes = null;
        if (getAvailableFreeBytes is not null)
        {
            freeBytes = getAvailableFreeBytes(targetDirectory);
        }
        else
        {
            try
            {
                var full = Path.GetFullPath(targetDirectory);
                var root = Path.GetPathRoot(full);
                if (!string.IsNullOrWhiteSpace(root) && !root.StartsWith(@"\\", StringComparison.Ordinal))
                    freeBytes = new DriveInfo(root).AvailableFreeSpace;
            }
            catch
            {
                // Ignore DriveInfo failures on UNC/virtual paths
            }
        }

        if (!freeBytes.HasValue)
            return;

        var requiredBytes = Math.Max(16L * 1024 * 1024, (long)(estimatedSourceBytes * 1.15) + (16L * 1024 * 1024));
        if (freeBytes.Value < requiredBytes)
        {
            var reqMb = requiredBytes / (1024.0 * 1024.0);
            var freeMb = freeBytes.Value / (1024.0 * 1024.0);
            throw new IOException($"Nicht genügend freier Speicherplatz im Backup-Ziel '{targetDirectory}' (benötigt ca. {reqMb:F0} MB, verfügbar: {freeMb:F0} MB).");
        }
    }

    private async Task<SaveCommandChannel> TrySendLiveCommandAsync(
        ServerProfile profile,
        IGameDefinition game,
        string command,
        SaveCommandChannel preferredChannel,
        CancellationToken cancellationToken)
    {
        var rconConfigured = _remoteAdmin is not null && _remoteAdmin.IsConfigured(profile, game);

        async Task<bool> TryRconAsync()
        {
            if (!rconConfigured)
                return false;

            try
            {
                await _remoteAdmin!.ExecuteCommandAsync(profile, game, command, cancellationToken);
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return false;
            }
        }

        async Task<bool> TryStdInAsync()
        {
            if (_trySendConsoleCommand is null)
                return false;

            try
            {
                return await _trySendConsoleCommand(profile.Id, command, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return false;
            }
        }

        if (preferredChannel == SaveCommandChannel.ConsoleStdIn)
        {
            if (await TryStdInAsync())
                return SaveCommandChannel.ConsoleStdIn;
            if (await TryRconAsync())
                return SaveCommandChannel.RemoteAdmin;
            return SaveCommandChannel.None;
        }

        if (await TryRconAsync())
            return SaveCommandChannel.RemoteAdmin;
        if (await TryStdInAsync())
            return SaveCommandChannel.ConsoleStdIn;
        return SaveCommandChannel.None;
    }

    private static bool IsLockFile(string filePath)
    {
        var fileName = Path.GetFileName(filePath);
        return string.Equals(fileName, "session.lock", StringComparison.OrdinalIgnoreCase)
               || fileName.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)
               || fileName.EndsWith(".lck", StringComparison.OrdinalIgnoreCase);
    }

    private static void CleanupStaleTemporaryBackups(string backupDir)
    {
        try
        {
            if (!Directory.Exists(backupDir))
                return;

            foreach (var tmpFile in Directory.EnumerateFiles(backupDir, "*.zip.tmp", SearchOption.TopDirectoryOnly))
            {
                try { File.Delete(tmpFile); } catch { }
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}

using System.IO.Compression;
using OttenHost.Core.Config;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Services.Config;

namespace OttenHost.Services.Java;

public enum ServerPropertiesMigrationMode
{
    Skip,
    FullCopy,
    MergeImportantKeys
}

public sealed class MinecraftMigrationOptions
{
    public bool CopyWorld { get; set; } = true;
    public ServerPropertiesMigrationMode PropertiesMode { get; set; } = ServerPropertiesMigrationMode.MergeImportantKeys;
    public bool CopyWhitelist { get; set; } = true;
    public bool CopyOps { get; set; } = true;
    public bool CopyBannedLists { get; set; } = true;
    public bool CopyEula { get; set; } = true;
    public bool CreatePreMigrationBackup { get; set; } = true;
    public bool PreserveTargetServerName { get; set; } = true;
}

public sealed record MinecraftMigrationPreview(
    string SourceWorldName,
    string SourceWorldPath,
    bool SourceWorldExists,
    long SourceWorldBytes,
    int SourceWorldFileCount,
    List<string> ItemsToCopy,
    List<string> Warnings);

public sealed record MinecraftMigrationResult(
    bool Success,
    string? PreMigrationBackupPath,
    int CopiedFilesCount,
    List<string> MigratedItems,
    List<string> SyncedProfileFields);

/// <summary>
/// Safely migrates Minecraft world saves, server.properties (merge or full), whitelist/ops/ban lists,
/// and eula.txt from an existing server directory to a target profile without altering the source.
/// </summary>
public sealed class MinecraftMigrationService
{
    public static readonly HashSet<string> ImportantServerPropertiesKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "motd",
        "max-players",
        "difficulty",
        "gamemode",
        "pvp",
        "allow-flight",
        "hardcore",
        "online-mode",
        "white-list",
        "enforce-whitelist",
        "enable-rcon",
        "rcon.port",
        "rcon.password",
        "server-port",
        "enable-query",
        "query.port",
        "view-distance",
        "simulation-distance",
        "spawn-protection"
    };

    private readonly ConfigFileService _configService;
    private readonly ProfileConfigSyncService _syncService;

    public MinecraftMigrationService(ConfigFileService configService, ProfileConfigSyncService syncService)
    {
        _configService = configService;
        _syncService = syncService;
    }

    public static string DetectSourceWorldName(string sourceDirectory)
    {
        var propsPath = Path.Combine(sourceDirectory, "server.properties");
        if (File.Exists(propsPath))
        {
            try
            {
                var parsed = new JavaPropertiesConfigAdapter().Parse(File.ReadAllText(propsPath));
                if (parsed.TryGetValue("level-name", out var levelName) && !string.IsNullOrWhiteSpace(levelName))
                    return levelName.Trim();
            }
            catch
            {
                // Fall back to default world folder below
            }
        }

        return "world";
    }

    public MinecraftMigrationPreview BuildPreview(string sourceDirectory, MinecraftMigrationOptions options)
    {
        var items = new List<string>();
        var warnings = new List<string>();

        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
        {
            warnings.Add("Quellordner wurde nicht gefunden.");
            return new MinecraftMigrationPreview("world", string.Empty, false, 0, 0, items, warnings);
        }

        var worldName = DetectSourceWorldName(sourceDirectory);
        var worldPath = Path.Combine(sourceDirectory, worldName);
        var worldExists = Directory.Exists(worldPath);
        long worldBytes = 0;
        int worldFiles = 0;

        if (worldExists)
        {
            foreach (var file in Directory.EnumerateFiles(worldPath, "*", SearchOption.AllDirectories))
            {
                worldFiles++;
                try { worldBytes += new FileInfo(file).Length; } catch { }
            }
        }

        if (options.CopyWorld)
        {
            if (worldExists)
                items.Add($"Welt-Ordner \"{worldName}\" ({worldFiles} Dateien, {worldBytes / (1024.0 * 1024.0):F1} MB)");
            else
                warnings.Add($"Welt-Ordner \"{worldName}\" existiert im Quellordner nicht.");
        }

        var srcProps = Path.Combine(sourceDirectory, "server.properties");
        if (options.PropertiesMode != ServerPropertiesMigrationMode.Skip)
        {
            if (File.Exists(srcProps))
            {
                items.Add(options.PropertiesMode == ServerPropertiesMigrationMode.MergeImportantKeys
                    ? "server.properties (wichtige Einstellungen wie MOTD, Ports, RCON, Schwierigkeit mergen)"
                    : "server.properties (komplett übernehmen)");
            }
            else
            {
                warnings.Add("server.properties im Quellordner nicht vorhanden.");
            }
        }

        if (options.CopyWhitelist && File.Exists(Path.Combine(sourceDirectory, "whitelist.json")))
            items.Add("whitelist.json");
        if (options.CopyOps && File.Exists(Path.Combine(sourceDirectory, "ops.json")))
            items.Add("ops.json");
        if (options.CopyBannedLists)
        {
            if (File.Exists(Path.Combine(sourceDirectory, "banned-players.json")))
                items.Add("banned-players.json");
            if (File.Exists(Path.Combine(sourceDirectory, "banned-ips.json")))
                items.Add("banned-ips.json");
        }
        if (options.CopyEula && File.Exists(Path.Combine(sourceDirectory, "eula.txt")))
            items.Add("eula.txt");

        return new MinecraftMigrationPreview(worldName, worldPath, worldExists, worldBytes, worldFiles, items, warnings);
    }

    public async Task<MinecraftMigrationResult> MigrateAsync(
        string sourceDirectory,
        ServerProfile targetProfile,
        IGameDefinition minecraftGame,
        MinecraftMigrationOptions options,
        string? preMigrationBackupDir = null,
        IProgress<(int Done, int Total, string CurrentItem)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
            throw new DirectoryNotFoundException($"Quellordner nicht gefunden: {sourceDirectory}");

        if (string.IsNullOrWhiteSpace(targetProfile.InstallDirectory))
            throw new InvalidOperationException("Zielserver besitzt keinen gültigen Installationsordner.");

        var srcFull = Path.GetFullPath(sourceDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dstFull = Path.GetFullPath(targetProfile.InstallDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Quell- und Zielordner dürfen nicht identisch sein.");

        return await Task.Run(() =>
        {
            Directory.CreateDirectory(dstFull);

            var originalTargetName = targetProfile.Name?.Trim();
            var dstPropsPath = Path.Combine(dstFull, "server.properties");
            string? existingTargetMotd = null;
            if (File.Exists(dstPropsPath))
            {
                try
                {
                    var existingTargetProps = new JavaPropertiesConfigAdapter().Parse(File.ReadAllText(dstPropsPath));
                    if (existingTargetProps.TryGetValue("motd", out var motdVal) && !string.IsNullOrWhiteSpace(motdVal))
                        existingTargetMotd = motdVal.Trim();
                }
                catch
                {
                    // Ignore unreadable existing server.properties
                }
            }

            var preview = BuildPreview(srcFull, options);
            var migratedItems = new List<string>();
            var copiedCount = 0;

            string? backupPath = null;
            if (options.CreatePreMigrationBackup)
            {
                backupPath = CreatePreMigrationBackup(dstFull, preview.SourceWorldName, options, preMigrationBackupDir);
            }

            // Determine total work units for accurate progress reporting
            var worldFiles = options.CopyWorld && preview.SourceWorldExists
                ? Directory.EnumerateFiles(preview.SourceWorldPath, "*", SearchOption.AllDirectories).ToList()
                : [];
            var singleFileNames = new List<string>();
            if (options.CopyWhitelist && File.Exists(Path.Combine(srcFull, "whitelist.json")))
                singleFileNames.Add("whitelist.json");
            if (options.CopyOps && File.Exists(Path.Combine(srcFull, "ops.json")))
                singleFileNames.Add("ops.json");
            if (options.CopyBannedLists)
            {
                if (File.Exists(Path.Combine(srcFull, "banned-players.json")))
                    singleFileNames.Add("banned-players.json");
                if (File.Exists(Path.Combine(srcFull, "banned-ips.json")))
                    singleFileNames.Add("banned-ips.json");
            }
            if (options.CopyEula && File.Exists(Path.Combine(srcFull, "eula.txt")))
                singleFileNames.Add("eula.txt");

            var totalSteps = worldFiles.Count + singleFileNames.Count + (options.PropertiesMode != ServerPropertiesMigrationMode.Skip ? 1 : 0);
            var doneSteps = 0;

            // 1) World folder (clean destination world after PreMigration backup to avoid mixed region chunks)
            if (options.CopyWorld && preview.SourceWorldExists)
            {
                var targetWorldDir = Path.Combine(dstFull, preview.SourceWorldName);
                if (Directory.Exists(targetWorldDir))
                    Directory.Delete(targetWorldDir, recursive: true);

                Directory.CreateDirectory(targetWorldDir);
                foreach (var srcFile in worldFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(preview.SourceWorldPath, srcFile);
                    var dstFile = Path.Combine(targetWorldDir, rel);
                    var parent = Path.GetDirectoryName(dstFile);
                    if (!string.IsNullOrWhiteSpace(parent))
                        Directory.CreateDirectory(parent);

                    File.Copy(srcFile, dstFile, overwrite: true);
                    copiedCount++;
                    doneSteps++;
                    if (doneSteps % 10 == 0 || doneSteps == totalSteps)
                        progress?.Report((doneSteps, Math.Max(1, totalSteps), Path.Combine(preview.SourceWorldName, rel)));
                }

                targetProfile.MapName = preview.SourceWorldName;
                migratedItems.Add($"Welt \"{preview.SourceWorldName}\" ({worldFiles.Count} Dateien)");
            }

            // 2) Single files (whitelist, ops, banned lists, eula)
            foreach (var fileName in singleFileNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var srcFile = Path.Combine(srcFull, fileName);
                var dstFile = Path.Combine(dstFull, fileName);
                File.Copy(srcFile, dstFile, overwrite: true);
                copiedCount++;
                doneSteps++;
                migratedItems.Add(fileName);
                progress?.Report((doneSteps, Math.Max(1, totalSteps), fileName));

                if (string.Equals(fileName, "eula.txt", StringComparison.OrdinalIgnoreCase) &&
                    File.ReadAllText(dstFile).Contains("eula=true", StringComparison.OrdinalIgnoreCase))
                {
                    targetProfile.EulaAccepted = true;
                }
            }

            // 3) server.properties (Skip / FullCopy / MergeImportantKeys)
            var srcPropsPath = Path.Combine(srcFull, "server.properties");
            if (options.PropertiesMode != ServerPropertiesMigrationMode.Skip && File.Exists(srcPropsPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var adapter = new JavaPropertiesConfigAdapter();
                var srcRaw = File.ReadAllText(srcPropsPath);
                if (options.PropertiesMode == ServerPropertiesMigrationMode.FullCopy)
                {
                    var contentToSave = srcRaw;
                    if (options.PreserveTargetServerName)
                    {
                        var desiredMotd = !string.IsNullOrWhiteSpace(existingTargetMotd)
                            ? existingTargetMotd
                            : originalTargetName;
                        if (!string.IsNullOrWhiteSpace(desiredMotd))
                        {
                            contentToSave = adapter.ApplyChanges(srcRaw, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["motd"] = desiredMotd
                            });
                        }
                    }

                    _configService.SaveWithBackup(dstPropsPath, contentToSave, ConfigFormat.JavaProperties);
                    migratedItems.Add("server.properties (vollständig)");
                }
                else
                {
                    var srcParsed = adapter.Parse(srcRaw);
                    var dstExistingRaw = File.Exists(dstPropsPath) ? File.ReadAllText(dstPropsPath) : string.Empty;

                    var keysToMerge = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var key in ImportantServerPropertiesKeys)
                    {
                        if (options.PreserveTargetServerName && string.Equals(key, "motd", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (srcParsed.TryGetValue(key, out var val))
                            keysToMerge[key] = val;
                    }

                    if (options.PreserveTargetServerName &&
                        string.IsNullOrWhiteSpace(existingTargetMotd) &&
                        !string.IsNullOrWhiteSpace(originalTargetName))
                    {
                        keysToMerge["motd"] = originalTargetName;
                    }

                    if (options.CopyWorld)
                        keysToMerge["level-name"] = preview.SourceWorldName;

                    var mergedRaw = adapter.ApplyChanges(dstExistingRaw, keysToMerge);
                    _configService.SaveWithBackup(dstPropsPath, mergedRaw, ConfigFormat.JavaProperties);
                    migratedItems.Add($"server.properties ({keysToMerge.Count} Keys gemerged)");
                }

                copiedCount++;
                doneSteps++;
                progress?.Report((doneSteps, Math.Max(1, totalSteps), "server.properties"));
            }

            // 4) Sync ServerProfile from target server.properties
            var syncedFields = new List<string>();
            if (File.Exists(dstPropsPath))
            {
                var targetPropsParsed = new JavaPropertiesConfigAdapter().Parse(File.ReadAllText(dstPropsPath));
                syncedFields = _syncService.SyncConfigToProfile(targetProfile, minecraftGame, "server.properties", targetPropsParsed);
            }

            if (options.PreserveTargetServerName && !string.IsNullOrWhiteSpace(originalTargetName))
            {
                targetProfile.Name = originalTargetName;
                syncedFields.RemoveAll(f => string.Equals(f, nameof(ProfileMirroredField.Name), StringComparison.OrdinalIgnoreCase));
            }

            return new MinecraftMigrationResult(
                Success: true,
                PreMigrationBackupPath: backupPath,
                CopiedFilesCount: copiedCount,
                MigratedItems: migratedItems,
                SyncedProfileFields: syncedFields);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static string? CreatePreMigrationBackup(
        string targetDir,
        string sourceWorldName,
        MinecraftMigrationOptions options,
        string? backupRootDir)
    {
        var filesToBackup = new List<(string FullPath, string EntryName)>();

        if (options.CopyWorld)
        {
            var candidateWorlds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sourceWorldName, "world" };
            var targetProps = Path.Combine(targetDir, "server.properties");
            if (File.Exists(targetProps))
                candidateWorlds.Add(DetectSourceWorldName(targetDir));

            foreach (var w in candidateWorlds)
            {
                var wPath = Path.Combine(targetDir, w);
                if (!Directory.Exists(wPath))
                    continue;

                foreach (var f in Directory.EnumerateFiles(wPath, "*", SearchOption.AllDirectories))
                    filesToBackup.Add((f, Path.Combine(w, Path.GetRelativePath(wPath, f))));
            }
        }

        foreach (var fileName in new[] { "server.properties", "whitelist.json", "ops.json", "banned-players.json", "banned-ips.json", "eula.txt" })
        {
            var p = Path.Combine(targetDir, fileName);
            if (File.Exists(p))
                filesToBackup.Add((p, fileName));
        }

        if (filesToBackup.Count == 0)
            return null;

        var resolvedBackupDir = string.IsNullOrWhiteSpace(backupRootDir)
            ? Path.Combine(targetDir, "_PreMigrationBackups")
            : backupRootDir;
        Directory.CreateDirectory(resolvedBackupDir);

        var zipPath = Path.Combine(resolvedBackupDir, $"PreMigration_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.zip");
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var (fullPath, entryName) in filesToBackup)
        {
            archive.CreateEntryFromFile(fullPath, entryName.Replace('\\', '/'), CompressionLevel.Optimal);
        }

        return zipPath;
    }
}

using System.Text.Json;
using OttenHost.Core;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Services.Config;
using OttenHost.Services.Validation;

namespace OttenHost.Services.Import;

public sealed class ServerDuplicateOptions
{
    public string NewName { get; set; } = string.Empty;
    public string? NewMapName { get; set; }
    public bool IncludeSavegames { get; set; } = false;
    public string? TargetInstallDirectory { get; set; }
}

/// <summary>
/// Clones a server profile (settings, mods, automation schedules, configs) with conflict-free ports,
/// an isolated backup directory, and opt-in savegame copying.
/// </summary>
public sealed class ServerDuplicateService
{
    private static readonly JsonSerializerOptions CloneJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly AppPaths _paths;
    private readonly PortConflictService _portConflicts;
    private readonly ProfileConfigSyncService _syncService;
    private readonly Func<AppSettings>? _getSettings;

    public ServerDuplicateService(
        AppPaths paths,
        PortConflictService portConflicts,
        ProfileConfigSyncService syncService,
        Func<AppSettings>? getSettings = null)
    {
        _paths = paths;
        _portConflicts = portConflicts;
        _syncService = syncService;
        _getSettings = getSettings;
    }

    public async Task<ServerProfile> DuplicateServerAsync(
        ServerProfile source,
        IGameDefinition game,
        IReadOnlyList<ServerProfile> existingProfiles,
        Func<string, IGameDefinition?> resolveGame,
        ServerDuplicateOptions options,
        bool checkSystemLocalPorts = true,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(options);

        var newName = string.IsNullOrWhiteSpace(options.NewName)
            ? $"{source.Name} (Kopie)"
            : options.NewName.Trim();

        var json = JsonSerializer.Serialize(source, CloneJsonOptions);
        var clone = JsonSerializer.Deserialize<ServerProfile>(json, CloneJsonOptions)
            ?? throw new InvalidOperationException("Serverprofil konnte nicht geklont werden.");

        clone.Id = Guid.NewGuid().ToString("N");
        clone.Name = newName;
        if (!string.IsNullOrWhiteSpace(options.NewMapName))
            clone.MapName = options.NewMapName.Trim();
        clone.CreatedAt = DateTimeOffset.UtcNow;
        clone.CustomBackupDirectory = string.Empty; // Guarantees dedicated isolated backup directory
        clone.ImportedFromAsam = false;
        clone.ImportSource = "Duplikat";

        var serversRoot = _getSettings?.Invoke().DefaultServersDirectory;
        if (string.IsNullOrWhiteSpace(serversRoot))
            serversRoot = _paths.DefaultServersDir;

        var targetDir = !string.IsNullOrWhiteSpace(options.TargetInstallDirectory)
            ? options.TargetInstallDirectory.Trim()
            : BuildUniqueServerDirectory(serversRoot, newName, clone.Id);

        clone.InstallDirectory = targetDir;
        Directory.CreateDirectory(targetDir);

        // Suggest conflict-free ports across all existing profiles + local system ports
        var suggested = _portConflicts.SuggestFreePorts(
            clone,
            existingProfiles,
            game,
            checkSystemLocalPorts: checkSystemLocalPorts,
            resolveGame: resolveGame);

        clone.GamePort = suggested.GamePort;
        clone.QueryPort = suggested.QueryPort;
        clone.RconPort = suggested.RconPort;
        clone.WebAdminPort = suggested.WebAdminPort;
        clone.RestApiPort = suggested.RestApiPort;
        if (suggested.ReliablePort > 0)
            clone.ReliablePort = suggested.ReliablePort;

        progress?.Report((10, "Kopiere Konfigurationsdateien..."));

        // Copy config files from source install directory
        foreach (var cfg in game.ConfigFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(source.InstallDirectory))
                continue;

            var srcCfg = Path.Combine(source.InstallDirectory, cfg.RelativePath);
            if (!File.Exists(srcCfg))
                continue;

            var dstCfg = Path.Combine(clone.InstallDirectory, cfg.RelativePath);
            var dstParent = Path.GetDirectoryName(dstCfg);
            if (!string.IsNullOrWhiteSpace(dstParent))
                Directory.CreateDirectory(dstParent);

            File.Copy(srcCfg, dstCfg, overwrite: true);
        }

        if (game.SupportsJavaRuntime && !string.IsNullOrWhiteSpace(source.InstallDirectory))
        {
            foreach (var extraFile in new[] { "user_jvm_args.txt", "eula.txt" })
            {
                var srcExtra = Path.Combine(source.InstallDirectory, extraFile);
                if (File.Exists(srcExtra))
                    File.Copy(srcExtra, Path.Combine(clone.InstallDirectory, extraFile), overwrite: true);
            }
        }

        // Copy savegames ONLY when explicitly requested
        if (options.IncludeSavegames && !string.IsNullOrWhiteSpace(source.InstallDirectory))
        {
            var sourceSaves = game.GetSaveDirectories(source).Where(Directory.Exists).ToList();
            var targetSaves = game.GetSaveDirectories(clone);

            var allSavePairs = new List<(string SourceFile, string DestFile)>();
            for (int i = 0; i < sourceSaves.Count; i++)
            {
                var srcSaveDir = sourceSaves[i];
                var dstSaveDir = i < targetSaves.Count
                    ? targetSaves[i]
                    : Path.Combine(clone.InstallDirectory, Path.GetRelativePath(source.InstallDirectory, srcSaveDir));

                foreach (var srcFile in Directory.EnumerateFiles(srcSaveDir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(srcSaveDir, srcFile);
                    allSavePairs.Add((srcFile, Path.Combine(dstSaveDir, rel)));
                }
            }

            if (allSavePairs.Count > 0)
            {
                await Task.Run(() =>
                {
                    for (int i = 0; i < allSavePairs.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var (srcFile, dstFile) = allSavePairs[i];
                        var parent = Path.GetDirectoryName(dstFile);
                        if (!string.IsNullOrWhiteSpace(parent))
                            Directory.CreateDirectory(parent);

                        using var srcStream = new FileStream(srcFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var dstStream = new FileStream(dstFile, FileMode.Create, FileAccess.Write, FileShare.None);
                        srcStream.CopyTo(dstStream);

                        if (i % 15 == 0 || i == allSavePairs.Count - 1)
                        {
                            var pct = 20 + (i + 1) * 70.0 / allSavePairs.Count;
                            progress?.Report((pct, $"Kopiere Savegames ({i + 1}/{allSavePairs.Count})..."));
                        }
                    }
                }, cancellationToken).ConfigureAwait(false);
            }
        }

        progress?.Report((95, "Synchronisiere Profil & Ports in Config-Dateien..."));
        _syncService.SyncProfileToConfigs(clone, game, createIfMissing: false);
        progress?.Report((100, "Duplizieren abgeschlossen."));

        return clone;
    }

    private static string BuildUniqueServerDirectory(string rootDir, string name, string id)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray()).Trim('_');
        if (string.IsNullOrWhiteSpace(cleaned))
            cleaned = "Server";

        var shortId = id.Length >= 6 ? id[..6] : id;
        var candidate = Path.Combine(rootDir, $"{cleaned}_{shortId}");
        if (!Directory.Exists(candidate))
            return candidate;

        return Path.Combine(rootDir, $"{cleaned}_{Guid.NewGuid().ToString("N")[..6]}");
    }
}

using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using OttenHost.Core.Config;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.Services.Import;

/// <summary>
/// Universal non-destructive inspector and importer for ASAM, Steam-Client (steamapps\common),
/// and arbitrary dedicated server installations across ASA, Palworld, and 7 Days to Die.
/// </summary>
public sealed partial class ServerImportService
{
    private static readonly string[] KnownAsaMaps =
    [
        "TheIsland_WP", "ScorchedEarth_WP", "TheCenter_WP",
        "Aberration_WP", "Extinction_WP", "Astraeos_WP",
        "Ragnarok_WP", "Valguero_WP", "LostColony_WP",
        "Genesis_WP", "Dragontopia_WP", "BobsMissions_WP"
    ];

    public Task<List<ServerImportCandidate>> InspectFolderAsync(string selectedPath, CancellationToken cancellationToken = default)
        => Task.Run(() => InspectFolder(selectedPath, cancellationToken), cancellationToken);

    public Task<List<ServerImportCandidate>> DiscoverSteamServersAsync(
        IEnumerable<string>? extraSteamRoots = null,
        CancellationToken cancellationToken = default)
        => Task.Run(() => DiscoverSteamServers(extraSteamRoots, cancellationToken), cancellationToken);

    public static List<string> ParseSteamLibraryFoldersVdf(string vdfContent)
    {
        var results = new List<string>();
        if (string.IsNullOrWhiteSpace(vdfContent))
            return results;

        foreach (Match match in VdfPathRegex().Matches(vdfContent))
        {
            var raw = match.Groups[1].Value.Replace(@"\\", @"\", StringComparison.Ordinal).Trim();
            if (!string.IsNullOrWhiteSpace(raw) && !results.Contains(raw, StringComparer.OrdinalIgnoreCase))
                results.Add(raw);
        }

        return results;
    }

    private static List<ServerImportCandidate> DiscoverSteamServers(IEnumerable<string>? extraSteamRoots, CancellationToken ct)
    {
        var steamRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (extraSteamRoots is not null)
        {
            foreach (var r in extraSteamRoots)
            {
                if (!string.IsNullOrWhiteSpace(r) && Directory.Exists(r))
                    steamRoots.Add(Path.GetFullPath(r));
            }
        }

        var defaultCandidates = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam")
        };

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable))
        {
            var root = drive.RootDirectory.FullName;
            defaultCandidates.Add(Path.Combine(root, "Steam"));
            defaultCandidates.Add(Path.Combine(root, "SteamLibrary"));
            defaultCandidates.Add(Path.Combine(root, "Program Files (x86)", "Steam"));
            defaultCandidates.Add(Path.Combine(root, "Games", "Steam"));
        }

        foreach (var c in defaultCandidates)
        {
            if (Directory.Exists(c))
                steamRoots.Add(Path.GetFullPath(c));
        }

        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in steamRoots)
        {
            libraries.Add(root);
            var vdfPath = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath))
                continue;

            try
            {
                foreach (var lib in ParseSteamLibraryFoldersVdf(File.ReadAllText(vdfPath)))
                {
                    if (Directory.Exists(lib))
                        libraries.Add(Path.GetFullPath(lib));
                }
            }
            catch
            {
                // Ignore unreadable vdf
            }
        }

        var discovered = new List<ServerImportCandidate>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var lib in libraries)
        {
            ct.ThrowIfCancellationRequested();
            var commonDir = Path.Combine(lib, "steamapps", "common");
            if (!Directory.Exists(commonDir))
                continue;

            foreach (var appDir in EnumerateDirectoriesSafe(commonDir, maxDepth: 1, ct))
            {
                foreach (var match in DetectGamesInRoot(appDir))
                {
                    var candidate = BuildCandidate(match.GameId, match.RootDir, commonDir);
                    if (seenDirs.Add($"{candidate.GameId}|{candidate.SourceDirectory}"))
                        discovered.Add(candidate);
                }
            }
        }

        return discovered
            .OrderBy(c => c.GameDisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.SessionName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<ServerImportCandidate> InspectFolder(string selectedPath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(selectedPath) || !Directory.Exists(selectedPath))
            throw new DirectoryNotFoundException($"Ordner nicht gefunden: {selectedPath}");

        var rootFull = Path.GetFullPath(selectedPath);
        var detected = new Dictionary<string, (string GameId, string RootDir)>(StringComparer.OrdinalIgnoreCase);

        foreach (var hit in DetectGamesInRoot(rootFull))
            detected.TryAdd($"{hit.GameId}|{hit.RootDir}", hit);

        foreach (var dir in EnumerateDirectoriesSafe(rootFull, maxDepth: 3, ct))
        {
            foreach (var hit in DetectGamesInRoot(dir))
                detected.TryAdd($"{hit.GameId}|{hit.RootDir}", hit);
        }

        var results = new List<ServerImportCandidate>();
        foreach (var entry in detected.Values.OrderBy(v => v.RootDir, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            results.Add(BuildCandidate(entry.GameId, entry.RootDir, rootFull));
        }

        return results;
    }

    public ServerProfile ImportInPlace(
        ServerImportCandidate candidate,
        ServerProfile? overrides = null,
        bool? allowSteamCmdUpdates = null)
    {
        // STRICTLY READ-ONLY on candidate.SourceDirectory: never creates, moves, modifies, or deletes files there.
        var profile = BuildProfileFromCandidate(candidate, candidate.SourceDirectory, overrides);
        profile.ImportSource = candidate.OriginType;
        profile.ImportedFromAsam = string.Equals(candidate.OriginType, "ASAM", StringComparison.OrdinalIgnoreCase);
        profile.AllowSteamCmdUpdates = allowSteamCmdUpdates ?? !candidate.IsSteamClientInstall;
        return profile;
    }

    public async Task<ServerProfile> ImportAsCopyAsync(
        ServerImportCandidate candidate,
        IGameDefinition game,
        string destinationDirectory,
        ServerImportCopyScope copyScope = ServerImportCopyScope.FullServer,
        ServerProfile? overrides = null,
        IProgress<(int Done, int Total, string CurrentFile)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationDirectory))
            throw new ArgumentException("Zielordner darf nicht leer sein.", nameof(destinationDirectory));

        var srcFull = Path.GetFullPath(candidate.SourceDirectory);
        var dstFull = Path.GetFullPath(destinationDirectory);

        if (string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Zielordner darf für eine Kopie nicht identisch mit dem Quellordner sein.");

        string? copiedExternalSavePath = null;

        await Task.Run(() =>
        {
            Directory.CreateDirectory(dstFull);

            if (copyScope == ServerImportCopyScope.FullServer)
            {
                var files = Directory.EnumerateFiles(srcFull, "*", SearchOption.AllDirectories).ToList();
                CopyFilesWithProgress(files, srcFull, dstFull, progress, cancellationToken);
            }
            else
            {
                // Copy only existing configs and savegames (original folder remains untouched)
                var copyPairs = new List<(string SrcFile, string DstFile, string DisplayRel)>();

                foreach (var cfgDef in game.ConfigFiles)
                {
                    var srcCfg = Path.Combine(srcFull, cfgDef.RelativePath);
                    if (File.Exists(srcCfg))
                        copyPairs.Add((srcCfg, Path.Combine(dstFull, cfgDef.RelativePath), cfgDef.RelativePath));
                }

                // Include ASAM launch scripts / metadata if present at root
                foreach (var extraCfg in candidate.ConfigPaths)
                {
                    if (File.Exists(extraCfg) && IsSubPathOf(extraCfg, srcFull))
                    {
                        var rel = Path.GetRelativePath(srcFull, extraCfg);
                        if (!copyPairs.Any(p => string.Equals(p.SrcFile, extraCfg, StringComparison.OrdinalIgnoreCase)))
                            copyPairs.Add((extraCfg, Path.Combine(dstFull, rel), rel));
                    }
                }

                var saveDir = candidate.DetectedSaveDirectory;
                if (!string.IsNullOrWhiteSpace(saveDir) && Directory.Exists(saveDir))
                {
                    var saveInsideSource = IsSubPathOf(saveDir, srcFull);
                    var saveTargetRoot = saveInsideSource
                        ? Path.Combine(dstFull, Path.GetRelativePath(srcFull, saveDir))
                        : Path.Combine(dstFull, "Saves");

                    if (!saveInsideSource)
                        copiedExternalSavePath = saveTargetRoot;

                    foreach (var sf in Directory.EnumerateFiles(saveDir, "*", SearchOption.AllDirectories))
                    {
                        var relInsideSave = Path.GetRelativePath(saveDir, sf);
                        copyPairs.Add((sf, Path.Combine(saveTargetRoot, relInsideSave), Path.Combine("Saves", relInsideSave)));
                    }
                }

                for (var i = 0; i < copyPairs.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var pair = copyPairs[i];
                    var dir = Path.GetDirectoryName(pair.DstFile);
                    if (!string.IsNullOrWhiteSpace(dir))
                        Directory.CreateDirectory(dir);

                    File.Copy(pair.SrcFile, pair.DstFile, overwrite: true);
                    progress?.Report((i + 1, Math.Max(1, copyPairs.Count), pair.DisplayRel));
                }
            }
        }, cancellationToken);

        var profile = BuildProfileFromCandidate(candidate, dstFull, overrides);
        profile.ImportSource = candidate.OriginType;
        profile.ImportedFromAsam = string.Equals(candidate.OriginType, "ASAM", StringComparison.OrdinalIgnoreCase);
        profile.AllowSteamCmdUpdates = true;
        if (!string.IsNullOrWhiteSpace(copiedExternalSavePath))
            profile.CustomSaveDirectory = copiedExternalSavePath;

        return profile;
    }

    private static void CopyFilesWithProgress(
        List<string> files,
        string srcRoot,
        string dstRoot,
        IProgress<(int Done, int Total, string CurrentFile)>? progress,
        CancellationToken ct)
    {
        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var srcFile = files[i];
            var rel = Path.GetRelativePath(srcRoot, srcFile);
            var dstFile = Path.Combine(dstRoot, rel);
            var dstDir = Path.GetDirectoryName(dstFile);
            if (!string.IsNullOrWhiteSpace(dstDir))
                Directory.CreateDirectory(dstDir);

            File.Copy(srcFile, dstFile, overwrite: true);
            progress?.Report((i + 1, Math.Max(1, files.Count), rel));
        }
    }

    private static IEnumerable<(string GameId, string RootDir)> DetectGamesInRoot(string dir)
    {
        // 1) ARK: Survival Ascended
        if (File.Exists(Path.Combine(dir, "ShooterGame", "Binaries", "Win64", "ArkAscendedServer.exe")) ||
            File.Exists(Path.Combine(dir, "ShooterGame", "Saved", "Config", "WindowsServer", "GameUserSettings.ini")))
        {
            yield return ("asa", dir);
        }

        // 2) Palworld
        if (File.Exists(Path.Combine(dir, "PalServer.exe")) ||
            File.Exists(Path.Combine(dir, "Pal", "Binaries", "Win64", "PalServer-Win64-Shipping-Cmd.exe")) ||
            File.Exists(Path.Combine(dir, "Pal", "Saved", "Config", "WindowsServer", "PalWorldSettings.ini")))
        {
            yield return ("palworld", dir);
        }

        // 3) 7 Days to Die
        if (File.Exists(Path.Combine(dir, "7DaysToDieServer.exe")) ||
            File.Exists(Path.Combine(dir, "serverconfig.xml")))
        {
            yield return ("7dtd", dir);
        }

        // 4) Satisfactory Dedicated Server
        if (File.Exists(Path.Combine(dir, "FactoryServer.exe")) ||
            File.Exists(Path.Combine(dir, "Engine", "Binaries", "Win64", "FactoryServer-Win64-Shipping-Cmd.exe")) ||
            File.Exists(Path.Combine(dir, "FactoryGame", "Saved", "Config", "WindowsServer", "Game.ini")))
        {
            yield return ("satisfactory", dir);
        }

        // 5) Minecraft (CurseForge / FTB / Forge / NeoForge / Fabric / Paper / Purpur / Vanilla)
        if (File.Exists(Path.Combine(dir, "server.properties")) ||
            File.Exists(Path.Combine(dir, "startserver.bat")) ||
            File.Exists(Path.Combine(dir, "ServerStart.bat")) ||
            Directory.EnumerateFiles(dir, "serverinstall_*.exe", SearchOption.TopDirectoryOnly).Any() ||
            Directory.Exists(Path.Combine(dir, "libraries", "net", "neoforged", "neoforge")) ||
            Directory.Exists(Path.Combine(dir, "libraries", "net", "minecraftforge", "forge")) ||
            File.Exists(Path.Combine(dir, "fabric-server-launch.jar")) ||
            (File.Exists(Path.Combine(dir, "run.bat")) && Directory.Exists(Path.Combine(dir, "mods"))) ||
            Directory.EnumerateFiles(dir, "paper-*.jar", SearchOption.TopDirectoryOnly).Any() ||
            Directory.EnumerateFiles(dir, "purpur-*.jar", SearchOption.TopDirectoryOnly).Any())
        {
            yield return ("minecraft", dir);
        }
    }

    private static ServerImportCandidate BuildCandidate(string gameId, string serverRoot, string selectedParent)
    {
        var isSteam = serverRoot.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) ||
                      serverRoot.Contains(@"/steamapps/common/", StringComparison.OrdinalIgnoreCase);

        var candidate = gameId switch
        {
            "asa" => BuildAsaCandidate(serverRoot, selectedParent, isSteam),
            "palworld" => BuildPalworldCandidate(serverRoot, selectedParent, isSteam),
            "7dtd" => Build7DtdCandidate(serverRoot, selectedParent, isSteam),
            "satisfactory" => BuildSatisfactoryCandidate(serverRoot, selectedParent, isSteam),
            "minecraft" => BuildMinecraftCandidate(serverRoot, selectedParent),
            _ => new ServerImportCandidate { GameId = gameId, SourceDirectory = serverRoot }
        };

        candidate.DetectedBackupDirectory ??= DetectBackupDirectory(serverRoot, selectedParent);
        if (!string.IsNullOrWhiteSpace(candidate.DetectedBackupDirectory))
            candidate.Notes.Add($"Backup-Ordner erkannt: {candidate.DetectedBackupDirectory}");

        if (candidate.IsSteamClientInstall)
            candidate.Notes.Add("Steam-Client-Installation erkannt (SteamCMD-Updates standardmäßig deaktiviert).");

        return candidate;
    }

    private static ServerImportCandidate BuildAsaCandidate(string serverRoot, string selectedParent, bool isSteam)
    {
        var candidate = new ServerImportCandidate
        {
            GameId = "asa",
            GameDisplayName = "ARK: Survival Ascended",
            IsSteamClientInstall = isSteam,
            OriginType = isSteam ? "Steam-Client" : "Ordner",
            SourceDirectory = serverRoot,
            SessionName = new DirectoryInfo(serverRoot).Name,
            MapName = "TheIsland_WP",
            GamePort = 7777,
            QueryPort = 27015,
            RconPort = 27020,
            RconEnabled = true,
            MaxPlayers = 70
        };

        var exePath = Path.Combine(serverRoot, "ShooterGame", "Binaries", "Win64", "ArkAscendedServer.exe");
        if (File.Exists(exePath))
        {
            candidate.DetectedExecutablePath = exePath;
            candidate.Notes.Add("ArkAscendedServer.exe erkannt.");
        }
        else
        {
            candidate.Notes.Add("ArkAscendedServer.exe nicht gefunden (kann per SteamCMD geladen werden).");
        }

        var gusPath = Path.Combine(serverRoot, "ShooterGame", "Saved", "Config", "WindowsServer", "GameUserSettings.ini");
        if (File.Exists(gusPath))
        {
            candidate.ConfigPaths.Add(gusPath);
            ParseAsaGameUserSettings(gusPath, candidate);
            candidate.Notes.Add("GameUserSettings.ini ausgelesen.");
        }

        var gameIniPath = Path.Combine(serverRoot, "ShooterGame", "Saved", "Config", "WindowsServer", "Game.ini");
        if (File.Exists(gameIniPath))
        {
            candidate.ConfigPaths.Add(gameIniPath);
            candidate.Notes.Add("Game.ini gefunden.");
        }

        var savedDir = Path.Combine(serverRoot, "ShooterGame", "Saved");
        if (Directory.Exists(savedDir))
        {
            var saveDirs = Directory.EnumerateDirectories(savedDir, "SavedArks*", SearchOption.TopDirectoryOnly).ToList();
            if (saveDirs.Count > 0)
            {
                candidate.DetectedSaveDirectory = saveDirs[0];
                var folderName = new DirectoryInfo(saveDirs[0]).Name;
                if (!string.Equals(folderName, "SavedArks", StringComparison.OrdinalIgnoreCase))
                    candidate.AltSaveDirectoryName = folderName;

                var arkFiles = Directory.EnumerateFiles(saveDirs[0], "*.ark", SearchOption.AllDirectories)
                    .Select(Path.GetFileNameWithoutExtension)
                    .Where(n => !string.IsNullOrWhiteSpace(n) && !n.EndsWith("_AntiCorruptionBackup", StringComparison.OrdinalIgnoreCase))
                    .Cast<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                candidate.DetectedSaveMaps.AddRange(arkFiles);
                if (arkFiles.Count > 0)
                {
                    var known = arkFiles.FirstOrDefault(f => KnownAsaMaps.Contains(f, StringComparer.OrdinalIgnoreCase));
                    candidate.MapName = known ?? arkFiles[0];
                    candidate.Notes.Add($"Savegames erkannt ({string.Join(", ", arkFiles)}).");
                }
            }
        }

        var hadAsamMetadata = ScanLaunchScriptsAndAsamMetadata(serverRoot, selectedParent, candidate);
        if (!isSteam && (hadAsamMetadata || !string.IsNullOrWhiteSpace(candidate.ClusterId) || Directory.Exists(Path.Combine(selectedParent, "ASAM_Backups"))))
            candidate.OriginType = "ASAM";

        return candidate;
    }

    private static ServerImportCandidate BuildPalworldCandidate(string serverRoot, string selectedParent, bool isSteam)
    {
        var candidate = new ServerImportCandidate
        {
            GameId = "palworld",
            GameDisplayName = "Palworld Dedicated Server",
            IsSteamClientInstall = isSteam,
            OriginType = isSteam ? "Steam-Client" : "Ordner",
            SourceDirectory = serverRoot,
            SessionName = new DirectoryInfo(serverRoot).Name,
            MapName = "Pal",
            GamePort = 8211,
            QueryPort = 27015,
            RconPort = 25575,
            RestApiPort = 8212,
            RconEnabled = true,
            RestApiEnabled = true,
            MaxPlayers = 32
        };

        var primaryExe = Path.Combine(serverRoot, "Pal", "Binaries", "Win64", "PalServer-Win64-Shipping-Cmd.exe");
        var wrapperExe = Path.Combine(serverRoot, "PalServer.exe");
        if (File.Exists(primaryExe))
        {
            candidate.DetectedExecutablePath = primaryExe;
            candidate.Notes.Add("PalServer-Win64-Shipping-Cmd.exe erkannt.");
        }
        else if (File.Exists(wrapperExe))
        {
            candidate.DetectedExecutablePath = wrapperExe;
            candidate.Notes.Add("PalServer.exe erkannt.");
        }

        var settingsPath = Path.Combine(serverRoot, "Pal", "Saved", "Config", "WindowsServer", "PalWorldSettings.ini");
        var defaultTemplatePath = Path.Combine(serverRoot, "DefaultPalWorldSettings.ini");

        string? configToParse = null;
        if (File.Exists(settingsPath))
        {
            configToParse = settingsPath;
            candidate.ConfigPaths.Add(settingsPath);
            candidate.Notes.Add("PalWorldSettings.ini ausgelesen.");
        }
        else if (File.Exists(defaultTemplatePath))
        {
            configToParse = defaultTemplatePath;
            candidate.UsedDefaultConfigTemplate = true;
            candidate.ConfigPaths.Add(defaultTemplatePath);
            candidate.Notes.Add("Keine PalWorldSettings.ini vorhanden — DefaultPalWorldSettings.ini als Vorlage erkannt.");
        }

        if (configToParse is not null)
        {
            var values = new PalWorldIniConfigAdapter().Parse(File.ReadAllText(configToParse));
            if (TryGet(values, "ServerName", out var sName) && !sName.StartsWith("Default Palworld", StringComparison.OrdinalIgnoreCase))
                candidate.SessionName = sName;
            if (TryGet(values, "PublicPort", out var pPort) && int.TryParse(pPort, out var gp))
                candidate.GamePort = gp;
            if (TryGet(values, "ServerPlayerMaxNum", out var maxP) && int.TryParse(maxP, out var mp))
                candidate.MaxPlayers = mp;
            if (TryGet(values, "RCONEnabled", out var rconEn) && bool.TryParse(rconEn, out var re))
                candidate.RconEnabled = re;
            if (TryGet(values, "RCONPort", out var rconPort) && int.TryParse(rconPort, out var rp))
                candidate.RconPort = rp;
            if (TryGet(values, "RESTAPIEnabled", out var restEn) && bool.TryParse(restEn, out var rae))
                candidate.RestApiEnabled = rae;
            if (TryGet(values, "RESTAPIPort", out var restPort) && int.TryParse(restPort, out var rap))
                candidate.RestApiPort = rap;
            if (TryGet(values, "AdminPassword", out var apwd))
                candidate.AdminPassword = apwd;
            if (TryGet(values, "ServerPassword", out var spwd))
                candidate.ServerPassword = spwd;
        }

        var saveDir = Path.Combine(serverRoot, "Pal", "Saved", "SaveGames");
        if (Directory.Exists(saveDir))
        {
            candidate.DetectedSaveDirectory = saveDir;
            var worlds = Directory.EnumerateDirectories(saveDir, "*", SearchOption.AllDirectories)
                .Where(d => File.Exists(Path.Combine(d, "Level.sav")))
                .Select(d => new DirectoryInfo(d).Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            candidate.DetectedSaveMaps.AddRange(worlds);
            candidate.Notes.Add(worlds.Count > 0
                ? $"Palworld Savegames erkannt ({worlds.Count} Welt(en))."
                : "Palworld SaveGames-Ordner erkannt.");
        }

        _ = selectedParent;
        return candidate;
    }

    private static ServerImportCandidate Build7DtdCandidate(string serverRoot, string selectedParent, bool isSteam)
    {
        var candidate = new ServerImportCandidate
        {
            GameId = "7dtd",
            GameDisplayName = "7 Days to Die",
            IsSteamClientInstall = isSteam,
            OriginType = isSteam ? "Steam-Client" : "Ordner",
            SourceDirectory = serverRoot,
            SessionName = new DirectoryInfo(serverRoot).Name,
            MapName = "Navezgane",
            GamePort = 26900,
            QueryPort = 26901,
            RconPort = 8081,
            WebAdminPort = 8080,
            RconEnabled = false,
            TelnetEnabled = true,
            MaxPlayers = 8
        };

        var exePath = Path.Combine(serverRoot, "7DaysToDieServer.exe");
        if (File.Exists(exePath))
        {
            candidate.DetectedExecutablePath = exePath;
            candidate.Notes.Add("7DaysToDieServer.exe erkannt.");
        }

        string? configuredSaveFolder = null;
        string? configuredUserDataFolder = null;
        var xmlPath = Path.Combine(serverRoot, "serverconfig.xml");
        if (File.Exists(xmlPath))
        {
            candidate.ConfigPaths.Add(xmlPath);
            var values = new XmlServerConfigAdapter().Parse(File.ReadAllText(xmlPath));
            if (TryGet(values, "ServerName", out var sName))
                candidate.SessionName = sName;
            if (TryGet(values, "ServerPort", out var sPort) && int.TryParse(sPort, out var gp))
            {
                candidate.GamePort = gp;
                candidate.QueryPort = gp + 1;
            }
            if (TryGet(values, "TelnetEnabled", out var tEn) && bool.TryParse(tEn, out var te))
                candidate.TelnetEnabled = te;
            if (TryGet(values, "TelnetPort", out var tPort) && int.TryParse(tPort, out var tp))
                candidate.RconPort = tp;
            if (TryGet(values, "TelnetPassword", out var tPwd))
                candidate.AdminPassword = tPwd;
            if (TryGet(values, "WebDashboardEnabled", out var wEn) && bool.TryParse(wEn, out _))
            {
                if (TryGet(values, "WebDashboardPort", out var wPort) && int.TryParse(wPort, out var wp))
                    candidate.WebAdminPort = wp;
            }
            if (TryGet(values, "ServerPassword", out var sPwd))
                candidate.ServerPassword = sPwd;
            if (TryGet(values, "ServerMaxPlayerCount", out var maxP) && int.TryParse(maxP, out var mp))
                candidate.MaxPlayers = mp;
            if (TryGet(values, "GameWorld", out var world))
                candidate.MapName = world;

            TryGet(values, "SaveGameFolder", out configuredSaveFolder);
            TryGet(values, "UserDataFolder", out configuredUserDataFolder);
            candidate.Notes.Add("serverconfig.xml ausgelesen.");
        }

        var localSaves = Path.Combine(serverRoot, "Saves");
        var appDataSaves = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "7DaysToDie", "Saves");
        var saveCandidate = !string.IsNullOrWhiteSpace(configuredSaveFolder) && Directory.Exists(configuredSaveFolder)
            ? configuredSaveFolder
            : !string.IsNullOrWhiteSpace(configuredUserDataFolder) && Directory.Exists(Path.Combine(configuredUserDataFolder, "Saves"))
                ? Path.Combine(configuredUserDataFolder, "Saves")
                : Directory.Exists(localSaves)
                    ? localSaves
                    : Directory.Exists(appDataSaves)
                        ? appDataSaves
                        : null;

        if (saveCandidate is not null)
        {
            candidate.DetectedSaveDirectory = saveCandidate;
            candidate.Notes.Add($"Savegame-Ordner erkannt: {saveCandidate}");
        }

        _ = selectedParent;
        return candidate;
    }

    public async Task<ServerImportCandidate> ExtractAndInspectCurseForgeZipAsync(
        string zipPath,
        string destinationDir,
        IProgress<(int Done, int Total, string CurrentFile)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            throw new FileNotFoundException("CurseForge Server-Pack ZIP nicht gefunden.", zipPath);

        var dstFull = Path.GetFullPath(destinationDir);
        await Task.Run(() =>
        {
            Directory.CreateDirectory(dstFull);
            using var archive = ZipFile.OpenRead(zipPath);
            var fileEntries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();

            // Strip common single top-level directory inside the ZIP (typical for CurseForge server packs)
            string? commonTopPrefix = null;
            var firstSegments = fileEntries
                .Select(e => e.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault())
                .Where(s => !string.IsNullOrEmpty(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (firstSegments.Count == 1 &&
                fileEntries.All(e => e.FullName.Replace('\\', '/').Contains('/')))
            {
                commonTopPrefix = firstSegments[0] + "/";
            }

            var dstPrefix = dstFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            for (var i = 0; i < fileEntries.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = fileEntries[i];
                var rel = entry.FullName.Replace('\\', '/');
                if (commonTopPrefix is not null && rel.StartsWith(commonTopPrefix, StringComparison.OrdinalIgnoreCase))
                    rel = rel[commonTopPrefix.Length..];

                if (string.IsNullOrWhiteSpace(rel))
                    continue;

                var targetPath = Path.GetFullPath(Path.Combine(dstFull, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!targetPath.StartsWith(dstPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var targetDir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrWhiteSpace(targetDir))
                    Directory.CreateDirectory(targetDir);

                entry.ExtractToFile(targetPath, overwrite: true);
                progress?.Report((i + 1, Math.Max(1, fileEntries.Count), rel));
            }
        }, cancellationToken);

        var candidate = BuildMinecraftCandidate(dstFull, Path.GetDirectoryName(zipPath) ?? dstFull);
        candidate.OriginType = "CurseForge ZIP";
        candidate.SourceZipPath = zipPath;
        candidate.SessionName = Path.GetFileNameWithoutExtension(zipPath);
        candidate.Notes.Insert(0, $"Aus CurseForge ZIP entpackt ({Path.GetFileName(zipPath)}).");
        return candidate;
    }

    private static ServerImportCandidate BuildSatisfactoryCandidate(string serverRoot, string selectedParent, bool isSteam)
    {
        var candidate = new ServerImportCandidate
        {
            GameId = "satisfactory",
            GameDisplayName = "Satisfactory Dedicated Server",
            IsSteamClientInstall = isSteam,
            OriginType = isSteam ? "Steam-Client" : "Ordner",
            SourceDirectory = serverRoot,
            SessionName = new DirectoryInfo(serverRoot).Name,
            MapName = "Persistent_Level",
            GamePort = 7777,
            QueryPort = 0,
            ReliablePort = 8888,
            RconPort = 0,
            RconEnabled = false,
            MaxPlayers = 4
        };

        var exePath = Path.Combine(serverRoot, "FactoryServer.exe");
        var altExe = Path.Combine(serverRoot, "Engine", "Binaries", "Win64", "FactoryServer-Win64-Shipping-Cmd.exe");
        if (File.Exists(exePath))
        {
            candidate.DetectedExecutablePath = exePath;
            candidate.Notes.Add("FactoryServer.exe erkannt.");
        }
        else if (File.Exists(altExe))
        {
            candidate.DetectedExecutablePath = altExe;
            candidate.Notes.Add("FactoryServer-Win64-Shipping-Cmd.exe erkannt.");
        }

        var gameIni = Path.Combine(serverRoot, "FactoryGame", "Saved", "Config", "WindowsServer", "Game.ini");
        if (File.Exists(gameIni))
        {
            candidate.ConfigPaths.Add(gameIni);
            var parsed = new IniConfigAdapter().Parse(File.ReadAllText(gameIni));
            if (TryGet(parsed, "/Script/Engine.GameSession/MaxPlayers", out var maxStr) && int.TryParse(maxStr, out var mp))
                candidate.MaxPlayers = mp;
            candidate.Notes.Add("Game.ini ausgelesen.");
        }

        var engineIni = Path.Combine(serverRoot, "FactoryGame", "Saved", "Config", "WindowsServer", "Engine.ini");
        if (File.Exists(engineIni))
        {
            candidate.ConfigPaths.Add(engineIni);
            candidate.Notes.Add("Engine.ini erkannt.");
        }

        var acf = Path.Combine(serverRoot, "steamapps", "appmanifest_1690800.acf");
        if (File.Exists(acf) && File.ReadAllText(acf).Contains("experimental", StringComparison.OrdinalIgnoreCase))
        {
            candidate.SteamBetaBranch = "experimental";
            candidate.Notes.Add("Experimental-Branch erkannt.");
        }

        var localSaves = Path.Combine(serverRoot, "FactoryGame", "Saved", "SaveGames", "server");
        var appDataSaves = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FactoryGame", "Saved", "SaveGames", "server");
        var saveDir = Directory.Exists(localSaves) ? localSaves : (Directory.Exists(appDataSaves) ? appDataSaves : null);
        if (saveDir is not null)
        {
            candidate.DetectedSaveDirectory = saveDir;
            var savs = Directory.EnumerateFiles(saveDir, "*.sav", SearchOption.AllDirectories)
                .Select(Path.GetFileNameWithoutExtension)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(10)
                .ToList();
            candidate.DetectedSaveMaps.AddRange(savs);
            candidate.Notes.Add(savs.Count > 0 ? $"Savegames erkannt ({savs.Count} .sav)." : "SaveGames-Ordner erkannt.");
        }

        _ = selectedParent;
        return candidate;
    }

    private static ServerImportCandidate BuildMinecraftCandidate(string serverRoot, string selectedParent)
    {
        var inspection = MinecraftLoaderInspector.InspectDirectory(serverRoot);
        var candidate = new ServerImportCandidate
        {
            GameId = "minecraft",
            GameDisplayName = "Minecraft (CurseForge / Java)",
            OriginType = inspection.HasRunBat || inspection.DetectedModsCount > 0 ? "CurseForge / Modpack" : "Ordner",
            SourceDirectory = serverRoot,
            SessionName = new DirectoryInfo(serverRoot).Name,
            MapName = inspection.WorldName,
            GamePort = 25565,
            QueryPort = 25565,
            RconPort = 25575,
            RconEnabled = true,
            MaxPlayers = 20,
            MinecraftLoader = inspection.Loader,
            MinecraftVersion = inspection.MinecraftVersion,
            JavaMajorVersion = 0, // Auto (empfiehlt 17/21/25 anhand MC-Version)
            MinRamMb = inspection.SuggestedMinRamMb ?? 2048,
            MaxRamMb = inspection.SuggestedMaxRamMb ?? 6144,
            EulaAccepted = inspection.HasEulaAccepted
        };

        var targetJarOrArgs = Path.Combine(serverRoot, inspection.LaunchTarget);
        if (File.Exists(targetJarOrArgs))
            candidate.DetectedExecutablePath = targetJarOrArgs;

        var loaderInfo = string.IsNullOrWhiteSpace(inspection.MinecraftVersion)
            ? inspection.Loader
            : $"{inspection.Loader} (MC {inspection.MinecraftVersion})";
        candidate.Notes.Add($"Loader: {loaderInfo} · Empfohlenes Java: {inspection.RecommendedJavaMajor}");
        if (inspection.NeedsFirstTimeInstall)
            candidate.Notes.Add($"FTB-Erstinstallation erforderlich ({inspection.BootstrapScriptPath}) – wird beim ersten Start automatisch ausgeführt.");
        if (inspection.DetectedModsCount > 0)
            candidate.Notes.Add($"{inspection.DetectedModsCount} Mod-JARs im mods/-Ordner erkannt.");

        var propsPath = Path.Combine(serverRoot, "server.properties");
        if (File.Exists(propsPath))
        {
            candidate.ConfigPaths.Add(propsPath);
            var props = new JavaPropertiesConfigAdapter().Parse(File.ReadAllText(propsPath));
            if (TryGet(props, "motd", out var motd))
                candidate.SessionName = motd;
            if (TryGet(props, "level-name", out var lvl))
                candidate.MapName = lvl;
            if (TryGet(props, "max-players", out var mp) && int.TryParse(mp, out var maxP))
                candidate.MaxPlayers = maxP;
            if (TryGet(props, "server-port", out var sp) && int.TryParse(sp, out var gp))
                candidate.GamePort = gp;
            if (TryGet(props, "query.port", out var qp) && int.TryParse(qp, out var qPort))
                candidate.QueryPort = qPort;
            if (TryGet(props, "enable-rcon", out var re) && bool.TryParse(re, out var rconEn))
                candidate.RconEnabled = rconEn;
            if (TryGet(props, "rcon.port", out var rp) && int.TryParse(rp, out var rPort))
                candidate.RconPort = rPort;
            if (TryGet(props, "rcon.password", out var rPwd))
                candidate.AdminPassword = rPwd;
            candidate.Notes.Add("server.properties ausgelesen.");
        }

        var worldDir = Path.Combine(serverRoot, candidate.MapName);
        if (Directory.Exists(worldDir))
        {
            candidate.DetectedSaveDirectory = worldDir;
            candidate.DetectedSaveMaps.Add(candidate.MapName);
        }

        _ = selectedParent;
        return candidate;
    }

    private static ServerProfile BuildProfileFromCandidate(ServerImportCandidate candidate, string installDir, ServerProfile? overrides)
    {
        var profile = new ServerProfile
        {
            Id = overrides?.Id ?? Guid.NewGuid().ToString("N"),
            Name = !string.IsNullOrWhiteSpace(overrides?.Name)
                ? overrides.Name
                : (!string.IsNullOrWhiteSpace(candidate.SessionName) ? candidate.SessionName : new DirectoryInfo(installDir).Name),
            GameId = candidate.GameId,
            InstallDirectory = installDir,
            MapName = !string.IsNullOrWhiteSpace(overrides?.MapName) ? overrides.MapName : candidate.MapName,
            MaxPlayers = overrides?.MaxPlayers > 0 ? overrides.MaxPlayers : candidate.MaxPlayers,
            GamePort = overrides?.GamePort > 0 ? overrides.GamePort : candidate.GamePort,
            QueryPort = overrides?.QueryPort > 0 ? overrides.QueryPort : candidate.QueryPort,
            RconPort = overrides?.RconPort > 0 ? overrides.RconPort : candidate.RconPort,
            WebAdminPort = overrides?.WebAdminPort > 0 ? overrides.WebAdminPort : candidate.WebAdminPort,
            RestApiPort = overrides?.RestApiPort > 0 ? overrides.RestApiPort : candidate.RestApiPort,
            ReliablePort = overrides?.ReliablePort > 0 ? overrides.ReliablePort : candidate.ReliablePort,
            SteamBetaBranch = overrides is not null && !string.IsNullOrWhiteSpace(overrides.SteamBetaBranch)
                ? overrides.SteamBetaBranch
                : candidate.SteamBetaBranch,
            JavaMajorVersion = overrides?.JavaMajorVersion ?? candidate.JavaMajorVersion,
            MinRamMb = overrides?.MinRamMb > 0 ? overrides.MinRamMb : candidate.MinRamMb,
            MaxRamMb = overrides?.MaxRamMb > 0 ? overrides.MaxRamMb : candidate.MaxRamMb,
            EulaAccepted = overrides?.EulaAccepted ?? candidate.EulaAccepted,
            MinecraftVersion = overrides is not null && !string.IsNullOrWhiteSpace(overrides.MinecraftVersion)
                ? overrides.MinecraftVersion
                : candidate.MinecraftVersion,
            MinecraftLoader = overrides is not null && !string.IsNullOrWhiteSpace(overrides.MinecraftLoader)
                ? overrides.MinecraftLoader
                : candidate.MinecraftLoader,
            RconEnabled = overrides?.RconEnabled ?? candidate.RconEnabled,
            TelnetEnabled = overrides?.TelnetEnabled ?? candidate.TelnetEnabled,
            RestApiEnabled = overrides?.RestApiEnabled ?? candidate.RestApiEnabled,
            AdminPassword = overrides is not null && !string.IsNullOrEmpty(overrides.AdminPassword)
                ? overrides.AdminPassword
                : candidate.AdminPassword,
            ServerPassword = overrides is not null && !string.IsNullOrEmpty(overrides.ServerPassword)
                ? overrides.ServerPassword
                : candidate.ServerPassword,
            Mods = overrides is not null && !string.IsNullOrWhiteSpace(overrides.Mods)
                ? overrides.Mods
                : candidate.Mods,
            ClusterId = overrides is not null && !string.IsNullOrWhiteSpace(overrides.ClusterId)
                ? overrides.ClusterId
                : candidate.ClusterId,
            ClusterDirectory = overrides is not null && !string.IsNullOrWhiteSpace(overrides.ClusterDirectory)
                ? overrides.ClusterDirectory
                : candidate.ClusterDirectory,
            AltSaveDirectoryName = overrides is not null && !string.IsNullOrWhiteSpace(overrides.AltSaveDirectoryName)
                ? overrides.AltSaveDirectoryName
                : candidate.AltSaveDirectoryName,
            CustomBackupDirectory = overrides is not null && !string.IsNullOrWhiteSpace(overrides.CustomBackupDirectory)
                ? overrides.CustomBackupDirectory
                : (!string.IsNullOrWhiteSpace(candidate.DetectedBackupDirectory) && IsSubPathOf(candidate.DetectedBackupDirectory, installDir)
                    ? candidate.DetectedBackupDirectory
                    : string.Empty),
            ImportSource = candidate.OriginType,
            ImportedFromAsam = string.Equals(candidate.OriginType, "ASAM", StringComparison.OrdinalIgnoreCase)
        };

        if (candidate.GameId == "asa" &&
            !string.IsNullOrWhiteSpace(candidate.DetectedSaveDirectory) &&
            string.IsNullOrWhiteSpace(profile.AltSaveDirectoryName))
        {
            var folderName = new DirectoryInfo(candidate.DetectedSaveDirectory).Name;
            if (!string.Equals(folderName, "SavedArks", StringComparison.OrdinalIgnoreCase))
                profile.AltSaveDirectoryName = folderName;
        }

        return profile;
    }

    private static void ParseAsaGameUserSettings(string gusPath, ServerImportCandidate candidate)
    {
        var values = new IniConfigAdapter().Parse(File.ReadAllText(gusPath));

        if (TryGet(values, "SessionSettings/SessionName", out var sessionName))
            candidate.SessionName = sessionName.Trim('"');
        if (TryGet(values, "ServerSettings/ServerAdminPassword", out var adminPwd))
            candidate.AdminPassword = adminPwd;
        if (TryGet(values, "ServerSettings/ServerPassword", out var srvPwd))
            candidate.ServerPassword = srvPwd;
        if (TryGet(values, "ServerSettings/RCONEnabled", out var rconEnabled) && bool.TryParse(rconEnabled, out var enabled))
            candidate.RconEnabled = enabled;
        if (TryGet(values, "ServerSettings/RCONPort", out var rconPortStr) && int.TryParse(rconPortStr, out var rconPort))
            candidate.RconPort = rconPort;
        if (TryGet(values, "ServerSettings/Port", out var portStr) && int.TryParse(portStr, out var gamePort))
            candidate.GamePort = gamePort;
        if (TryGet(values, "ServerSettings/QueryPort", out var queryStr) && int.TryParse(queryStr, out var queryPort))
            candidate.QueryPort = queryPort;
        if (TryGet(values, "/Script/Engine.GameSession/MaxPlayers", out var maxStr) && int.TryParse(maxStr, out var maxPlayers))
            candidate.MaxPlayers = maxPlayers;
        if (TryGet(values, "ServerSettings/ActiveMods", out var activeMods))
            candidate.Mods = activeMods;
    }

    private static bool ScanLaunchScriptsAndAsamMetadata(string serverRoot, string selectedParent, ServerImportCandidate candidate)
    {
        var foundAsamSignal = false;
        var dirsToCheck = new[] { serverRoot, selectedParent }.Distinct(StringComparer.OrdinalIgnoreCase);
        var scriptFiles = new List<string>();
        foreach (var dir in dirsToCheck)
        {
            if (!Directory.Exists(dir)) continue;
            scriptFiles.AddRange(Directory.EnumerateFiles(dir, "*.bat", SearchOption.TopDirectoryOnly));
            scriptFiles.AddRange(Directory.EnumerateFiles(dir, "*.cmd", SearchOption.TopDirectoryOnly));
            scriptFiles.AddRange(Directory.EnumerateFiles(dir, "*.ps1", SearchOption.TopDirectoryOnly));
            scriptFiles.AddRange(Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly));
        }

        foreach (var file in scriptFiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var content = File.ReadAllText(file);
                if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryParseAsamJson(content, candidate))
                        foundAsamSignal = true;
                }
                else
                {
                    if (ExtractFromLaunchCommandLine(content, candidate))
                        foundAsamSignal = true;
                }
            }
            catch
            {
                // Non-fatal
            }
        }

        return foundAsamSignal;
    }

    private static bool TryParseAsamJson(string json, ServerImportCandidate candidate)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            var matchedAny = false;
            var root = doc.RootElement;
            if (TryJsonString(root, "ServerName", out var sn) || TryJsonString(root, "SessionName", out sn)) { candidate.SessionName = sn; matchedAny = true; }
            if (TryJsonString(root, "Map", out var map) || TryJsonString(root, "MapName", out map)) { candidate.MapName = map; matchedAny = true; }
            if (TryJsonInt(root, "Port", out var port) || TryJsonInt(root, "GamePort", out port)) { candidate.GamePort = port; matchedAny = true; }
            if (TryJsonInt(root, "QueryPort", out var qPort)) { candidate.QueryPort = qPort; matchedAny = true; }
            if (TryJsonInt(root, "RCONPort", out var rPort) || TryJsonInt(root, "RconPort", out rPort)) { candidate.RconPort = rPort; matchedAny = true; }
            if (TryJsonString(root, "Mods", out var mods) || TryJsonString(root, "ModIds", out mods)) { candidate.Mods = mods; matchedAny = true; }
            if (TryJsonString(root, "ClusterId", out var cid)) { candidate.ClusterId = cid; matchedAny = true; }
            if (TryJsonString(root, "ClusterDirectory", out var cdir) || TryJsonString(root, "ClusterDirOverride", out cdir)) { candidate.ClusterDirectory = cdir; matchedAny = true; }
            if (TryJsonString(root, "AdminPassword", out var apwd)) { candidate.AdminPassword = apwd; matchedAny = true; }
            return matchedAny;
        }
        catch
        {
            return false;
        }
    }

    private static bool ExtractFromLaunchCommandLine(string text, ServerImportCandidate candidate)
    {
        var matchedAny = false;
        if (PortRegex().Match(text) is { Success: true } portMatch && int.TryParse(portMatch.Groups[1].Value, out var p)) { candidate.GamePort = p; matchedAny = true; }
        if (QueryPortRegex().Match(text) is { Success: true } qpMatch && int.TryParse(qpMatch.Groups[1].Value, out var qp)) { candidate.QueryPort = qp; matchedAny = true; }
        if (RconPortRegex().Match(text) is { Success: true } rpMatch && int.TryParse(rpMatch.Groups[1].Value, out var rp)) { candidate.RconPort = rp; matchedAny = true; }
        if (ModsRegex().Match(text) is { Success: true } modsMatch) { candidate.Mods = modsMatch.Groups[1].Value.Trim('"', '\'', ' '); matchedAny = true; }
        if (ClusterIdRegex().Match(text) is { Success: true } cidMatch) { candidate.ClusterId = cidMatch.Groups[1].Value.Trim('"', '\'', ' '); matchedAny = true; }
        if (ClusterDirRegex().Match(text) is { Success: true } cdirMatch) { candidate.ClusterDirectory = cdirMatch.Groups[1].Value.Trim('"', '\'', ' '); matchedAny = true; }
        if (AltSaveRegex().Match(text) is { Success: true } altMatch) { candidate.AltSaveDirectoryName = altMatch.Groups[1].Value.Trim('"', '\'', ' '); matchedAny = true; }
        if (SessionNameRegex().Match(text) is { Success: true } sessMatch) { candidate.SessionName = sessMatch.Groups[1].Value.Trim('"', '\'', ' '); matchedAny = true; }

        var matchedKnownMap = false;
        foreach (var map in KnownAsaMaps)
        {
            if (text.Contains(map, StringComparison.OrdinalIgnoreCase))
            {
                candidate.MapName = map;
                matchedAny = true;
                matchedKnownMap = true;
                break;
            }
        }

        if (!matchedKnownMap && AsaWpMapRegex().Match(text) is { Success: true } wpMapMatch)
        {
            candidate.MapName = wpMapMatch.Groups[1].Value;
            matchedAny = true;
        }

        return matchedAny;
    }

    private static string? DetectBackupDirectory(string serverRoot, string selectedParent)
    {
        var names = new[] { "Backups", "Backup", "ServerBackups", "ASAM_Backups" };
        // Scan strictly inside this individual server directory (never shared parent directories)
        foreach (var baseDir in new[] { serverRoot, Path.Combine(serverRoot, "ShooterGame", "Saved") })
        {
            if (!Directory.Exists(baseDir)) continue;
            foreach (var name in names)
            {
                var path = Path.Combine(baseDir, name);
                if (Directory.Exists(path))
                    return path;
            }
        }

        return null;
    }

    private static bool IsSubPathOf(string candidatePath, string baseDir)
    {
        var fullCandidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fullCandidate.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase)
               || string.Equals(fullCandidate, fullBase.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> EnumerateDirectoriesSafe(string root, int maxDepth, CancellationToken ct)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (current, depth) = queue.Dequeue();
            if (depth >= maxDepth)
                continue;

            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (var child in children)
            {
                yield return child;
                queue.Enqueue((child, depth + 1));
            }
        }
    }

    private static bool TryGet(Dictionary<string, string> map, string key, out string value)
    {
        if (map.TryGetValue(key, out var found) && !string.IsNullOrWhiteSpace(found))
        {
            value = found;
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static bool TryJsonString(JsonElement el, string propName, out string value)
    {
        foreach (var p in el.EnumerateObject())
        {
            if (string.Equals(p.Name, propName, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
            {
                value = p.Value.GetString() ?? string.Empty;
                return !string.IsNullOrWhiteSpace(value);
            }
        }
        value = string.Empty;
        return false;
    }

    private static bool TryJsonInt(JsonElement el, string propName, out int value)
    {
        foreach (var p in el.EnumerateObject())
        {
            if (string.Equals(p.Name, propName, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out value))
                return value > 0;
        }
        value = 0;
        return false;
    }

    [GeneratedRegex(@"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPathRegex();

    [GeneratedRegex(@"[?& ]Port=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PortRegex();

    [GeneratedRegex(@"[?& ]QueryPort=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex QueryPortRegex();

    [GeneratedRegex(@"[?& ]RCONPort=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex RconPortRegex();

    [GeneratedRegex(@"-mods=([^\s""]+|""[^""]+"")", RegexOptions.IgnoreCase)]
    private static partial Regex ModsRegex();

    [GeneratedRegex(@"-clusterid=([^\s""]+|""[^""]+"")", RegexOptions.IgnoreCase)]
    private static partial Regex ClusterIdRegex();

    [GeneratedRegex(@"-ClusterDirOverride=([^\s""]+|""[^""]+"")", RegexOptions.IgnoreCase)]
    private static partial Regex ClusterDirRegex();

    [GeneratedRegex(@"AltSaveDirectoryName=([^\s?&""]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AltSaveRegex();

    [GeneratedRegex(@"SessionName=(""[^""]+""|[^\s?&]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SessionNameRegex();

    [GeneratedRegex(@"\b([A-Za-z0-9_]+_WP)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AsaWpMapRegex();
}

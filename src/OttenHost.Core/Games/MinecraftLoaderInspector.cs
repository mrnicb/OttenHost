using System.Text.Json;
using System.Text.RegularExpressions;

namespace OttenHost.Core.Games;

public sealed record MinecraftServerInspection(
    string Loader,
    string MinecraftVersion,
    int RecommendedJavaMajor,
    string LaunchMode,
    string LaunchTarget,
    bool HasRunBat,
    bool HasStartPs1,
    bool HasUserJvmArgs,
    bool HasEulaAccepted,
    string WorldName,
    int DetectedModsCount,
    int? SuggestedMinRamMb,
    int? SuggestedMaxRamMb,
    bool NeedsFirstTimeInstall = false,
    string? BootstrapScriptPath = null,
    bool RequiresJava25 = false);

/// <summary>
/// Inspects unpacked Minecraft / CurseForge server packs (NeoForge, Forge, Fabric, Paper/Purpur, Vanilla)
/// and recommends the appropriate LTS Java runtime (17, 21, or 25).
/// </summary>
public static partial class MinecraftLoaderInspector
{
    public static bool ContainsJava25JvmFlags(string? text)
        => !string.IsNullOrWhiteSpace(text) &&
           text.Contains("UseCompactObjectHeaders", StringComparison.OrdinalIgnoreCase);

    public static bool RequiresJava25FromDirectory(string? serverRoot)
    {
        if (string.IsNullOrWhiteSpace(serverRoot) || !Directory.Exists(serverRoot))
            return false;

        var candidates = new[]
        {
            "user_jvm_args.txt",
            "run.bat",
            "startserver.bat",
            "ServerStart.bat",
            "start.bat",
            "start.ps1",
            "variables.txt"
        };

        foreach (var file in candidates)
        {
            var path = Path.Combine(serverRoot, file);
            if (!File.Exists(path))
                continue;

            try
            {
                var content = File.ReadAllText(path);
                if (ContainsJava25JvmFlags(content) ||
                    content.Contains("ATM11", StringComparison.OrdinalIgnoreCase) ||
                    content.Contains("All the Mods 11", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch { }
        }

        return false;
    }

    public static int RecommendJavaMajorVersion(
        string? minecraftVersion,
        string? loader = null,
        string? jvmArgsOrScriptText = null,
        string? packName = null)
    {
        if (ContainsJava25JvmFlags(jvmArgsOrScriptText))
            return 25;

        if (!string.IsNullOrWhiteSpace(packName) &&
            (packName.Contains("ATM11", StringComparison.OrdinalIgnoreCase) ||
             packName.Contains("All the Mods 11", StringComparison.OrdinalIgnoreCase)))
            return 25;

        if (!string.IsNullOrWhiteSpace(minecraftVersion) &&
            (minecraftVersion.Contains("ATM11", StringComparison.OrdinalIgnoreCase) ||
             minecraftVersion.Contains("All the Mods 11", StringComparison.OrdinalIgnoreCase)))
            return 25;

        if (!string.IsNullOrWhiteSpace(minecraftVersion))
        {
            var verMatch = McVersionNumberRegex().Match(minecraftVersion);
            if (verMatch.Success)
            {
                var major = int.Parse(verMatch.Groups[1].Value);
                var minor = verMatch.Groups[2].Success ? int.Parse(verMatch.Groups[2].Value) : 0;
                var patch = verMatch.Groups[3].Success ? int.Parse(verMatch.Groups[3].Value) : 0;

                // Minecraft 26.1+ (e.g. 26.1.x - 26.4, ATM11) requires Java 25
                if (major >= 26)
                    return 25;

                // Minecraft 1.20.5 through 1.21.11 requires Java 21
                if (major == 1 && (minor >= 21 || (minor == 20 && patch >= 5)))
                    return 21;

                // Minecraft 1.18 through 1.20.4 (and 1.17) runs on Java 17
                if (major == 1 && minor is >= 17 and <= 20)
                    return 17;

                // Fallback for 2.x+ future numbering
                if (major >= 2)
                    return 25;
            }
        }

        return 21;
    }

    public static MinecraftServerInspection InspectDirectory(string serverRoot)
    {
        if (string.IsNullOrWhiteSpace(serverRoot) || !Directory.Exists(serverRoot))
        {
            return new MinecraftServerInspection(
                Loader: "Unbekannt",
                MinecraftVersion: string.Empty,
                RecommendedJavaMajor: 21,
                LaunchMode: "Jar",
                LaunchTarget: "server.jar",
                HasRunBat: false,
                HasStartPs1: false,
                HasUserJvmArgs: false,
                HasEulaAccepted: false,
                WorldName: "world",
                DetectedModsCount: 0,
                SuggestedMinRamMb: null,
                SuggestedMaxRamMb: null);
        }

        var hasRunBat = File.Exists(Path.Combine(serverRoot, "run.bat"));
        var hasStartPs1 = File.Exists(Path.Combine(serverRoot, "start.ps1"));
        var userJvmArgsPath = Path.Combine(serverRoot, "user_jvm_args.txt");
        var hasUserJvmArgs = File.Exists(userJvmArgsPath);

        var (minRam, maxRam) = DetectRamHints(serverRoot, userJvmArgsPath);
        var hasEula = CheckEulaAccepted(Path.Combine(serverRoot, "eula.txt"));
        var worldName = ReadWorldName(Path.Combine(serverRoot, "server.properties"));
        var modsCount = CountMods(Path.Combine(serverRoot, "mods"));

        string loader = "Vanilla";
        string mcVersion = string.Empty;
        string launchMode = "Jar";
        string launchTarget = "server.jar";
        var hasInstalledLoader = false;

        // 1) NeoForge (libraries/net/neoforged/neoforge/<ver>/win_args.txt)
        var neoRoot = Path.Combine(serverRoot, "libraries", "net", "neoforged", "neoforge");
        var neoArgs = FindNewestWinArgs(neoRoot);
        if (neoArgs is not null)
        {
            hasInstalledLoader = true;
            loader = "NeoForge";
            launchMode = "ArgsFile";
            launchTarget = Path.GetRelativePath(serverRoot, neoArgs);
            mcVersion = InferMinecraftVersionFromNeoForge(new DirectoryInfo(Path.GetDirectoryName(neoArgs)!).Name);
        }
        else
        {
            // 2) Forge (libraries/net/minecraftforge/forge/<mc-forge>/win_args.txt)
            var forgeRoot = Path.Combine(serverRoot, "libraries", "net", "minecraftforge", "forge");
            var forgeArgs = FindNewestWinArgs(forgeRoot);
            if (forgeArgs is not null)
            {
                hasInstalledLoader = true;
                loader = "Forge";
                launchMode = "ArgsFile";
                launchTarget = Path.GetRelativePath(serverRoot, forgeArgs);
                var folderName = new DirectoryInfo(Path.GetDirectoryName(forgeArgs)!).Name;
                mcVersion = ExtractVersionPrefix(folderName);
            }
            else
            {
                // 3) Fabric
                var fabricLaunch = Path.Combine(serverRoot, "fabric-server-launch.jar");
                if (File.Exists(fabricLaunch) || Directory.Exists(Path.Combine(serverRoot, ".fabric")))
                {
                    hasInstalledLoader = true;
                    loader = "Fabric";
                    launchMode = "Jar";
                    launchTarget = File.Exists(fabricLaunch) ? "fabric-server-launch.jar" : FindTopJar(serverRoot, "fabric") ?? "server.jar";
                    mcVersion = InferMcVersionFromPropertiesOrJarName(serverRoot, launchTarget);
                }
                else
                {
                    // 4) Purpur / Paper / Spigot / Forge legacy jar / Vanilla
                    var purpur = FindTopJar(serverRoot, "purpur");
                    var paper = FindTopJar(serverRoot, "paper");
                    var forgeJar = FindTopJar(serverRoot, "forge");
                    var vanilla = FindTopJar(serverRoot, "minecraft_server") ?? (File.Exists(Path.Combine(serverRoot, "server.jar")) ? "server.jar" : null);

                    if (purpur is not null)
                    {
                        hasInstalledLoader = true;
                        loader = "Purpur";
                        launchTarget = purpur;
                        mcVersion = ExtractVersionPrefix(purpur);
                    }
                    else if (paper is not null)
                    {
                        hasInstalledLoader = true;
                        loader = "Paper";
                        launchTarget = paper;
                        mcVersion = ExtractVersionPrefix(paper);
                    }
                    else if (forgeJar is not null)
                    {
                        hasInstalledLoader = true;
                        loader = "Forge";
                        launchTarget = forgeJar;
                        mcVersion = ExtractVersionPrefix(forgeJar);
                    }
                    else if (vanilla is not null)
                    {
                        hasInstalledLoader = true;
                        loader = "Vanilla";
                        launchTarget = vanilla;
                        mcVersion = InferMcVersionFromPropertiesOrJarName(serverRoot, vanilla);
                    }
                    else
                    {
                        var anyJar = Directory.EnumerateFiles(serverRoot, "*.jar", SearchOption.TopDirectoryOnly)
                            .Select(Path.GetFileName)
                            .FirstOrDefault(n => n is not null && !n.Contains("installer", StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrWhiteSpace(anyJar))
                        {
                            hasInstalledLoader = true;
                            launchTarget = anyJar;
                            mcVersion = ExtractVersionPrefix(anyJar);
                        }
                    }
                }
            }
        }

        // Supplement MinecraftVersion from CurseForge manifest.json / variables.txt / start scripts if still blank
        var fromMeta = DetectVersionFromCurseForgeMetadata(serverRoot);
        if (!string.IsNullOrWhiteSpace(fromMeta))
            mcVersion = fromMeta;

        // Also infer loader from start scripts or mods if still generic
        if (loader == "Vanilla" && modsCount > 0)
        {
            if (hasRunBat && File.ReadAllText(Path.Combine(serverRoot, "run.bat")).Contains("neoforge", StringComparison.OrdinalIgnoreCase))
                loader = "NeoForge";
            else if (hasRunBat && File.ReadAllText(Path.Combine(serverRoot, "run.bat")).Contains("forge", StringComparison.OrdinalIgnoreCase))
                loader = "Forge";
        }

        // Check any @libraries/.../win_args.txt reference inside run.bat if specialized loader layout wasn't found above
        if (!hasInstalledLoader && hasRunBat)
        {
            try
            {
                var runBatContent = File.ReadAllText(Path.Combine(serverRoot, "run.bat"));
                var winArgsMatch = WinArgsRefRegex().Match(runBatContent);
                if (winArgsMatch.Success)
                {
                    var relPath = (winArgsMatch.Groups[1].Success ? winArgsMatch.Groups[1].Value : winArgsMatch.Groups[2].Value).Trim();
                    var fullArgsPath = Path.Combine(serverRoot, relPath.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(fullArgsPath))
                    {
                        hasInstalledLoader = true;
                        launchMode = "ArgsFile";
                        launchTarget = Path.GetRelativePath(serverRoot, fullArgsPath);
                        loader = relPath.Contains("neoforged", StringComparison.OrdinalIgnoreCase) ? "NeoForge" : "Forge";
                    }
                }
            }
            catch { }
        }

        var bootstrapScript = FindBootstrapScript(serverRoot);
        var needsFirstTimeInstall = !hasInstalledLoader && !hasRunBat && !string.IsNullOrWhiteSpace(bootstrapScript);
        if (needsFirstTimeInstall)
        {
            loader = "FTB / Bootstrap";
            launchMode = "Bootstrap";
            launchTarget = bootstrapScript!;
        }

        var requiresJava25 = RequiresJava25FromDirectory(serverRoot) ||
                             RecommendJavaMajorVersion(mcVersion, loader, null, new DirectoryInfo(serverRoot).Name) == 25;
        var recommendedJava = requiresJava25 ? 25 : RecommendJavaMajorVersion(mcVersion, loader);

        return new MinecraftServerInspection(
            Loader: loader,
            MinecraftVersion: mcVersion,
            RecommendedJavaMajor: recommendedJava,
            LaunchMode: launchMode,
            LaunchTarget: launchTarget,
            HasRunBat: hasRunBat,
            HasStartPs1: hasStartPs1,
            HasUserJvmArgs: hasUserJvmArgs,
            HasEulaAccepted: hasEula,
            WorldName: worldName,
            DetectedModsCount: modsCount,
            SuggestedMinRamMb: minRam,
            SuggestedMaxRamMb: maxRam,
            NeedsFirstTimeInstall: needsFirstTimeInstall,
            BootstrapScriptPath: bootstrapScript,
            RequiresJava25: requiresJava25);
    }

    private static string? FindBootstrapScript(string serverRoot)
    {
        foreach (var candidate in new[] { "startserver.bat", "ServerStart.bat", "start.bat" })
        {
            if (File.Exists(Path.Combine(serverRoot, candidate)))
                return candidate;
        }

        return Directory.EnumerateFiles(serverRoot, "serverinstall_*.exe", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
    }

    public static List<string> ReadExtraJvmArgs(string userJvmArgsPath)
    {
        var extras = new List<string>();
        if (!File.Exists(userJvmArgsPath))
            return extras;

        try
        {
            foreach (var rawLine in File.ReadAllLines(userJvmArgsPath))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                    continue;

                foreach (var token in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (token.StartsWith("-Xms", StringComparison.OrdinalIgnoreCase) ||
                        token.StartsWith("-Xmx", StringComparison.OrdinalIgnoreCase))
                        continue;

                    extras.Add(token);
                }
            }
        }
        catch
        {
            // Ignore unreadable user_jvm_args.txt
        }

        return extras;
    }

    private static string? FindNewestWinArgs(string parentDir)
    {
        if (!Directory.Exists(parentDir))
            return null;

        return Directory.EnumerateFiles(parentDir, "win_args.txt", SearchOption.AllDirectories)
            .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static string? FindTopJar(string root, string prefixOrContains)
    {
        return Directory.EnumerateFiles(root, "*.jar", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .FirstOrDefault(n => n is not null &&
                                 n.Contains(prefixOrContains, StringComparison.OrdinalIgnoreCase) &&
                                 !n.Contains("installer", StringComparison.OrdinalIgnoreCase));
    }

    private static string InferMinecraftVersionFromNeoForge(string neoVersion)
    {
        // NeoForge versioning: 20.4.x -> MC 1.20.4, 21.1.x -> MC 1.21.1, 26.1.x -> MC 26.1
        var m = McVersionNumberRegex().Match(neoVersion);
        if (!m.Success)
            return neoVersion;

        var major = int.Parse(m.Groups[1].Value);
        var minor = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;

        if (major >= 26)
            return $"{major}.{minor}";

        if (major is >= 20 and <= 25)
            return $"1.{major}.{minor}";

        return m.Value;
    }

    private static string InferMcVersionFromPropertiesOrJarName(string root, string jarName)
    {
        var ver = ExtractVersionPrefix(jarName);
        if (!string.IsNullOrWhiteSpace(ver))
            return ver;

        var versionJson = Path.Combine(root, "version.json");
        if (File.Exists(versionJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(versionJson));
                if (doc.RootElement.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                    return idEl.GetString() ?? string.Empty;
            }
            catch { }
        }

        return string.Empty;
    }

    private static string DetectVersionFromCurseForgeMetadata(string root)
    {
        var variablesTxt = Path.Combine(root, "variables.txt");
        if (File.Exists(variablesTxt))
        {
            try
            {
                var content = File.ReadAllText(variablesTxt);
                var m = VariablesMcVersionRegex().Match(content);
                if (m.Success)
                    return m.Groups[1].Value.Trim();
            }
            catch { }
        }

        var manifestPath = Path.Combine(root, "manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                if (doc.RootElement.TryGetProperty("minecraft", out var mcEl) &&
                    mcEl.TryGetProperty("version", out var verEl) &&
                    verEl.ValueKind == JsonValueKind.String)
                {
                    return verEl.GetString() ?? string.Empty;
                }
            }
            catch { }
        }

        foreach (var scriptName in new[] { "run.bat", "start.ps1" })
        {
            var p = Path.Combine(root, scriptName);
            if (!File.Exists(p))
                continue;
            try
            {
                var text = File.ReadAllText(p);
                var m = ScriptMcVersionRegex().Match(text);
                if (m.Success)
                    return m.Groups[1].Value.Trim();
            }
            catch { }
        }

        return string.Empty;
    }

    private static (int? MinMb, int? MaxMb) DetectRamHints(string root, string userJvmArgsPath)
    {
        int? minMb = null;
        int? maxMb = null;

        var candidates = new[]
        {
            userJvmArgsPath,
            Path.Combine(root, "variables.txt"),
            Path.Combine(root, "run.bat"),
            Path.Combine(root, "start.ps1")
        };

        foreach (var path in candidates)
        {
            if (!File.Exists(path))
                continue;

            try
            {
                var content = File.ReadAllText(path);
                if (minMb is null)
                {
                    var minMatch = XmsRegex().Match(content);
                    if (minMatch.Success)
                        minMb = ConvertRamToMb(minMatch.Groups[1].Value, minMatch.Groups[2].Value);
                }

                if (maxMb is null)
                {
                    var maxMatch = XmxRegex().Match(content);
                    if (maxMatch.Success)
                        maxMb = ConvertRamToMb(maxMatch.Groups[1].Value, maxMatch.Groups[2].Value);
                }
            }
            catch { }
        }

        return (minMb, maxMb);
    }

    private static int ConvertRamToMb(string numberStr, string unit)
    {
        if (!int.TryParse(numberStr, out var val) || val <= 0)
            return 2048;

        return unit.Equals("G", StringComparison.OrdinalIgnoreCase) ? val * 1024 : val;
    }

    private static bool CheckEulaAccepted(string eulaPath)
    {
        if (!File.Exists(eulaPath))
            return false;

        try
        {
            return File.ReadAllText(eulaPath).Contains("eula=true", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string ReadWorldName(string propsPath)
    {
        if (!File.Exists(propsPath))
            return "world";

        try
        {
            var props = new Config.JavaPropertiesConfigAdapter().Parse(File.ReadAllText(propsPath));
            if (props.TryGetValue("level-name", out var level) && !string.IsNullOrWhiteSpace(level))
                return level.Trim();
        }
        catch { }

        return "world";
    }

    private static int CountMods(string modsDir)
    {
        if (!Directory.Exists(modsDir))
            return 0;

        try
        {
            return Directory.EnumerateFiles(modsDir, "*.jar", SearchOption.TopDirectoryOnly).Count();
        }
        catch
        {
            return 0;
        }
    }

    private static string ExtractVersionPrefix(string text)
    {
        var m = McVersionNumberRegex().Match(text);
        return m.Success ? m.Value : string.Empty;
    }

    [GeneratedRegex(@"(?<!\d)(\d+)\.(\d+)(?:\.(\d+))?(?!\d)")]
    private static partial Regex McVersionNumberRegex();

    [GeneratedRegex(@"MINECRAFT_VERSION\s*=\s*[""']?([0-9]+\.[0-9]+(?:\.[0-9]+)?)[""']?", RegexOptions.IgnoreCase)]
    private static partial Regex VariablesMcVersionRegex();

    [GeneratedRegex(@"(?:MC_VERSION|MINECRAFT_VERSION|GAME_VERSION)\s*=\s*[""']?([0-9]+\.[0-9]+(?:\.[0-9]+)?)[""']?", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptMcVersionRegex();

    [GeneratedRegex(@"-Xms(\d+)([GMgm])")]
    private static partial Regex XmsRegex();

    [GeneratedRegex(@"-Xmx(\d+)([GMgm])")]
    private static partial Regex XmxRegex();

    [GeneratedRegex(@"@(?:""([^""]+win_args\.txt)""|([^\s""]+win_args\.txt))", RegexOptions.IgnoreCase)]
    private static partial Regex WinArgsRefRegex();
}

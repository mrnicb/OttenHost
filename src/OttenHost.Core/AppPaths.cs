namespace OttenHost.Core;

/// <summary>
/// Resolves application data paths supporting both %LocalAppData%\OttenHost and portable ./data mode.
/// </summary>
public sealed class AppPaths
{
    public string BaseDirectory { get; }
    public string DataRoot { get; }
    public bool IsPortable { get; }

    public string ToolsDir => Path.Combine(DataRoot, "tools");
    public string SteamCmdDir => Path.Combine(ToolsDir, "steamcmd");
    public string SteamCmdExe => Path.Combine(SteamCmdDir, "steamcmd.exe");
    public string JavaToolsDir => Path.Combine(ToolsDir, "java");
    public string DefaultServersDir => Path.Combine(DataRoot, "servers");
    public string DefaultBackupsDir => Path.Combine(DataRoot, "backups");
    public string DefaultArchivesDir => Path.Combine(DataRoot, "archives");
    public string CustomGamesDir => Path.Combine(DataRoot, "games");
    public string BlueprintsDir => Path.Combine(DataRoot, "blueprints");
    public string LogsDir => Path.Combine(DataRoot, "logs");
    public string TelemetryDir => Path.Combine(DataRoot, "telemetry");
    public string IconCacheDir => Path.Combine(DataRoot, "cache", "icons");
    public string BannerCacheDir => Path.Combine(DataRoot, "cache", "banners");
    public string SteamStagingDir => Path.Combine(DataRoot, "cache", "steam-staging");
    public string SettingsFile => Path.Combine(DataRoot, "settings.json");
    public string ProfilesFile => Path.Combine(DataRoot, "profiles.json");
    public string ClustersFile => Path.Combine(DataRoot, "clusters.json");
    public string TrashFile => Path.Combine(DataRoot, "trash.json");
    public string ModCacheFile => Path.Combine(DataRoot, "mod-metadata-cache.json");
    public string RunningServersFile => Path.Combine(DataRoot, "running-servers.json");
    public string RuntimeStateFile => Path.Combine(DataRoot, "runtime-state.json");

    public AppPaths(string? explicitDataRoot = null, string[]? args = null, bool? forcePortable = null)
    {
        BaseDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!string.IsNullOrWhiteSpace(explicitDataRoot))
        {
            DataRoot = Path.GetFullPath(explicitDataRoot);
            IsPortable = forcePortable ?? false;
            return;
        }

        var dataDirArg = args?.FirstOrDefault(a => a.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase));
        if (dataDirArg is not null)
        {
            var rawPath = dataDirArg["--data-dir=".Length..].Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(rawPath))
            {
                DataRoot = Path.GetFullPath(rawPath);
                IsPortable = forcePortable ?? true;
                return;
            }
        }

        var portableDataDir = Path.Combine(BaseDirectory, "data");
        var portableFlag = Path.Combine(BaseDirectory, "portable.flag");
        var hasPortableArg = args?.Any(a => string.Equals(a, "--portable", StringComparison.OrdinalIgnoreCase)) == true;

        if (hasPortableArg || File.Exists(portableFlag) || Directory.Exists(portableDataDir))
        {
            DataRoot = portableDataDir;
            IsPortable = true;
        }
        else
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            DataRoot = Path.Combine(localAppData, "OttenHost");
            IsPortable = false;
        }
    }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(ToolsDir);
        Directory.CreateDirectory(SteamCmdDir);
        Directory.CreateDirectory(JavaToolsDir);
        Directory.CreateDirectory(DefaultServersDir);
        Directory.CreateDirectory(DefaultBackupsDir);
        Directory.CreateDirectory(DefaultArchivesDir);
        Directory.CreateDirectory(CustomGamesDir);
        Directory.CreateDirectory(BlueprintsDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(TelemetryDir);
        Directory.CreateDirectory(IconCacheDir);
        Directory.CreateDirectory(BannerCacheDir);
        Directory.CreateDirectory(SteamStagingDir);
    }
}

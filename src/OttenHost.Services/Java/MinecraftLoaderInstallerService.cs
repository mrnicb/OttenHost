using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OttenHost.Core.Games;
using SystemProcess = System.Diagnostics.Process;

namespace OttenHost.Services.Java;

public enum MinecraftLoaderType
{
    NeoForge,
    Forge,
    Fabric,
    Paper,
    Purpur,
    Vanilla
}

public sealed record MinecraftLoaderInstallResult(
    bool Success,
    MinecraftLoaderType Loader,
    string MinecraftVersion,
    string LoaderVersion,
    int RecommendedJavaMajor,
    string Message,
    MinecraftServerInspection? Inspection);

public sealed record MinecraftInstallProgress(
    string Stage,
    string Message,
    double Percent,
    bool IsIndeterminate = false);

/// <summary>
/// Discovers versions and installs Minecraft servers for NeoForge, Forge, Fabric, Paper, Purpur, and Vanilla
/// using official, API-key-free endpoints.
/// </summary>
public sealed partial class MinecraftLoaderInstallerService : IDisposable
{
    public const string MojangManifestUrl = "https://launchermeta.mojang.com/mc/game/version_manifest_v2.json";
    public const string PaperProjectUrl = "https://api.papermc.io/v2/projects/paper";
    public const string PurpurProjectUrl = "https://api.purpurmc.org/v2/purpur";
    public const string FabricGameVersionsUrl = "https://meta.fabricmc.net/v2/versions/game";
    public const string FabricInstallerVersionsUrl = "https://meta.fabricmc.net/v2/versions/installer";
    public const string ForgePromotionsUrl = "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json";
    public const string NeoForgeMetadataUrl = "https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml";

    private readonly JavaRuntimeService _javaRuntimeService;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private bool _disposed;

    public MinecraftLoaderInstallerService(JavaRuntimeService javaRuntimeService, HttpClient? httpClient = null)
    {
        _javaRuntimeService = javaRuntimeService ?? throw new ArgumentNullException(nameof(javaRuntimeService));

        if (httpClient is null)
        {
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OttenHost", "0.5.0"));
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
                _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OttenHost", "0.5.0"));
            _ownsHttpClient = false;
        }
    }

    public async Task<List<string>> GetMinecraftVersionsAsync(
        MinecraftLoaderType loader,
        bool includeSnapshots = false,
        CancellationToken ct = default)
    {
        switch (loader)
        {
            case MinecraftLoaderType.Vanilla:
                {
                    var json = await _httpClient.GetStringAsync(MojangManifestUrl, ct).ConfigureAwait(false);
                    return ParseMojangManifestVersions(json, includeSnapshots);
                }
            case MinecraftLoaderType.Paper:
                {
                    var json = await _httpClient.GetStringAsync(PaperProjectUrl, ct).ConfigureAwait(false);
                    return ParseProjectVersionsList(json, includeSnapshots);
                }
            case MinecraftLoaderType.Purpur:
                {
                    var json = await _httpClient.GetStringAsync(PurpurProjectUrl, ct).ConfigureAwait(false);
                    return ParseProjectVersionsList(json, includeSnapshots);
                }
            case MinecraftLoaderType.Fabric:
                {
                    var json = await _httpClient.GetStringAsync(FabricGameVersionsUrl, ct).ConfigureAwait(false);
                    return ParseFabricGameVersions(json, includeSnapshots);
                }
            case MinecraftLoaderType.Forge:
                {
                    var json = await _httpClient.GetStringAsync(ForgePromotionsUrl, ct).ConfigureAwait(false);
                    var promos = ParseForgePromotions(json);
                    return promos.Keys
                        .Where(v => includeSnapshots || !IsSnapshotOrPreRelease(v))
                        .OrderByDescending(v => v, VersionStringComparer.Instance)
                        .ToList();
                }
            case MinecraftLoaderType.NeoForge:
                {
                    var xml = await _httpClient.GetStringAsync(NeoForgeMetadataUrl, ct).ConfigureAwait(false);
                    var neoVersions = ParseNeoForgeMetadata(xml);
                    return neoVersions
                        .Where(v => includeSnapshots || !v.IsPreRelease)
                        .Select(v => v.MinecraftVersion)
                        .Where(v => !string.IsNullOrWhiteSpace(v))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderByDescending(v => v, VersionStringComparer.Instance)
                        .ToList();
                }
            default:
                throw new ArgumentOutOfRangeException(nameof(loader), loader, "Unsupported Minecraft loader.");
        }
    }

    public async Task<List<string>> GetLoaderVersionsAsync(
        MinecraftLoaderType loader,
        string minecraftVersion,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(minecraftVersion))
            throw new ArgumentException("Minecraft version must not be empty.", nameof(minecraftVersion));

        var mc = minecraftVersion.Trim();

        switch (loader)
        {
            case MinecraftLoaderType.Vanilla:
                return ["release"];

            case MinecraftLoaderType.Paper:
                {
                    var url = $"{PaperProjectUrl}/versions/{Uri.EscapeDataString(mc)}/builds";
                    var json = await _httpClient.GetStringAsync(url, ct).ConfigureAwait(false);
                    return ParsePaperBuilds(json);
                }
            case MinecraftLoaderType.Purpur:
                {
                    var url = $"{PurpurProjectUrl}/{Uri.EscapeDataString(mc)}";
                    var json = await _httpClient.GetStringAsync(url, ct).ConfigureAwait(false);
                    return ParsePurpurBuilds(json);
                }
            case MinecraftLoaderType.Fabric:
                {
                    var url = $"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(mc)}";
                    var json = await _httpClient.GetStringAsync(url, ct).ConfigureAwait(false);
                    return ParseFabricLoaderVersions(json);
                }
            case MinecraftLoaderType.Forge:
                {
                    var json = await _httpClient.GetStringAsync(ForgePromotionsUrl, ct).ConfigureAwait(false);
                    var promos = ParseForgePromotions(json);
                    return promos.TryGetValue(mc, out var list) ? list : [];
                }
            case MinecraftLoaderType.NeoForge:
                {
                    var xml = await _httpClient.GetStringAsync(NeoForgeMetadataUrl, ct).ConfigureAwait(false);
                    var neoVersions = ParseNeoForgeMetadata(xml);
                    return neoVersions
                        .Where(v => MinecraftVersionsMatch(v.MinecraftVersion, mc))
                        .Select(v => v.LoaderVersion)
                        .ToList();
                }
            default:
                throw new ArgumentOutOfRangeException(nameof(loader), loader, "Unsupported Minecraft loader.");
        }
    }

    public async Task<MinecraftLoaderInstallResult> InstallLoaderAsync(
        string installDir,
        MinecraftLoaderType loader,
        string minecraftVersion,
        string? loaderVersion = null,
        IProgress<MinecraftInstallProgress>? progress = null,
        Action<string>? onLog = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(installDir))
            throw new ArgumentException("Install directory must not be empty.", nameof(installDir));
        if (string.IsNullOrWhiteSpace(minecraftVersion))
            throw new ArgumentException("Minecraft version must not be empty.", nameof(minecraftVersion));

        var mc = minecraftVersion.Trim();
        var resolvedLoaderVersion = loaderVersion?.Trim() ?? string.Empty;
        var recommendedJava = MinecraftLoaderInspector.RecommendJavaMajorVersion(mc, loader.ToString());

        Directory.CreateDirectory(installDir);

        try
        {
            if (loader != MinecraftLoaderType.Vanilla && string.IsNullOrWhiteSpace(resolvedLoaderVersion))
            {
                progress?.Report(new MinecraftInstallProgress("Resolving", $"Ermittle neueste {loader}-Version für {mc}...", 5, IsIndeterminate: true));
                var versions = await GetLoaderVersionsAsync(loader, mc, ct).ConfigureAwait(false);
                if (versions.Count == 0)
                {
                    return new MinecraftLoaderInstallResult(
                        Success: false,
                        Loader: loader,
                        MinecraftVersion: mc,
                        LoaderVersion: string.Empty,
                        RecommendedJavaMajor: recommendedJava,
                        Message: $"Keine {loader}-Version für Minecraft {mc} gefunden.",
                        Inspection: null);
                }

                resolvedLoaderVersion = versions[0];
            }
            else if (loader == MinecraftLoaderType.Vanilla && string.IsNullOrWhiteSpace(resolvedLoaderVersion))
            {
                resolvedLoaderVersion = "release";
            }

            switch (loader)
            {
                case MinecraftLoaderType.Vanilla:
                    {
                        progress?.Report(new MinecraftInstallProgress("Resolving", $"Lade Mojang-Manifest für Minecraft {mc}...", 10));
                        var manifestJson = await _httpClient.GetStringAsync(MojangManifestUrl, ct).ConfigureAwait(false);
                        var versionUrl = FindMojangVersionUrl(manifestJson, mc);
                        if (string.IsNullOrWhiteSpace(versionUrl))
                        {
                            return Fail(loader, mc, resolvedLoaderVersion, recommendedJava, $"Minecraft-Version {mc} wurde im Mojang-Manifest nicht gefunden.");
                        }

                        var versionJson = await _httpClient.GetStringAsync(versionUrl, ct).ConfigureAwait(false);
                        var serverJarUrl = FindMojangServerJarUrl(versionJson);
                        if (string.IsNullOrWhiteSpace(serverJarUrl))
                        {
                            return Fail(loader, mc, resolvedLoaderVersion, recommendedJava, $"Für Minecraft {mc} ist kein Server-JAR-Download hinterlegt.");
                        }

                        var targetJar = Path.Combine(installDir, "server.jar");
                        onLog?.Invoke($"Lade Vanilla Server {mc} nach {targetJar}...");
                        await DownloadFileAsync(serverJarUrl, targetJar, $"Vanilla {mc}", 15, 90, progress, ct).ConfigureAwait(false);
                        break;
                    }

                case MinecraftLoaderType.Paper:
                    {
                        var fileName = $"paper-{mc}-{resolvedLoaderVersion}.jar";
                        var url = $"{PaperProjectUrl}/versions/{Uri.EscapeDataString(mc)}/builds/{Uri.EscapeDataString(resolvedLoaderVersion)}/downloads/{Uri.EscapeDataString(fileName)}";
                        var targetJar = Path.Combine(installDir, fileName);
                        onLog?.Invoke($"Lade Paper {mc} Build #{resolvedLoaderVersion}...");
                        await DownloadFileAsync(url, targetJar, fileName, 10, 90, progress, ct).ConfigureAwait(false);
                        break;
                    }

                case MinecraftLoaderType.Purpur:
                    {
                        var fileName = $"purpur-{mc}-{resolvedLoaderVersion}.jar";
                        var url = $"{PurpurProjectUrl}/{Uri.EscapeDataString(mc)}/{Uri.EscapeDataString(resolvedLoaderVersion)}/download";
                        var targetJar = Path.Combine(installDir, fileName);
                        onLog?.Invoke($"Lade Purpur {mc} Build #{resolvedLoaderVersion}...");
                        await DownloadFileAsync(url, targetJar, fileName, 10, 90, progress, ct).ConfigureAwait(false);
                        break;
                    }

                case MinecraftLoaderType.Fabric:
                    {
                        progress?.Report(new MinecraftInstallProgress("Resolving", "Ermittle neuesten Fabric-Installer...", 10));
                        var installerJson = await _httpClient.GetStringAsync(FabricInstallerVersionsUrl, ct).ConfigureAwait(false);
                        var installerVersion = ParseLatestFabricInstallerVersion(installerJson);
                        if (string.IsNullOrWhiteSpace(installerVersion))
                        {
                            return Fail(loader, mc, resolvedLoaderVersion, recommendedJava, "Kein Fabric-Installer in den Metadaten gefunden.");
                        }

                        var url = $"https://meta.fabricmc.net/v2/versions/loader/{Uri.EscapeDataString(mc)}/{Uri.EscapeDataString(resolvedLoaderVersion)}/{Uri.EscapeDataString(installerVersion)}/server/jar";
                        var targetJar = Path.Combine(installDir, "fabric-server-launch.jar");
                        onLog?.Invoke($"Lade Fabric {mc} (Loader {resolvedLoaderVersion}, Installer {installerVersion})...");
                        await DownloadFileAsync(url, targetJar, "fabric-server-launch.jar", 15, 90, progress, ct).ConfigureAwait(false);
                        break;
                    }

                case MinecraftLoaderType.Forge:
                    {
                        var fullVersion = resolvedLoaderVersion.StartsWith(mc + "-", StringComparison.OrdinalIgnoreCase)
                            ? resolvedLoaderVersion
                            : $"{mc}-{resolvedLoaderVersion}";
                        var installerName = $"forge-{fullVersion}-installer.jar";
                        var url = $"https://maven.minecraftforge.net/net/minecraftforge/forge/{Uri.EscapeDataString(fullVersion)}/{Uri.EscapeDataString(installerName)}";
                        var installerResult = await RunServerInstallerAsync(installDir, loader, mc, resolvedLoaderVersion, recommendedJava, installerName, url, progress, onLog, ct).ConfigureAwait(false);
                        if (installerResult is not null)
                            return installerResult;
                        break;
                    }

                case MinecraftLoaderType.NeoForge:
                    {
                        var installerName = $"neoforge-{resolvedLoaderVersion}-installer.jar";
                        var url = $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{Uri.EscapeDataString(resolvedLoaderVersion)}/{Uri.EscapeDataString(installerName)}";
                        var installerResult = await RunServerInstallerAsync(installDir, loader, mc, resolvedLoaderVersion, recommendedJava, installerName, url, progress, onLog, ct).ConfigureAwait(false);
                        if (installerResult is not null)
                            return installerResult;
                        break;
                    }

                default:
                    throw new ArgumentOutOfRangeException(nameof(loader), loader, "Unsupported Minecraft loader.");
            }

            progress?.Report(new MinecraftInstallProgress("Inspecting", "Prüfe installierte Server-Dateien...", 95));
            var inspection = MinecraftLoaderInspector.InspectDirectory(installDir);
            var finalJava = inspection.RecommendedJavaMajor > 0 ? inspection.RecommendedJavaMajor : recommendedJava;
            var message = $"{loader} {mc} ({resolvedLoaderVersion}) erfolgreich installiert.";
            onLog?.Invoke(message);
            progress?.Report(new MinecraftInstallProgress("Completed", message, 100));

            return new MinecraftLoaderInstallResult(
                Success: true,
                Loader: loader,
                MinecraftVersion: mc,
                LoaderVersion: resolvedLoaderVersion,
                RecommendedJavaMajor: finalJava,
                Message: message,
                Inspection: inspection);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var errMsg = $"{loader}-Installation fehlgeschlagen: {ex.Message}";
            onLog?.Invoke(errMsg);
            return Fail(loader, mc, resolvedLoaderVersion, recommendedJava, errMsg);
        }
    }

    private async Task<MinecraftLoaderInstallResult?> RunServerInstallerAsync(
        string installDir,
        MinecraftLoaderType loader,
        string mc,
        string loaderVersion,
        int recommendedJava,
        string installerFileName,
        string installerUrl,
        IProgress<MinecraftInstallProgress>? progress,
        Action<string>? onLog,
        CancellationToken ct)
    {
        var installerPath = Path.Combine(installDir, installerFileName);
        onLog?.Invoke($"Lade {loader}-Installer {installerFileName}...");
        await DownloadFileAsync(installerUrl, installerPath, installerFileName, 10, 45, progress, ct).ConfigureAwait(false);

        progress?.Report(new MinecraftInstallProgress("Java", $"Stelle Java {recommendedJava} bereit...", 50));
        var javaProgress = new Progress<(double Percent, string Message)>(p =>
        {
            var mapped = 50 + (p.Percent * 0.15);
            progress?.Report(new MinecraftInstallProgress("Java", p.Message, mapped));
        });
        var javaExe = await _javaRuntimeService.EnsureJavaRuntimeAsync(recommendedJava, javaProgress, onLog, ct).ConfigureAwait(false);

        progress?.Report(new MinecraftInstallProgress("Installing", $"Führe {loader}-Server-Installer aus...", 68, IsIndeterminate: true));
        onLog?.Invoke($"Starte: \"{javaExe}\" -jar \"{installerPath}\" --installServer");

        string? lastOutputLine = null;
        var outputLock = new object();

        using var process = new SystemProcess
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = javaExe,
                WorkingDirectory = installDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        process.StartInfo.ArgumentList.Add("-jar");
        process.StartInfo.ArgumentList.Add(installerPath);
        process.StartInfo.ArgumentList.Add("--installServer");

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
                return;
            lock (outputLock)
                lastOutputLine = e.Data;
            onLog?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
                return;
            lock (outputLock)
                lastOutputLine = e.Data;
            onLog?.Invoke(e.Data);
        };

        if (!process.Start())
            return Fail(loader, mc, loaderVersion, recommendedJava, $"{loader}-Installer konnte nicht gestartet werden.");

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await using var reg = ct.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignore kill races during cancellation
            }
        });

        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        process.WaitForExit(); // Flush async stdout/stderr callbacks

        if (process.ExitCode != 0)
        {
            string? tail;
            lock (outputLock)
                tail = lastOutputLine;
            var detail = string.IsNullOrWhiteSpace(tail) ? $"Exit-Code {process.ExitCode}" : $"Exit-Code {process.ExitCode}: {tail}";
            return Fail(loader, mc, loaderVersion, recommendedJava, $"{loader}-Installer fehlgeschlagen ({detail}).");
        }

        // Remove installer jar and log files on success
        TryDeleteFile(installerPath);
        TryDeleteFile(installerPath + ".log");
        TryDeleteFile(Path.Combine(installDir, "installer.log"));
        return null;
    }

    private async Task DownloadFileAsync(
        string url,
        string destinationPath,
        string label,
        double startPercent,
        double endPercent,
        IProgress<MinecraftInstallProgress>? progress,
        CancellationToken ct)
    {
        var tempPath = destinationPath + ".tmp";
        TryDeleteFile(tempPath);

        try
        {
            using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength;
            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                var lastReportUtc = DateTime.UtcNow;

                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    readTotal += read;

                    var now = DateTime.UtcNow;
                    if (totalBytes.HasValue && totalBytes.Value > 0 && (now - lastReportUtc).TotalMilliseconds >= 100)
                    {
                        lastReportUtc = now;
                        var fraction = Math.Clamp(readTotal / (double)totalBytes.Value, 0.0, 1.0);
                        var pct = startPercent + (fraction * (endPercent - startPercent));
                        progress?.Report(new MinecraftInstallProgress(
                            "Downloading",
                            $"Lade {label}: {readTotal / 1024.0 / 1024.0:F1} / {totalBytes.Value / 1024.0 / 1024.0:F1} MB",
                            pct));
                    }
                }
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            progress?.Report(new MinecraftInstallProgress("Downloading", $"{label} heruntergeladen.", endPercent));
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    // --- Pure parsing helpers (unit-testable without live network) ---

    public static List<string> ParseMojangManifestVersions(string json, bool includeSnapshots = false)
    {
        var results = new List<string>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("versions", out var versionsEl) || versionsEl.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var item in versionsEl.EnumerateArray())
        {
            var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var type = item.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(id))
                continue;

            if (!includeSnapshots && !string.Equals(type, "release", StringComparison.OrdinalIgnoreCase))
                continue;

            results.Add(id);
        }

        return results;
    }

    public static string? FindMojangVersionUrl(string manifestJson, string minecraftVersion)
    {
        using var doc = JsonDocument.Parse(manifestJson);
        if (!doc.RootElement.TryGetProperty("versions", out var versionsEl) || versionsEl.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var item in versionsEl.EnumerateArray())
        {
            var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            if (string.Equals(id, minecraftVersion, StringComparison.OrdinalIgnoreCase) &&
                item.TryGetProperty("url", out var urlEl) &&
                urlEl.ValueKind == JsonValueKind.String)
            {
                return urlEl.GetString();
            }
        }

        return null;
    }

    public static string? FindMojangServerJarUrl(string versionJson)
    {
        using var doc = JsonDocument.Parse(versionJson);
        if (doc.RootElement.TryGetProperty("downloads", out var downloadsEl) &&
            downloadsEl.TryGetProperty("server", out var serverEl) &&
            serverEl.TryGetProperty("url", out var urlEl) &&
            urlEl.ValueKind == JsonValueKind.String)
        {
            return urlEl.GetString();
        }

        return null;
    }

    public static List<string> ParseProjectVersionsList(string json, bool includeSnapshots = false)
    {
        var results = new List<string>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("versions", out var versionsEl) || versionsEl.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var item in versionsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                continue;
            var ver = item.GetString();
            if (string.IsNullOrWhiteSpace(ver))
                continue;
            if (!includeSnapshots && IsSnapshotOrPreRelease(ver))
                continue;
            results.Add(ver);
        }

        // Paper & Purpur APIs return oldest-first; reverse so newest is first.
        results.Reverse();
        return results;
    }

    public static List<string> ParsePaperBuilds(string json)
    {
        var builds = new List<int>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("builds", out var buildsEl) || buildsEl.ValueKind != JsonValueKind.Array)
            return [];

        foreach (var item in buildsEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("build", out var bEl) && bEl.TryGetInt32(out var bNum))
                builds.Add(bNum);
            else if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var directNum))
                builds.Add(directNum);
        }

        return builds
            .Distinct()
            .OrderByDescending(x => x)
            .Select(x => x.ToString(CultureInfo.InvariantCulture))
            .ToList();
    }

    public static List<string> ParsePurpurBuilds(string json)
    {
        var builds = new List<string>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("builds", out var buildsEl) ||
            buildsEl.ValueKind != JsonValueKind.Object ||
            !buildsEl.TryGetProperty("all", out var allEl) ||
            allEl.ValueKind != JsonValueKind.Array)
        {
            return builds;
        }

        foreach (var item in allEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var s = item.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                    builds.Add(s);
            }
            else if (item.ValueKind == JsonValueKind.Number)
            {
                builds.Add(item.GetRawText());
            }
        }

        return builds
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(x => int.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1)
            .ThenByDescending(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static List<string> ParseFabricGameVersions(string json, bool includeSnapshots = false)
    {
        var results = new List<string>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var version = item.TryGetProperty("version", out var vEl) ? vEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(version))
                continue;

            var stable = !item.TryGetProperty("stable", out var sEl) || sEl.ValueKind != JsonValueKind.False;
            if (!includeSnapshots && !stable)
                continue;

            results.Add(version);
        }

        return results;
    }

    public static List<string> ParseFabricLoaderVersions(string json)
    {
        var results = new List<string>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.TryGetProperty("loader", out var loaderEl) &&
                loaderEl.ValueKind == JsonValueKind.Object &&
                loaderEl.TryGetProperty("version", out var vEl) &&
                vEl.ValueKind == JsonValueKind.String)
            {
                var ver = vEl.GetString();
                if (!string.IsNullOrWhiteSpace(ver))
                    results.Add(ver);
            }
        }

        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string? ParseLatestFabricInstallerVersion(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return null;

        string? firstAny = null;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var version = item.TryGetProperty("version", out var vEl) ? vEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(version))
                continue;

            firstAny ??= version;
            var stable = item.TryGetProperty("stable", out var sEl) && sEl.ValueKind == JsonValueKind.True;
            if (stable)
                return version;
        }

        return firstAny;
    }

    /// <summary>
    /// Parses Forge promotions_slim.json into a map of Minecraft version -> ordered loader versions (recommended first, then latest).
    /// </summary>
    public static Dictionary<string, List<string>> ParseForgePromotions(string json)
    {
        var recommended = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var latest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("promos", out var promosEl) || promosEl.ValueKind != JsonValueKind.Object)
            return new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var prop in promosEl.EnumerateObject())
        {
            var val = prop.Value.GetString();
            if (string.IsNullOrWhiteSpace(val))
                continue;

            if (prop.Name.EndsWith("-recommended", StringComparison.OrdinalIgnoreCase))
            {
                var mc = prop.Name[..^"-recommended".Length];
                recommended[mc] = val;
            }
            else if (prop.Name.EndsWith("-latest", StringComparison.OrdinalIgnoreCase))
            {
                var mc = prop.Name[..^"-latest".Length];
                latest[mc] = val;
            }
        }

        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var allMcVersions = recommended.Keys.Union(latest.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(v => v, VersionStringComparer.Instance);

        foreach (var mc in allMcVersions)
        {
            var list = new List<string>();
            if (recommended.TryGetValue(mc, out var rec))
                list.Add(rec);
            if (latest.TryGetValue(mc, out var lat) && !list.Contains(lat, StringComparer.OrdinalIgnoreCase))
                list.Add(lat);
            result[mc] = list;
        }

        return result;
    }

    public sealed record NeoForgeVersionEntry(string LoaderVersion, string MinecraftVersion, bool IsPreRelease);

    /// <summary>
    /// Parses NeoForge maven-metadata.xml and maps NeoForge loader versions (e.g. 21.1.x -> 1.21.1, 20.4.x -> 1.20.4, 26.1.x -> 26.1)
    /// in newest-first order.
    /// </summary>
    public static List<NeoForgeVersionEntry> ParseNeoForgeMetadata(string xml)
    {
        var doc = XDocument.Parse(xml);
        var versions = doc.Descendants("version")
            .Select(e => e.Value?.Trim())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!)
            .ToList();

        var parsed = new List<NeoForgeVersionEntry>();
        for (var i = versions.Count - 1; i >= 0; i--)
        {
            var loaderVer = versions[i];
            var mcVer = MapNeoForgeToMinecraftVersion(loaderVer);
            if (string.IsNullOrWhiteSpace(mcVer))
                continue;

            var isPre = loaderVer.Contains("-beta", StringComparison.OrdinalIgnoreCase) ||
                        loaderVer.Contains("-alpha", StringComparison.OrdinalIgnoreCase) ||
                        loaderVer.Contains("snapshot", StringComparison.OrdinalIgnoreCase);
            parsed.Add(new NeoForgeVersionEntry(loaderVer, mcVer, isPre));
        }

        return parsed;
    }

    public static string? MapNeoForgeToMinecraftVersion(string neoForgeVersion)
    {
        var match = NeoForgeVersionRegex().Match(neoForgeVersion);
        if (!match.Success)
            return null;

        var major = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var minor = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);

        if (major >= 26)
            return $"{major}.{minor}";

        if (major is >= 20 and <= 25)
            return minor == 0 ? $"1.{major}" : $"1.{major}.{minor}";

        return null;
    }

    private static bool MinecraftVersionsMatch(string candidateMc, string targetMc)
    {
        if (string.Equals(candidateMc, targetMc, StringComparison.OrdinalIgnoreCase))
            return true;

        var cNorm = NormalizeMcVersion(candidateMc);
        var tNorm = NormalizeMcVersion(targetMc);
        return string.Equals(cNorm, tNorm, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeMcVersion(string mc)
    {
        var parts = mc.Split('.');
        if (parts.Length == 3 && parts[2] == "0")
            return $"{parts[0]}.{parts[1]}";
        return mc;
    }

    private static bool IsSnapshotOrPreRelease(string version)
    {
        return version.Contains("-pre", StringComparison.OrdinalIgnoreCase) ||
               version.Contains("-rc", StringComparison.OrdinalIgnoreCase) ||
               version.Contains("-exp", StringComparison.OrdinalIgnoreCase) ||
               version.Contains("snapshot", StringComparison.OrdinalIgnoreCase) ||
               WeeklySnapshotRegex().IsMatch(version);
    }

    private static MinecraftLoaderInstallResult Fail(
        MinecraftLoaderType loader,
        string mc,
        string loaderVersion,
        int recommendedJava,
        string message)
        => new(false, loader, mc, loaderVersion, recommendedJava, message, null);

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup errors for temp files
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }

    private sealed class VersionStringComparer : IComparer<string>
    {
        public static readonly VersionStringComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var xParts = ExtractNumericParts(x);
            var yParts = ExtractNumericParts(y);
            var max = Math.Max(xParts.Length, yParts.Length);
            for (var i = 0; i < max; i++)
            {
                var a = i < xParts.Length ? xParts[i] : 0;
                var b = i < yParts.Length ? yParts[i] : 0;
                var cmp = a.CompareTo(b);
                if (cmp != 0)
                    return cmp;
            }

            return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
        }

        private static int[] ExtractNumericParts(string version)
        {
            var matches = DigitSegmentRegex().Matches(version);
            var parts = new int[matches.Count];
            for (var i = 0; i < matches.Count; i++)
            {
                int.TryParse(matches[i].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parts[i]);
            }
            return parts;
        }
    }

    [GeneratedRegex(@"^(\d+)\.(\d+)\.\d+")]
    private static partial Regex NeoForgeVersionRegex();

    [GeneratedRegex(@"^\d{2}w\d{2}[a-z]$", RegexOptions.IgnoreCase)]
    private static partial Regex WeeklySnapshotRegex();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitSegmentRegex();
}

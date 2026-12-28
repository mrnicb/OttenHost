using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;
using OttenHost.Core;
using OttenHost.Core.Games;
using SystemProcess = System.Diagnostics.Process;

namespace OttenHost.Services.Java;

public sealed record JavaInstallationInfo(int MajorVersion, string JavaExePath, string Source);

/// <summary>
/// Discovers local Java runtimes and automatically downloads and extracts Eclipse Temurin JRE 17, 21, or 25
/// (Windows x64 LTS) to %LocalAppData%\OttenHost\tools\java\jre-&lt;ver&gt; when needed.
/// </summary>
public sealed partial class JavaRuntimeService
{
    public static readonly int[] SupportedLtsVersions = [17, 21, 25];

    private readonly AppPaths _paths;
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _downloadLock = new(1, 1);

    public JavaRuntimeService(AppPaths paths, HttpClient? httpClient = null)
    {
        _paths = paths;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
    }

    public static int RecommendJavaMajorVersion(string? minecraftVersion, string? loader = null)
        => MinecraftLoaderInspector.RecommendJavaMajorVersion(minecraftVersion, loader);

    public static int RecommendJavaMajorVersion(
        string? minecraftVersion,
        string? loader,
        string? installDirectory,
        string? serverName = null)
    {
        if (MinecraftLoaderInspector.RequiresJava25FromDirectory(installDirectory))
            return 25;

        return MinecraftLoaderInspector.RecommendJavaMajorVersion(minecraftVersion, loader, null, serverName);
    }

    public static int? GetJavaMajorVersion(string javaExePath)
        => File.Exists(javaExePath) ? ProbeJavaMajorVersion(javaExePath) : null;

    public string GetManagedJavaDirectory(int majorVersion)
        => Path.Combine(_paths.JavaToolsDir, $"jre-{majorVersion}");

    public string GetManagedJavaExecutable(int majorVersion)
        => Path.Combine(GetManagedJavaDirectory(majorVersion), "bin", "java.exe");

    public static int? ParseJavaMajorVersion(string versionOutput)
    {
        if (string.IsNullOrWhiteSpace(versionOutput))
            return null;

        var m = JavaVersionQuoteRegex().Match(versionOutput);
        if (!m.Success)
            return null;

        var major = int.Parse(m.Groups[1].Value);
        if (major == 1 && m.Groups[2].Success)
            return int.Parse(m.Groups[2].Value);

        return major;
    }

    public List<JavaInstallationInfo> DiscoverLocalJavaInstallations()
    {
        var results = new List<JavaInstallationInfo>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryInspectExe(string? exePath, string source)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return;

            var full = Path.GetFullPath(exePath);
            if (!seenPaths.Add(full))
                return;

            var major = ProbeJavaMajorVersion(full);
            if (major.HasValue)
                results.Add(new JavaInstallationInfo(major.Value, full, source));
        }

        // 1) OttenHost managed JREs
        if (Directory.Exists(_paths.JavaToolsDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(_paths.JavaToolsDir, "jre-*", SearchOption.TopDirectoryOnly))
                TryInspectExe(Path.Combine(dir, "bin", "java.exe"), "OttenHost Managed");
        }

        // 2) JAVA_HOME
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
            TryInspectExe(Path.Combine(javaHome, "bin", "java.exe"), "JAVA_HOME");

        // 3) Standard Windows JDK/JRE vendor locations
        var programRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")
        };

        var vendorSubdirs = new[] { "Eclipse Adoptium", "Java", "Microsoft", "Zulu", "BellSoft", "Amazon Corretto", "Temurin" };
        foreach (var progRoot in programRoots.Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p)))
        {
            foreach (var vendor in vendorSubdirs)
            {
                var vendorDir = Path.Combine(progRoot, vendor);
                if (!Directory.Exists(vendorDir))
                    continue;

                try
                {
                    foreach (var installDir in Directory.EnumerateDirectories(vendorDir))
                        TryInspectExe(Path.Combine(installDir, "bin", "java.exe"), vendor);
                }
                catch { }
            }
        }

        // 4) PATH lookup
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var entry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            TryInspectExe(Path.Combine(entry.Trim(), "java.exe"), "PATH");
        }

        return results
            .OrderByDescending(i => i.Source == "OttenHost Managed")
            .ThenByDescending(i => i.MajorVersion)
            .ToList();
    }

    public Task<string?> FindJavaExecutableAsync(int majorVersion, CancellationToken cancellationToken = default)
        => Task.Run(() => FindJavaExecutable(majorVersion), cancellationToken);

    public string? FindJavaExecutable(int majorVersion)
    {
        var managedExe = GetManagedJavaExecutable(majorVersion);
        if (File.Exists(managedExe))
            return managedExe;

        return DiscoverLocalJavaInstallations()
            .FirstOrDefault(i => i.MajorVersion == majorVersion)
            ?.JavaExePath;
    }

    public async Task<string> EnsureJavaRuntimeAsync(
        int majorVersion,
        IProgress<(double Percent, string Message)>? progress = null,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(async () =>
        {
            if (majorVersion <= 0)
                majorVersion = 21;

            var existing = FindJavaExecutable(majorVersion);
            if (!string.IsNullOrWhiteSpace(existing) && File.Exists(existing))
            {
                progress?.Report((100, $"Java {majorVersion} bereit ({existing})."));
                return existing;
            }

            await _downloadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                existing = FindJavaExecutable(majorVersion);
                if (!string.IsNullOrWhiteSpace(existing) && File.Exists(existing))
                    return existing;

                Directory.CreateDirectory(_paths.JavaToolsDir);
                var targetDir = GetManagedJavaDirectory(majorVersion);
                var stageDir = targetDir + ".staging";
                var zipPath = Path.Combine(_paths.JavaToolsDir, $"temurin-jre-{majorVersion}.zip");

                if (Directory.Exists(stageDir))
                    Directory.Delete(stageDir, recursive: true);
                if (File.Exists(zipPath))
                    File.Delete(zipPath);

                var primaryUrl = BuildAdoptiumDownloadUrl(majorVersion, "jre");
                var fallbackUrl = BuildAdoptiumDownloadUrl(majorVersion, "jdk");

                onLog?.Invoke($"Kein lokales Java {majorVersion} gefunden. Lade Eclipse Temurin {majorVersion} (Windows x64)...");
                progress?.Report((5, $"Lade Eclipse Temurin Java {majorVersion} herunter..."));

                HttpResponseMessage? response = null;
                try
                {
                    response = await _httpClient.GetAsync(primaryUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        response.Dispose();
                        response = await _httpClient.GetAsync(fallbackUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                    }

                    response.EnsureSuccessStatusCode();
                    var totalBytes = response.Content.Headers.ContentLength;
                    await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    await using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    {
                        var buffer = new byte[81920];
                        long readTotal = 0;
                        int read;
                        var lastProgressReportUtc = DateTime.UtcNow;

                        while ((read = await contentStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            readTotal += read;
                            var nowUtc = DateTime.UtcNow;
                            if (totalBytes.HasValue && totalBytes.Value > 0 && (nowUtc - lastProgressReportUtc).TotalMilliseconds >= 150)
                            {
                                lastProgressReportUtc = nowUtc;
                                var pct = 5 + (readTotal * 65.0 / totalBytes.Value);
                                progress?.Report((pct, $"Java {majorVersion} Download: {readTotal / 1024.0 / 1024.0:F1} MB"));
                            }
                        }
                    }
                }
                finally
                {
                    response?.Dispose();
                }

                onLog?.Invoke($"Entpacke Java {majorVersion} nach {targetDir}...");
                progress?.Report((75, $"Entpacke Java {majorVersion}..."));

                Directory.CreateDirectory(stageDir);
                ZipFile.ExtractToDirectory(zipPath, stageDir, overwriteFiles: true);
                File.Delete(zipPath);

                // Adoptium archives contain a single top-level directory (e.g. jdk-21.0.5+11-jre)
                var extractedDirs = Directory.GetDirectories(stageDir);
                var sourceRoot = extractedDirs.Length == 1 ? extractedDirs[0] : stageDir;

                if (Directory.Exists(targetDir))
                    Directory.Delete(targetDir, recursive: true);

                Directory.Move(sourceRoot, targetDir);
                if (Directory.Exists(stageDir))
                    Directory.Delete(stageDir, recursive: true);

                var finalExe = GetManagedJavaExecutable(majorVersion);
                if (!File.Exists(finalExe))
                    throw new FileNotFoundException($"Entpackte Java-Runtime enthält keine bin\\java.exe unter {targetDir}.", finalExe);

                onLog?.Invoke($"Java {majorVersion} erfolgreich installiert: {finalExe}");
                progress?.Report((100, $"Java {majorVersion} bereit."));
                return finalExe;
            }
            finally
            {
                _downloadLock.Release();
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public static string BuildAdoptiumDownloadUrl(int majorVersion, string imageType = "jre")
        => $"https://api.adoptium.net/v3/binary/latest/{majorVersion}/ga/windows/x64/{imageType}/hotspot/normal/eclipse";

    private static int? ProbeJavaMajorVersion(string javaExePath)
    {
        SystemProcess? proc = null;
        try
        {
            proc = new SystemProcess
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = javaExePath,
                    Arguments = "-version",
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                }
            };
            if (!proc.Start())
                return null;

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
            var errTask = proc.StandardError.ReadToEndAsync(cts.Token);
            var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);

            var outputs = Task.WhenAll(errTask, outTask).GetAwaiter().GetResult();
            proc.WaitForExit(500);
            return ParseJavaMajorVersion(string.Concat(outputs[0], "\n", outputs[1]));
        }
        catch
        {
            try
            {
                if (proc is not null && !proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best-effort cleanup of timed-out probe process
            }

            return null;
        }
        finally
        {
            proc?.Dispose();
        }
    }

    [GeneratedRegex(@"version\s+""(\d+)(?:\.(\d+))?", RegexOptions.IgnoreCase)]
    private static partial Regex JavaVersionQuoteRegex();
}

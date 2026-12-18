using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OttenHost.Services.Updates;

public sealed class AppUpdateInfo
{
    public string CurrentVersion { get; init; } = string.Empty;
    public string LatestVersion { get; init; } = string.Empty;
    public string TagName { get; init; } = string.Empty;
    public string ReleaseName { get; init; } = string.Empty;
    public string ReleaseNotes { get; init; } = string.Empty;
    public string ReleaseUrl { get; init; } = string.Empty;
    public string ExeDownloadUrl { get; init; } = string.Empty;
    public string ChecksumsDownloadUrl { get; init; } = string.Empty;
    public bool IsUpdateAvailable { get; init; }
}

public sealed class AppUpdateDownloadResult
{
    public string StagedExePath { get; init; } = string.Empty;
    public string ExpectedSha256 { get; init; } = string.Empty;
    public string ActualSha256 { get; init; } = string.Empty;
    public bool Verified { get; init; }
}

/// <summary>
/// Checks GitHub Releases for newer OttenHost versions, downloads OttenHost.exe + SHA256SUMS.txt,
/// verifies the SHA-256 hash, and launches a clean restart replacement script.
/// </summary>
public sealed partial class AppUpdateService
{
    public const string DefaultRepository = "mrnicb/OttenHost";
    public static readonly TimeSpan AutoCheckCooldown = TimeSpan.FromHours(6);
    private const string ExeAssetName = "OttenHost.exe";
    private const string ChecksumsAssetName = "SHA256SUMS.txt";

    private readonly HttpClient _httpClient;

    public AppUpdateService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public static string ResolveRepository(string? repositoryOverride)
    {
        if (string.IsNullOrWhiteSpace(repositoryOverride))
            return DefaultRepository;

        var trimmed = repositoryOverride.Trim().Trim('/');
        return trimmed.Contains('/') ? trimmed : DefaultRepository;
    }

    public static bool ShouldRunAutoUpdateCheck(DateTimeOffset? lastCheckUtc, DateTimeOffset nowUtc)
        => !lastCheckUtc.HasValue || (nowUtc - lastCheckUtc.Value) >= AutoCheckCooldown;

    public static string GetCurrentAppVersion(Assembly? assembly = null)
    {
        var asm = assembly ?? Assembly.GetEntryAssembly() ?? typeof(AppUpdateService).Assembly;
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            var plusIndex = infoVer.IndexOf('+', StringComparison.Ordinal);
            var clean = (plusIndex >= 0 ? infoVer[..plusIndex] : infoVer).Trim().TrimStart('v', 'V');
            if (!string.IsNullOrWhiteSpace(clean))
                return clean;
        }

        var v = asm.GetName().Version;
        return v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }

    public static string BuildUserAgent(string? currentVersion)
    {
        var ver = string.IsNullOrWhiteSpace(currentVersion)
            ? GetCurrentAppVersion()
            : currentVersion.Trim().TrimStart('v', 'V');
        return $"OttenHost/{ver}";
    }

    public static string FormatReleaseNotesForPlainText(string? markdown, int? maxLines = null)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return string.Empty;

        var normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var rawLines = normalized.Split('\n');
        var cleanedLines = new List<string>(rawLines.Length);
        var lastWasBlank = false;

        foreach (var rawLine in rawLines)
        {
            var line = rawLine.TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
            {
                if (cleanedLines.Count > 0 && !lastWasBlank)
                {
                    cleanedLines.Add(string.Empty);
                    lastWasBlank = true;
                }
                continue;
            }

            // Strip Markdown headings (### Title -> Title)
            line = MarkdownHeadingRegex().Replace(line, string.Empty);

            // Convert list bullets (- item / * item -> • item) keeping leading indentation
            line = MarkdownBulletRegex().Replace(line, "$1• ");

            // Convert inline links [text](url) -> text
            line = MarkdownLinkRegex().Replace(line, "$1");

            // Strip bold markers and inline code backticks
            line = line.Replace("**", string.Empty, StringComparison.Ordinal)
                       .Replace("__", string.Empty, StringComparison.Ordinal)
                       .Replace("`", string.Empty, StringComparison.Ordinal);

            cleanedLines.Add(line);
            lastWasBlank = false;
        }

        while (cleanedLines.Count > 0 && string.IsNullOrEmpty(cleanedLines[^1]))
            cleanedLines.RemoveAt(cleanedLines.Count - 1);

        if (maxLines.HasValue && maxLines.Value > 0 && cleanedLines.Count > maxLines.Value)
        {
            var truncated = cleanedLines.Take(maxLines.Value).ToList();
            while (truncated.Count > 0 && string.IsNullOrEmpty(truncated[^1]))
                truncated.RemoveAt(truncated.Count - 1);
            truncated.Add("… (vollständige Änderungen über „Release Notes“)");
            return string.Join("\n", truncated);
        }

        return string.Join("\n", cleanedLines);
    }

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+")]
    private static partial Regex MarkdownHeadingRegex();

    [GeneratedRegex(@"^(\s*)[-*]\s+")]
    private static partial Regex MarkdownBulletRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex MarkdownLinkRegex();

    public static bool ShouldNotifyUpdate(AppUpdateInfo? info, string? skippedVersion)
    {
        if (info is null || !info.IsUpdateAvailable)
            return false;

        if (string.IsNullOrWhiteSpace(skippedVersion))
            return true;

        var normSkipped = skippedVersion.Trim().TrimStart('v', 'V');
        var normTag = info.TagName.Trim().TrimStart('v', 'V');
        var normLatest = info.LatestVersion.Trim().TrimStart('v', 'V');

        return !string.Equals(normSkipped, normTag, StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(normSkipped, normLatest, StringComparison.OrdinalIgnoreCase);
    }

    public static void CleanupOldExecutable(string? currentExePath, string? updatesStagingDir = null)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(currentExePath))
            {
                var oldPath = currentExePath + ".old";
                if (File.Exists(oldPath))
                    File.Delete(oldPath);
            }
        }
        catch
        {
            // Ignore locked .old cleanup errors
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(updatesStagingDir))
            {
                var scriptPath = Path.Combine(updatesStagingDir, "apply-update.cmd");
                if (File.Exists(scriptPath))
                    File.Delete(scriptPath);
            }
        }
        catch
        {
            // Ignore staging cleanup errors
        }
    }

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim().TrimStart('v', 'V');
        var cutIdx = trimmed.IndexOfAny(['-', '+']);
        if (cutIdx > 0)
            trimmed = trimmed[..cutIdx];

        if (!Version.TryParse(trimmed, out var parsed) || parsed is null)
            return false;

        version = new Version(
            Math.Max(0, parsed.Major),
            Math.Max(0, parsed.Minor),
            parsed.Build >= 0 ? parsed.Build : 0,
            parsed.Revision >= 0 ? parsed.Revision : 0);
        return true;
    }

    public static bool IsNewerVersion(string currentVersion, string latestTag)
    {
        if (!TryParseVersion(currentVersion, out var current) || !TryParseVersion(latestTag, out var latest))
            return false;

        // Normalize Revision when omitted so 0.2.0 matches 0.2.0.0
        var cNorm = new Version(current.Major, current.Minor, Math.Max(0, current.Build), Math.Max(0, current.Revision));
        var lNorm = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build), Math.Max(0, latest.Revision));
        return lNorm > cNorm;
    }

    public static string? ParseExpectedSha256(string? checksumsContent, string targetFileName = ExeAssetName)
    {
        if (string.IsNullOrWhiteSpace(checksumsContent))
            return null;

        foreach (var rawLine in checksumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.StartsWith('#'))
                continue;

            var match = Sha256LineRegex().Match(line);
            if (!match.Success)
                continue;

            var hash = match.Groups["hash"].Value.ToLowerInvariant();
            var file = match.Groups["file"].Value.Trim();
            var fileNameOnly = Path.GetFileName(file);
            if (string.Equals(fileNameOnly, targetFileName, StringComparison.OrdinalIgnoreCase))
                return hash;
        }

        return null;
    }

    public static string ComputeFileSha256Hex(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        var hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifyFileSha256(string filePath, string expectedSha256Hex, out string actualSha256Hex)
    {
        actualSha256Hex = ComputeFileSha256Hex(filePath);
        return string.Equals(actualSha256Hex, expectedSha256Hex.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildReplacementScript(string currentExePath, string stagedExePath, int currentPid)
    {
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("setlocal");
        sb.AppendLine($"set \"TARGET={currentExePath}\"");
        sb.AppendLine($"set \"STAGED={stagedExePath}\"");
        sb.AppendLine($"set \"BACKUP={currentExePath}.old\"");
        sb.AppendLine("set /a WAIT_RETRIES=0");
        sb.AppendLine(":waitloop");
        sb.AppendLine($"tasklist /FI \"PID eq {currentPid}\" 2>NUL | find /I \"{currentPid}\" >NUL");
        sb.AppendLine("if \"%ERRORLEVEL%\"==\"0\" (");
        sb.AppendLine("    set /a WAIT_RETRIES+=1");
        sb.AppendLine("    if %WAIT_RETRIES% GEQ 30 goto replacephase");
        sb.AppendLine("    timeout /t 1 /nobreak >NUL");
        sb.AppendLine("    goto waitloop");
        sb.AppendLine(")");
        sb.AppendLine(":replacephase");
        sb.AppendLine("if exist \"%BACKUP%\" del /F /Q \"%BACKUP%\" >NUL 2>&1");
        sb.AppendLine("set /a MOVE_RETRIES=0");
        sb.AppendLine(":movetarget");
        sb.AppendLine("if exist \"%TARGET%\" move /Y \"%TARGET%\" \"%BACKUP%\" >NUL 2>&1");
        sb.AppendLine("move /Y \"%STAGED%\" \"%TARGET%\" >NUL 2>&1");
        sb.AppendLine("if \"%ERRORLEVEL%\"==\"0\" (");
        sb.AppendLine("    start \"\" \"%TARGET%\"");
        sb.AppendLine("    goto cleanup");
        sb.AppendLine(")");
        sb.AppendLine("set /a MOVE_RETRIES+=1");
        sb.AppendLine("if %MOVE_RETRIES% LSS 5 (");
        sb.AppendLine("    timeout /t 1 /nobreak >NUL");
        sb.AppendLine("    goto movetarget");
        sb.AppendLine(")");
        sb.AppendLine("if exist \"%BACKUP%\" move /Y \"%BACKUP%\" \"%TARGET%\" >NUL 2>&1");
        sb.AppendLine(":cleanup");
        sb.AppendLine("del /F /Q \"%~f0\" >NUL 2>&1");
        return sb.ToString();
    }

    public async Task<AppUpdateInfo> CheckForUpdateAsync(
        string? repositoryOverride,
        string currentVersion,
        CancellationToken cancellationToken = default)
    {
        var cleanRepo = ResolveRepository(repositoryOverride);
        var url = $"https://api.github.com/repos/{cleanRepo}/releases/latest";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd(BuildUserAgent(currentVersion));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? string.Empty : string.Empty;
        var releaseName = root.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? tagName : tagName;
        var notes = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? string.Empty : string.Empty;
        var htmlUrl = root.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() ?? string.Empty : string.Empty;

        var exeUrl = string.Empty;
        var checksumsUrl = string.Empty;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var an) ? an.GetString() ?? string.Empty : string.Empty;
                var dl = asset.TryGetProperty("browser_download_url", out var adl) ? adl.GetString() ?? string.Empty : string.Empty;

                if (string.Equals(name, ExeAssetName, StringComparison.OrdinalIgnoreCase))
                    exeUrl = dl;
                else if (string.Equals(name, ChecksumsAssetName, StringComparison.OrdinalIgnoreCase))
                    checksumsUrl = dl;
            }
        }

        var isNewer = IsNewerVersion(currentVersion, tagName);
        TryParseVersion(tagName, out var parsedLatest);

        return new AppUpdateInfo
        {
            CurrentVersion = currentVersion,
            LatestVersion = parsedLatest.ToString(3),
            TagName = tagName,
            ReleaseName = releaseName,
            ReleaseNotes = notes,
            ReleaseUrl = htmlUrl,
            ExeDownloadUrl = exeUrl,
            ChecksumsDownloadUrl = checksumsUrl,
            IsUpdateAvailable = isNewer
        };
    }

    public async Task<AppUpdateDownloadResult> DownloadAndVerifyUpdateAsync(
        AppUpdateInfo info,
        string stagingDir,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (string.IsNullOrWhiteSpace(info.ExeDownloadUrl))
            throw new InvalidOperationException($"Das GitHub-Release '{info.TagName}' enthält kein Asset '{ExeAssetName}'.");
        if (string.IsNullOrWhiteSpace(info.ChecksumsDownloadUrl))
            throw new InvalidOperationException($"Das GitHub-Release '{info.TagName}' enthält keine Prüfsumme '{ChecksumsAssetName}'.");

        Directory.CreateDirectory(stagingDir);

        var ua = BuildUserAgent(info.CurrentVersion);
        progress?.Report((5, "Lade SHA256SUMS.txt herunter..."));
        using var csReq = new HttpRequestMessage(HttpMethod.Get, info.ChecksumsDownloadUrl);
        csReq.Headers.UserAgent.ParseAdd(ua);
        using var csResp = await _httpClient.SendAsync(csReq, cancellationToken).ConfigureAwait(false);
        csResp.EnsureSuccessStatusCode();
        var checksumsText = await csResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        var expectedHash = ParseExpectedSha256(checksumsText, ExeAssetName)
            ?? throw new InvalidDataException($"Keine gültige SHA-256-Prüfsumme für '{ExeAssetName}' in '{ChecksumsAssetName}' gefunden.");

        var stagedExePath = Path.Combine(stagingDir, $"{ExeAssetName}.new");
        if (File.Exists(stagedExePath))
            File.Delete(stagedExePath);

        progress?.Report((10, "Lade neue OttenHost.exe herunter..."));
        using var dlReq = new HttpRequestMessage(HttpMethod.Get, info.ExeDownloadUrl);
        dlReq.Headers.UserAgent.ParseAdd(ua);
        using var dlResp = await _httpClient.SendAsync(dlReq, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        dlResp.EnsureSuccessStatusCode();

        var totalBytes = dlResp.Content.Headers.ContentLength ?? -1L;
        await using (var src = await dlResp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var dst = new FileStream(stagedExePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;
                if (totalBytes > 0)
                {
                    var pct = 10 + (received * 80.0 / totalBytes);
                    var mbDone = received / (1024.0 * 1024.0);
                    var mbTotal = totalBytes / (1024.0 * 1024.0);
                    progress?.Report((pct, $"Download: {mbDone:F1} / {mbTotal:F1} MB"));
                }
            }
        }

        progress?.Report((95, "Prüfe SHA-256-Signatur..."));
        if (!VerifyFileSha256(stagedExePath, expectedHash, out var actualHash))
        {
            try { File.Delete(stagedExePath); } catch { }
            throw new InvalidDataException($"SHA-256-Prüfung fehlgeschlagen! Erwartet: {expectedHash}, Erhalten: {actualHash}");
        }

        progress?.Report((100, "Update heruntergeladen und verifiziert."));
        return new AppUpdateDownloadResult
        {
            StagedExePath = stagedExePath,
            ExpectedSha256 = expectedHash,
            ActualSha256 = actualHash,
            Verified = true
        };
    }

    public static void LaunchSelfUpdateHelper(string currentExePath, string stagedExePath, int currentPid)
    {
        var stagingDir = Path.GetDirectoryName(stagedExePath) ?? Path.GetTempPath();
        var scriptPath = Path.Combine(stagingDir, "apply-update.cmd");
        var script = BuildReplacementScript(currentExePath, stagedExePath, currentPid);
        File.WriteAllText(scriptPath, script, Encoding.ASCII);

        System.Diagnostics.Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/C \"{scriptPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = stagingDir
        });
    }

    [GeneratedRegex(@"^(?<hash>[A-Fa-f0-9]{64})\s+[* ]?(?<file>.+)$")]
    private static partial Regex Sha256LineRegex();
}

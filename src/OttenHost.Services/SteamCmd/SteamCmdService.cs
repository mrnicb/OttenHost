using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using OttenHost.Core;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.Services.SteamCmd;

public sealed record SteamCmdProgress(
    double Percent,
    string Stage,
    string Message,
    bool IsIndeterminate = false,
    long? BytesDownloaded = null,
    long? BytesTotal = null);

public sealed record UpdateCheckResult(bool UpdateAvailable, string? InstalledBuildId, string? LatestBuildId, string Message);

public sealed partial class SteamCmdService
{
    public const string SteamCmdDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

    private readonly AppPaths _paths;
    private readonly HttpClient _httpClient;
    private readonly Func<double>? _getMaxDownloadSpeedMbPerSec;
    private readonly SemaphoreSlim _steamCmdLock = new(1, 1);

    public SteamCmdService(AppPaths paths, HttpClient? httpClient = null, Func<double>? getMaxDownloadSpeedMbPerSec = null)
    {
        _paths = paths;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _getMaxDownloadSpeedMbPerSec = getMaxDownloadSpeedMbPerSec;
    }

    public static int ConvertMbPerSecToKbps(double mbPerSec)
    {
        if (!double.IsFinite(mbPerSec) || mbPerSec <= 0)
            return 0;

        return Math.Clamp((int)Math.Round(mbPerSec * 8000.0), 80, 10_000_000);
    }

    public static string BuildThrottleArgument(double mbPerSec)
        => $"+set_download_throttle {ConvertMbPerSecToKbps(mbPerSec)} true";

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0)
            bytes = 0;

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024.0 && unit < units.Length - 1)
        {
            value /= 1024.0;
            unit++;
        }

        return unit >= 3
            ? $"{value.ToString("F2", CultureInfo.InvariantCulture)} {units[unit]}"
            : unit >= 1
                ? $"{value.ToString("F1", CultureInfo.InvariantCulture)} {units[unit]}"
                : $"{bytes} B";
    }

    public static SteamCmdProgress? ParseOutputLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;

        var trimmed = line.Trim();

        if (trimmed.Contains("CWorkThreadPool", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("ILocalize::AddFile", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("configstore.cpp", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Redirecting stderr", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Logging directory:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("-- type 'quit'", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (trimmed.Contains("Success! App", StringComparison.OrdinalIgnoreCase) &&
            (trimmed.Contains("fully installed", StringComparison.OrdinalIgnoreCase) ||
             trimmed.Contains("already up to date", StringComparison.OrdinalIgnoreCase)))
        {
            return new SteamCmdProgress(100, "Fertig", trimmed, IsIndeterminate: false);
        }

        var stateMatch = UpdateStateRegex().Match(trimmed);
        if (stateMatch.Success)
        {
            var rawPhase = stateMatch.Groups[1].Value.Trim();
            var stage = MapPhaseToStage(rawPhase);

            var pctMatch = ProgressPercentRegex().Match(trimmed);
            if (pctMatch.Success && double.TryParse(pctMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
            {
                pct = Math.Clamp(pct, 0, 100);
                long? doneBytes = null;
                long? totalBytes = null;
                var bytesMatch = ProgressBytesRegex().Match(trimmed);
                if (bytesMatch.Success &&
                    long.TryParse(bytesMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var done) &&
                    long.TryParse(bytesMatch.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var total))
                {
                    doneBytes = done;
                    totalBytes = total;
                }

                var isZeroIndeterminate = pct <= 0.001 && (!totalBytes.HasValue || totalBytes.Value <= 0 || (doneBytes ?? 0) <= 0);
                if (isZeroIndeterminate)
                {
                    var waitMessage = stage switch
                    {
                        "Konfiguriere" => "Konfiguriere Update...",
                        "Speicher reservieren" => "Speicherplatz wird reserviert...",
                        "Download" => totalBytes is > 0 ? $"Download wird gestartet ({FormatBytes(totalBytes.Value)})..." : "Download wird gestartet...",
                        "Verifiziere" => "Dateien werden überprüft...",
                        "Entpacken" => "Dateien werden entpackt...",
                        "Abschließen" => "Installation wird abgeschlossen...",
                        _ => trimmed
                    };
                    return new SteamCmdProgress(0, stage, waitMessage, IsIndeterminate: true, doneBytes, totalBytes);
                }

                var msg = totalBytes is > 0 && doneBytes.HasValue
                    ? $"{pct.ToString("F1", CultureInfo.InvariantCulture)} % ({FormatBytes(doneBytes.Value)} / {FormatBytes(totalBytes.Value)})"
                    : $"{pct.ToString("F1", CultureInfo.InvariantCulture)} % – {trimmed}";

                return new SteamCmdProgress(pct, stage, msg, IsIndeterminate: false, doneBytes, totalBytes);
            }

            return new SteamCmdProgress(0, stage, trimmed, IsIndeterminate: true);
        }

        var genericPctMatch = ProgressPercentRegex().Match(trimmed);
        if (genericPctMatch.Success && double.TryParse(genericPctMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var genericPct))
        {
            genericPct = Math.Clamp(genericPct, 0, 100);
            var stage = MapPhaseToStage(trimmed);
            long? doneBytes = null;
            long? totalBytes = null;
            var bytesMatch = ProgressBytesRegex().Match(trimmed);
            if (bytesMatch.Success &&
                long.TryParse(bytesMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var done) &&
                long.TryParse(bytesMatch.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var total))
            {
                doneBytes = done;
                totalBytes = total;
            }

            if (genericPct <= 0.001 && (!totalBytes.HasValue || totalBytes.Value <= 0 || (doneBytes ?? 0) <= 0))
                return new SteamCmdProgress(0, stage, trimmed, IsIndeterminate: true, doneBytes, totalBytes);

            var msg = totalBytes is > 0 && doneBytes.HasValue
                ? $"{genericPct.ToString("F1", CultureInfo.InvariantCulture)} % ({FormatBytes(doneBytes.Value)} / {FormatBytes(totalBytes.Value)})"
                : $"{genericPct.ToString("F1", CultureInfo.InvariantCulture)} % – {trimmed}";
            return new SteamCmdProgress(genericPct, stage, msg, IsIndeterminate: false, doneBytes, totalBytes);
        }

        var bootDlMatch = BootstrapDownloadRegex().Match(trimmed);
        if (bootDlMatch.Success &&
            double.TryParse(bootDlMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var bootPct))
        {
            var doneKbRaw = bootDlMatch.Groups[2].Value.Replace(",", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal);
            var totalKbRaw = bootDlMatch.Groups[3].Value.Replace(",", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal);
            long? doneB = long.TryParse(doneKbRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dKb) ? dKb * 1024L : null;
            long? totalB = long.TryParse(totalKbRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tKb) ? tKb * 1024L : null;

            var msg = totalB is > 0 && doneB.HasValue
                ? $"SteamCMD-Update: {FormatBytes(doneB.Value)} / {FormatBytes(totalB.Value)}"
                : trimmed;

            return new SteamCmdProgress(Math.Clamp(bootPct, 0, 100), "SteamCMD-Update", msg, IsIndeterminate: bootPct <= 0 && (doneB ?? 0) <= 0, doneB, totalB);
        }

        var bootStepMatch = BootstrapStepRegex().Match(trimmed);
        if (bootStepMatch.Success)
        {
            var stepText = bootStepMatch.Groups[1].Value.Trim();
            if (!string.IsNullOrWhiteSpace(stepText))
                return new SteamCmdProgress(0, "SteamCMD", stepText, IsIndeterminate: true);
        }

        if (BootstrapCheckingRegex().IsMatch(trimmed))
            return new SteamCmdProgress(0, "SteamCMD", trimmed, IsIndeterminate: true);

        if (trimmed.Contains("Loading Steam API", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Connecting anonymously", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Logging in", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Waiting for client config", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Waiting for user info", StringComparison.OrdinalIgnoreCase))
        {
            return new SteamCmdProgress(0, "Verbinde", trimmed, IsIndeterminate: true);
        }

        return null;
    }

    public static SteamCmdProgress? ParseContentLogLine(string? line, int appId)
    {
        if (string.IsNullOrWhiteSpace(line) || appId <= 0)
            return null;

        var appMarker = $"AppID {appId} ";
        if (!line.Contains(appMarker, StringComparison.OrdinalIgnoreCase))
            return null;

        var startedMatch = ContentLogUpdateStartedRegex().Match(line);
        if (startedMatch.Success &&
            int.TryParse(startedMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var startedAppId) &&
            startedAppId == appId &&
            long.TryParse(startedMatch.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var done) &&
            long.TryParse(startedMatch.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var total))
        {
            var msg = total > 0
                ? $"Download gestartet ({FormatBytes(total)})..."
                : "Download gestartet...";
            return new SteamCmdProgress(0, "Download", msg, IsIndeterminate: true, done, total);
        }

        var changedMatch = ContentLogStateChangedRegex().Match(line);
        if (changedMatch.Success &&
            int.TryParse(changedMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var changedAppId) &&
            changedAppId == appId)
        {
            var stateText = changedMatch.Groups[2].Value.Trim();
            if (stateText.Contains("Preallocating", StringComparison.OrdinalIgnoreCase))
                return new SteamCmdProgress(0, "Speicher reservieren", "Speicherplatz wird reserviert...", IsIndeterminate: true);
            if (stateText.Contains("Verifying Installed", StringComparison.OrdinalIgnoreCase))
                return new SteamCmdProgress(0, "Verifiziere", "Installierte Dateien werden geprüft...", IsIndeterminate: true);
            if (stateText.Contains("Downloading", StringComparison.OrdinalIgnoreCase))
                return new SteamCmdProgress(0, "Download", "Download läuft...", IsIndeterminate: true);
            if (stateText.Contains("Staging", StringComparison.OrdinalIgnoreCase))
                return new SteamCmdProgress(0, "Entpacken", "Dateien werden vorbereitet...", IsIndeterminate: true);
            if (stateText.Contains("Committing", StringComparison.OrdinalIgnoreCase))
                return new SteamCmdProgress(0, "Abschließen", "Dateien werden abgeschlossen...", IsIndeterminate: true);
            if (stateText.Contains("Reconfiguring", StringComparison.OrdinalIgnoreCase))
                return new SteamCmdProgress(0, "Konfiguriere", "Update wird konfiguriert...", IsIndeterminate: true);
        }

        return null;
    }

    private static string MapPhaseToStage(string rawPhase)
    {
        if (rawPhase.Contains("verifying", StringComparison.OrdinalIgnoreCase) ||
            rawPhase.Contains("validating", StringComparison.OrdinalIgnoreCase))
            return "Verifiziere";
        if (rawPhase.Contains("downloading", StringComparison.OrdinalIgnoreCase))
            return "Download";
        if (rawPhase.Contains("preallocating", StringComparison.OrdinalIgnoreCase))
            return "Speicher reservieren";
        if (rawPhase.Contains("reconfiguring", StringComparison.OrdinalIgnoreCase))
            return "Konfiguriere";
        if (rawPhase.Contains("staging", StringComparison.OrdinalIgnoreCase))
            return "Entpacken";
        if (rawPhase.Contains("committing", StringComparison.OrdinalIgnoreCase))
            return "Abschließen";
        return "Update";
    }

    public bool IsInstalled => File.Exists(_paths.SteamCmdExe);

    public async Task EnsureSteamCmdAsync(
        IProgress<SteamCmdProgress>? progress = null,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        if (IsInstalled)
        {
            progress?.Report(new SteamCmdProgress(100, "Bereit", "SteamCMD ist bereits installiert."));
            return;
        }

        await _steamCmdLock.WaitAsync(cancellationToken);
        try
        {
            if (IsInstalled)
                return;

            _paths.EnsureDirectoriesExist();
            var zipPath = Path.Combine(_paths.SteamCmdDir, "steamcmd.zip");

            onLog?.Invoke($"Lade SteamCMD von {SteamCmdDownloadUrl} herunter...");
            progress?.Report(new SteamCmdProgress(5, "Download", "SteamCMD wird heruntergeladen..."));

            using (var response = await _httpClient.GetAsync(SteamCmdDownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                var totalBytes = response.Content.Headers.ContentLength;
                await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var fileStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buffer = new byte[81920];
                long readTotal = 0;
                int bytesRead;
                while ((bytesRead = await contentStream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    readTotal += bytesRead;
                    if (totalBytes.HasValue && totalBytes.Value > 0)
                    {
                        var pct = 5 + (readTotal * 45.0 / totalBytes.Value);
                        progress?.Report(new SteamCmdProgress(pct, "Download", $"SteamCMD Download: {readTotal / 1024.0 / 1024.0:F1} MB"));
                    }
                }
            }

            onLog?.Invoke($"Entpacke SteamCMD nach {_paths.SteamCmdDir}...");
            progress?.Report(new SteamCmdProgress(55, "Entpacken", "SteamCMD wird entpackt..."));
            ZipFile.ExtractToDirectory(zipPath, _paths.SteamCmdDir, overwriteFiles: true);
            File.Delete(zipPath);

            onLog?.Invoke("Initialisiere SteamCMD (Erst-Update)...");
            progress?.Report(new SteamCmdProgress(65, "Initialisierung", "SteamCMD führt Erst-Update durch..."));

            await RunSteamCmdProcessAsync("+quit", line =>
            {
                onLog?.Invoke(line);
                var parsed = ParseOutputLine(line);
                if (parsed is not null)
                    progress?.Report(parsed);
            }, cancellationToken);

            progress?.Report(new SteamCmdProgress(100, "Bereit", "SteamCMD erfolgreich eingerichtet."));
        }
        finally
        {
            _steamCmdLock.Release();
        }
    }

    public async Task<bool> InstallOrUpdateServerAsync(
        ServerProfile profile,
        IGameDefinition game,
        bool validate,
        IProgress<SteamCmdProgress>? progress = null,
        Action<string>? onLog = null,
        CancellationToken cancellationToken = default)
    {
        if (!game.UsesSteamCmd || game.SteamAppId <= 0)
        {
            onLog?.Invoke($"{game.DisplayName} nutzt kein SteamCMD (kein Update erforderlich).");
            progress?.Report(new SteamCmdProgress(100, "Übersprungen", $"{game.DisplayName} nutzt kein SteamCMD."));
            return true;
        }

        await EnsureSteamCmdAsync(progress, onLog, cancellationToken);

        Directory.CreateDirectory(profile.InstallDirectory);

        await _steamCmdLock.WaitAsync(cancellationToken);
        try
        {
            var maxSpeedMb = _getMaxDownloadSpeedMbPerSec?.Invoke() ?? 0;
            var throttleKbps = ConvertMbPerSecToKbps(maxSpeedMb);
            var throttleArg = BuildThrottleArgument(maxSpeedMb);
            var betaBranch = game.SupportsBetaBranch && !string.IsNullOrWhiteSpace(profile.SteamBetaBranch)
                ? $" -beta {profile.SteamBetaBranch.Trim()}"
                : string.Empty;
            var validateFlag = validate ? " validate" : string.Empty;
            var args = $"+force_install_dir \"{profile.InstallDirectory}\" +login anonymous {throttleArg} +app_update {game.SteamAppId}{betaBranch}{validateFlag} +quit";

            const int maxAttempts = 2;
            var exitCode = -1;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attemptLines = new List<string>();
                var hasNumericProgress = 0;

                if (attempt == 1)
                {
                    if (throttleKbps > 0)
                        onLog?.Invoke($"Download-Limit aktiv: {maxSpeedMb.ToString("F1", CultureInfo.InvariantCulture)} MB/s ({throttleKbps} Kbps)");
                    onLog?.Invoke($"Starte SteamCMD: {args}");
                    progress?.Report(new SteamCmdProgress(0, "Verbinde", $"Verbinde mit Steam für {game.DisplayName} (App-ID {game.SteamAppId})...", IsIndeterminate: true));
                }
                else
                {
                    onLog?.Invoke($"Temporärer SteamCMD-Fehler erkannt – starte automatischen Wiederholungsversuch ({attempt}/{maxAttempts})...");
                    progress?.Report(new SteamCmdProgress(0, "Wiederholung", $"SteamCMD-Wiederholung ({attempt}/{maxAttempts}) für {game.DisplayName}...", IsIndeterminate: true));
                }

                var contentLogPath = Path.Combine(_paths.SteamCmdDir, "logs", "content_log.txt");
                var contentLogOffset = GetSafeFileLength(contentLogPath);
                using var pollCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var pollTask = PollContentLogAsync(contentLogPath, contentLogOffset, game.SteamAppId, () => Volatile.Read(ref hasNumericProgress) != 0, progress, pollCts.Token);

                try
                {
                    exitCode = await RunSteamCmdProcessAsync(args, line =>
                    {
                        attemptLines.Add(line);
                        onLog?.Invoke(line);
                        var parsed = ParseOutputLine(line);
                        if (parsed is not null)
                        {
                            if (!parsed.IsIndeterminate && parsed.Percent > 0 && parsed.Percent < 100)
                                Volatile.Write(ref hasNumericProgress, 1);
                            else if (parsed.IsIndeterminate && parsed.Stage is "Speicher reservieren" or "Verifiziere" or "Konfiguriere")
                                Volatile.Write(ref hasNumericProgress, 0);

                            progress?.Report(parsed);
                        }
                    }, cancellationToken);
                }
                finally
                {
                    await pollCts.CancelAsync();
                    try { await pollTask; } catch { }
                }

                if (exitCode == 0)
                    break;

                if (attempt < maxAttempts && IsTransientSteamCmdFailure(exitCode, attemptLines))
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
                    continue;
                }

                break;
            }

            var buildId = GetInstalledBuildId(profile.InstallDirectory, game.SteamAppId);
            if (!string.IsNullOrWhiteSpace(buildId))
                profile.InstalledBuildId = buildId;

            if (exitCode == 0)
            {
                progress?.Report(new SteamCmdProgress(100, "Fertig", $"{game.DisplayName} ist aktuell (Build {buildId ?? "?"})."));
                return true;
            }

            onLog?.Invoke($"SteamCMD beendet mit ExitCode {exitCode}.");
            return false;
        }
        finally
        {
            _steamCmdLock.Release();
        }
    }

    public string? GetInstalledBuildId(string installDirectory, int appId)
    {
        if (string.IsNullOrWhiteSpace(installDirectory))
            return null;

        var manifestPath = Path.Combine(installDirectory, "steamapps", $"appmanifest_{appId}.acf");
        if (!File.Exists(manifestPath))
            return null;

        try
        {
            var content = File.ReadAllText(manifestPath);
            var match = BuildIdAcfRegex().Match(content);
            return match.Success ? match.Groups[1].Value.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        ServerProfile profile,
        IGameDefinition game,
        CancellationToken cancellationToken = default)
    {
        if (!game.UsesSteamCmd || game.SteamAppId <= 0)
            return new UpdateCheckResult(false, null, null, $"{game.DisplayName} wird nicht über SteamCMD verwaltet.");

        var installed = GetInstalledBuildId(profile.InstallDirectory, game.SteamAppId) ?? profile.InstalledBuildId;
        if (!IsInstalled)
            return new UpdateCheckResult(false, installed, null, "SteamCMD ist noch nicht eingerichtet.");

        await _steamCmdLock.WaitAsync(cancellationToken);
        try
        {
            var lines = new List<string>();
            var args = $"+login anonymous +app_info_update 1 +app_info_print {game.SteamAppId} +quit";
            await RunSteamCmdProcessAsync(args, line => lines.Add(line), cancellationToken);

            var fullOutput = string.Join('\n', lines);
            var latest = ExtractPublicBuildId(fullOutput);

            if (string.IsNullOrWhiteSpace(latest))
                return new UpdateCheckResult(false, installed, null, "Konnte aktuelle Build-ID nicht aus SteamCMD auslesen.");

            var hasUpdate = !string.IsNullOrWhiteSpace(installed) && !string.Equals(installed, latest, StringComparison.OrdinalIgnoreCase);
            var msg = hasUpdate
                ? $"Update verfügbar: Build {installed} -> {latest}"
                : $"Server ist aktuell (Build {latest}).";

            return new UpdateCheckResult(hasUpdate, installed, latest, msg);
        }
        finally
        {
            _steamCmdLock.Release();
        }
    }

    private async Task<int> RunSteamCmdProcessAsync(string arguments, Action<string> onOutput, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _paths.SteamCmdExe,
            Arguments = arguments,
            WorkingDirectory = _paths.SteamCmdDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var process = new System.Diagnostics.Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) onOutput(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) onOutput(e.Data); };

        if (!process.Start())
            throw new InvalidOperationException("SteamCMD-Prozess konnte nicht gestartet werden.");

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await using var reg = cancellationToken.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });

        await process.WaitForExitAsync(cancellationToken);
        return process.ExitCode;
    }

    public static bool IsTransientSteamCmdFailure(int exitCode, IReadOnlyList<string> outputLines)
    {
        if (exitCode == 0)
            return false;

        if (outputLines is not null && outputLines.Count > 0)
        {
            var joined = string.Join('\n', outputLines);
            if (joined.Contains("Invalid Password", StringComparison.OrdinalIgnoreCase) ||
                joined.Contains("Account Logon Denied", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (joined.Contains("0x202", StringComparison.OrdinalIgnoreCase) ||
                joined.Contains("0x602", StringComparison.OrdinalIgnoreCase) ||
                joined.Contains("0x212", StringComparison.OrdinalIgnoreCase) ||
                joined.Contains("0x402", StringComparison.OrdinalIgnoreCase) ||
                joined.Contains("No Connection", StringComparison.OrdinalIgnoreCase) ||
                joined.Contains("Failed to request App info", StringComparison.OrdinalIgnoreCase) ||
                joined.Contains("Timed out", StringComparison.OrdinalIgnoreCase) ||
                joined.Contains("Timeout", StringComparison.OrdinalIgnoreCase) ||
                joined.Contains("connection reset", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return exitCode is 7 or 8 or 10;
    }

    private static string? ExtractPublicBuildId(string appInfoOutput)
    {
        var branchMatch = PublicBranchRegex().Match(appInfoOutput);
        if (branchMatch.Success)
            return branchMatch.Groups[1].Value.Trim();

        var fallback = BuildIdAcfRegex().Match(appInfoOutput);
        return fallback.Success ? fallback.Groups[1].Value.Trim() : null;
    }

    private static long GetSafeFileLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static async Task PollContentLogAsync(
        string contentLogPath,
        long startOffset,
        int appId,
        Func<bool> hasNumericStdoutProgress,
        IProgress<SteamCmdProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (progress is null)
            return;

        var offset = startOffset;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1500, cancellationToken).ConfigureAwait(false);
                if (!File.Exists(contentLogPath))
                    continue;

                await using var fs = new FileStream(contentLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length < offset)
                    offset = 0;

                if (fs.Length == offset)
                    continue;

                fs.Seek(offset, SeekOrigin.Begin);
                using var reader = new StreamReader(fs);
                string? line;
                while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
                {
                    if (hasNumericStdoutProgress())
                        continue;

                    var parsed = ParseContentLogLine(line, appId);
                    if (parsed is not null)
                        progress.Report(parsed);
                }
                offset = fs.Position;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Best-effort secondary progress source
            }
        }
    }

    [GeneratedRegex(@"Update state\s*\(0x[0-9a-fA-F]+\)\s*([^,]+)", RegexOptions.IgnoreCase)]
    private static partial Regex UpdateStateRegex();

    [GeneratedRegex(@"progress:\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex ProgressPercentRegex();

    [GeneratedRegex(@"\(\s*(\d+)\s*/\s*(\d+)\s*\)")]
    private static partial Regex ProgressBytesRegex();

    [GeneratedRegex(@"^\[\s*(\d+)%\]\s+Downloading update\s*\(([\d,\.]+)\s+of\s+([\d,\.]+)\s*KB\)", RegexOptions.IgnoreCase)]
    private static partial Regex BootstrapDownloadRegex();

    [GeneratedRegex(@"^\[----\]\s*(.+)$")]
    private static partial Regex BootstrapStepRegex();

    [GeneratedRegex(@"^\[\s*0%\]\s*(?:Checking|Suche)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BootstrapCheckingRegex();

    [GeneratedRegex(@"AppID\s+(\d+)\s+update started\s*:\s*download\s+(\d+)/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ContentLogUpdateStartedRegex();

    [GeneratedRegex(@"AppID\s+(\d+)\s+App update changed\s*:\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ContentLogStateChangedRegex();

    [GeneratedRegex(@"""buildid""\s+""(\d+)""", RegexOptions.IgnoreCase)]
    private static partial Regex BuildIdAcfRegex();

    [GeneratedRegex(@"""public""\s*\{[^}]*?""buildid""\s+""(\d+)""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex PublicBranchRegex();
}

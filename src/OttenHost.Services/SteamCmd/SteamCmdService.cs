using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using OttenHost.Core;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.Services.SteamCmd;

public sealed record SteamCmdProgress(double Percent, string Stage, string Message);

public sealed record UpdateCheckResult(bool UpdateAvailable, string? InstalledBuildId, string? LatestBuildId, string Message);

public sealed partial class SteamCmdService
{
    public const string SteamCmdDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

    private readonly AppPaths _paths;
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _steamCmdLock = new(1, 1);

    public SteamCmdService(AppPaths paths, HttpClient? httpClient = null)
    {
        _paths = paths;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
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
            var betaBranch = game.SupportsBetaBranch && !string.IsNullOrWhiteSpace(profile.SteamBetaBranch)
                ? $" -beta {profile.SteamBetaBranch.Trim()}"
                : string.Empty;
            var validateFlag = validate ? " validate" : string.Empty;
            var args = $"+force_install_dir \"{profile.InstallDirectory}\" +login anonymous +app_update {game.SteamAppId}{betaBranch}{validateFlag} +quit";

            const int maxAttempts = 2;
            var exitCode = -1;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attemptLines = new List<string>();

                if (attempt == 1)
                {
                    onLog?.Invoke($"Starte SteamCMD: {args}");
                    progress?.Report(new SteamCmdProgress(0, "SteamCMD", $"Installiere/Aktualisiere {game.DisplayName} (App-ID {game.SteamAppId})..."));
                }
                else
                {
                    onLog?.Invoke($"Temporärer SteamCMD-Fehler erkannt – starte automatischen Wiederholungsversuch ({attempt}/{maxAttempts})...");
                    progress?.Report(new SteamCmdProgress(0, "Wiederholung", $"SteamCMD-Wiederholung ({attempt}/{maxAttempts}) für {game.DisplayName}..."));
                }

                exitCode = await RunSteamCmdProcessAsync(args, line =>
                {
                    attemptLines.Add(line);
                    onLog?.Invoke(line);
                    var pctMatch = ProgressPercentRegex().Match(line);
                    if (pctMatch.Success && double.TryParse(pctMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
                    {
                        var stage = line.Contains("verifying", StringComparison.OrdinalIgnoreCase)
                            ? "Verifiziere"
                            : line.Contains("downloading", StringComparison.OrdinalIgnoreCase)
                                ? "Download"
                                : "Update";
                        progress?.Report(new SteamCmdProgress(Math.Clamp(pct, 0, 100), stage, line.Trim()));
                    }
                }, cancellationToken);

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

    [GeneratedRegex(@"progress:\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex ProgressPercentRegex();

    [GeneratedRegex(@"""buildid""\s+""(\d+)""", RegexOptions.IgnoreCase)]
    private static partial Regex BuildIdAcfRegex();

    [GeneratedRegex(@"""public""\s*\{[^}]*?""buildid""\s+""(\d+)""", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex PublicBranchRegex();
}

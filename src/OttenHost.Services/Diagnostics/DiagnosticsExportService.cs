using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.Services.Storage;

namespace OttenHost.Services.Diagnostics;

/// <summary>
/// Exports a password-free diagnostics ZIP archive (system info, sanitized settings/profiles, port conflicts, recent logs).
/// </summary>
public sealed partial class DiagnosticsExportService
{
    private const string RedactedPlaceholder = "***REDACTED***";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly AppPaths _paths;
    private readonly AppLogService _logService;

    public DiagnosticsExportService(AppPaths paths, AppLogService logService)
    {
        _paths = paths;
        _logService = logService;
    }

    public void CreateDiagnosticsZip(
        string outputZipPath,
        AppSettings settings,
        IEnumerable<ServerProfile> profiles,
        IReadOnlyList<PortConflict> conflicts,
        bool isSteamCmdInstalled,
        string appVersion)
    {
        var outDir = Path.GetDirectoryName(outputZipPath);
        if (!string.IsNullOrWhiteSpace(outDir))
            Directory.CreateDirectory(outDir);

        if (File.Exists(outputZipPath))
            File.Delete(outputZipPath);

        using var archive = ZipFile.Open(outputZipPath, ZipArchiveMode.Create);

        WriteTextEntry(archive, "system-info.txt", BuildSystemInfo(isSteamCmdInstalled, appVersion));
        WriteTextEntry(archive, "settings.sanitized.json", JsonSerializer.Serialize(SanitizeSettings(settings), JsonOptions));
        WriteTextEntry(archive, "profiles.sanitized.json", JsonSerializer.Serialize(profiles.Select(SanitizeProfile).ToList(), JsonOptions));
        WriteTextEntry(archive, "port-conflicts.json", JsonSerializer.Serialize(conflicts, JsonOptions));

        foreach (var logFile in _logService.GetRecentLogFiles(maxFiles: 7))
        {
            try
            {
                using var src = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(src, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var sanitized = SanitizeText(reader.ReadToEnd());
                WriteTextEntry(archive, $"logs/{Path.GetFileName(logFile)}", sanitized);
            }
            catch
            {
                // Skip unreadable log file gracefully
            }
        }
    }

    public static AppSettings SanitizeSettings(AppSettings source)
    {
        var clone = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(source, JsonOptions), JsonOptions) ?? new AppSettings();
        if (!string.IsNullOrWhiteSpace(clone.DiscordWebhook.WebhookUrl))
            clone.DiscordWebhook.WebhookUrl = RedactedPlaceholder;
        if (!string.IsNullOrWhiteSpace(clone.DiscordBot.BotToken))
            clone.DiscordBot.BotToken = RedactedPlaceholder;
        if (!string.IsNullOrWhiteSpace(clone.CurseForgeApiKey))
            clone.CurseForgeApiKey = RedactedPlaceholder;
        return clone;
    }

    public static ServerProfile SanitizeProfile(ServerProfile source)
    {
        var clone = JsonSerializer.Deserialize<ServerProfile>(JsonSerializer.Serialize(source, JsonOptions), JsonOptions) ?? new ServerProfile();
        if (!string.IsNullOrWhiteSpace(clone.AdminPassword))
            clone.AdminPassword = RedactedPlaceholder;
        if (!string.IsNullOrWhiteSpace(clone.ServerPassword))
            clone.ServerPassword = RedactedPlaceholder;
        if (!string.IsNullOrWhiteSpace(clone.SatisfactoryApiToken))
            clone.SatisfactoryApiToken = RedactedPlaceholder;
        if (!string.IsNullOrWhiteSpace(clone.ServerToken))
            clone.ServerToken = RedactedPlaceholder;
        if (!string.IsNullOrWhiteSpace(clone.ExtraLaunchArgs))
        {
            clone.ExtraLaunchArgs = SanitizeText(clone.ExtraLaunchArgs);
        }

        foreach (var key in clone.ExtraProperties.Keys.ToList())
        {
            if ((SecretProtector.IsSecretPropertyKey(key) || SecretProtector.IsProtected(clone.ExtraProperties[key])) &&
                !string.IsNullOrWhiteSpace(clone.ExtraProperties[key]))
            {
                clone.ExtraProperties[key] = RedactedPlaceholder;
            }
        }

        return clone;
    }

    public static string SanitizeText(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var sanitized = JsonSecretFieldRegex().Replace(input, $"$1{RedactedPlaceholder}$3");
        sanitized = LaunchPasswordArgRegex().Replace(sanitized, $"$1{RedactedPlaceholder}");
        sanitized = ConnectionStringSecretRegex().Replace(sanitized, $"$1{RedactedPlaceholder}");
        sanitized = DpapiTokenRegex().Replace(sanitized, RedactedPlaceholder);
        return sanitized;
    }

    private string BuildSystemInfo(bool isSteamCmdInstalled, string appVersion)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"App: OttenHost {appVersion}");
        sb.AppendLine($"GeneratedUtc: {DateTimeOffset.UtcNow:O}");
        sb.AppendLine($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"CPUs: {Environment.ProcessorCount}");
        sb.AppendLine($"PortableMode: {_paths.IsPortable}");
        sb.AppendLine($"DataRoot: {_paths.DataRoot}");
        sb.AppendLine($"SteamCmdInstalled: {isSteamCmdInstalled}");
        return sb.ToString();
    }

    private static void WriteTextEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }

    [GeneratedRegex(@"((?:ServerAdminPassword|ServerPassword|AdminPassword|RconPassword|ApiToken|SatisfactoryApiToken|ServerToken)\s*=\s*)([^\s?""]+)", RegexOptions.IgnoreCase)]
    private static partial Regex LaunchPasswordArgRegex();

    [GeneratedRegex(@"(""(?:server-token|serverToken|password|passwd|pass|connectionString|connection_string|adminPassword|serverPassword|apiKey|api_key|botToken|webhookUrl|satisfactoryApiToken)""\s*:\s*"")([^""]+)("")", RegexOptions.IgnoreCase)]
    private static partial Regex JsonSecretFieldRegex();

    [GeneratedRegex(@"((?:^|;)\s*(?:Password|Pwd|Pass)\s*=\s*)([^;""\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ConnectionStringSecretRegex();

    [GeneratedRegex(@"dpapi1:[A-Za-z0-9+/=]+", RegexOptions.IgnoreCase)]
    private static partial Regex DpapiTokenRegex();
}

using System.IO.Compression;
using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.Services.Diagnostics;
using Xunit;

namespace OttenHost.Tests;

public sealed class DiagnosticsExportServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public DiagnosticsExportServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ottenhost-diag-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void CreateDiagnosticsZip_RedactsPasswordsAndTokens_AndIncludesLogs()
    {
        var paths = new AppPaths(explicitDataRoot: _tempRoot);
        var logService = new AppLogService(paths);
        logService.Info("Test", "Diagnostics log test entry");

        var settings = new AppSettings
        {
            CurseForgeApiKey = "CF_SECRET_KEY_999",
            DiscordWebhook = new DiscordWebhookSettings { Enabled = true, WebhookUrl = "https://discord.com/api/webhooks/secret123" },
            DiscordBot = new DiscordBotSettings { Enabled = true, BotToken = "SUPER_SECRET_BOT_TOKEN" }
        };

        var profile = new ServerProfile
        {
            Name = "ASA Cluster 1",
            AdminPassword = "MySecretAdminPassword",
            ServerPassword = "JoinPassword123",
            SatisfactoryApiToken = "SF_BEARER_TOKEN_XYZ",
            ServerToken = "ARCANE_SERVER_TOKEN_777",
            ExtraLaunchArgs = "?ServerAdminPassword=ArgSecretPass ServerToken=InlineTok123 -NoBattlEye"
        };

        var exporter = new DiagnosticsExportService(paths, logService);
        var zipPath = Path.Combine(_tempRoot, "diag.zip");
        exporter.CreateDiagnosticsZip(zipPath, settings, [profile], [], isSteamCmdInstalled: true, appVersion: "v0.2.0");

        Assert.True(File.Exists(zipPath));

        using var archive = ZipFile.OpenRead(zipPath);
        string ReadEntry(string name)
        {
            var e = archive.GetEntry(name);
            Assert.NotNull(e);
            using var sr = new StreamReader(e!.Open());
            return sr.ReadToEnd();
        }

        var settingsJson = ReadEntry("settings.sanitized.json");
        var profilesJson = ReadEntry("profiles.sanitized.json");
        var sysInfo = ReadEntry("system-info.txt");

        Assert.Contains("OttenHost v0.2.0", sysInfo);
        Assert.DoesNotContain("secret123", settingsJson);
        Assert.DoesNotContain("SUPER_SECRET_BOT_TOKEN", settingsJson);
        Assert.DoesNotContain("CF_SECRET_KEY_999", settingsJson);
        Assert.DoesNotContain("MySecretAdminPassword", profilesJson);
        Assert.DoesNotContain("JoinPassword123", profilesJson);
        Assert.DoesNotContain("SF_BEARER_TOKEN_XYZ", profilesJson);
        Assert.DoesNotContain("ARCANE_SERVER_TOKEN_777", profilesJson);
        Assert.DoesNotContain("ArgSecretPass", profilesJson);
        Assert.DoesNotContain("InlineTok123", profilesJson);
        Assert.Contains("***REDACTED***", profilesJson);
        Assert.Contains(archive.Entries, e => e.FullName.StartsWith("logs/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SanitizeText_AndExportedLogs_RedactServerTokenAndMysqlCredentials()
    {
        var paths = new AppPaths(explicitDataRoot: _tempRoot);
        var logService = new AppLogService(paths);

        const string configSnippet = """
        {
          "host": "0.0.0.0",
          "port": 27015,
          "server-token": "HMP_LIVE_TOKEN_999",
          "password": "MySqlSecretPassword",
          "passwd": "AltDbPassword",
          "pass": "ShortPass123",
          "connectionString": "Server=127.0.0.1;Uid=hmp;Pwd=ConnStrSecret!;Database=hmp"
        }
        """;

        var sanitized = DiagnosticsExportService.SanitizeText(configSnippet);
        Assert.DoesNotContain("HMP_LIVE_TOKEN_999", sanitized);
        Assert.DoesNotContain("MySqlSecretPassword", sanitized);
        Assert.DoesNotContain("AltDbPassword", sanitized);
        Assert.DoesNotContain("ShortPass123", sanitized);
        Assert.DoesNotContain("ConnStrSecret!", sanitized);
        Assert.Contains("***REDACTED***", sanitized);

        // Also verify logs written into the diagnostics ZIP are sanitized
        logService.Info("ArcaneMP", """Loaded hmp-mysql.json: {"password": "LogMysqlPassword", "server-token": "LogTokenABC"}""");

        var exporter = new DiagnosticsExportService(paths, logService);
        var zipPath = Path.Combine(_tempRoot, "diag-logs.zip");
        exporter.CreateDiagnosticsZip(zipPath, new AppSettings(), [], [], isSteamCmdInstalled: false, appVersion: "v0.8.0");

        using var archive = ZipFile.OpenRead(zipPath);
        var logEntry = archive.Entries.FirstOrDefault(e => e.FullName.StartsWith("logs/", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(logEntry);
        using var sr = new StreamReader(logEntry!.Open());
        var exportedLog = sr.ReadToEnd();
        Assert.DoesNotContain("LogMysqlPassword", exportedLog);
        Assert.DoesNotContain("LogTokenABC", exportedLog);
        Assert.Contains("***REDACTED***", exportedLog);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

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
            ExtraLaunchArgs = "?ServerAdminPassword=ArgSecretPass -NoBattlEye"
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
        Assert.DoesNotContain("ArgSecretPass", profilesJson);
        Assert.Contains("***REDACTED***", profilesJson);
        Assert.Contains(archive.Entries, e => e.FullName.StartsWith("logs/", StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

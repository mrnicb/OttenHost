using System.Text.Json;
using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.Services.Diagnostics;
using OttenHost.Services.Storage;
using Xunit;

namespace OttenHost.Tests;

public sealed class SecretProtectorTests : IDisposable
{
    private readonly string _tempRoot;

    public SecretProtectorTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ottenhost-secret-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void ProtectAndTryUnprotect_RoundTripsUtf8Secrets_AndIsIdempotent()
    {
        const string plain = "S3cr3t!_Ümläute_🔐";

        var protectedValue = SecretProtector.Protect(plain);
        Assert.True(SecretProtector.IsProtected(protectedValue));
        Assert.StartsWith(SecretProtector.Prefix, protectedValue, StringComparison.Ordinal);
        Assert.DoesNotContain(plain, protectedValue);

        // Idempotent when called on already protected value
        var doubleProtected = SecretProtector.Protect(protectedValue);
        Assert.Equal(protectedValue, doubleProtected);

        // Empty remains empty
        Assert.Equal(string.Empty, SecretProtector.Protect(string.Empty));
        Assert.Equal(string.Empty, SecretProtector.Protect(null));

        Assert.True(SecretProtector.TryUnprotect(protectedValue, out var roundTripped));
        Assert.Equal(plain, roundTripped);

        // Legacy plaintext passes through intact
        Assert.True(SecretProtector.TryUnprotect("legacy-plain", out var legacyOut));
        Assert.Equal("legacy-plain", legacyOut);
    }

    [Theory]
    [InlineData("dpapi1:not-valid-base64!!!")]
    [InlineData("dpapi1:AQIDBAUGBwgJCgsM")]
    [InlineData("dpapi1:")]
    public void TryUnprotect_InvalidOrForeignDpapiPayload_ReturnsFalseWithoutThrowing(string payload)
    {
        var ok = SecretProtector.TryUnprotect(payload, out var result);
        Assert.False(ok);
        Assert.Equal(string.Empty, result);
    }

    [Fact]
    public void JsonDataStore_InstalledMode_EncryptsSecretsOnDisk_AndMigratesLegacyPlaintextOnNextSave()
    {
        var paths = new AppPaths(explicitDataRoot: _tempRoot, forcePortable: false);
        var store = new JsonDataStore(paths);

        // Write legacy plaintext files directly to disk
        File.WriteAllText(paths.SettingsFile, JsonSerializer.Serialize(new AppSettings
        {
            CurseForgeApiKey = "LegacyCFKey",
            DiscordWebhook = new DiscordWebhookSettings { Enabled = true, WebhookUrl = "https://discord.com/api/webhooks/legacy" },
            DiscordBot = new DiscordBotSettings { Enabled = true, BotToken = "LegacyBotToken" }
        }));
        File.WriteAllText(paths.ProfilesFile, JsonSerializer.Serialize(new List<ServerProfile>
        {
            new()
            {
                Id = "srv-1",
                Name = "ASA Migration Test",
                AdminPassword = "LegacyAdminPassword",
                ServerPassword = "LegacyServerPassword",
                SatisfactoryApiToken = "LegacySatToken",
                ExtraProperties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["CustomApiKey"] = "LegacyExtraSecret",
                    ["DisplayNote"] = "NotASecret"
                }
            }
        }));

        // Load migrates transparently into plaintext in memory
        var loadedSettings = store.LoadSettings();
        Assert.Equal("LegacyCFKey", loadedSettings.CurseForgeApiKey);
        Assert.Equal("https://discord.com/api/webhooks/legacy", loadedSettings.DiscordWebhook.WebhookUrl);
        Assert.Equal("LegacyBotToken", loadedSettings.DiscordBot.BotToken);
        Assert.False(loadedSettings.SecretNeedsReentry);

        var loadedProfile = Assert.Single(store.LoadProfiles());
        Assert.Equal("LegacyAdminPassword", loadedProfile.AdminPassword);
        Assert.Equal("LegacyServerPassword", loadedProfile.ServerPassword);
        Assert.Equal("LegacySatToken", loadedProfile.SatisfactoryApiToken);
        Assert.Equal("LegacyExtraSecret", loadedProfile.ExtraProperties["CustomApiKey"]);
        Assert.Equal("NotASecret", loadedProfile.ExtraProperties["DisplayNote"]);
        Assert.False(loadedProfile.SecretNeedsReentry);

        // Save re-encrypts on disk without mutating in-memory objects
        store.SaveSettings(loadedSettings);
        store.SaveProfiles([loadedProfile]);

        Assert.Equal("LegacyCFKey", loadedSettings.CurseForgeApiKey);
        Assert.Equal("LegacyAdminPassword", loadedProfile.AdminPassword);

        var rawSettingsJson = File.ReadAllText(paths.SettingsFile);
        Assert.Contains(SecretProtector.Prefix, rawSettingsJson);
        Assert.DoesNotContain("LegacyCFKey", rawSettingsJson);
        Assert.DoesNotContain("webhooks/legacy", rawSettingsJson);
        Assert.DoesNotContain("LegacyBotToken", rawSettingsJson);

        var rawProfilesJson = File.ReadAllText(paths.ProfilesFile);
        Assert.Contains(SecretProtector.Prefix, rawProfilesJson);
        Assert.DoesNotContain("LegacyAdminPassword", rawProfilesJson);
        Assert.DoesNotContain("LegacyServerPassword", rawProfilesJson);
        Assert.DoesNotContain("LegacySatToken", rawProfilesJson);
        Assert.DoesNotContain("LegacyExtraSecret", rawProfilesJson);
        Assert.Contains("NotASecret", rawProfilesJson);

        // Reload gives exact plaintext back
        var reloadedSettings = store.LoadSettings();
        Assert.Equal("LegacyCFKey", reloadedSettings.CurseForgeApiKey);
        Assert.Equal("https://discord.com/api/webhooks/legacy", reloadedSettings.DiscordWebhook.WebhookUrl);
        Assert.Equal("LegacyBotToken", reloadedSettings.DiscordBot.BotToken);

        var reloadedProfile = Assert.Single(store.LoadProfiles());
        Assert.Equal("LegacyAdminPassword", reloadedProfile.AdminPassword);
        Assert.Equal("LegacyServerPassword", reloadedProfile.ServerPassword);
        Assert.Equal("LegacySatToken", reloadedProfile.SatisfactoryApiToken);
        Assert.Equal("LegacyExtraSecret", reloadedProfile.ExtraProperties["CustomApiKey"]);
    }

    [Fact]
    public void JsonDataStore_UndecryptableDpapiPayload_ClearsSecretAndSetsSecretNeedsReentry()
    {
        var paths = new AppPaths(explicitDataRoot: _tempRoot, forcePortable: false);
        var store = new JsonDataStore(paths);

        File.WriteAllText(paths.SettingsFile, JsonSerializer.Serialize(new AppSettings
        {
            CurseForgeApiKey = "dpapi1:AQIDBAUGBwgJCgsM",
            AutoStartStaggerSeconds = 25
        }));
        File.WriteAllText(paths.ProfilesFile, JsonSerializer.Serialize(new List<ServerProfile>
        {
            new()
            {
                Id = "foreign-1",
                Name = "Moved Server",
                AdminPassword = "dpapi1:AQIDBAUGBwgJCgsM",
                GamePort = 7779
            }
        }));

        var settings = store.LoadSettings();
        Assert.True(settings.SecretNeedsReentry);
        Assert.Equal(string.Empty, settings.CurseForgeApiKey);
        Assert.Equal(25, settings.AutoStartStaggerSeconds);

        var profile = Assert.Single(store.LoadProfiles());
        Assert.True(profile.SecretNeedsReentry);
        Assert.Equal(string.Empty, profile.AdminPassword);
        Assert.Equal("Moved Server", profile.Name);
        Assert.Equal(7779, profile.GamePort);
    }

    [Fact]
    public void JsonDataStore_PortableMode_StoresPlaintextWithoutDpapiPrefix()
    {
        var paths = new AppPaths(explicitDataRoot: _tempRoot, forcePortable: true);
        Assert.True(paths.IsPortable);

        var store = new JsonDataStore(paths);
        store.SaveSettings(new AppSettings
        {
            CurseForgeApiKey = "PortableCFKey",
            DiscordBot = new DiscordBotSettings { BotToken = "PortableBotToken" },
            DiscordWebhook = new DiscordWebhookSettings { WebhookUrl = "https://discord.com/api/webhooks/portable" }
        });
        store.SaveProfiles([new ServerProfile
        {
            Id = "port-1",
            Name = "Portable ASA",
            AdminPassword = "PortableAdminPassword"
        }]);

        var rawSettings = File.ReadAllText(paths.SettingsFile);
        var rawProfiles = File.ReadAllText(paths.ProfilesFile);

        Assert.DoesNotContain(SecretProtector.Prefix, rawSettings);
        Assert.Contains("PortableCFKey", rawSettings);
        Assert.Contains("PortableBotToken", rawSettings);
        Assert.DoesNotContain(SecretProtector.Prefix, rawProfiles);
        Assert.Contains("PortableAdminPassword", rawProfiles);
    }

    [Fact]
    public void DiagnosticsExportService_RedactsDpapiProtectedSecrets()
    {
        const string fakeDpapi = "dpapi1:AQIDBAUGBwgJCgsMDQ4PEB==";

        var settings = DiagnosticsExportService.SanitizeSettings(new AppSettings
        {
            CurseForgeApiKey = fakeDpapi,
            DiscordBot = new DiscordBotSettings { BotToken = fakeDpapi },
            DiscordWebhook = new DiscordWebhookSettings { WebhookUrl = fakeDpapi }
        });
        var profile = DiagnosticsExportService.SanitizeProfile(new ServerProfile
        {
            AdminPassword = fakeDpapi,
            ServerPassword = fakeDpapi,
            SatisfactoryApiToken = fakeDpapi,
            ExtraLaunchArgs = $"-custom={fakeDpapi} -log"
        });

        Assert.Equal("***REDACTED***", settings.CurseForgeApiKey);
        Assert.Equal("***REDACTED***", settings.DiscordBot.BotToken);
        Assert.Equal("***REDACTED***", settings.DiscordWebhook.WebhookUrl);
        Assert.Equal("***REDACTED***", profile.AdminPassword);
        Assert.Equal("***REDACTED***", profile.ServerPassword);
        Assert.Equal("***REDACTED***", profile.SatisfactoryApiToken);
        Assert.DoesNotContain(SecretProtector.Prefix, profile.ExtraLaunchArgs);
        Assert.Contains("***REDACTED***", profile.ExtraLaunchArgs);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

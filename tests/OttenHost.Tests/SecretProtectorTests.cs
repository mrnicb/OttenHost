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

        // Load migrates transparently into plaintext in memory AND eagerly encrypts on disk
        var loadedSettings = store.LoadSettings();
        Assert.Equal("LegacyCFKey", loadedSettings.CurseForgeApiKey);
        Assert.Equal("https://discord.com/api/webhooks/legacy", loadedSettings.DiscordWebhook.WebhookUrl);
        Assert.Equal("LegacyBotToken", loadedSettings.DiscordBot.BotToken);
        Assert.False(loadedSettings.SecretNeedsReentry);

        // Immediately after LoadSettings (before explicit SaveSettings), disk must already be encrypted
        var eagerSettingsJson = File.ReadAllText(paths.SettingsFile);
        Assert.Contains(SecretProtector.Prefix, eagerSettingsJson);
        Assert.DoesNotContain("LegacyCFKey", eagerSettingsJson);
        Assert.DoesNotContain("webhooks/legacy", eagerSettingsJson);
        Assert.DoesNotContain("LegacyBotToken", eagerSettingsJson);

        var loadedProfile = Assert.Single(store.LoadProfiles());
        Assert.Equal("LegacyAdminPassword", loadedProfile.AdminPassword);
        Assert.Equal("LegacyServerPassword", loadedProfile.ServerPassword);
        Assert.Equal("LegacySatToken", loadedProfile.SatisfactoryApiToken);
        Assert.Equal("LegacyExtraSecret", loadedProfile.ExtraProperties["CustomApiKey"]);
        Assert.Equal("NotASecret", loadedProfile.ExtraProperties["DisplayNote"]);
        Assert.False(loadedProfile.SecretNeedsReentry);

        var eagerProfilesJson = File.ReadAllText(paths.ProfilesFile);
        Assert.Contains(SecretProtector.Prefix, eagerProfilesJson);
        Assert.DoesNotContain("LegacyAdminPassword", eagerProfilesJson);
        Assert.DoesNotContain("LegacyServerPassword", eagerProfilesJson);
        Assert.DoesNotContain("LegacySatToken", eagerProfilesJson);
        Assert.DoesNotContain("LegacyExtraSecret", eagerProfilesJson);
        Assert.Contains("NotASecret", eagerProfilesJson);

        // Save re-encrypts on disk without mutating in-memory objects
        store.SaveSettings(loadedSettings);
        store.SaveProfiles([loadedProfile]);

        Assert.Equal("LegacyCFKey", loadedSettings.CurseForgeApiKey);
        Assert.Equal("LegacyAdminPassword", loadedProfile.AdminPassword);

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
    public void JsonDataStore_EagerMigration_ReEncryptsLegacyPlaintextBackups()
    {
        var paths = new AppPaths(explicitDataRoot: _tempRoot, forcePortable: false);
        var store = new JsonDataStore(paths);

        var legacyJson = JsonSerializer.Serialize(new List<ServerProfile>
        {
            new() { Id = "bak-1", Name = "Legacy", AdminPassword = "OldBakSecretPassword", ExtraLaunchArgs = "-ServerPassword=OldArgSecret" }
        });
        File.WriteAllText(paths.ProfilesFile, legacyJson);
        File.WriteAllText(paths.ProfilesFile + ".bak1", legacyJson);
        File.WriteAllText(paths.ProfilesFile + ".bak2", legacyJson);
        File.WriteAllText(paths.ProfilesFile + ".bak3", "{ corrupt legacy OldBakSecretPassword");

        var loaded = store.LoadProfiles();
        Assert.Equal("OldBakSecretPassword", Assert.Single(loaded).AdminPassword);
        Assert.Equal("-ServerPassword=OldArgSecret", loaded[0].ExtraLaunchArgs);

        // Primary and readable .bak files must no longer contain plaintext secrets; corrupt .bak3 must be removed
        foreach (var path in new[] { paths.ProfilesFile, paths.ProfilesFile + ".bak1", paths.ProfilesFile + ".bak2" })
        {
            var raw = File.ReadAllText(path);
            Assert.Contains(SecretProtector.Prefix, raw);
            Assert.DoesNotContain("OldBakSecretPassword", raw);
            Assert.DoesNotContain("OldArgSecret", raw);
        }
        Assert.False(File.Exists(paths.ProfilesFile + ".bak3"));
    }

    [Fact]
    public void JsonDataStore_UndecryptableDpapiPayload_PreservesCiphertextUntilNewValueEntered()
    {
        const string foreignBlob = "dpapi1:AQIDBAUGBwgJCgsM";
        var paths = new AppPaths(explicitDataRoot: _tempRoot, forcePortable: false);
        var store = new JsonDataStore(paths);

        File.WriteAllText(paths.SettingsFile, JsonSerializer.Serialize(new AppSettings
        {
            CurseForgeApiKey = foreignBlob,
            AutoStartStaggerSeconds = 25
        }));
        File.WriteAllText(paths.ProfilesFile, JsonSerializer.Serialize(new List<ServerProfile>
        {
            new()
            {
                Id = "foreign-1",
                Name = "Moved Server",
                AdminPassword = foreignBlob,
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

        // Saving WITHOUT re-entering a new value must preserve the original dpapi1: blob non-destructively
        profile.Name = "Moved Server Renamed";
        store.SaveProfiles([profile]);
        store.SaveSettings(settings);

        Assert.True(profile.SecretNeedsReentry);
        Assert.Contains(foreignBlob, File.ReadAllText(paths.ProfilesFile));
        Assert.Contains(foreignBlob, File.ReadAllText(paths.SettingsFile));

        // After reload, flag still persists
        var reloaded = Assert.Single(store.LoadProfiles());
        Assert.True(reloaded.SecretNeedsReentry);
        Assert.Equal(string.Empty, reloaded.AdminPassword);

        // Once user enters a new value and saves, shadow is cleared and new ciphertext is stored
        reloaded.AdminPassword = "BrandNewPassword!";
        store.SaveProfiles([reloaded]);
        Assert.False(reloaded.SecretNeedsReentry);

        var rawAfterUpdate = File.ReadAllText(paths.ProfilesFile);
        Assert.DoesNotContain(foreignBlob, rawAfterUpdate);
        Assert.DoesNotContain("BrandNewPassword!", rawAfterUpdate);
        Assert.Equal("BrandNewPassword!", Assert.Single(store.LoadProfiles()).AdminPassword);
    }

    [Theory]
    [InlineData("ApiKey", true)]
    [InlineData("Custom_Api_Key", true)]
    [InlineData("DbPassword", true)]
    [InlineData("AuthToken", true)]
    [InlineData("ClientSecret", true)]
    [InlineData("WebhookUrl", true)]
    [InlineData("PrimaryKey", false)]
    [InlineData("Hotkey", false)]
    [InlineData("KeyboardLayout", false)]
    [InlineData("KeyMap", false)]
    [InlineData("Monkey", false)]
    public void IsSecretPropertyKey_MatchesOnlyRealSecretNames(string key, bool expected)
    {
        Assert.Equal(expected, SecretProtector.IsSecretPropertyKey(key));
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

using OttenHost.Core;
using OttenHost.Core.Config;
using OttenHost.Core.Games;
using OttenHost.Services.Backup;
using OttenHost.Services.Process;
using OttenHost.Services.SteamCmd;
using OttenHost.Services.Updates;
using Xunit;

namespace OttenHost.Tests;

public sealed class PolishAndStabilityTests
{
    [Fact]
    public void WindowPlacementHelper_KeepsWindowOnVisibleSecondMonitor_AndResetsDisconnectedMonitorToPrimary()
    {
        var primary = new RectBounds(0, 0, 1920, 1040);
        var secondary = new RectBounds(1920, 0, 1920, 1040);

        // On connected 2nd monitor: preserve bounds
        var onSecond = WindowPlacementHelper.ClampToVirtualWorkArea(
            new RectBounds(2100, 120, 1400, 860),
            [primary, secondary],
            primary);
        Assert.Equal(2100, onSecond.Left);
        Assert.Equal(120, onSecond.Top);
        Assert.Equal(1400, onSecond.Width);
        Assert.Equal(860, onSecond.Height);

        // 2nd monitor disconnected: move safely onto primary monitor and enforce min size
        var disconnected = WindowPlacementHelper.ClampToVirtualWorkArea(
            new RectBounds(2400, 100, 800, 500),
            [primary],
            primary,
            minWidth: 1040,
            minHeight: 660);
        Assert.InRange(disconnected.Left, 0, 1920 - 1040);
        Assert.InRange(disconnected.Top, 0, 1040 - 660);
        Assert.Equal(1040, disconnected.Width);
        Assert.Equal(660, disconnected.Height);
    }

    [Fact]
    public void ConfigValidationHelper_ValidatesTypedFieldsAndRawDocuments()
    {
        var portSchema = new ConfigFieldSchema { Key = "QueryPort", DisplayName = "Query Port", FieldType = ConfigFieldType.Int };
        Assert.Null(ConfigValidationHelper.ValidateFieldValue(portSchema, "27015"));
        Assert.NotNull(ConfigValidationHelper.ValidateFieldValue(portSchema, "70000"));
        Assert.NotNull(ConfigValidationHelper.ValidateFieldValue(portSchema, "abc"));

        var floatSchema = new ConfigFieldSchema { Key = "HarvestAmountMultiplier", DisplayName = "Harvest", FieldType = ConfigFieldType.Float };
        Assert.Null(ConfigValidationHelper.ValidateFieldValue(floatSchema, "2.5"));
        var commaMsg = ConfigValidationHelper.ValidateFieldValue(floatSchema, "2,5");
        Assert.NotNull(commaMsg);
        Assert.Contains("Dezimalpunkt", commaMsg);

        Assert.Null(ConfigValidationHelper.ValidateRawDocument(ConfigFormat.XmlServerConfig, "<ServerSettings><property name=\"ServerName\" value=\"Test\" /></ServerSettings>"));
        Assert.NotNull(ConfigValidationHelper.ValidateRawDocument(ConfigFormat.XmlServerConfig, "<ServerSettings><broken></ServerSettings>"));

        Assert.Null(ConfigValidationHelper.ValidateRawDocument(ConfigFormat.PalworldIni, "[/Script/Pal.PalGameWorldSettings]\nOptionSettings=(Difficulty=None,CrossplayPlatforms=(Steam,Xbox))"));
        Assert.NotNull(ConfigValidationHelper.ValidateRawDocument(ConfigFormat.PalworldIni, "[/Script/Pal.PalGameWorldSettings]\nOptionSettings=(Difficulty=None,CrossplayPlatforms=(Steam,Xbox)"));

        Assert.Null(ConfigValidationHelper.ValidateRawDocument(ConfigFormat.Ini, "[ServerSettings]\nMaxPlayers=32\n"));
        Assert.NotNull(ConfigValidationHelper.ValidateRawDocument(ConfigFormat.Ini, "[ServerSettings\nMaxPlayers=32\n"));
    }

    [Fact]
    public void ServerProcessManager_CrashLoopProtectionPausesAfterThreeCrashesInFiveMinutes()
    {
        var crashes = new List<DateTimeOffset>();
        var t0 = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

        Assert.False(ServerProcessManager.ShouldPauseForCrashLoop(crashes, t0));
        Assert.False(ServerProcessManager.ShouldPauseForCrashLoop(crashes, t0.AddMinutes(1)));
        Assert.True(ServerProcessManager.ShouldPauseForCrashLoop(crashes, t0.AddMinutes(3)));

        // Old crashes outside 5-minute window expire cleanly
        var later = t0.AddMinutes(12);
        Assert.False(ServerProcessManager.ShouldPauseForCrashLoop(crashes, later));
        Assert.Single(crashes);
    }

    [Fact]
    public void BackupService_EnsureSufficientDiskSpace_ChecksFreeBytesAndHandlesNullGracefully()
    {
        Assert.Throws<IOException>(() =>
            BackupService.EnsureSufficientDiskSpace(@"C:\Backups", 100L * 1024 * 1024, _ => 20L * 1024 * 1024));

        BackupService.EnsureSufficientDiskSpace(@"C:\Backups", 100L * 1024 * 1024, _ => 500L * 1024 * 1024);
        BackupService.EnsureSufficientDiskSpace(@"\\nas\backups", 100L * 1024 * 1024, _ => null);
    }

    [Fact]
    public void SteamCmdService_IsTransientSteamCmdFailure_DistinguishesTransientVsAuthOrSuccess()
    {
        Assert.False(SteamCmdService.IsTransientSteamCmdFailure(0, ["Success! App '2430930' fully installed."]));
        Assert.True(SteamCmdService.IsTransientSteamCmdFailure(8, ["ERROR! Failed to install app '2430930' (No Connection)"]));
        Assert.True(SteamCmdService.IsTransientSteamCmdFailure(1, ["Error! App '2394010' state is 0x602 after update job."]));
        Assert.False(SteamCmdService.IsTransientSteamCmdFailure(5, ["FAILED with result code 5 (Invalid Password)"]));
    }

    [Fact]
    public void AppUpdateService_ShouldNotifyUpdate_RespectsSkippedVersion_AndScriptHasBoundedRetries()
    {
        var info = new AppUpdateInfo
        {
            CurrentVersion = "v0.2.1",
            LatestVersion = "0.3.0",
            TagName = "v0.3.0",
            IsUpdateAvailable = true
        };

        Assert.True(AppUpdateService.ShouldNotifyUpdate(info, null));
        Assert.False(AppUpdateService.ShouldNotifyUpdate(info, "v0.3.0"));
        Assert.False(AppUpdateService.ShouldNotifyUpdate(info, "0.3.0"));
        Assert.True(AppUpdateService.ShouldNotifyUpdate(info, "v0.2.9"));

        var script = AppUpdateService.BuildReplacementScript(@"C:\Apps\OttenHost.exe", @"C:\Data\updates\OttenHost.exe.new", 1234);
        Assert.Contains("WAIT_RETRIES", script);
        Assert.Contains("MOVE_RETRIES", script);
        Assert.Contains("move /Y \"%BACKUP%\" \"%TARGET%\"", script);
    }

    [Fact]
    public void AppUpdateService_FormatReleaseNotesForPlainText_StripsMarkdownAndTruncates()
    {
        const string markdown = "### Hinzugefügt\n- **Dashboard:** Neue `Sortierung` und [Link](https://example.com)\n- Zeile 2\n- Zeile 3\n- Zeile 4";
        var cleaned = AppUpdateService.FormatReleaseNotesForPlainText(markdown);
        Assert.DoesNotContain("###", cleaned);
        Assert.DoesNotContain("**", cleaned);
        Assert.DoesNotContain("`", cleaned);
        Assert.DoesNotContain("https://example.com", cleaned);
        Assert.Contains("• Dashboard: Neue Sortierung und Link", cleaned);

        var truncated = AppUpdateService.FormatReleaseNotesForPlainText(markdown, maxLines: 2);
        Assert.Contains("… (vollständige Änderungen über „Release Notes“)", truncated);
        Assert.DoesNotContain("Zeile 4", truncated);
    }
}

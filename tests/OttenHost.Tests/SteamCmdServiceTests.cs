using OttenHost.Services.SteamCmd;
using Xunit;

namespace OttenHost.Tests;

public sealed class SteamCmdServiceTests
{
    [Fact]
    public void ParseOutputLine_ParsesDownloadingAndVerifyingWithBytes()
    {
        var dl = SteamCmdService.ParseOutputLine(
            "Update state (0x61) downloading, progress: 42.35 (1234567890 / 2915000000)");
        Assert.NotNull(dl);
        Assert.Equal("Download", dl.Stage);
        Assert.False(dl.IsIndeterminate);
        Assert.Equal(42.35, dl.Percent, precision: 2);
        Assert.Equal(1234567890L, dl.BytesDownloaded);
        Assert.Equal(2915000000L, dl.BytesTotal);
        Assert.Contains("42.4 %", dl.Message);
        Assert.Contains("GB", dl.Message);

        var verify = SteamCmdService.ParseOutputLine(
            "Update state (0x5) verifying install, progress: 88.12 (881200000 / 1000000000)");
        Assert.NotNull(verify);
        Assert.Equal("Verifiziere", verify.Stage);
        Assert.False(verify.IsIndeterminate);
        Assert.Equal(88.12, verify.Percent, precision: 2);
        Assert.Contains("MB", verify.Message);

        var validate = SteamCmdService.ParseOutputLine(
            "Update state (0x5) validating, progress: 15.00 (150 / 1000)");
        Assert.NotNull(validate);
        Assert.Equal("Verifiziere", validate.Stage);
        Assert.False(validate.IsIndeterminate);
        Assert.Equal(15.0, validate.Percent, precision: 2);
    }

    [Fact]
    public void ParseOutputLine_TreatsZeroPercentAndNonNumericPhasesAsIndeterminate()
    {
        var reconf = SteamCmdService.ParseOutputLine(
            "Update state (0x3) reconfiguring, progress: 0.00 (0 / 0)");
        Assert.NotNull(reconf);
        Assert.Equal("Konfiguriere", reconf.Stage);
        Assert.True(reconf.IsIndeterminate);

        var prealloc = SteamCmdService.ParseOutputLine(
            "Update state (0x11) preallocating, progress: 0.00 (0 / 5000000000)");
        Assert.NotNull(prealloc);
        Assert.Equal("Speicher reservieren", prealloc.Stage);
        Assert.True(prealloc.IsIndeterminate);

        var dlStart = SteamCmdService.ParseOutputLine(
            "Update state (0x61) downloading, progress: 0.00 (0 / 24251776)");
        Assert.NotNull(dlStart);
        Assert.Equal("Download", dlStart.Stage);
        Assert.True(dlStart.IsIndeterminate);
        Assert.Contains("MB", dlStart.Message);

        var connect = SteamCmdService.ParseOutputLine("Connecting anonymously to Steam Public...");
        Assert.NotNull(connect);
        Assert.Equal("Verbinde", connect.Stage);
        Assert.True(connect.IsIndeterminate);

        var bootStep = SteamCmdService.ParseOutputLine("[----] Extracting package...");
        Assert.NotNull(bootStep);
        Assert.True(bootStep.IsIndeterminate);
        Assert.Equal("Extracting package...", bootStep.Message);
    }

    [Fact]
    public void ParseOutputLine_ParsesBootstrapperDownloadAndSuccessAndIgnoresNoise()
    {
        var bootDl = SteamCmdService.ParseOutputLine("[ 47%] Downloading update (20,573 of 43,472 KB)...");
        Assert.NotNull(bootDl);
        Assert.Equal("SteamCMD-Update", bootDl.Stage);
        Assert.Equal(47, bootDl.Percent);
        Assert.False(bootDl.IsIndeterminate);
        Assert.Equal(20573L * 1024L, bootDl.BytesDownloaded);
        Assert.Equal(43472L * 1024L, bootDl.BytesTotal);

        var done = SteamCmdService.ParseOutputLine("Success! App '2430930' fully installed.");
        Assert.NotNull(done);
        Assert.Equal(100, done.Percent);
        Assert.Equal("Fertig", done.Stage);
        Assert.False(done.IsIndeterminate);

        Assert.Null(SteamCmdService.ParseOutputLine(""));
        Assert.Null(SteamCmdService.ParseOutputLine("CWorkThreadPool::~CWorkThreadPool: work processing queue not empty"));
        Assert.Null(SteamCmdService.ParseOutputLine("src\\clientdll\\configstore.cpp (423) : GSteamEngine().IsEngineThreadRunning()"));
    }

    [Fact]
    public void ParseContentLogLine_FiltersByAppIdAndMapsPhases()
    {
        var prealloc = SteamCmdService.ParseContentLogLine(
            "[2026-12-18 21:32:52] AppID 2430930 App update changed : Running Update,Preallocating,",
            2430930);
        Assert.NotNull(prealloc);
        Assert.Equal("Speicher reservieren", prealloc.Stage);
        Assert.True(prealloc.IsIndeterminate);

        var started = SteamCmdService.ParseContentLogLine(
            "[2026-12-18 21:32:52] AppID 2430930 update started : download 0/24251776, store 0/0",
            2430930);
        Assert.NotNull(started);
        Assert.Equal("Download", started.Stage);
        Assert.True(started.IsIndeterminate);
        Assert.Equal(24251776L, started.BytesTotal);

        var wrongApp = SteamCmdService.ParseContentLogLine(
            "[2026-12-18 21:32:52] AppID 1007 App update changed : Running Update,Downloading,Staging,",
            2430930);
        Assert.Null(wrongApp);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-5, 0)]
    [InlineData(double.NaN, 0)]
    [InlineData(1, 8000)]
    [InlineData(2.5, 20000)]
    [InlineData(10, 80000)]
    public void ConvertMbPerSecToKbps_AndBuildThrottleArgument_AreAccurate(double mbPerSec, int expectedKbps)
    {
        Assert.Equal(expectedKbps, SteamCmdService.ConvertMbPerSecToKbps(mbPerSec));
        Assert.Equal($"+set_download_throttle {expectedKbps} true", SteamCmdService.BuildThrottleArgument(mbPerSec));
    }

    [Fact]
    public void ProgressTracker_BurstDeliversTrailingHighestValue_AndBlocksRegressionInSamePhase()
    {
        var emitted = new List<SteamCmdProgress>();
        using var tracker = new SteamCmdProgressTracker(p =>
        {
            lock (emitted)
                emitted.Add(p);
        }, TimeSpan.FromMilliseconds(250));

        // Burst within throttle window: 82.3 -> 86.72 -> 87.59
        Assert.True(tracker.TrySubmit(new SteamCmdProgress(82.3, "Download", "82.3 %")));
        Assert.True(tracker.TrySubmit(new SteamCmdProgress(86.72, "Download", "86.7 %")));
        Assert.True(tracker.TrySubmit(new SteamCmdProgress(87.59, "Download", "87.6 %")));

        // Out-of-order lower value or indeterminate event in same phase must be ignored
        Assert.False(tracker.TrySubmit(new SteamCmdProgress(82.3, "Download", "82.3 %")));
        Assert.False(tracker.TrySubmit(new SteamCmdProgress(0, "Download", "Download läuft...", IsIndeterminate: true)));

        // Flush guarantees trailing latest value (87.59 %) is delivered immediately
        tracker.Flush();

        lock (emitted)
        {
            Assert.NotEmpty(emitted);
            Assert.Equal(82.3, emitted[0].Percent, precision: 2);
            Assert.Equal(87.59, emitted[^1].Percent, precision: 2);
            Assert.DoesNotContain(emitted.Skip(1), p => p.Percent < 86.0);
        }

        Assert.NotNull(tracker.LatestAccepted);
        Assert.Equal(87.59, tracker.LatestAccepted.Percent, precision: 2);

        // Fallback source may not roll back from Download to earlier phase
        Assert.False(tracker.TrySubmit(new SteamCmdProgress(0, "Konfiguriere", "Update wird konfiguriert...", IsIndeterminate: true), fromFallbackSource: true));

        // Real stage transition (Download -> Verifiziere) resets monotonicity and emits immediately
        Assert.True(tracker.TrySubmit(new SteamCmdProgress(12.0, "Verifiziere", "12.0 %")));
        lock (emitted)
        {
            Assert.Equal("Verifiziere", emitted[^1].Stage);
            Assert.Equal(12.0, emitted[^1].Percent, precision: 2);
        }
    }

    [Fact]
    public void FormatPercent_IsConsistentAcrossUiAndLogs()
    {
        Assert.Equal("0.0 %", SteamCmdService.FormatPercent(0));
        Assert.Equal("82.3 %", SteamCmdService.FormatPercent(82.3));
        Assert.Equal("87.6 %", SteamCmdService.FormatPercent(87.59));
        Assert.Equal("100 %", SteamCmdService.FormatPercent(99.96));
        Assert.Equal("100 %", SteamCmdService.FormatPercent(100));
    }
}

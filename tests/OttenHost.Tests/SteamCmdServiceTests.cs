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
}

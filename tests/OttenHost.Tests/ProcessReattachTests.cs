using OttenHost.Core.Models;
using OttenHost.Services.Process;
using Xunit;

namespace OttenHost.Tests;

public sealed class ProcessReattachTests
{
    [Fact]
    public void IsTrackedProcessMatch_MatchesSamePidStartTimeAndPath_RejectsPidReuseOrWrongPath()
    {
        var startTime = new DateTime(2026, 12, 18, 8, 30, 0, DateTimeKind.Utc);
        var saved = new TrackedProcessEntry
        {
            ServerId = "pal-1",
            Pid = 4420,
            ExecutablePath = @"D:\Servers\Palworld\Pal\Binaries\Win64\PalServer-Win64-Shipping-Cmd.exe",
            InstallDirectory = @"D:\Servers\Palworld",
            ProcessName = "PalServer-Win64-Shipping-Cmd",
            StartTimeUtcTicks = startTime.Ticks
        };

        // Exact match (within 5s tolerance for clock granularity)
        Assert.True(ServerProcessManager.IsTrackedProcessMatch(
            saved,
            4420,
            @"D:\Servers\Palworld\Pal\Binaries\Win64\PalServer-Win64-Shipping-Cmd.exe",
            startTime.AddMilliseconds(300).Ticks,
            @"D:\Servers\Palworld"));

        // Wrapper-EXE -> child process under the same InstallDirectory with matching start time
        var wrapperSaved = new TrackedProcessEntry
        {
            ServerId = saved.ServerId,
            Pid = saved.Pid,
            ExecutablePath = @"D:\Servers\Palworld\PalServer.exe",
            InstallDirectory = saved.InstallDirectory,
            ProcessName = "PalServer",
            StartTimeUtcTicks = saved.StartTimeUtcTicks
        };
        Assert.True(ServerProcessManager.IsTrackedProcessMatch(
            wrapperSaved,
            4420,
            @"D:\Servers\Palworld\Pal\Binaries\Win64\PalServer-Win64-Shipping-Cmd.exe",
            startTime.Ticks,
            @"D:\Servers\Palworld"));

        // PID reuse protection: StartTime differs by 20 seconds -> must REJECT
        Assert.False(ServerProcessManager.IsTrackedProcessMatch(
            saved,
            4420,
            @"D:\Servers\Palworld\Pal\Binaries\Win64\PalServer-Win64-Shipping-Cmd.exe",
            startTime.AddSeconds(20).Ticks,
            @"D:\Servers\Palworld"));

        // Unrelated executable path with same PID -> must REJECT
        Assert.False(ServerProcessManager.IsTrackedProcessMatch(
            saved,
            4420,
            @"C:\Windows\System32\notepad.exe",
            startTime.Ticks,
            @"D:\Servers\Palworld"));

        // Different PID -> must REJECT
        Assert.False(ServerProcessManager.IsTrackedProcessMatch(
            saved,
            9999,
            saved.ExecutablePath,
            startTime.Ticks,
            @"D:\Servers\Palworld"));
    }
}

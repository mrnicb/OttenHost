using System.Diagnostics;
using OttenHost.Services.Process;
using Xunit;

namespace OttenHost.Tests;

public sealed class ProcessMemoryMetricsTests
{
    [Theory]
    [InlineData(0L, 0.0)]
    [InlineData(-4096L, 0.0)]
    [InlineData(1_048_576L, 1.0)]
    [InlineData(1_572_864L, 1.5)]
    [InlineData(536_870_912L, 512.0)]
    [InlineData(18_097_373_184L, 17_259.0)]
    public void BytesToMegabytes_ConvertsUsingBinaryMiBAndClampsNegatives(long bytes, double expectedMb)
    {
        Assert.Equal(expectedMb, ProcessMemoryMetrics.BytesToMegabytes(bytes));
    }

    [Fact]
    public void SelectProcessMemoryBytes_PrefersPrivateWorkingSetOverTotalWorkingSet()
    {
        const long privateWs = 5_800L * 1024 * 1024;
        const long inflatedTotalWs = 17_259L * 1024 * 1024;

        Assert.Equal(privateWs, ProcessMemoryMetrics.SelectProcessMemoryBytes(privateWs, inflatedTotalWs));
        Assert.Equal(inflatedTotalWs, ProcessMemoryMetrics.SelectProcessMemoryBytes(0, inflatedTotalWs));
        Assert.Equal(0, ProcessMemoryMetrics.SelectProcessMemoryBytes(-1, -10));
    }

    [Fact]
    public void SumUniqueProcessMemoryBytes_DeduplicatesPidsAndIgnoresInvalidEntries()
    {
        var samples = new (int Pid, long MemoryBytes)[]
        {
            (100, 1024),
            (200, 2048),
            (100, 999999), // Duplicate PID must not be added twice
            (0, 5000),     // Invalid PID
            (-5, 5000),    // Invalid PID
            (300, -100),   // Negative value ignored
            (300, 4096)    // First valid non-negative entry for PID 300 counts
        };

        Assert.Equal(1024 + 2048 + 4096, ProcessMemoryMetrics.SumUniqueProcessMemoryBytes(samples));
    }

    [Fact]
    public void CollectUniqueProcessTreePids_HandlesDuplicatesCyclesPidReuseAndExclusions()
    {
        var snapshot = new ProcessParentLink[]
        {
            new(200, 100), // wrapper -> child
            new(200, 100), // duplicate snapshot row
            new(300, 200), // child -> grandchild
            new(100, 300), // cycle back to root
            new(400, 100), // PID reused (started before parent)
            new(500, 100), // excluded server root PID
            new(600, 500), // child of excluded server root PID
            new(100, 100)  // self-link ignored
        };

        var startTimes = new Dictionary<int, long?>
        {
            [100] = new DateTime(2026, 12, 26, 12, 0, 10, DateTimeKind.Utc).Ticks,
            [200] = new DateTime(2026, 12, 26, 12, 0, 11, DateTimeKind.Utc).Ticks,
            [300] = new DateTime(2026, 12, 26, 12, 0, 12, DateTimeKind.Utc).Ticks,
            [400] = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc).Ticks, // older than parent => PID reuse
            [500] = new DateTime(2026, 12, 26, 12, 0, 15, DateTimeKind.Utc).Ticks
        };

        var excluded = new HashSet<int> { 500 };

        var pids = ProcessMemoryMetrics.CollectUniqueProcessTreePids(
            rootPid: 100,
            snapshot,
            pid => startTimes.GetValueOrDefault(pid),
            excluded);

        Assert.Equal([100, 200, 300], pids);
    }

    [Fact]
    public void MeasureProcessTreeMemoryMb_CurrentProcess_ReturnsPositiveRealisticValue()
    {
        using var current = Process.GetCurrentProcess();
        var emptySnapshot = Array.Empty<ProcessParentLink>();

        var measuredMb = ProcessMemoryMetrics.MeasureProcessTreeMemoryMb(current, emptySnapshot);
        Assert.True(measuredMb > 0, $"Expected positive RAM measurement, got {measuredMb} MB.");

        if (OperatingSystem.IsWindows())
        {
            var privateWsBytes = ProcessMemoryMetrics.TryGetWindowsPrivateWorkingSetBytes(current.Id);
            Assert.True(privateWsBytes > 0, "Expected GetProcessMemoryInfo/NtQueryInformationProcess to report PrivateWorkingSetSize > 0 on Windows.");

            var expectedMb = ProcessMemoryMetrics.BytesToMegabytes(privateWsBytes);
            current.Refresh();
            var totalWsMb = ProcessMemoryMetrics.BytesToMegabytes(current.WorkingSet64);

            Assert.InRange(Math.Abs(measuredMb - expectedMb), 0.0, 128.0);
            Assert.True(measuredMb <= totalWsMb + 64.0, $"Measured Private Working Set ({measuredMb} MB) unexpectedly exceeded Total Working Set ({totalWsMb} MB).");
        }
    }
}

using OttenHost.Core.Models;
using Xunit;

namespace OttenHost.Tests;

public sealed class UxMetricsAndFormattingTests
{
    [Theory]
    [InlineData(-1, "0m")]
    [InlineData(-600, "0m")]
    [InlineData(0, "< 1m")]
    [InlineData(1, "< 1m")]
    [InlineData(59, "< 1m")]
    [InlineData(60, "1m")]
    [InlineData(840, "14m")]
    [InlineData(3599, "59m")]
    [InlineData(3600, "1h 0m")]
    [InlineData(8040, "2h 14m")]
    [InlineData(86399, "23h 59m")]
    [InlineData(86400, "1d 0h")]
    [InlineData(273600, "3d 4h")]
    [InlineData(1000000, "11d 13h")]
    public void FormatUptime_FormatsDurationRangesAccurately(int totalSeconds, string expected)
    {
        var formatted = ServerRuntimeState.FormatUptime(TimeSpan.FromSeconds(totalSeconds));
        Assert.Equal(expected, formatted);
    }

    [Fact]
    public void TelemetryStats_Compute_ReturnsNoData_ForNullEmptyOrNonFiniteValues()
    {
        var nullResult = TelemetryStats.Compute(null);
        Assert.False(nullResult.HasData);
        Assert.Equal(0, nullResult.Min);
        Assert.Equal(0, nullResult.Avg);
        Assert.Equal(0, nullResult.Peak);

        var emptyResult = TelemetryStats.Compute([]);
        Assert.False(emptyResult.HasData);

        var nonFiniteResult = TelemetryStats.Compute([double.NaN, double.PositiveInfinity, double.NegativeInfinity]);
        Assert.False(nonFiniteResult.HasData);
    }

    [Fact]
    public void TelemetryStats_Compute_HandlesSingleValue()
    {
        var (hasData, min, avg, peak) = TelemetryStats.Compute([42.5]);
        Assert.True(hasData);
        Assert.Equal(42.5, min, precision: 6);
        Assert.Equal(42.5, avg, precision: 6);
        Assert.Equal(42.5, peak, precision: 6);
    }

    [Fact]
    public void TelemetryStats_Compute_ComputesMinAvgPeak_AndIgnoresNonFiniteEntries()
    {
        var (hasData, min, avg, peak) = TelemetryStats.Compute([10.0, 25.0, double.NaN, 55.0, double.PositiveInfinity, 30.0]);
        Assert.True(hasData);
        Assert.Equal(10.0, min, precision: 6);
        Assert.Equal(30.0, avg, precision: 6);
        Assert.Equal(55.0, peak, precision: 6);
    }

    [Fact]
    public void TelemetryStats_Compute_HandlesZeroValues()
    {
        var (hasData, min, avg, peak) = TelemetryStats.Compute([0.0, 0.0, 0.0]);
        Assert.True(hasData);
        Assert.Equal(0.0, min);
        Assert.Equal(0.0, avg);
        Assert.Equal(0.0, peak);
    }
}

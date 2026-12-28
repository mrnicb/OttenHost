namespace OttenHost.Core.Models;

public sealed class TelemetrySample
{
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public double CpuPercent { get; set; }
    public double MemoryMb { get; set; }
    public int PlayerCount { get; set; }
}

public sealed class TelemetryDailyRecord
{
    public string ServerId { get; set; } = string.Empty;
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public double CpuPercent { get; set; }
    public double MemoryMb { get; set; }
    public int PlayerCount { get; set; }
}

public sealed class OnlinePlayerInfo
{
    public string Name { get; set; } = string.Empty;
    public string PlayerId { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
}

public static class TelemetryStats
{
    public static (bool HasData, double Min, double Avg, double Peak) Compute(IReadOnlyList<double>? values)
    {
        if (values is null || values.Count == 0)
            return (false, 0, 0, 0);

        var min = double.PositiveInfinity;
        var peak = double.NegativeInfinity;
        double sum = 0;
        var count = 0;

        for (var i = 0; i < values.Count; i++)
        {
            var value = values[i];
            if (!double.IsFinite(value))
                continue;

            if (value < min)
                min = value;
            if (value > peak)
                peak = value;

            sum += value;
            count++;
        }

        if (count == 0)
            return (false, 0, 0, 0);

        return (true, min, sum / count, peak);
    }
}

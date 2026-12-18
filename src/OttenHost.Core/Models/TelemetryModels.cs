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

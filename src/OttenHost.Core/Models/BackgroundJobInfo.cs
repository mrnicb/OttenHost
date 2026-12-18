namespace OttenHost.Core.Models;

public enum BackgroundJobStatus
{
    Queued,
    Running,
    Completed,
    Cancelled,
    Failed
}

public sealed class BackgroundJobInfo
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public string Category { get; set; } = "Task";
    public string StatusText { get; set; } = string.Empty;
    public double ProgressPercent { get; set; }
    public bool IsIndeterminate { get; set; }
    public bool IsCancellable { get; set; } = true;
    public BackgroundJobStatus Status { get; set; } = BackgroundJobStatus.Running;
    public string? ErrorMessage { get; set; }
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
}

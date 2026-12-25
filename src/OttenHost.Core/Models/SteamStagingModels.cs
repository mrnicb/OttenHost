namespace OttenHost.Core.Models;

public enum SteamStagingSyncMode
{
    DeltaCopy,
    Hardlink
}

public sealed class SteamStagingState
{
    public int AppId { get; set; }
    public string BetaBranch { get; set; } = string.Empty;
    public string? BuildId { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string SourcePath { get; set; } = string.Empty;
}

public sealed record StagingSyncProgress(
    int ProcessedFiles,
    int TotalFiles,
    string CurrentFile,
    double Percent);

public sealed record StagingSyncSummary(
    int TotalFiles,
    int SyncedFiles,
    int SkippedUnchangedFiles,
    int SkippedProtectedFiles,
    int HardlinkedFiles,
    long BytesCopied,
    string? BuildId);

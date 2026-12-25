namespace OttenHost.Core.Models;

public enum ArchiveFormat
{
    TarZst,
    Zip
}

public enum ArchiveMode
{
    Full,
    Compact
}

public enum ArchiveCompressionPreset
{
    Balanced,
    Maximum
}

public enum ArchiveErrorCode
{
    UnsupportedFormat,
    ServerMustBeOffline,
    AlreadyArchiving,
    InstallDirectoryNotFound,
    ProcessRunningFromDirectory,
    ManifestVerificationFailed,
    ArchiveFileNotFound,
    ManifestMissingOrInvalid,
    DuplicateName,
    InstallPathUsedByActiveProfile,
    InstallPathUsedByTrash,
    ExistingNonEmptyDirectory,
    InvalidTargetPath,
    UnsafePath,
    UnsafeLink
}

public sealed class ServerArchiveException : InvalidOperationException
{
    public ArchiveErrorCode ErrorCode { get; }
    public IReadOnlyList<string> FormatArgs { get; }

    public ServerArchiveException(ArchiveErrorCode errorCode, string fallbackMessage, params string[] formatArgs)
        : base(fallbackMessage)
    {
        ErrorCode = errorCode;
        FormatArgs = formatArgs ?? [];
    }
}

public sealed class ServerArchiveManifest
{
    public string ArchiveId { get; set; } = Guid.NewGuid().ToString("N");
    public string ServerName { get; set; } = string.Empty;
    public string GameId { get; set; } = string.Empty;
    public string GameDisplayName { get; set; } = string.Empty;
    public DateTimeOffset ArchivedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public ArchiveMode Mode { get; set; } = ArchiveMode.Full;
    public ArchiveFormat Format { get; set; } = ArchiveFormat.TarZst;
    public ArchiveCompressionPreset CompressionPreset { get; set; } = ArchiveCompressionPreset.Balanced;
    public string Note { get; set; } = string.Empty;
    public long OriginalSizeBytes { get; set; }
    public long ArchiveSizeBytes { get; set; }
    public string ArchiveFileName { get; set; } = string.Empty;
    public int IncludedFileCount { get; set; }
    public ServerProfile ProfileSnapshot { get; set; } = new();
}

public sealed record ArchiveProgress(
    string Stage,
    string CurrentFile,
    int ProcessedFiles,
    int TotalFiles,
    double Percent,
    bool IsIndeterminate = false);

public sealed record ArchiveResult(
    ServerArchiveManifest Manifest,
    string ArchiveFullPath,
    bool SourceDirectoryDeleted,
    IReadOnlyList<string> Warnings);

public sealed record RestoreArchiveResult(
    ServerProfile RestoredProfile,
    ServerArchiveManifest Manifest,
    string RestoredDirectory,
    bool NeedsSteamCmdUpdate,
    IReadOnlyList<string> Warnings);

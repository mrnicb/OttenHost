namespace OttenHost.Core.Models;

public sealed class TrashedServerEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ServerProfile Profile { get; set; } = new();
    public DateTimeOffset TrashedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool IsInPlaceLinked { get; set; }
    public string PreviousClusterId { get; set; } = string.Empty;
    public string BackupDirectory { get; set; } = string.Empty;
}

public sealed class TrashDeleteResult
{
    public bool ProfileRemoved { get; init; }
    public bool InstallFolderDeleted { get; init; }
    public bool BackupFolderDeleted { get; init; }
    public List<string> Warnings { get; init; } = [];
}

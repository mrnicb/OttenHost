namespace OttenHost.Core.Models;

public sealed class AsaModEntry
{
    public string ModId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string IconUrl { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

public sealed class AsaModMetadata
{
    public string ModId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string IconUrl { get; set; } = string.Empty;
    public string Source { get; set; } = "Offline";
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class MinecraftModFile
{
    public string FileName { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public long SizeBytes { get; set; }
    public DateTimeOffset LastModified { get; set; }
}

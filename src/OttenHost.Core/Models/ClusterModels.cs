namespace OttenHost.Core.Models;

public sealed class ClusterDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Neuer ASA Cluster";
    public string ClusterId { get; set; } = "OttenCluster";
    public string ClusterDirectory { get; set; } = string.Empty;
    public string GameId { get; set; } = "asa";
    public List<string> ServerIds { get; set; } = [];
    public int StartStaggerSeconds { get; set; } = 45;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ClusterSyncDiffItem
{
    public string ServerId { get; set; } = string.Empty;
    public string ServerName { get; set; } = string.Empty;
    public string Scope { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string OldValue { get; set; } = string.Empty;
    public string NewValue { get; set; } = string.Empty;
}

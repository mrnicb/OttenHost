namespace OttenHost.Core.Models;

public enum ServerStatus
{
    Offline,
    Starting,
    Online,
    Stopping,
    Updating,
    Installing,
    Error
}

public sealed class ServerRuntimeState
{
    public string ServerId { get; set; } = string.Empty;
    public ServerStatus Status { get; set; } = ServerStatus.Offline;
    public int? ProcessId { get; set; }
    public double CpuPercent { get; set; }
    public double MemoryMb { get; set; }
    public int? PlayerCount { get; set; }
    public int MaxPlayers { get; set; }
    public bool UpdateAvailable { get; set; }
    public string? LatestBuildId { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? StartedAt { get; set; }

    public static string FormatUptime(TimeSpan uptime)
    {
        if (uptime < TimeSpan.Zero)
            return "0m";

        if (uptime < TimeSpan.FromMinutes(1))
            return "< 1m";

        if (uptime < TimeSpan.FromHours(1))
            return $"{(int)uptime.TotalMinutes}m";

        if (uptime < TimeSpan.FromDays(1))
            return $"{uptime.Hours}h {uptime.Minutes}m";

        return $"{uptime.Days}d {uptime.Hours}h";
    }
}

public sealed class BackupEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ServerId { get; set; } = string.Empty;
    public string ServerName { get; set; } = string.Empty;
    public string GameId { get; set; } = string.Empty;
    public string MapName { get; set; } = string.Empty;
    public bool HasExplicitOwnership { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public long SizeBytes { get; set; }
    public string Trigger { get; set; } = "Manuell";
    public string Note { get; set; } = string.Empty;
}

public sealed class BackupRestoreCheckResult
{
    public string BackupFileName { get; init; } = string.Empty;
    public string? DetectedServerId { get; init; }
    public string? DetectedServerName { get; init; }
    public string? DetectedMapName { get; init; }
    public bool IsMismatch { get; init; }
    public string? MismatchReason { get; init; }
}

public sealed class PortConflict
{
    public string ServerAId { get; set; } = string.Empty;
    public string ServerAName { get; set; } = string.Empty;
    public string ServerBId { get; set; } = string.Empty;
    public string ServerBName { get; set; } = string.Empty;
    public int Port { get; set; }
    public string PortTypeA { get; set; } = string.Empty;
    public string PortTypeB { get; set; } = string.Empty;

    public string Summary =>
        string.Equals(ServerAId, ServerBId, StringComparison.Ordinal)
            ? $"Port {Port} wird innerhalb von \"{ServerAName}\" doppelt genutzt ({PortTypeA} & {PortTypeB})."
            : $"Port {Port} kollidiert zwischen \"{ServerAName}\" ({PortTypeA}) und \"{ServerBName}\" ({PortTypeB}).";
}

public enum LogSource
{
    Stdout,
    Stderr,
    LogFile,
    System,
    Rcon,
    SteamCmd
}

public enum LogLevel
{
    Info,
    Warning,
    Error,
    Command
}

public sealed class LogLine
{
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public LogSource Source { get; set; } = LogSource.System;
    public LogLevel Level { get; set; } = LogLevel.Info;
    public string Message { get; set; } = string.Empty;

    public string Formatted => $"[{Timestamp:HH:mm:ss}] [{Source}] {Message}";
}

public enum ServerImportCopyScope
{
    FullServer,
    SavegamesAndConfigsOnly
}

public sealed class ServerImportCandidate
{
    public string GameId { get; set; } = "asa";
    public string GameDisplayName { get; set; } = "ARK: Survival Ascended";
    public string OriginType { get; set; } = "Ordner"; // ASAM | Steam-Client | Ordner
    public bool IsSteamClientInstall { get; set; }

    public string SourceDirectory { get; set; } = string.Empty;
    public string? DetectedExecutablePath { get; set; }
    public bool HasExecutable => !string.IsNullOrWhiteSpace(DetectedExecutablePath) && File.Exists(DetectedExecutablePath);

    public List<string> ConfigPaths { get; set; } = [];
    public bool UsedDefaultConfigTemplate { get; set; }

    public string? DetectedSaveDirectory { get; set; }
    public List<string> DetectedSaveMaps { get; set; } = [];
    public string? DetectedBackupDirectory { get; set; }

    public string SessionName { get; set; } = string.Empty;
    public string MapName { get; set; } = string.Empty;
    public int GamePort { get; set; } = 7777;
    public int QueryPort { get; set; } = 27015;
    public int RconPort { get; set; } = 27020;
    public int WebAdminPort { get; set; }
    public int RestApiPort { get; set; }
    public int ReliablePort { get; set; }
    public string SteamBetaBranch { get; set; } = string.Empty;
    public string MinecraftVersion { get; set; } = string.Empty;
    public string MinecraftLoader { get; set; } = string.Empty;
    public int JavaMajorVersion { get; set; }
    public int MinRamMb { get; set; } = 2048;
    public int MaxRamMb { get; set; } = 6144;
    public bool EulaAccepted { get; set; }
    public string? SourceZipPath { get; set; }

    public bool RconEnabled { get; set; } = true;
    public bool TelnetEnabled { get; set; }
    public bool RestApiEnabled { get; set; }

    public string AdminPassword { get; set; } = string.Empty;
    public string ServerPassword { get; set; } = string.Empty;
    public int MaxPlayers { get; set; } = 32;
    public string Mods { get; set; } = string.Empty;
    public string ClusterId { get; set; } = string.Empty;
    public string ClusterDirectory { get; set; } = string.Empty;
    public string AltSaveDirectoryName { get; set; } = string.Empty;
    public List<string> Notes { get; set; } = [];
}

public sealed class TrackedProcessEntry
{
    public string ServerId { get; set; } = string.Empty;
    public int Pid { get; set; }
    public string ExecutablePath { get; set; } = string.Empty;
    public string InstallDirectory { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public long StartTimeUtcTicks { get; set; }
}

public sealed record FirewallPortRule(int Port, string Protocol, string Label);

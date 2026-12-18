namespace OttenHost.Core.Models;

public sealed class ServerBlueprint
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string GameId { get; set; } = "asa";
    public List<string> Tags { get; set; } = [];
    public string ModIds { get; set; } = string.Empty;
    public BlueprintProfileOverrides ProfileOverrides { get; set; } = new();
    public Dictionary<string, Dictionary<string, string>> ConfigOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class BlueprintProfileOverrides
{
    public int? MaxPlayers { get; set; }
    public bool? RconEnabled { get; set; }
    public bool? TelnetEnabled { get; set; }
    public bool? RestApiEnabled { get; set; }
    public string? ExtraLaunchArgs { get; set; }
    public bool? AutoRestartOnCrash { get; set; }
    public bool? AutoUpdateOnStart { get; set; }
    public bool? AutoUpdateCheckEnabled { get; set; }
    public bool? ValidateOnUpdate { get; set; }
    public bool? BackupEnabled { get; set; }
    public int? BackupIntervalMinutes { get; set; }
    public int? BackupMaxBackups { get; set; }
    public int? BackupMaxAgeDays { get; set; }
    public bool? BackupOnlyWhenRunning { get; set; }
    public bool? BackupOnStop { get; set; }
    public bool? BackupBeforeUpdate { get; set; }
    public bool? RestartScheduleEnabled { get; set; }
    public string? RestartDailyTimes { get; set; }
}

public sealed class BlueprintCaptureOptions
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
    public bool IncludeMods { get; set; } = true;
    public bool IncludeConfigDiffsFromDefault { get; set; } = true;
    public bool IncludeAutomationAndBackups { get; set; } = true;
    public bool IncludePasswords { get; set; } = false;
}

public sealed class BlueprintDiffItem
{
    public string Scope { get; init; } = string.Empty;
    public string Key { get; init; } = string.Empty;
    public string OldValue { get; init; } = string.Empty;
    public string NewValue { get; init; } = string.Empty;
}

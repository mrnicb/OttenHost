using System.Text.Json.Serialization;

namespace OttenHost.Core.Models;

public sealed class ServerProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Neuer Server";
    public string GameId { get; set; } = "asa";
    public string InstallDirectory { get; set; } = string.Empty;
    public string CustomIconPath { get; set; } = string.Empty;
    public string? ExecutableOverride { get; set; }

    public string MapName { get; set; } = string.Empty;
    public int MaxPlayers { get; set; } = 32;

    public int GamePort { get; set; } = 7777;
    public int QueryPort { get; set; } = 27015;
    public int RconPort { get; set; } = 27020;
    public int WebAdminPort { get; set; } = 0;
    public int RestApiPort { get; set; } = 0;
    public int ReliablePort { get; set; } = 0;
    public int ExternalReliablePort { get; set; } = 0;
    public int HttpStatusPort { get; set; } = 0;
    public string SteamBetaBranch { get; set; } = string.Empty;
    public string SatisfactoryApiToken { get; set; } = string.Empty;
    public string ServerToken { get; set; } = string.Empty;

    public int JavaMajorVersion { get; set; } = 0; // 0 = Auto (17 / 21 / 25 depending on MC version)
    public string JvmPreset { get; set; } = "Default";
    public int MinRamMb { get; set; } = 2048;
    public int MaxRamMb { get; set; } = 6144;
    public bool EulaAccepted { get; set; } = false;
    public string MinecraftVersion { get; set; } = string.Empty;
    public string MinecraftLoader { get; set; } = string.Empty;

    public string AdminPassword { get; set; } = string.Empty;
    public string ServerPassword { get; set; } = string.Empty;

    public bool RconEnabled { get; set; } = true;
    public bool TelnetEnabled { get; set; } = false;
    public bool RestApiEnabled { get; set; } = false;

    public string Mods { get; set; } = string.Empty;
    public List<AsaModEntry> AsaMods { get; set; } = [];
    public string ClusterId { get; set; } = string.Empty;
    public string ClusterDirectory { get; set; } = string.Empty;
    public string AltSaveDirectoryName { get; set; } = string.Empty;

    public string CustomSaveDirectory { get; set; } = string.Empty;
    public string CustomBackupDirectory { get; set; } = string.Empty;
    public string ExtraLaunchArgs { get; set; } = string.Empty;

    public bool AutoRestartOnCrash { get; set; } = true;
    public bool EnableHangWatchdog { get; set; } = false;
    public int HangWatchdogGracePeriodMinutes { get; set; } = 5;
    public int HangWatchdogIntervalSeconds { get; set; } = 60;
    public int HangWatchdogFailureThreshold { get; set; } = 3;
    public bool AutoStartWithApp { get; set; } = false;
    public bool AutoUpdateOnStart { get; set; } = false;
    public bool AutoUpdateCheckEnabled { get; set; } = true;
    public bool ValidateOnUpdate { get; set; } = false;

    public BackupScheduleSettings BackupSchedule { get; set; } = new();
    public RestartScheduleSettings RestartSchedule { get; set; } = new();

    public string? InstalledBuildId { get; set; }
    public bool ImportedFromAsam { get; set; }
    public string ImportSource { get; set; } = string.Empty;
    public bool AllowSteamCmdUpdates { get; set; } = true;
    public bool IsPinned { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Dictionary<string, string> ExtraProperties { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool SecretNeedsReentry { get; set; }

    [JsonIgnore]
    public Dictionary<string, string> ProtectedSecretShadows { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class BackupScheduleSettings
{
    public bool Enabled { get; set; } = true;
    public int IntervalMinutes { get; set; } = 120;
    public int MaxBackups { get; set; } = 10;
    public int MaxAgeDays { get; set; } = 0;
    public bool OnlyWhenRunning { get; set; } = true;
    public bool BackupOnStop { get; set; } = false;
    public bool BackupBeforeUpdate { get; set; } = true;
    public int SaveWaitSeconds { get; set; } = 5;
    public bool UseFixedTimes { get; set; } = false;
    public string FixedTimes { get; set; } = "03:00";
    public List<DayOfWeek> AllowedDays { get; set; } = [];
}

public sealed class RestartScheduleSettings
{
    public bool Enabled { get; set; } = false;
    public string DailyTimes { get; set; } = "04:00";
    public List<int> WarningMinutes { get; set; } = [15, 5, 1];
    public List<DayOfWeek> AllowedDays { get; set; } = [];
    public bool OnlyWhenZeroPlayers { get; set; } = false;
    public int DeferRecheckMinutes { get; set; } = 5;
    public int MaxDeferMinutes { get; set; } = 60;
}

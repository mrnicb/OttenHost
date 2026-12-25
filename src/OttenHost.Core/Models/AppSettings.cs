using System.Text.Json.Serialization;

namespace OttenHost.Core.Models;

public sealed class AppSettings
{
    public bool AutoCheckSteamCmdUpdates { get; set; } = true;
    public int AutoUpdateCheckIntervalMinutes { get; set; } = 60;
    public string? DefaultServersDirectory { get; set; }
    public string? DefaultBackupsDirectory { get; set; }
    public string? DefaultArchivesDirectory { get; set; }
    public bool DefaultValidateOnUpdate { get; set; } = false;
    public double SteamCmdMaxDownloadSpeedMbPerSec { get; set; } = 0;
    public SteamStagingSyncMode SteamStagingSyncMode { get; set; } = SteamStagingSyncMode.DeltaCopy;
    public int GracefulShutdownTimeoutSeconds { get; set; } = 30;
    public bool MinimizeToTray { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public bool StartMinimizedToTray { get; set; } = false;
    public int AutoStartStaggerSeconds { get; set; } = 15;
    public List<string> CollapsedSidebarGames { get; set; } = [];
    public string SelectedDashboardGameTab { get; set; } = "ALL";
    public string DashboardViewMode { get; set; } = "Cards";
    public string CurseForgeApiKey { get; set; } = string.Empty;
    public string GitHubUpdateRepository { get; set; } = string.Empty;
    public bool AutoCheckAppUpdates { get; set; } = true;
    public DateTimeOffset? LastUpdateCheckUtc { get; set; }
    public string SkippedUpdateVersion { get; set; } = string.Empty;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public double SidebarWidth { get; set; } = 264;
    public bool SidebarCollapsed { get; set; }
    public string DashboardSortMode { get; set; } = "OnlineFirst";
    public string UiLanguage { get; set; } = "Auto";
    public AppThemePreset ThemePreset { get; set; } = AppThemePreset.Midnight;
    public CustomThemeColors CustomTheme { get; set; } = new();
    public DiscordWebhookSettings DiscordWebhook { get; set; } = new();
    public DiscordBotSettings DiscordBot { get; set; } = new();

    [JsonIgnore]
    public bool SecretNeedsReentry { get; set; }

    [JsonIgnore]
    public Dictionary<string, string> ProtectedSecretShadows { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class DiscordWebhookSettings
{
    public bool Enabled { get; set; }
    public string WebhookUrl { get; set; } = string.Empty;
    public bool NotifyOnStart { get; set; } = true;
    public bool NotifyOnStop { get; set; } = true;
    public bool NotifyOnCrash { get; set; } = true;
    public bool NotifyOnUpdate { get; set; } = true;
    public bool NotifyOnBackup { get; set; } = false;
}

public sealed class DiscordBotSettings
{
    public bool Enabled { get; set; }
    public string BotToken { get; set; } = string.Empty;
    public string CommandPrefix { get; set; } = "!";
    public string AllowedChannelIds { get; set; } = string.Empty;
    public string AllowedUserIds { get; set; } = string.Empty;
}

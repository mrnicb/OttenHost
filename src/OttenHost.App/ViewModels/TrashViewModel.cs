using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services.Storage;

namespace OttenHost.ViewModels;

public sealed partial class TrashedServerItemViewModel : ObservableObject
{
    public TrashedServerEntry Entry { get; }
    public ServerProfile Profile => Entry.Profile;
    public IGameDefinition? Game { get; }

    public string Id => Entry.Id;
    public string Name => Profile.Name;
    public string GameDisplayName => Game?.DisplayName ?? Profile.GameId;
    public string GameShortName => Game?.ShortName ?? Profile.GameId.ToUpperInvariant();
    public string GameId => Profile.GameId;
    public int SteamClientAppId => Game?.SteamClientAppId ?? 0;
    public string CustomIconPath => Profile.CustomIconPath;
    public string ExecutableRelativePath => !string.IsNullOrWhiteSpace(Profile.ExecutableOverride)
        ? Profile.ExecutableOverride
        : (Game?.ServerExecutableRelativePath ?? string.Empty);
    public string FallbackExecutableRelativePath => Game?.FallbackExecutableRelativePath ?? string.Empty;
    public string GameAccentHex => Game?.AccentHex ?? "#64748B";
    public string GameIconGlyph => Game?.IconGlyph ?? "?";
    public string TrashedAtDisplay => Entry.TrashedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
    public bool IsInPlaceLinked => Entry.IsInPlaceLinked;
    public string ImportModeBadge => IsInPlaceLinked ? Loc.Get("Trash_BadgeLinked") : Loc.Get("Trash_BadgeManaged");
    public string InstallDirectory => Profile.InstallDirectory;
    public string BackupDirectory => Entry.BackupDirectory;
    public string ShortInstallPath => ShortenPath(InstallDirectory);
    public string ShortBackupPath => ShortenPath(BackupDirectory);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallSizeDisplay))]
    private long? _installFolderBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackupSizeDisplay))]
    private long? _backupFolderBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallSizeDisplay))]
    [NotifyPropertyChangedFor(nameof(BackupSizeDisplay))]
    private bool _isCalculatingSize = true;

    public string InstallSizeDisplay => IsCalculatingSize ? Loc.Get("Trash_Calculating") : TrashService.FormatByteSize(InstallFolderBytes);
    public string BackupSizeDisplay => IsCalculatingSize ? Loc.Get("Trash_Calculating") : TrashService.FormatByteSize(BackupFolderBytes);

    public void NotifyLocalized()
    {
        OnPropertyChanged(nameof(ImportModeBadge));
        OnPropertyChanged(nameof(InstallSizeDisplay));
        OnPropertyChanged(nameof(BackupSizeDisplay));
        OnPropertyChanged(nameof(ShortInstallPath));
        OnPropertyChanged(nameof(ShortBackupPath));
    }

    public TrashedServerItemViewModel(TrashedServerEntry entry, IGameDefinition? game)
    {
        Entry = entry;
        Game = game;
    }

    public async Task LoadSizesAsync(TrashService trashService, CancellationToken cancellationToken = default)
    {
        IsCalculatingSize = true;
        try
        {
            var installTask = trashService.CalculateDirectorySizeAsync(InstallDirectory, cancellationToken);
            var backupTask = trashService.CalculateDirectorySizeAsync(BackupDirectory, cancellationToken);
            await Task.WhenAll(installTask, backupTask);

            InstallFolderBytes = await installTask;
            BackupFolderBytes = await backupTask;
        }
        catch (OperationCanceledException)
        {
            // Ignore
        }
        finally
        {
            IsCalculatingSize = false;
        }
    }

    private static string ShortenPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Loc.Get("Trash_NoPath");

        if (path.Length <= 58)
            return path;

        var parts = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (parts.Length >= 4)
            return $@"{parts[0]}\…\{parts[^2]}\{parts[^1]}";

        return "…" + path[^55..];
    }
}

public sealed partial class DashboardGameTabViewModel : ObservableObject
{
    public string GameId { get; }
    public string DisplayName { get; private set; }
    public string ShortName { get; }
    public string AccentHex { get; }
    public bool UsesSteamCmd { get; }

    public void SetDisplayName(string displayName)
    {
        if (DisplayName == displayName)
            return;

        DisplayName = displayName;
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Label));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    private int _serverCount;

    [ObservableProperty] private bool _hasOnlineServer;
    [ObservableProperty] private bool _isSelected;

    public string Label => $"{DisplayName} ({ServerCount})";

    public DashboardGameTabViewModel(
        string gameId,
        string displayName,
        string shortName,
        string accentHex,
        bool usesSteamCmd,
        int serverCount,
        bool hasOnlineServer,
        bool isSelected)
    {
        GameId = gameId;
        DisplayName = displayName;
        ShortName = shortName;
        AccentHex = accentHex;
        UsesSteamCmd = usesSteamCmd;
        _serverCount = serverCount;
        _hasOnlineServer = hasOnlineServer;
        _isSelected = isSelected;
    }
}

using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OttenHost.Services.Artwork;

namespace OttenHost.Controls;

/// <summary>
/// Reusable square icon badge with strict priority:
/// 1. Custom server icon (CustomIconPath)
/// 2. Minecraft server-icon.png (unlocked via BitmapCacheOption.OnLoad)
/// 3. Optional local server executable icon (extracted strictly in-memory, never copied/exported)
/// 4. Crisp WPF vector fallback from GameIcons.xaml
/// Wide Steam store banners are intentionally never shown in this badge.
/// </summary>
public partial class GameIconBadge : UserControl
{
    public static GameArtworkService? ArtworkService
    {
        get => _artworkService;
        set
        {
            if (_artworkService is not null)
                _artworkService.ArtworkUpdated -= OnStaticArtworkUpdated;
            _artworkService = value;
            if (_artworkService is not null)
                _artworkService.ArtworkUpdated += OnStaticArtworkUpdated;
        }
    }

    private static GameArtworkService? _artworkService;
    private static event Action<string>? ArtworkUpdatedBroadcast;
    private static readonly ConcurrentDictionary<string, ImageSource> ExeIconCache = new(StringComparer.OrdinalIgnoreCase);

    public static readonly DependencyProperty GameIdProperty =
        DependencyProperty.Register(nameof(GameId), typeof(string), typeof(GameIconBadge),
            new PropertyMetadata(string.Empty, OnIconInputChanged));

    public static readonly DependencyProperty SteamClientAppIdProperty =
        DependencyProperty.Register(nameof(SteamClientAppId), typeof(int), typeof(GameIconBadge),
            new PropertyMetadata(0, OnIconInputChanged));

    public static readonly DependencyProperty InstallDirectoryProperty =
        DependencyProperty.Register(nameof(InstallDirectory), typeof(string), typeof(GameIconBadge),
            new PropertyMetadata(string.Empty, OnIconInputChanged));

    public static readonly DependencyProperty ExecutableRelativePathProperty =
        DependencyProperty.Register(nameof(ExecutableRelativePath), typeof(string), typeof(GameIconBadge),
            new PropertyMetadata(string.Empty, OnIconInputChanged));

    public static readonly DependencyProperty FallbackExecutableRelativePathProperty =
        DependencyProperty.Register(nameof(FallbackExecutableRelativePath), typeof(string), typeof(GameIconBadge),
            new PropertyMetadata(string.Empty, OnIconInputChanged));

    public static readonly DependencyProperty CustomIconPathProperty =
        DependencyProperty.Register(nameof(CustomIconPath), typeof(string), typeof(GameIconBadge),
            new PropertyMetadata(string.Empty, OnIconInputChanged));

    public static readonly DependencyProperty BadgeSizeProperty =
        DependencyProperty.Register(nameof(BadgeSize), typeof(double), typeof(GameIconBadge),
            new PropertyMetadata(36.0));

    public static readonly DependencyProperty BadgeCornerRadiusProperty =
        DependencyProperty.Register(nameof(BadgeCornerRadius), typeof(CornerRadius), typeof(GameIconBadge),
            new PropertyMetadata(new CornerRadius(9)));

    public string GameId
    {
        get => (string)GetValue(GameIdProperty);
        set => SetValue(GameIdProperty, value);
    }

    public int SteamClientAppId
    {
        get => (int)GetValue(SteamClientAppIdProperty);
        set => SetValue(SteamClientAppIdProperty, value);
    }

    public string InstallDirectory
    {
        get => (string)GetValue(InstallDirectoryProperty);
        set => SetValue(InstallDirectoryProperty, value);
    }

    public string ExecutableRelativePath
    {
        get => (string)GetValue(ExecutableRelativePathProperty);
        set => SetValue(ExecutableRelativePathProperty, value);
    }

    public string FallbackExecutableRelativePath
    {
        get => (string)GetValue(FallbackExecutableRelativePathProperty);
        set => SetValue(FallbackExecutableRelativePathProperty, value);
    }

    public string CustomIconPath
    {
        get => (string)GetValue(CustomIconPathProperty);
        set => SetValue(CustomIconPathProperty, value);
    }

    public double BadgeSize
    {
        get => (double)GetValue(BadgeSizeProperty);
        set => SetValue(BadgeSizeProperty, value);
    }

    public CornerRadius BadgeCornerRadius
    {
        get => (CornerRadius)GetValue(BadgeCornerRadiusProperty);
        set => SetValue(BadgeCornerRadiusProperty, value);
    }

    public GameIconBadge()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ArtworkUpdatedBroadcast -= OnArtworkUpdated;
            ArtworkUpdatedBroadcast += OnArtworkUpdated;
            UpdateIcon();
        };
        Unloaded += (_, _) =>
        {
            ArtworkUpdatedBroadcast -= OnArtworkUpdated;
        };
    }

    private static void OnStaticArtworkUpdated(string key) => ArtworkUpdatedBroadcast?.Invoke(key);

    private static void OnIconInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is GameIconBadge badge)
            badge.UpdateIcon();
    }

    private void OnArtworkUpdated(string key)
    {
        if (!key.StartsWith("custom:", StringComparison.OrdinalIgnoreCase) &&
            !key.StartsWith("icon:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _ = Dispatcher.InvokeAsync(UpdateIcon);
    }

    private void UpdateIcon()
    {
        var service = ArtworkService;
        var resolved = service?.ResolveBadgeIcon(
            GameId,
            SteamClientAppId,
            InstallDirectory,
            ExecutableRelativePath,
            CustomIconPath,
            FallbackExecutableRelativePath);

        if (resolved is { Kind: ResolvedBadgeIconKind.ImageFile, Path: not null } &&
            TryLoadBitmapUnlocked(resolved.Path, out var bitmap))
        {
            IconImage.Source = bitmap;
            IconImage.Stretch = Stretch.UniformToFill;
            return;
        }

        if (resolved is { Kind: ResolvedBadgeIconKind.LocalExecutable, Path: not null } &&
            TryExtractExeIconCached(resolved.Path, out var exeIcon))
        {
            IconImage.Source = exeIcon;
            IconImage.Stretch = Stretch.Uniform;
            return;
        }

        // Crisp WPF vector fallback from GameIcons.xaml.
        IconImage.Source = ResolveVectorFallback(GameId);
        IconImage.Stretch = Stretch.Uniform;
    }

    private static bool TryLoadBitmapUnlocked(string filePath, out BitmapImage? bitmap)
    {
        bitmap = null;
        try
        {
            if (!File.Exists(filePath))
                return false;

            var bytes = File.ReadAllBytes(filePath);
            if (bytes.Length == 0)
                return false;

            using var ms = new MemoryStream(bytes, writable: false);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();
            bitmap = img;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryExtractExeIconCached(string exePath, out ImageSource? iconSource)
    {
        iconSource = null;
        try
        {
            var stamp = File.GetLastWriteTimeUtc(exePath).Ticks;
            var cacheKey = $"{exePath}|{stamp}";
            if (ExeIconCache.TryGetValue(cacheKey, out var cached))
            {
                iconSource = cached;
                return true;
            }

            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
            if (icon is null)
                return false;

            var source = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            ExeIconCache[cacheKey] = source;
            iconSource = source;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private ImageSource? ResolveVectorFallback(string? gameId)
    {
        var key = gameId?.Trim().ToLowerInvariant() switch
        {
            "minecraft" => "GameIcon_Minecraft",
            "asa" => "GameIcon_Asa",
            "palworld" => "GameIcon_Palworld",
            "7dtd" => "GameIcon_7dtd",
            "satisfactory" => "GameIcon_Satisfactory",
            "arcanemp" => "GameIcon_ArcaneMp",
            "valheim" => "GameIcon_Valheim",
            "vrising" => "GameIcon_VRising",
            "projectzomboid" => "GameIcon_ProjectZomboid",
            "enshrouded" => "GameIcon_Enshrouded",
            "rust" => "GameIcon_Rust",
            _ => "GameIcon_Default"
        };

        return TryFindResource(key) as ImageSource ?? TryFindResource("GameIcon_Default") as ImageSource;
    }
}

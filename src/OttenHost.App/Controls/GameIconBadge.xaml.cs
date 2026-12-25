using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OttenHost.Services.Artwork;

namespace OttenHost.Controls;

/// <summary>
/// Reusable icon badge displaying custom server icon, Minecraft server-icon.png,
/// cached Steam artwork (downloaded lazily in background), or a crisp WPF vector fallback.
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

    public static readonly DependencyProperty GameIdProperty =
        DependencyProperty.Register(nameof(GameId), typeof(string), typeof(GameIconBadge),
            new PropertyMetadata(string.Empty, OnIconInputChanged));

    public static readonly DependencyProperty SteamClientAppIdProperty =
        DependencyProperty.Register(nameof(SteamClientAppId), typeof(int), typeof(GameIconBadge),
            new PropertyMetadata(0, OnIconInputChanged));

    public static readonly DependencyProperty InstallDirectoryProperty =
        DependencyProperty.Register(nameof(InstallDirectory), typeof(string), typeof(GameIconBadge),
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
        _ = Dispatcher.InvokeAsync(() =>
        {
            var matchSteam = SteamClientAppId > 0 && string.Equals(key, $"steam:{SteamClientAppId}", StringComparison.OrdinalIgnoreCase);
            var matchCustom = key.StartsWith("custom:", StringComparison.OrdinalIgnoreCase);
            if (matchSteam || matchCustom)
                UpdateIcon();
        });
    }

    private void UpdateIcon()
    {
        var service = ArtworkService;
        var resolvedPath = service?.ResolveIconPath(GameId, SteamClientAppId, InstallDirectory, CustomIconPath);

        if (resolvedPath is not null && TryLoadBitmapUnlocked(resolvedPath, out var bitmap))
        {
            IconImage.Source = bitmap;
            IconImage.Stretch = Stretch.UniformToFill;
            return;
        }

        // Render crisp vector fallback immediately.
        IconImage.Source = ResolveVectorFallback(GameId);
        IconImage.Stretch = Stretch.Uniform;

        // Lazily fetch official Steam artwork in background if not cached yet.
        if (service is not null && SteamClientAppId > 0 && resolvedPath is null)
            _ = service.EnsureSteamArtworkAsync(SteamClientAppId);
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

    private ImageSource? ResolveVectorFallback(string? gameId)
    {
        var key = gameId?.Trim().ToLowerInvariant() switch
        {
            "minecraft" => "GameIcon_Minecraft",
            "asa" => "GameIcon_Asa",
            "palworld" => "GameIcon_Palworld",
            "7dtd" => "GameIcon_7dtd",
            "satisfactory" => "GameIcon_Satisfactory",
            _ => "GameIcon_Default"
        };

        return TryFindResource(key) as ImageSource ?? TryFindResource("GameIcon_Default") as ImageSource;
    }
}

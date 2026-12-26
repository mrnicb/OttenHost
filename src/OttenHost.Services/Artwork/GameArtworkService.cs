using System.Collections.Concurrent;
using System.Text;
using OttenHost.Core;

namespace OttenHost.Services.Artwork;

public enum ResolvedBadgeIconKind
{
    None,
    ImageFile,
    LocalExecutable
}

public sealed record ResolvedBadgeIcon(ResolvedBadgeIconKind Kind, string? Path);

public sealed record GameIconDescriptor(
    string GameId,
    int SteamClientAppId,
    string? InstallDirectory,
    string? ExecutableRelativePath,
    string? FallbackExecutableRelativePath,
    string? CustomIconPath);

/// <summary>
/// Manages square badge icons and wide Steam store banners separately.
/// Badge icon priority (NEVER returns wide Steam store banners):
/// 1. Custom server icon (<c>CustomIconPath</c>)
/// 2. Minecraft <c>server-icon.png</c> inside <c>InstallDirectory</c>
/// 3. Optional local server executable path (for in-memory icon extraction)
/// 4. Registered game-level local executable fallback (never leaks another server's custom/world icon)
/// 5. None (caller renders crisp WPF vector fallback from GameIcons.xaml)
/// </summary>
public sealed class GameArtworkService : IDisposable
{
    private static readonly string[] AllowedCustomExtensions = [".png", ".jpg", ".jpeg", ".ico"];
    private static readonly string[] CachedBannerExtensions = [".jpg", ".png"];
    private static readonly TimeSpan FailedRetryCooldown = TimeSpan.FromMinutes(5);

    private readonly AppPaths _paths;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ConcurrentDictionary<int, DateTimeOffset> _failedSteamAppIds = new();
    private readonly ConcurrentDictionary<int, Task<string?>> _inFlightBannerDownloads = new();
    private readonly ConcurrentDictionary<string, string> _gameExecutableFallbacks = new(StringComparer.OrdinalIgnoreCase);

    public event Action<string>? ArtworkUpdated;

    public GameArtworkService(AppPaths paths, HttpClient? httpClient = null)
    {
        _paths = paths;
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            var version = typeof(GameArtworkService).Assembly.GetName().Version?.ToString(3) ?? "0.6.5";
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"OttenHost/{version}");
            _ownsHttpClient = true;
        }

        // Remove legacy wide Steam header banners that v0.6.0 mistakenly cached into cache/icons/.
        CleanupLegacySteamBannerCaches();
    }

    /// <summary>
    /// Deletes legacy <c>steam_*.jpg</c>, <c>steam_*.png</c>, and <c>steam_*.tmp</c> banner files
    /// from <see cref="AppPaths.IconCacheDir"/> without touching <c>custom_*</c> user icons.
    /// </summary>
    public int CleanupLegacySteamBannerCaches()
    {
        if (!Directory.Exists(_paths.IconCacheDir))
            return 0;

        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(_paths.IconCacheDir, "steam_*", SearchOption.TopDirectoryOnly))
        {
            var ext = Path.GetExtension(file);
            if (!ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".png", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                File.Delete(file);
                removed++;
            }
            catch
            {
                // Best-effort cleanup
            }
        }

        return removed;
    }

    /// <summary>
    /// Resolves a square image file path suitable for <c>GameIconBadge</c>.
    /// Intentionally excludes wide Steam store banners.
    /// </summary>
    public string? ResolveIconPath(string? gameId, int steamClientAppId, string? installDirectory, string? customIconPath)
    {
        if (!string.IsNullOrWhiteSpace(customIconPath) && File.Exists(customIconPath))
            return customIconPath;

        if (string.Equals(gameId, "minecraft", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(installDirectory))
        {
            var mcIcon = Path.Combine(installDirectory, "server-icon.png");
            if (File.Exists(mcIcon))
                return mcIcon;
        }

        return null;
    }

    /// <summary>
    /// Resolves a local server executable path when available on disk so the UI can extract
    /// its native Windows icon purely in-memory without copying or committing binaries.
    /// </summary>
    public string? ResolveLocalExecutablePath(
        string? installDirectory,
        string? executableRelativePath,
        string? fallbackExecutableRelativePath = null)
    {
        if (string.IsNullOrWhiteSpace(installDirectory))
            return null;

        var primary = TryResolveSingleExecutablePath(installDirectory, executableRelativePath);
        if (primary is not null)
            return primary;

        return TryResolveSingleExecutablePath(installDirectory, fallbackExecutableRelativePath);
    }

    private static string? TryResolveSingleExecutablePath(string installDirectory, string? relativeOrFullPath)
    {
        if (string.IsNullOrWhiteSpace(relativeOrFullPath))
            return null;

        try
        {
            var fullPath = Path.IsPathRooted(relativeOrFullPath)
                ? relativeOrFullPath
                : Path.Combine(installDirectory, relativeOrFullPath);
            return File.Exists(fullPath) && fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? fullPath
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Updates game-level installed executable fallbacks (strictly local .exe paths only —
    /// never leaks another server's custom icon or Minecraft server-icon.png).
    /// </summary>
    public void RefreshGameIconFallbacks(IEnumerable<GameIconDescriptor> descriptors)
    {
        var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in descriptors)
        {
            if (string.IsNullOrWhiteSpace(d.GameId) || next.ContainsKey(d.GameId.Trim()))
                continue;

            var exePath = ResolveLocalExecutablePath(d.InstallDirectory, d.ExecutableRelativePath, d.FallbackExecutableRelativePath);
            if (exePath is not null)
                next[d.GameId.Trim()] = exePath;
        }

        var changed = _gameExecutableFallbacks.Count != next.Count;
        if (!changed)
        {
            foreach (var (key, val) in next)
            {
                if (!_gameExecutableFallbacks.TryGetValue(key, out var existing) ||
                    !string.Equals(existing, val, StringComparison.OrdinalIgnoreCase))
                {
                    changed = true;
                    break;
                }
            }
        }

        if (!changed)
            return;

        _gameExecutableFallbacks.Clear();
        foreach (var (key, val) in next)
            _gameExecutableFallbacks[key] = val;

        ArtworkUpdated?.Invoke("icon:refresh");
    }

    /// <summary>
    /// Central single-source-of-truth icon resolver used by all <c>GameIconBadge</c> instances.
    /// </summary>
    public ResolvedBadgeIcon ResolveBadgeIcon(
        string? gameId,
        int steamClientAppId,
        string? installDirectory,
        string? executableRelativePath,
        string? customIconPath,
        string? fallbackExecutableRelativePath = null)
    {
        var imagePath = ResolveIconPath(gameId, steamClientAppId, installDirectory, customIconPath);
        if (imagePath is not null)
            return new ResolvedBadgeIcon(ResolvedBadgeIconKind.ImageFile, imagePath);

        var exePath = ResolveLocalExecutablePath(installDirectory, executableRelativePath, fallbackExecutableRelativePath);
        if (exePath is not null)
            return new ResolvedBadgeIcon(ResolvedBadgeIconKind.LocalExecutable, exePath);

        if (!string.IsNullOrWhiteSpace(gameId) &&
            _gameExecutableFallbacks.TryGetValue(gameId.Trim(), out var fallbackExe) &&
            File.Exists(fallbackExe))
        {
            return new ResolvedBadgeIcon(ResolvedBadgeIconKind.LocalExecutable, fallbackExe);
        }

        return new ResolvedBadgeIcon(ResolvedBadgeIconKind.None, null);
    }

    /// <summary>
    /// Picks the best representative server descriptor for a sidebar group header.
    /// Priority: Custom icon file → Minecraft server-icon.png → Local executable → First descriptor.
    /// </summary>
    public GameIconDescriptor? SelectBestRepresentative(IEnumerable<GameIconDescriptor> descriptors)
    {
        var list = descriptors as IReadOnlyList<GameIconDescriptor> ?? descriptors.ToList();
        if (list.Count == 0)
            return null;

        return list.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d.CustomIconPath) && File.Exists(d.CustomIconPath))
               ?? list.FirstOrDefault(d => ResolveIconPath(d.GameId, d.SteamClientAppId, d.InstallDirectory, d.CustomIconPath) is not null)
               ?? list.FirstOrDefault(d => ResolveLocalExecutablePath(d.InstallDirectory, d.ExecutableRelativePath, d.FallbackExecutableRelativePath) is not null)
               ?? list[0];
    }

    /// <summary>
    /// Resolves a cached wide Steam Store banner from <see cref="AppPaths.BannerCacheDir"/>.
    /// </summary>
    public string? ResolveBannerPath(int steamClientAppId)
    {
        if (steamClientAppId <= 0 || !Directory.Exists(_paths.BannerCacheDir))
            return null;

        foreach (var ext in CachedBannerExtensions)
        {
            var path = Path.Combine(_paths.BannerCacheDir, $"banner_{steamClientAppId}{ext}");
            if (!File.Exists(path))
                continue;

            try
            {
                if (new FileInfo(path).Length > 0)
                    return path;
            }
            catch
            {
                // Ignore transient IO error
            }
        }

        return null;
    }

    public Task<string?> EnsureSteamBannerAsync(int steamClientAppId, CancellationToken cancellationToken = default)
    {
        if (steamClientAppId <= 0)
            return Task.FromResult<string?>(null);

        var existing = ResolveBannerPath(steamClientAppId);
        if (existing is not null)
            return Task.FromResult<string?>(existing);

        if (_failedSteamAppIds.TryGetValue(steamClientAppId, out var failedAt) &&
            DateTimeOffset.UtcNow - failedAt < FailedRetryCooldown)
        {
            return Task.FromResult<string?>(null);
        }

        return _inFlightBannerDownloads.GetOrAdd(steamClientAppId, id => DownloadSteamBannerCoreAsync(id, cancellationToken));
    }

    public async Task PrefetchBannersAsync(IEnumerable<int> steamClientAppIds, CancellationToken cancellationToken = default)
    {
        var tasks = steamClientAppIds
            .Where(id => id > 0)
            .Distinct()
            .Select(id => EnsureSteamBannerAsync(id, cancellationToken));

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task<string?> DownloadSteamBannerCoreAsync(int steamClientAppId, CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(_paths.BannerCacheDir);

            string[] urls =
            [
                $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{steamClientAppId}/header.jpg",
                $"https://cdn.cloudflare.steamstatic.com/steam/apps/{steamClientAppId}/header.jpg"
            ];

            foreach (var url in urls)
            {
                try
                {
                    using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        continue;

                    var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    if (bytes.Length < 128)
                        continue;

                    var mediaType = response.Content.Headers.ContentType?.MediaType;
                    var ext = string.Equals(mediaType, "image/png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
                    var targetPath = Path.Combine(_paths.BannerCacheDir, $"banner_{steamClientAppId}{ext}");
                    var tmpPath = targetPath + ".tmp";

                    await File.WriteAllBytesAsync(tmpPath, bytes, ct).ConfigureAwait(false);
                    File.Move(tmpPath, targetPath, overwrite: true);

                    _failedSteamAppIds.TryRemove(steamClientAppId, out _);
                    ArtworkUpdated?.Invoke($"banner:{steamClientAppId}");
                    return targetPath;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return null;
                }
                catch
                {
                    // Try next CDN URL silently (offline tolerance)
                }
            }

            _failedSteamAppIds[steamClientAppId] = DateTimeOffset.UtcNow;
            return null;
        }
        finally
        {
            _inFlightBannerDownloads.TryRemove(steamClientAppId, out _);
        }
    }

    public string ImportCustomServerIcon(string serverId, string sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(serverId))
            throw new ArgumentException("Server ID must not be empty.", nameof(serverId));

        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            throw new FileNotFoundException("Selected icon file was not found.", sourceFilePath);

        var ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
        if (!AllowedCustomExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            throw new NotSupportedException($"Unsupported icon format '{ext}'. Allowed: .png, .jpg, .jpeg, .ico.");

        Directory.CreateDirectory(_paths.IconCacheDir);
        var safeId = SanitizeKey(serverId);

        foreach (var oldExt in AllowedCustomExtensions)
        {
            var oldPath = Path.Combine(_paths.IconCacheDir, $"custom_{safeId}{oldExt}");
            if (File.Exists(oldPath))
            {
                try { File.Delete(oldPath); } catch { }
            }
        }

        var destPath = Path.Combine(_paths.IconCacheDir, $"custom_{safeId}{ext}");
        File.Copy(sourceFilePath, destPath, overwrite: true);
        ArtworkUpdated?.Invoke($"custom:{serverId}");
        return destPath;
    }

    public void RemoveCustomServerIcon(string? customIconPath)
    {
        if (string.IsNullOrWhiteSpace(customIconPath))
            return;

        try
        {
            var fullIcon = Path.GetFullPath(customIconPath);
            var fullCache = Path.GetFullPath(_paths.IconCacheDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (fullIcon.StartsWith(fullCache, StringComparison.OrdinalIgnoreCase) && File.Exists(fullIcon))
            {
                File.Delete(fullIcon);
                ArtworkUpdated?.Invoke("custom:removed");
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private static string SanitizeKey(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
            sb.Append(invalid.Contains(ch) ? '_' : ch);
        return sb.Length == 0 ? "server" : sb.ToString();
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }
}

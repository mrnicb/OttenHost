using System.Collections.Concurrent;
using System.Text;
using OttenHost.Core;

namespace OttenHost.Services.Artwork;

/// <summary>
/// Resolves and caches game/server icons with priority:
/// 1. Custom server icon (CustomIconPath)
/// 2. Minecraft server-icon.png inside InstallDirectory
/// 3. Cached official Steam CDN artwork (downloaded lazily in background)
/// 4. null (caller renders WPF vector fallback)
/// </summary>
public sealed class GameArtworkService : IDisposable
{
    private static readonly string[] AllowedCustomExtensions = [".png", ".jpg", ".jpeg", ".ico"];
    private static readonly string[] CachedSteamExtensions = [".jpg", ".png"];
    private static readonly TimeSpan FailedRetryCooldown = TimeSpan.FromMinutes(30);

    private readonly AppPaths _paths;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ConcurrentDictionary<int, DateTimeOffset> _failedSteamAppIds = new();
    private readonly ConcurrentDictionary<int, Task<string?>> _inFlightDownloads = new();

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
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("OttenHost/0.6.0");
            _ownsHttpClient = true;
        }
    }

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

        if (steamClientAppId > 0)
        {
            var cached = FindCachedSteamIcon(steamClientAppId);
            if (cached is not null)
                return cached;
        }

        return null;
    }

    public Task<string?> EnsureSteamArtworkAsync(int steamClientAppId, CancellationToken cancellationToken = default)
    {
        if (steamClientAppId <= 0)
            return Task.FromResult<string?>(null);

        var existing = FindCachedSteamIcon(steamClientAppId);
        if (existing is not null)
            return Task.FromResult<string?>(existing);

        if (_failedSteamAppIds.TryGetValue(steamClientAppId, out var failedAt) &&
            DateTimeOffset.UtcNow - failedAt < FailedRetryCooldown)
        {
            return Task.FromResult<string?>(null);
        }

        return _inFlightDownloads.GetOrAdd(steamClientAppId, id => DownloadSteamArtworkCoreAsync(id, cancellationToken));
    }

    private async Task<string?> DownloadSteamArtworkCoreAsync(int steamClientAppId, CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(_paths.IconCacheDir);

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
                    var targetPath = Path.Combine(_paths.IconCacheDir, $"steam_{steamClientAppId}{ext}");
                    var tmpPath = targetPath + ".tmp";

                    await File.WriteAllBytesAsync(tmpPath, bytes, ct).ConfigureAwait(false);
                    File.Move(tmpPath, targetPath, overwrite: true);

                    _failedSteamAppIds.TryRemove(steamClientAppId, out _);
                    ArtworkUpdated?.Invoke($"steam:{steamClientAppId}");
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
            _inFlightDownloads.TryRemove(steamClientAppId, out _);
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
                File.Delete(fullIcon);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private string? FindCachedSteamIcon(int steamClientAppId)
    {
        foreach (var ext in CachedSteamExtensions)
        {
            var path = Path.Combine(_paths.IconCacheDir, $"steam_{steamClientAppId}{ext}");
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

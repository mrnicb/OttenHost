using System.Net;
using OttenHost.Core;
using OttenHost.Services.Artwork;
using Xunit;

namespace OttenHost.Tests;

public sealed class GameArtworkServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly AppPaths _paths;

    public GameArtworkServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"OttenHost_ArtworkTests_{Guid.NewGuid():N}");
        _paths = new AppPaths(explicitDataRoot: _tempRoot, forcePortable: false);
        _paths.EnsureDirectoriesExist();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup locks
        }
    }

    [Fact]
    public void ResolveIconPath_FollowsExactPriorityOrder()
    {
        using var service = new GameArtworkService(_paths);

        var mcDir = Path.Combine(_paths.DefaultServersDir, "McServer");
        Directory.CreateDirectory(mcDir);
        var mcIcon = Path.Combine(mcDir, "server-icon.png");
        File.WriteAllBytes(mcIcon, new byte[256]);

        var steamCache = Path.Combine(_paths.IconCacheDir, "steam_2399830.jpg");
        File.WriteAllBytes(steamCache, new byte[256]);

        var customSource = Path.Combine(_tempRoot, "custom.png");
        File.WriteAllBytes(customSource, new byte[256]);
        var importedCustom = service.ImportCustomServerIcon("srv-1", customSource);

        // 1. Custom icon wins over everything
        Assert.Equal(importedCustom, service.ResolveIconPath("minecraft", 2399830, mcDir, importedCustom));
        // 2. Minecraft server-icon.png wins over Steam cache
        Assert.Equal(mcIcon, service.ResolveIconPath("minecraft", 2399830, mcDir, null));
        // 3. Cached Steam icon used for Steam games
        Assert.Equal(steamCache, service.ResolveIconPath("asa", 2399830, mcDir, null));
        // 4. Null triggers WPF vector fallback when nothing exists
        Assert.Null(service.ResolveIconPath("minecraft", 0, Path.Combine(_tempRoot, "empty"), null));
        Assert.Null(service.ResolveIconPath("palworld", 1623730, null, null));
    }

    [Fact]
    public async Task EnsureSteamArtworkAsync_HandlesOfflineFailureGracefullyWithoutThrowing()
    {
        using var http = new HttpClient(new FailingHandler());
        using var service = new GameArtworkService(_paths, http);

        var result = await service.EnsureSteamArtworkAsync(2399830);
        Assert.Null(result);
    }

    [Fact]
    public async Task EnsureSteamArtworkAsync_DownloadsCachesAndFiresEvent()
    {
        var fakeBytes = new byte[512];
        new Random(42).NextBytes(fakeBytes);
        string? notifiedKey = null;

        using var http = new HttpClient(new StaticImageHandler(fakeBytes));
        using var service = new GameArtworkService(_paths, http);
        service.ArtworkUpdated += key => notifiedKey = key;

        var cachedPath = await service.EnsureSteamArtworkAsync(1623730);
        Assert.NotNull(cachedPath);
        Assert.True(File.Exists(cachedPath));
        Assert.Equal("steam:1623730", notifiedKey);
        Assert.Equal(cachedPath, service.ResolveIconPath("palworld", 1623730, null, null));
    }

    [Fact]
    public void ImportCustomServerIcon_RejectsUnsupportedExtensions()
    {
        using var service = new GameArtworkService(_paths);
        var badFile = Path.Combine(_tempRoot, "malware.exe");
        File.WriteAllText(badFile, "nope");

        Assert.Throws<NotSupportedException>(() => service.ImportCustomServerIcon("srv-1", badFile));
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("Simulated offline network");
    }

    private sealed class StaticImageHandler(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            resp.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            return Task.FromResult(resp);
        }
    }
}

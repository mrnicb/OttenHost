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
    public void Constructor_CleansLegacySteamBannerFilesFromIconCache_AndKeepsCustomIcons()
    {
        var legacyJpg = Path.Combine(_paths.IconCacheDir, "steam_2399830.jpg");
        var legacyPng = Path.Combine(_paths.IconCacheDir, "steam_1623730.png");
        var legacyTmp = Path.Combine(_paths.IconCacheDir, "steam_526870.tmp");
        var customKeep = Path.Combine(_paths.IconCacheDir, "custom_srv-1.png");

        File.WriteAllBytes(legacyJpg, new byte[256]);
        File.WriteAllBytes(legacyPng, new byte[256]);
        File.WriteAllBytes(legacyTmp, new byte[64]);
        File.WriteAllBytes(customKeep, new byte[256]);

        using var service = new GameArtworkService(_paths);

        Assert.False(File.Exists(legacyJpg));
        Assert.False(File.Exists(legacyPng));
        Assert.False(File.Exists(legacyTmp));
        Assert.True(File.Exists(customKeep));
    }

    [Fact]
    public void ResolveIconPath_ExcludesWideSteamBanners_AndFollowsSquareBadgePriority()
    {
        using var service = new GameArtworkService(_paths);

        var mcDir = Path.Combine(_paths.DefaultServersDir, "McServer");
        Directory.CreateDirectory(mcDir);
        var mcIcon = Path.Combine(mcDir, "server-icon.png");
        File.WriteAllBytes(mcIcon, new byte[256]);

        // Banner stored in cache/banners/ must NEVER be returned as a badge icon.
        var bannerPath = Path.Combine(_paths.BannerCacheDir, "banner_2399830.jpg");
        File.WriteAllBytes(bannerPath, new byte[512]);

        var customSource = Path.Combine(_tempRoot, "custom.png");
        File.WriteAllBytes(customSource, new byte[256]);
        var importedCustom = service.ImportCustomServerIcon("srv-1", customSource);

        // 1. Custom icon wins over everything
        Assert.Equal(importedCustom, service.ResolveIconPath("minecraft", 2399830, mcDir, importedCustom));
        // 2. Minecraft server-icon.png wins when no custom icon is set
        Assert.Equal(mcIcon, service.ResolveIconPath("minecraft", 2399830, mcDir, null));
        // 3. Steam banner must never be returned as badge icon (returns null -> local exe / vector fallback)
        Assert.Null(service.ResolveIconPath("asa", 2399830, mcDir, null));
        Assert.Null(service.ResolveIconPath("palworld", 1623730, null, null));
        // 4. Separate banner resolver finds it cleanly
        Assert.Equal(bannerPath, service.ResolveBannerPath(2399830));
    }

    [Fact]
    public void ResolveLocalExecutablePath_FindsExistingExeOnly()
    {
        using var service = new GameArtworkService(_paths);
        var serverDir = Path.Combine(_paths.DefaultServersDir, "AsaExe");
        var exeDir = Path.Combine(serverDir, "ShooterGame", "Binaries", "Win64");
        Directory.CreateDirectory(exeDir);
        var exePath = Path.Combine(exeDir, "ArkAscendedServer.exe");
        File.WriteAllBytes(exePath, new byte[64]);

        Assert.Equal(exePath, service.ResolveLocalExecutablePath(serverDir, @"ShooterGame\Binaries\Win64\ArkAscendedServer.exe"));
        Assert.Null(service.ResolveLocalExecutablePath(serverDir, @"ShooterGame\Binaries\Win64\Missing.exe"));
        Assert.Null(service.ResolveLocalExecutablePath(serverDir, "notes.txt"));
    }

    [Fact]
    public async Task EnsureSteamBannerAsync_HandlesOfflineFailureGracefullyWithoutThrowing()
    {
        using var http = new HttpClient(new FailingHandler());
        using var service = new GameArtworkService(_paths, http);

        var result = await service.EnsureSteamBannerAsync(2399830);
        Assert.Null(result);
    }

    [Fact]
    public async Task EnsureSteamBannerAsync_CachesInBannersDirAndFiresEvent()
    {
        var fakeBytes = new byte[512];
        new Random(42).NextBytes(fakeBytes);
        string? notifiedKey = null;

        using var http = new HttpClient(new StaticImageHandler(fakeBytes));
        using var service = new GameArtworkService(_paths, http);
        service.ArtworkUpdated += key => notifiedKey = key;

        var cachedPath = await service.EnsureSteamBannerAsync(1623730);
        Assert.NotNull(cachedPath);
        Assert.True(File.Exists(cachedPath));
        Assert.StartsWith(_paths.BannerCacheDir, cachedPath);
        Assert.Equal("banner:1623730", notifiedKey);
        Assert.Equal(cachedPath, service.ResolveBannerPath(1623730));
        // Badge icon lookup still stays strictly free of wide banners
        Assert.Null(service.ResolveIconPath("palworld", 1623730, null, null));
    }

    [Fact]
    public void ImportCustomServerIcon_RejectsUnsupportedExtensions()
    {
        using var service = new GameArtworkService(_paths);
        var badFile = Path.Combine(_tempRoot, "malware.exe");
        File.WriteAllText(badFile, "nope");

        Assert.Throws<NotSupportedException>(() => service.ImportCustomServerIcon("srv-1", badFile));
    }

    [Fact]
    public void GroupIconSelection_PrefersCustomThenWorldIconThenLocalExe()
    {
        using var service = new GameArtworkService(_paths);
        var emptyDir = Path.Combine(_paths.DefaultServersDir, "EmptyMc");
        var worldDir = Path.Combine(_paths.DefaultServersDir, "WorldMc");
        var exeDir = Path.Combine(_paths.DefaultServersDir, "ExeAsa", "ShooterGame", "Binaries", "Win64");
        Directory.CreateDirectory(emptyDir);
        Directory.CreateDirectory(worldDir);
        Directory.CreateDirectory(exeDir);

        var mcWorldIcon = Path.Combine(worldDir, "server-icon.png");
        File.WriteAllBytes(mcWorldIcon, new byte[128]);
        var exePath = Path.Combine(exeDir, "ArkAscendedServer.exe");
        File.WriteAllBytes(exePath, new byte[64]);

        var customSource = Path.Combine(_tempRoot, "custom-group.png");
        File.WriteAllBytes(customSource, new byte[128]);
        var customCached = service.ImportCustomServerIcon("grp-1", customSource);

        Assert.Null(service.ResolveIconPath("minecraft", 0, emptyDir, null));
        Assert.Equal(mcWorldIcon, service.ResolveIconPath("minecraft", 0, worldDir, null));
        Assert.Equal(customCached, service.ResolveIconPath("minecraft", 0, worldDir, customCached));
        Assert.Equal(exePath, service.ResolveLocalExecutablePath(Path.Combine(_paths.DefaultServersDir, "ExeAsa"), @"ShooterGame\Binaries\Win64\ArkAscendedServer.exe"));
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

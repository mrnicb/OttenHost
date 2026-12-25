using System.Net;
using System.Text;
using OttenHost.Core;
using OttenHost.Services.Java;
using Xunit;

namespace OttenHost.Tests;

public sealed class MinecraftInstallerAndAccessTests : IDisposable
{
    private readonly string _tempRoot;

    public MinecraftInstallerAndAccessTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ottenhost-mc-installer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void ParseMojangManifestVersions_FiltersSnapshotsAndFindsUrls()
    {
        const string json = """
        {
          "latest": { "release": "1.21.4", "snapshot": "25w02a" },
          "versions": [
            { "id": "25w02a", "type": "snapshot", "url": "https://example.invalid/25w02a.json" },
            { "id": "1.21.4", "type": "release", "url": "https://example.invalid/1.21.4.json" },
            { "id": "1.21.1", "type": "release", "url": "https://example.invalid/1.21.1.json" },
            { "id": "b1.7.3", "type": "old_beta", "url": "https://example.invalid/b1.7.3.json" }
          ]
        }
        """;

        var releases = MinecraftLoaderInstallerService.ParseMojangManifestVersions(json, includeSnapshots: false);
        Assert.Equal(["1.21.4", "1.21.1"], releases);

        var all = MinecraftLoaderInstallerService.ParseMojangManifestVersions(json, includeSnapshots: true);
        Assert.Equal(["25w02a", "1.21.4", "1.21.1", "b1.7.3"], all);

        Assert.Equal("https://example.invalid/1.21.4.json", MinecraftLoaderInstallerService.FindMojangVersionUrl(json, "1.21.4"));
        Assert.Null(MinecraftLoaderInstallerService.FindMojangVersionUrl(json, "1.99.9"));
    }

    [Fact]
    public void ParsePaperAndPurpurBuilds_ReturnNewestFirst()
    {
        const string paperVersionsJson = """
        { "project_id": "paper", "versions": ["1.20.4", "1.21.1", "1.21.4-pre1", "1.21.4"] }
        """;
        Assert.Equal(["1.21.4", "1.21.1", "1.20.4"], MinecraftLoaderInstallerService.ParseProjectVersionsList(paperVersionsJson, includeSnapshots: false));
        Assert.Equal(["1.21.4", "1.21.4-pre1", "1.21.1", "1.20.4"], MinecraftLoaderInstallerService.ParseProjectVersionsList(paperVersionsJson, includeSnapshots: true));

        const string paperBuildsJson = """
        {
          "project_id": "paper",
          "version": "1.21.1",
          "builds": [
            { "build": 130 },
            { "build": 132 },
            { "build": 131 }
          ]
        }
        """;
        Assert.Equal(["132", "131", "130"], MinecraftLoaderInstallerService.ParsePaperBuilds(paperBuildsJson));

        const string purpurBuildsJson = """
        {
          "project": "purpur",
          "version": "1.21.1",
          "builds": {
            "latest": "2329",
            "all": ["2320", "2325", "2329"]
          }
        }
        """;
        Assert.Equal(["2329", "2325", "2320"], MinecraftLoaderInstallerService.ParsePurpurBuilds(purpurBuildsJson));
    }

    [Fact]
    public void ParseFabricVersionsAndInstaller_FilterStableAndOrderProperly()
    {
        const string gameJson = """
        [
          { "version": "25w02a", "stable": false },
          { "version": "1.21.4", "stable": true },
          { "version": "1.21.1", "stable": true }
        ]
        """;
        Assert.Equal(["1.21.4", "1.21.1"], MinecraftLoaderInstallerService.ParseFabricGameVersions(gameJson, includeSnapshots: false));
        Assert.Equal(["25w02a", "1.21.4", "1.21.1"], MinecraftLoaderInstallerService.ParseFabricGameVersions(gameJson, includeSnapshots: true));

        const string loaderJson = """
        [
          { "loader": { "version": "0.16.10", "stable": true } },
          { "loader": { "version": "0.16.9", "stable": true } },
          { "loader": { "version": "0.16.10", "stable": true } }
        ]
        """;
        Assert.Equal(["0.16.10", "0.16.9"], MinecraftLoaderInstallerService.ParseFabricLoaderVersions(loaderJson));

        const string installerJson = """
        [
          { "version": "1.0.2-beta", "stable": false },
          { "version": "1.0.1", "stable": true },
          { "version": "1.0.0", "stable": true }
        ]
        """;
        Assert.Equal("1.0.1", MinecraftLoaderInstallerService.ParseLatestFabricInstallerVersion(installerJson));
    }

    [Fact]
    public void ParseForgePromotions_ExtractsRecommendedFirstAndLatest()
    {
        const string json = """
        {
          "homepage": "https://files.minecraftforge.net/net/minecraftforge/forge/",
          "promos": {
            "1.20.1-latest": "47.3.12",
            "1.20.1-recommended": "47.3.0",
            "1.21.1-latest": "52.0.28",
            "1.21.1-recommended": "52.0.16",
            "1.21.4-latest": "54.0.21"
          }
        }
        """;

        var promos = MinecraftLoaderInstallerService.ParseForgePromotions(json);
        Assert.Equal(["1.21.4", "1.21.1", "1.20.1"], promos.Keys.ToList());
        Assert.Equal(["52.0.16", "52.0.28"], promos["1.21.1"]);
        Assert.Equal(["47.3.0", "47.3.12"], promos["1.20.1"]);
        Assert.Equal(["54.0.21"], promos["1.21.4"]);
    }

    [Fact]
    public void ParseNeoForgeMetadata_MapsVersionPrefixesAndReturnsNewestFirst()
    {
        const string xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <metadata>
          <groupId>net.neoforged</groupId>
          <artifactId>neoforge</artifactId>
          <versioning>
            <versions>
              <version>20.4.237</version>
              <version>21.0.167</version>
              <version>21.1.72</version>
              <version>21.1.77</version>
              <version>26.1.3-beta</version>
            </versions>
          </versioning>
        </metadata>
        """;

        var entries = MinecraftLoaderInstallerService.ParseNeoForgeMetadata(xml);
        Assert.Equal(5, entries.Count);

        Assert.Equal("26.1.3-beta", entries[0].LoaderVersion);
        Assert.Equal("26.1", entries[0].MinecraftVersion);
        Assert.True(entries[0].IsPreRelease);

        Assert.Equal("21.1.77", entries[1].LoaderVersion);
        Assert.Equal("1.21.1", entries[1].MinecraftVersion);
        Assert.False(entries[1].IsPreRelease);

        Assert.Equal("21.1.72", entries[2].LoaderVersion);
        Assert.Equal("1.21.1", entries[2].MinecraftVersion);

        Assert.Equal("21.0.167", entries[3].LoaderVersion);
        Assert.Equal("1.21", entries[3].MinecraftVersion);

        Assert.Equal("20.4.237", entries[4].LoaderVersion);
        Assert.Equal("1.20.4", entries[4].MinecraftVersion);
    }

    [Fact]
    public async Task InstallLoaderAsync_VanillaPaperFabric_DownloadsExpectedJars()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            return url switch
            {
                MinecraftLoaderInstallerService.MojangManifestUrl => JsonResponse("""
                { "versions": [ { "id": "1.21.4", "type": "release", "url": "https://mock.invalid/mc/1.21.4.json" } ] }
                """),
                "https://mock.invalid/mc/1.21.4.json" => JsonResponse("""
                { "downloads": { "server": { "url": "https://mock.invalid/downloads/server.jar" } } }
                """),
                "https://mock.invalid/downloads/server.jar" => BinaryResponse("VANILLA_JAR_BYTES"),
                "https://api.papermc.io/v2/projects/paper/versions/1.21.1/builds" => JsonResponse("""
                { "builds": [ { "build": 130 }, { "build": 132 } ] }
                """),
                "https://api.papermc.io/v2/projects/paper/versions/1.21.1/builds/132/downloads/paper-1.21.1-132.jar" => BinaryResponse("PAPER_JAR_BYTES"),
                "https://meta.fabricmc.net/v2/versions/loader/1.21.4" => JsonResponse("""
                [ { "loader": { "version": "0.16.10" } } ]
                """),
                MinecraftLoaderInstallerService.FabricInstallerVersionsUrl => JsonResponse("""
                [ { "version": "1.0.1", "stable": true } ]
                """),
                "https://meta.fabricmc.net/v2/versions/loader/1.21.4/0.16.10/1.0.1/server/jar" => BinaryResponse("FABRIC_JAR_BYTES"),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        using var http = new HttpClient(handler);
        var javaService = new JavaRuntimeService(new AppPaths());
        using var installer = new MinecraftLoaderInstallerService(javaService, http);

        // 1) Vanilla
        var vanillaDir = Path.Combine(_tempRoot, "vanilla");
        var vanillaRes = await installer.InstallLoaderAsync(vanillaDir, MinecraftLoaderType.Vanilla, "1.21.4");
        Assert.True(vanillaRes.Success, vanillaRes.Message);
        Assert.Equal("VANILLA_JAR_BYTES", File.ReadAllText(Path.Combine(vanillaDir, "server.jar")));
        Assert.Equal(21, vanillaRes.RecommendedJavaMajor);
        Assert.NotNull(vanillaRes.Inspection);
        Assert.Equal("Vanilla", vanillaRes.Inspection!.Loader);

        // 2) Paper (auto-resolves latest build 132)
        var paperDir = Path.Combine(_tempRoot, "paper");
        var paperRes = await installer.InstallLoaderAsync(paperDir, MinecraftLoaderType.Paper, "1.21.1");
        Assert.True(paperRes.Success, paperRes.Message);
        Assert.Equal("132", paperRes.LoaderVersion);
        Assert.Equal("PAPER_JAR_BYTES", File.ReadAllText(Path.Combine(paperDir, "paper-1.21.1-132.jar")));
        Assert.Equal("Paper", paperRes.Inspection!.Loader);

        // 3) Fabric (auto-resolves loader 0.16.10 & installer 1.0.1)
        var fabricDir = Path.Combine(_tempRoot, "fabric");
        var fabricRes = await installer.InstallLoaderAsync(fabricDir, MinecraftLoaderType.Fabric, "1.21.4");
        Assert.True(fabricRes.Success, fabricRes.Message);
        Assert.Equal("0.16.10", fabricRes.LoaderVersion);
        Assert.Equal("FABRIC_JAR_BYTES", File.ReadAllText(Path.Combine(fabricDir, "fabric-server-launch.jar")));
        Assert.Equal("Fabric", fabricRes.Inspection!.Loader);
    }

    [Fact]
    public void CreateOfflineUuid_MatchesJavaNameUuidFromBytesFormat()
    {
        var steve = MinecraftAccessListService.CreateOfflineUuid("Steve");
        // Known Java UUID.nameUUIDFromBytes("OfflinePlayer:Steve".getBytes(UTF_8)) value
        Assert.Equal("5627dd98-e6be-3c21-b8a8-e92344183641", steve);
        Assert.Equal('3', steve[14]); // version 3 nibble
        Assert.Contains(steve[19], new[] { '8', '9', 'a', 'b' }); // RFC 4122 variant nibble

        // Deterministic & case-sensitive (matching Minecraft server behavior)
        Assert.Equal(steve, MinecraftAccessListService.CreateOfflineUuid("Steve"));
        Assert.NotEqual(steve, MinecraftAccessListService.CreateOfflineUuid("steve"));
    }

    [Fact]
    public async Task AccessListService_ResolveUuidAndFallbackOn404OrError()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            var name = req.RequestUri!.Segments.Last();
            return name switch
            {
                "Notch" => JsonResponse("""{ "id": "069a79f444e94726a5befca90e38aaf5", "name": "Notch" }"""),
                "MissingPlayer" => new HttpResponseMessage(HttpStatusCode.NotFound),
                "OfflineError" => throw new HttpRequestException("Network unavailable"),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        using var http = new HttpClient(handler);
        using var service = new MinecraftAccessListService(http);

        Assert.Equal("069a79f4-44e9-4726-a5be-fca90e38aaf5", await service.ResolvePlayerUuidAsync("Notch"));
        Assert.Equal(MinecraftAccessListService.CreateOfflineUuid("MissingPlayer"), await service.ResolvePlayerUuidAsync("MissingPlayer"));
        Assert.Equal(MinecraftAccessListService.CreateOfflineUuid("OfflineError"), await service.ResolvePlayerUuidAsync("OfflineError"));
    }

    [Fact]
    public async Task AccessListService_FullCrudRoundtripAndDeduplication()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            var name = req.RequestUri!.Segments.Last();
            return name.Equals("Alice", StringComparison.OrdinalIgnoreCase)
                ? JsonResponse("""{ "id": "11111111222233334444555555555555", "name": "Alice" }""")
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        using var service = new MinecraftAccessListService(http);
        var serverDir = Path.Combine(_tempRoot, "access-server");
        Directory.CreateDirectory(serverDir);

        // Missing files return empty lists
        Assert.Empty(service.ReadWhitelist(serverDir));
        Assert.Empty(service.ReadOps(serverDir));
        Assert.Empty(service.ReadBannedPlayers(serverDir));

        // Whitelist CRUD + case-insensitive deduplication
        var wl1 = await service.AddWhitelistAsync(serverDir, "Alice");
        Assert.Equal("11111111-2222-3333-4444-555555555555", wl1.Uuid);
        await service.AddWhitelistAsync(serverDir, "alice"); // dedup by name & uuid
        await service.AddWhitelistAsync(serverDir, "Bob");
        var wl = service.ReadWhitelist(serverDir);
        Assert.Equal(2, wl.Count);
        Assert.True(service.RemoveWhitelist(serverDir, "BOB"));
        Assert.False(service.RemoveWhitelist(serverDir, "BOB"));
        Assert.Single(service.ReadWhitelist(serverDir));

        // Ops CRUD + level clamping (1..4) + update existing op
        await service.AddOpAsync(serverDir, "Alice", level: 2, bypassesPlayerLimit: false);
        await service.AddOpAsync(serverDir, "ALICE", level: 9, bypassesPlayerLimit: true); // clamps to 4 & replaces
        await service.AddOpAsync(serverDir, "Bob", level: 0); // clamps to 1
        var ops = service.ReadOps(serverDir);
        Assert.Equal(2, ops.Count);
        Assert.Equal(4, ops.Single(o => o.Name.Equals("Alice", StringComparison.OrdinalIgnoreCase)).Level);
        Assert.True(ops.Single(o => o.Name.Equals("Alice", StringComparison.OrdinalIgnoreCase)).BypassesPlayerLimit);
        Assert.Equal(1, ops.Single(o => o.Name == "Bob").Level);
        Assert.True(service.RemoveOp(serverDir, "11111111-2222-3333-4444-555555555555"));
        Assert.Single(service.ReadOps(serverDir));

        // Verify ops.json uses exact Minecraft camelCase key
        var opsRaw = File.ReadAllText(Path.Combine(serverDir, "ops.json"));
        Assert.Contains("\"bypassesPlayerLimit\"", opsRaw);

        // Banned players CRUD + reason/source/expires + dedup update
        await service.AddBanAsync(serverDir, "Bob", reason: "Griefing", source: "Admin", expires: "forever");
        await service.AddBanAsync(serverDir, "bob", reason: "Repeated griefing", source: "OttenHost", expires: "2027-01-01 00:00:00 +0000");
        var bans = service.ReadBannedPlayers(serverDir);
        Assert.Single(bans);
        Assert.Equal("Repeated griefing", bans[0].Reason);
        Assert.Equal("OttenHost", bans[0].Source);
        Assert.Equal("2027-01-01 00:00:00 +0000", bans[0].Expires);
        Assert.NotEmpty(bans[0].Created);
        Assert.True(service.RemoveBan(serverDir, "Bob"));
        Assert.Empty(service.ReadBannedPlayers(serverDir));

        // Reload command helper
        Assert.Equal("whitelist reload", MinecraftAccessListService.GetReloadCommand("whitelist"));
        Assert.Equal("op Alice", MinecraftAccessListService.GetReloadCommand("op", "Alice"));
        Assert.Equal("deop Alice", MinecraftAccessListService.GetReloadCommand("deop", "Alice"));
        Assert.Equal("ban Bob Griefing", MinecraftAccessListService.GetReloadCommand("ban", "Bob", "Griefing"));
        Assert.Equal("pardon Bob", MinecraftAccessListService.GetReloadCommand("pardon", "Bob"));

        // Ensure no leftover .tmp files exist after atomic writes
        Assert.Empty(Directory.EnumerateFiles(serverDir, "*.tmp"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch { }
    }

    private static HttpResponseMessage JsonResponse(string json)
        => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage BinaryResponse(string content)
        => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(content))
        };

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}

using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.Services.RemoteAdmin;
using OttenHost.Services.Telemetry;
using Xunit;

namespace OttenHost.Tests;

public sealed class TelemetryAndPlayerTests : IDisposable
{
    private readonly string _rootDir;
    private readonly AppPaths _paths;

    public TelemetryAndPlayerTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "OttenHostTelemetryTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(explicitDataRoot: _rootDir);
        _paths.EnsureDirectoriesExist();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_rootDir))
                Directory.Delete(_rootDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void TelemetryHistoryService_EnforcesRingBufferCap_AndRotatesOlderThan7Days()
    {
        var telemetry = new TelemetryHistoryService(_paths, maxRingBufferSamples: 5, retentionDays: 7);
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

        for (int i = 0; i < 8; i++)
        {
            telemetry.RecordSample("srv-1", new TelemetrySample
            {
                TimestampUtc = now.AddSeconds(i * 15),
                CpuPercent = 10 + i,
                MemoryMb = 1000 + i * 10,
                PlayerCount = i
            });
        }

        var history = telemetry.GetHistory("srv-1");
        Assert.Equal(5, history.Count);
        Assert.Equal(13, history[0].CpuPercent);
        Assert.Equal(17, history[^1].CpuPercent);

        var dailyRecords = telemetry.LoadDailyRecords(now.UtcDateTime);
        Assert.Equal(8, dailyRecords.Count);

        // Create stale (8 days ago) and within-retention (3 days ago) telemetry files
        var oldFile = Path.Combine(_paths.TelemetryDir, $"{now.UtcDateTime.AddDays(-8):yyyy-MM-dd}.jsonl");
        var keepFile = Path.Combine(_paths.TelemetryDir, $"{now.UtcDateTime.AddDays(-3):yyyy-MM-dd}.jsonl");
        File.WriteAllText(oldFile, "{}");
        File.WriteAllText(keepFile, "{}");

        var deleted = telemetry.RotateOldFiles(now.UtcDateTime);
        Assert.Equal(1, deleted);
        Assert.False(File.Exists(oldFile));
        Assert.True(File.Exists(keepFile));
    }

    [Fact]
    public void PlayerAdminService_ParsesPlayersAcrossSupportedGames()
    {
        var asaPlayers = PlayerAdminService.ParsePlayers("asa", "0. Otten, 0002f3a4b5c6d7e8\n1. SurvivorTwo, 0002abcdef123456");
        Assert.Equal(2, asaPlayers.Count);
        Assert.Equal("Otten", asaPlayers[0].Name);
        Assert.Equal("0002f3a4b5c6d7e8", asaPlayers[0].PlayerId);

        var palPlayers = PlayerAdminService.ParsePlayers("palworld", "name, playeruid, userid\nAlex, 111222, steam_76561198000000001");
        var pal = Assert.Single(palPlayers);
        Assert.Equal("Alex", pal.Name);
        Assert.Equal("steam_76561198000000001", pal.PlayerId);

        var mcPlayers = PlayerAdminService.ParsePlayers("minecraft", "There are 2 of a max of 20 players online: Steve, Alex");
        Assert.Equal(2, mcPlayers.Count);
        Assert.Equal("Steve", mcPlayers[0].Name);
        Assert.Equal("Alex", mcPlayers[1].Name);

        var dtdPlayers = PlayerAdminService.ParsePlayers("7dtd", "0. id=171, BuilderOne, pos=(0,60,0), pltfid=Steam_76561198012345678\nTotal of 1 in the game");
        var dtd = Assert.Single(dtdPlayers);
        Assert.Equal("BuilderOne", dtd.Name);
        Assert.Equal("Steam_76561198012345678", dtd.PlayerId);
    }
}

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Process;
using OttenHost.Services.RemoteAdmin;
using Xunit;

namespace OttenHost.Tests;

public sealed class MinecraftPlayerAndJvmTests : IDisposable
{
    private readonly string _tempRoot;

    public MinecraftPlayerAndJvmTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ottenhost-mc-pj-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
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

    [Fact]
    public void MinecraftJvmPresets_ExposesExpectedPresetsAndJava25Requirement()
    {
        Assert.Equal(4, MinecraftJvmPresets.All.Count);
        Assert.Contains(MinecraftJvmPresets.All, o => o.Key == MinecraftJvmPresets.Default);
        Assert.Contains(MinecraftJvmPresets.All, o => o.Key == MinecraftJvmPresets.AikarsFlags);
        Assert.Contains(MinecraftJvmPresets.All, o => o.Key == MinecraftJvmPresets.GenerationalZgc);
        Assert.Contains(MinecraftJvmPresets.All, o => o.Key == MinecraftJvmPresets.Java25Compact);

        Assert.False(MinecraftJvmPresets.RequiresJava25(MinecraftJvmPresets.Default));
        Assert.False(MinecraftJvmPresets.RequiresJava25(MinecraftJvmPresets.AikarsFlags));
        Assert.False(MinecraftJvmPresets.RequiresJava25(MinecraftJvmPresets.GenerationalZgc));
        Assert.True(MinecraftJvmPresets.RequiresJava25(MinecraftJvmPresets.Java25Compact));
        Assert.True(MinecraftJvmPresets.RequiresJava25("java25compact"));
    }

    [Fact]
    public void MinecraftJvmPresets_DefaultReturnsEmpty()
    {
        Assert.Empty(MinecraftJvmPresets.GetFlags(MinecraftJvmPresets.Default, 8192, 21));
        Assert.Empty(MinecraftJvmPresets.GetFlags(null, 8192, 21));
        Assert.Empty(MinecraftJvmPresets.GetFlags("UnknownPreset", 8192, 21));
    }

    [Fact]
    public void MinecraftJvmPresets_AikarsFlagsScalesForLowAndHighRam()
    {
        var lowRam = MinecraftJvmPresets.GetFlags(MinecraftJvmPresets.AikarsFlags, 8192, 21);
        Assert.Contains("-XX:+UseG1GC", lowRam);
        Assert.Contains("-XX:G1NewSizePercent=30", lowRam);
        Assert.Contains("-XX:G1MaxNewSizePercent=40", lowRam);
        Assert.Contains("-XX:G1HeapRegionSize=8M", lowRam);
        Assert.Contains("-XX:G1ReservePercent=20", lowRam);
        Assert.Contains("-XX:InitiatingHeapOccupancyPercent=15", lowRam);

        var highRam = MinecraftJvmPresets.GetFlags(MinecraftJvmPresets.AikarsFlags, 12288, 21);
        Assert.Contains("-XX:+UseG1GC", highRam);
        Assert.Contains("-XX:G1NewSizePercent=40", highRam);
        Assert.Contains("-XX:G1MaxNewSizePercent=50", highRam);
        Assert.Contains("-XX:G1HeapRegionSize=16M", highRam);
        Assert.Contains("-XX:G1ReservePercent=15", highRam);
        Assert.Contains("-XX:InitiatingHeapOccupancyPercent=20", highRam);
    }

    [Fact]
    public void MinecraftJvmPresets_GenerationalZgcAndJava25CompactRespectJavaVersion()
    {
        var zgc21 = MinecraftJvmPresets.GetFlags(MinecraftJvmPresets.GenerationalZgc, 8192, 21);
        Assert.Equal(["-XX:+UseZGC", "-XX:+ZGenerational"], zgc21);

        var zgc24 = MinecraftJvmPresets.GetFlags(MinecraftJvmPresets.GenerationalZgc, 8192, 24);
        Assert.Equal(["-XX:+UseZGC"], zgc24);

        var compact21 = MinecraftJvmPresets.GetFlags(MinecraftJvmPresets.Java25Compact, 8192, 21);
        Assert.Equal(["-XX:+UseZGC"], compact21);
        Assert.DoesNotContain("-XX:+UseCompactObjectHeaders", compact21);

        var compact25 = MinecraftJvmPresets.GetFlags(MinecraftJvmPresets.Java25Compact, 8192, 25);
        Assert.Equal(["-XX:+UseZGC", "-XX:+UseCompactObjectHeaders"], compact25);
    }

    [Fact]
    public void MinecraftJvmPresets_AvoidsDuplicateAndConflictingFlags()
    {
        // Existing ZGC must block all G1GC/Aikar flags
        var aikarFlags = MinecraftJvmPresets.GetFlags(MinecraftJvmPresets.AikarsFlags, 8192, 21);
        var filteredAikar = MinecraftJvmPresets.FilterNonConflictingFlags(aikarFlags, ["-XX:+UseZGC"]);
        Assert.Empty(filteredAikar);

        // Existing G1GC must block ZGC selector and ZGenerational
        var zgcFlags = MinecraftJvmPresets.GetFlags(MinecraftJvmPresets.GenerationalZgc, 8192, 21);
        Assert.Empty(MinecraftJvmPresets.FilterNonConflictingFlags(zgcFlags, ["-XX:+UseG1GC"]));

        // Existing G1GC with Java25Compact skips -XX:+UseZGC but keeps GC-agnostic -XX:+UseCompactObjectHeaders
        var compactFlags = MinecraftJvmPresets.GetFlags(MinecraftJvmPresets.Java25Compact, 8192, 25);
        var filteredCompact = MinecraftJvmPresets.FilterNonConflictingFlags(compactFlags, ["-XX:+UseG1GC"]);
        Assert.Equal(["-XX:+UseCompactObjectHeaders"], filteredCompact);

        // Custom MaxGCPauseMillis overrides Aikar's value and prevents duplicates
        var filteredOverride = MinecraftJvmPresets.FilterNonConflictingFlags(aikarFlags, ["-XX:MaxGCPauseMillis=100"]);
        Assert.DoesNotContain("-XX:MaxGCPauseMillis=200", filteredOverride);
        Assert.Contains("-XX:+UseG1GC", filteredOverride);

        Assert.True(MinecraftJvmPresets.HasExplicitGcFlag(["-XX:+UseZGC"]));
        Assert.False(MinecraftJvmPresets.HasExplicitGcFlag(["-XX:+UseCompactObjectHeaders"]));
    }

    [Fact]
    public void MinecraftGameDefinition_BuildLaunchArguments_InjectsPresetAndSkipsUserConflicts()
    {
        var dir = Path.Combine(_tempRoot, "mc-args");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "server.jar"), "stub");

        var mc = new MinecraftGameDefinition();
        var profile = new ServerProfile
        {
            GameId = "minecraft",
            InstallDirectory = dir,
            MinRamMb = 4096,
            MaxRamMb = 8192,
            JavaMajorVersion = 0,
            JvmPreset = MinecraftJvmPresets.Java25Compact
        };

        var args = mc.BuildLaunchArguments(profile);
        Assert.Contains("-Xms4096M -Xmx8192M", args);
        Assert.Contains("-XX:+UseZGC", args);
        Assert.Contains("-XX:+UseCompactObjectHeaders", args);
        Assert.Contains("-jar \"server.jar\"", args);
        Assert.Contains("nogui", args);

        // When user_jvm_args.txt already specifies -XX:+UseG1GC, ZGC is NOT emitted alongside it
        File.WriteAllText(Path.Combine(dir, "user_jvm_args.txt"), "-XX:+UseG1GC\n-XX:+UseCompactObjectHeaders\n");
        var dedupArgs = mc.BuildLaunchArguments(profile);
        Assert.DoesNotContain("-XX:+UseZGC", dedupArgs);
        Assert.Equal(1, CountOccurrences(dedupArgs, "-XX:+UseCompactObjectHeaders"));
        Assert.Contains("-XX:+UseG1GC", dedupArgs);
    }

    [Theory]
    [InlineData("There are 3 of a max of 20 players online: Steve, Alex, Bob", 3)]
    [InlineData("There are 0 of a max of 20 players online:", 0)]
    [InlineData("There are 5 of a max 20 players online", 5)]
    [InlineData("[12:34:56 INFO]: There are 2 of a max of 20 players online: Steve, Alex", 2)]
    [InlineData("§aThere are §64 §aof a max of §620 §aplayers online: A, B, C, D", 4)]
    [InlineData("3/20 players online", 3)]
    [InlineData("Online players (3/20): Alice, Bob, Charlie", 3)]
    [InlineData("Players online: 7", 7)]
    [InlineData("0/10 players", 0)]
    [InlineData("Unknown command", null)]
    [InlineData("Chunk 3/20 loaded", null)]
    [InlineData("", null)]
    public void MinecraftGameDefinition_TryParsePlayerCount_HandlesVanillaPaperAndModdedFormats(string response, int? expected)
    {
        var mc = new MinecraftGameDefinition();
        Assert.Equal(expected, mc.TryParsePlayerCount(response));
    }

    [Fact]
    public void PlayerAdminService_ParsePlayers_MinecraftHandlesColorCodesTimestampsAndEmptyLists()
    {
        var single = PlayerAdminService.ParsePlayers("minecraft", "There are 1 of a max of 20 players online: Steve");
        Assert.Single(single);
        Assert.Equal("Steve", single[0].Name);

        var colored = PlayerAdminService.ParsePlayers("minecraft", "§aThere are §62 §aof a max of §620 §aplayers online: §fSteve§7, §bAlex§r");
        Assert.Equal(2, colored.Count);
        Assert.Equal("Steve", colored[0].Name);
        Assert.Equal("Alex", colored[1].Name);

        var timestamped = PlayerAdminService.ParsePlayers("minecraft", "[12:34:56 INFO]: There are 2 of a max of 20 players online: Alice, Bob");
        Assert.Equal(2, timestamped.Count);
        Assert.Equal("Alice", timestamped[0].Name);
        Assert.Equal("Bob", timestamped[1].Name);

        Assert.Empty(PlayerAdminService.ParsePlayers("minecraft", "There are 0 of a max of 20 players online:"));
        Assert.Empty(PlayerAdminService.ParsePlayers("minecraft", "There are 0 of a max of 20 players online."));
        Assert.Empty(PlayerAdminService.ParsePlayers("minecraft", "Online players (0/20): (none)"));

        var grouped = PlayerAdminService.ParsePlayers("minecraft", "There are 2 of a max of 20 players online:\ndefault: Steve, Alex");
        Assert.Equal(2, grouped.Count);
        Assert.Equal("Steve", grouped[0].Name);
        Assert.Equal("Alex", grouped[1].Name);
    }

    [Fact]
    public async Task RemoteAdminRouter_QueryMinecraftStatusAndGetPlayerCount_WorkWithoutRcon()
    {
        var payload = JsonSerializer.Serialize(new
        {
            version = new { name = "1.21.4", protocol = 769 },
            players = new
            {
                max = 20,
                online = 2,
                sample = new[]
                {
                    new { name = "Steve", id = "11111111-1111-1111-1111-111111111111" },
                    new { name = "Alex", id = "22222222-2222-2222-2222-222222222222" }
                }
            }
        });

        await using var mockServer = new MockMinecraftSlpServer(payload);
        var status = await RemoteAdminRouter.QueryMinecraftStatusAsync("127.0.0.1", mockServer.Port, timeoutSeconds: 5);

        Assert.NotNull(status);
        Assert.Equal(2, status.OnlinePlayers);
        Assert.Equal(20, status.MaxPlayers);
        Assert.Equal("1.21.4", status.VersionName);
        Assert.Equal(2, status.SamplePlayers.Count);
        Assert.Equal("Steve", status.SamplePlayers[0].Name);
        Assert.Equal("11111111-1111-1111-1111-111111111111", status.SamplePlayers[0].PlayerId);
        Assert.Equal("Alex", status.SamplePlayers[1].Name);

        var profile = new ServerProfile
        {
            GameId = "minecraft",
            GamePort = mockServer.Port,
            RconEnabled = false
        };
        var mc = new MinecraftGameDefinition();
        using var router = new RemoteAdminRouter();

        var count = await router.GetPlayerCountAsync(profile, mc);
        Assert.Equal(2, count);

        var playerAdmin = new PlayerAdminService(router);
        var players = await playerAdmin.GetOnlinePlayersAsync(profile, mc);
        Assert.Equal(2, players.Count);
        Assert.Equal("Steve", players[0].Name);
        Assert.Equal("Alex", players[1].Name);

        var ping = await RemoteAdminRouter.ProbeMinecraftStatusPingAsync("127.0.0.1", mockServer.Port, timeoutSeconds: 5);
        Assert.True(ping.IsSupported);
        Assert.True(ping.IsResponsive);
    }

    [Theory]
    [InlineData("[12:34:56] [Server thread/INFO]: Alice joined the game", "Alice", null)]
    [InlineData("[12:34:56 INFO]: Bob joined the game", "Bob", null)]
    [InlineData("[25Dec2026 19:13:31.123] [Server thread/INFO] [net.minecraft.server.MinecraftServer/]: .BedrockPlayer joined the game", ".BedrockPlayer", null)]
    [InlineData("§eCharlie joined the game§r", "Charlie", null)]
    [InlineData("\x1B[33mDana joined the game\x1B[0m", "Dana", null)]
    [InlineData("[12:34:56] [Server thread/INFO]: Alice left the game", null, "Alice")]
    [InlineData("[12:34:56 INFO]: Bob lost connection: Disconnected", null, "Bob")]
    [InlineData("Eve lost connection: Timed out", null, "Eve")]
    [InlineData("[12:34:56] [Server thread/INFO]: <Steve> Alice joined the game", null, null)]
    [InlineData("[12:34:56] [Server thread/INFO]: [Not Secure] <Steve> Alice left the game", null, null)]
    [InlineData("[12:34:56] [Server thread/INFO]: [Server] Alice joined the game", null, null)]
    [InlineData("<Steve> Bob lost connection: fake", null, null)]
    [InlineData("[12:34:56 INFO]: (/127.0.0.1:54321) lost connection: Timed out", null, null)]
    [InlineData("[12:34:56 INFO]: com.mojang.authlib.GameProfile@1234 lost connection: Disconnected", null, null)]
    public void ServerProcessManager_TryParseMinecraftConsolePlayerEvent_PreventsChatSpoofing(
        string line,
        string? expectedJoined,
        string? expectedLeft)
    {
        var (joined, left) = ServerProcessManager.TryParseMinecraftConsolePlayerEvent(line);
        Assert.Equal(expectedJoined, joined);
        Assert.Equal(expectedLeft, left);
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private sealed class MockMinecraftSlpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;
        private readonly byte[] _responsePacket;

        public int Port { get; }

        public MockMinecraftSlpServer(string jsonPayload)
        {
            _responsePacket = BuildStatusResponsePacket(jsonPayload);
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(() => ServeAsync(_cts.Token));
        }

        private async Task ServeAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                _ = Task.Run(async () =>
                {
                    using (client)
                    await using (var stream = client.GetStream())
                    {
                        try
                        {
                            // Read handshake packet
                            var handshakeLen = await ReadVarIntAsync(stream, ct).ConfigureAwait(false);
                            var handshakeBuf = new byte[handshakeLen];
                            await stream.ReadExactlyAsync(handshakeBuf, ct).ConfigureAwait(false);

                            // Read status request packet (length=1, packetId=0x00)
                            var reqLen = await ReadVarIntAsync(stream, ct).ConfigureAwait(false);
                            var reqBuf = new byte[reqLen];
                            await stream.ReadExactlyAsync(reqBuf, ct).ConfigureAwait(false);

                            // Send status response
                            await stream.WriteAsync(_responsePacket, ct).ConfigureAwait(false);
                            await stream.FlushAsync(ct).ConfigureAwait(false);
                        }
                        catch
                        {
                            // Ignore client disconnect
                        }
                    }
                }, ct);
            }
        }

        private static byte[] BuildStatusResponsePacket(string jsonPayload)
        {
            var jsonBytes = Encoding.UTF8.GetBytes(jsonPayload);
            using var body = new MemoryStream();
            WriteVarInt(body, 0x00); // packetId
            WriteVarInt(body, jsonBytes.Length);
            body.Write(jsonBytes, 0, jsonBytes.Length);

            var bodyBytes = body.ToArray();
            using var packet = new MemoryStream();
            WriteVarInt(packet, bodyBytes.Length);
            packet.Write(bodyBytes, 0, bodyBytes.Length);
            return packet.ToArray();
        }

        private static void WriteVarInt(Stream stream, int value)
        {
            var unsigned = (uint)value;
            while ((unsigned & ~0x7Fu) != 0)
            {
                stream.WriteByte((byte)((unsigned & 0x7Fu) | 0x80u));
                unsigned >>= 7;
            }
            stream.WriteByte((byte)unsigned);
        }

        private static async Task<int> ReadVarIntAsync(Stream stream, CancellationToken ct)
        {
            var numRead = 0;
            var result = 0;
            var single = new byte[1];

            while (true)
            {
                var read = await stream.ReadAsync(single.AsMemory(0, 1), ct).ConfigureAwait(false);
                if (read == 0)
                    throw new EndOfStreamException();

                var value = single[0] & 0x7F;
                result |= value << (7 * numRead);
                numRead++;
                if (numRead > 5)
                    throw new InvalidDataException();

                if ((single[0] & 0x80) == 0)
                    return result;
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _acceptLoop.ConfigureAwait(false); } catch { }
            _cts.Dispose();
        }
    }
}

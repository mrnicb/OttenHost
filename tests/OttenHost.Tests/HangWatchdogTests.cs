using System.Net;
using System.Net.Sockets;
using System.Text;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Automation;
using OttenHost.Services.Process;
using OttenHost.Services.RemoteAdmin;
using Xunit;

namespace OttenHost.Tests;

public sealed class HangWatchdogTests
{
    private static ServerProfile CreateProfile(
        bool enabled = true,
        int graceMinutes = 5,
        int intervalSeconds = 60,
        int failureThreshold = 3)
        => new()
        {
            Id = "wd-1",
            Name = "Watchdog Test Server",
            GameId = "asa",
            EnableHangWatchdog = enabled,
            HangWatchdogGracePeriodMinutes = graceMinutes,
            HangWatchdogIntervalSeconds = intervalSeconds,
            HangWatchdogFailureThreshold = failureThreshold
        };

    [Fact]
    public async Task EvaluateServerAsync_IgnoresPingsDuringGracePeriod_AndChecksOnceElapsed()
    {
        var profile = CreateProfile(graceMinutes: 5, intervalSeconds: 60, failureThreshold: 3);
        var startedAt = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var state = new ServerRuntimeState { ServerId = profile.Id, Status = ServerStatus.Online, ProcessId = 42, StartedAt = startedAt };
        var pingCalls = 0;

        using var watchdog = new HangWatchdogService(
            () => [profile],
            _ => state,
            _ => new ArkAscendedGameDefinition(),
            _ => false,
            (_, _, _) =>
            {
                pingCalls++;
                return Task.FromResult(new WatchdogPingResult(true, true, "OK"));
            },
            (_, _, _, _) => Task.FromResult(true));

        Assert.Equal(WatchdogCheckOutcome.InGracePeriod, await watchdog.EvaluateServerAsync(profile, startedAt.AddMinutes(2)));
        Assert.Equal(WatchdogCheckOutcome.InGracePeriod, await watchdog.EvaluateServerAsync(profile, startedAt.AddMinutes(4).AddSeconds(59)));
        Assert.Equal(0, pingCalls);

        Assert.Equal(WatchdogCheckOutcome.Healthy, await watchdog.EvaluateServerAsync(profile, startedAt.AddMinutes(5)));
        Assert.Equal(1, pingCalls);

        // Respect interval before next ping
        Assert.Equal(WatchdogCheckOutcome.IntervalNotElapsed, await watchdog.EvaluateServerAsync(profile, startedAt.AddMinutes(5).AddSeconds(30)));
        Assert.Equal(1, pingCalls);
    }

    [Theory]
    [InlineData(ServerStatus.Installing, false)]
    [InlineData(ServerStatus.Updating, false)]
    [InlineData(ServerStatus.Stopping, false)]
    [InlineData(ServerStatus.Starting, false)]
    [InlineData(ServerStatus.Online, true)]
    public async Task EvaluateServerAsync_PausesDuringInstallingUpdatingStoppingAndActiveBackup(
        ServerStatus status,
        bool backupRunning)
    {
        var profile = CreateProfile(graceMinutes: 0, intervalSeconds: 10, failureThreshold: 1);
        var now = new DateTimeOffset(2026, 12, 18, 12, 10, 0, TimeSpan.Zero);
        var state = new ServerRuntimeState { ServerId = profile.Id, Status = status, ProcessId = 100, StartedAt = now.AddMinutes(-10) };
        var pingCalls = 0;

        using var watchdog = new HangWatchdogService(
            () => [profile],
            _ => state,
            _ => new ArkAscendedGameDefinition(),
            _ => backupRunning,
            (_, _, _) =>
            {
                pingCalls++;
                return Task.FromResult(new WatchdogPingResult(true, false, "Timeout"));
            },
            (_, _, _, _) => Task.FromResult(true));

        var outcome = await watchdog.EvaluateServerAsync(profile, now);
        Assert.Equal(WatchdogCheckOutcome.PausedForMaintenance, outcome);
        Assert.Equal(0, pingCalls);
    }

    [Fact]
    public async Task EvaluateServerAsync_CountsConsecutiveFailures_ResetsAfterHealthyPing_AndTriggersAtThreshold()
    {
        var profile = CreateProfile(graceMinutes: 0, intervalSeconds: 10, failureThreshold: 3);
        var t0 = new DateTimeOffset(2026, 12, 18, 12, 10, 0, TimeSpan.Zero);
        var state = new ServerRuntimeState { ServerId = profile.Id, Status = ServerStatus.Online, ProcessId = 200, StartedAt = t0.AddMinutes(-10) };

        var nextPing = false;
        var restartCalls = 0;

        using var watchdog = new HangWatchdogService(
            () => [profile],
            _ => state,
            _ => new ArkAscendedGameDefinition(),
            _ => false,
            (_, _, _) => Task.FromResult(new WatchdogPingResult(true, nextPing, nextPing ? "OK" : "RCON timeout")),
            (_, _, _, _) =>
            {
                restartCalls++;
                return Task.FromResult(true);
            });

        // 2 failures
        Assert.Equal(WatchdogCheckOutcome.FailureCounted, await watchdog.EvaluateServerAsync(profile, t0));
        Assert.Equal(WatchdogCheckOutcome.FailureCounted, await watchdog.EvaluateServerAsync(profile, t0.AddSeconds(15)));

        // Healthy ping resets counter
        nextPing = true;
        Assert.Equal(WatchdogCheckOutcome.Healthy, await watchdog.EvaluateServerAsync(profile, t0.AddSeconds(30)));

        // Need full 3 consecutive failures again
        nextPing = false;
        Assert.Equal(WatchdogCheckOutcome.FailureCounted, await watchdog.EvaluateServerAsync(profile, t0.AddSeconds(45)));
        Assert.Equal(WatchdogCheckOutcome.FailureCounted, await watchdog.EvaluateServerAsync(profile, t0.AddSeconds(60)));
        Assert.Equal(0, restartCalls);

        Assert.Equal(WatchdogCheckOutcome.RestartTriggered, await watchdog.EvaluateServerAsync(profile, t0.AddSeconds(75)));
        Assert.Equal(1, restartCalls);
    }

    [Fact]
    public async Task EvaluateServerAsync_IntegratesWithCrashLoopProtection_PausesAtThirdTriggerInFiveMinutes()
    {
        var profile = CreateProfile(graceMinutes: 0, intervalSeconds: 10, failureThreshold: 1);
        var t0 = new DateTimeOffset(2026, 12, 18, 12, 10, 0, TimeSpan.Zero);
        var state = new ServerRuntimeState { ServerId = profile.Id, Status = ServerStatus.Online, ProcessId = 300, StartedAt = t0.AddMinutes(-10) };
        var crashHistory = new List<DateTimeOffset>();
        var currentNow = t0;
        var restartsExecuted = 0;

        using var watchdog = new HangWatchdogService(
            () => [profile],
            _ => state,
            _ => new ArkAscendedGameDefinition(),
            _ => false,
            (_, _, _) => Task.FromResult(new WatchdogPingResult(true, false, "Frozen")),
            (_, _, _, _) =>
            {
                if (ServerProcessManager.ShouldPauseForCrashLoop(crashHistory, currentNow, maxCrashesInWindow: 3, window: TimeSpan.FromMinutes(5)))
                    return Task.FromResult(false);

                restartsExecuted++;
                return Task.FromResult(true);
            });

        // 1st hang restart
        Assert.Equal(WatchdogCheckOutcome.RestartTriggered, await watchdog.EvaluateServerAsync(profile, currentNow));

        // 2nd hang restart (1 minute later)
        currentNow = t0.AddMinutes(1);
        Assert.Equal(WatchdogCheckOutcome.RestartTriggered, await watchdog.EvaluateServerAsync(profile, currentNow));

        // 3rd hang within 5 min triggers crash-loop pause
        currentNow = t0.AddMinutes(2);
        Assert.Equal(WatchdogCheckOutcome.PausedForCrashLoop, await watchdog.EvaluateServerAsync(profile, currentNow));
        Assert.Equal(2, restartsExecuted);

        // Subsequent evaluations stay paused for the same run
        currentNow = t0.AddMinutes(3);
        Assert.Equal(WatchdogCheckOutcome.PausedForCrashLoop, await watchdog.EvaluateServerAsync(profile, currentNow));
    }

    [Fact]
    public async Task EvaluateServerAsync_SkipsCleanlyWhenProtocolUnsupported_AndDisabledByDefault()
    {
        var defaultProfile = new ServerProfile();
        Assert.False(defaultProfile.EnableHangWatchdog);

        var profile = CreateProfile(graceMinutes: 0, intervalSeconds: 10, failureThreshold: 1);
        var now = new DateTimeOffset(2026, 12, 18, 12, 10, 0, TimeSpan.Zero);
        var state = new ServerRuntimeState { ServerId = profile.Id, Status = ServerStatus.Online, ProcessId = 400, StartedAt = now.AddMinutes(-10) };
        var restartCalls = 0;

        using var watchdog = new HangWatchdogService(
            () => [profile],
            _ => state,
            _ => new ArkAscendedGameDefinition(),
            _ => false,
            (_, _, _) => Task.FromResult(new WatchdogPingResult(IsSupported: false, IsResponsive: true, "No RCON")),
            (_, _, _, _) =>
            {
                restartCalls++;
                return Task.FromResult(true);
            });

        Assert.Equal(WatchdogCheckOutcome.UnsupportedProtocol, await watchdog.EvaluateServerAsync(profile, now));
        Assert.Equal(0, restartCalls);
    }

    [Fact]
    public async Task EvaluateAllOnceAsync_RunsServerChecksInParallel()
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 10, 0, TimeSpan.Zero);
        var profiles = Enumerable.Range(1, 4)
            .Select(i => new ServerProfile
            {
                Id = $"par-{i}",
                Name = $"Parallel {i}",
                GameId = "asa",
                EnableHangWatchdog = true,
                HangWatchdogGracePeriodMinutes = 0,
                HangWatchdogIntervalSeconds = 10,
                HangWatchdogFailureThreshold = 3
            })
            .ToList();

        var activeConcurrent = 0;
        var maxConcurrent = 0;
        var completedChecks = 0;
        var concurrentOverlapReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var watchdog = new HangWatchdogService(
            () => profiles,
            p => new ServerRuntimeState { ServerId = p.Id, Status = ServerStatus.Online, ProcessId = 500, StartedAt = now.AddMinutes(-10) },
            _ => new ArkAscendedGameDefinition(),
            _ => false,
            async (_, _, ct) =>
            {
                var current = Interlocked.Increment(ref activeConcurrent);
                try
                {
                    int prev;
                    do
                    {
                        prev = Volatile.Read(ref maxConcurrent);
                        if (current <= prev)
                            break;
                    } while (Interlocked.CompareExchange(ref maxConcurrent, current, prev) != prev);

                    if (current >= 2)
                        concurrentOverlapReached.TrySetResult();

                    // Deterministic barrier: hold the first concurrent worker until at least one peer enters
                    await concurrentOverlapReached.Task.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                    Interlocked.Increment(ref completedChecks);
                    return new WatchdogPingResult(true, true, "OK");
                }
                finally
                {
                    Interlocked.Decrement(ref activeConcurrent);
                }
            },
            (_, _, _, _) => Task.FromResult(true));

        using var overallCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await watchdog.EvaluateAllOnceAsync(now, overallCts.Token);

        Assert.True(concurrentOverlapReached.Task.IsCompletedSuccessfully, "Expected at least 2 checks to overlap concurrently.");
        Assert.True(maxConcurrent >= 2, $"Expected parallel execution, got maxConcurrent={maxConcurrent}");
        Assert.Equal(profiles.Count, completedChecks);
    }

    [Fact]
    public async Task ProbeMinecraftStatusPingAsync_ValidatesRealStatusHandshakeResponse()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            var buf = new byte[256];
            _ = await stream.ReadAsync(buf);

            // Minimal valid Status Response packet: [packetLen][0x00][jsonLen][json]
            var json = Encoding.UTF8.GetBytes("{\"version\":{\"name\":\"1.21.4\"}}");
            var payloadLen = 1 + 1 + json.Length;
            var response = new List<byte> { (byte)payloadLen, 0x00, (byte)json.Length };
            response.AddRange(json);
            await stream.WriteAsync(response.ToArray());
            await stream.FlushAsync();
        });

        var result = await RemoteAdminRouter.ProbeMinecraftStatusPingAsync("127.0.0.1", port, timeoutSeconds: 5);
        await serverTask;

        Assert.True(result.IsSupported);
        Assert.True(result.IsResponsive);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    [Fact]
    public async Task ProbeSatisfactoryHealthCheckAsync_CallsUnauthenticatedHealthCheckEndpoint()
    {
        string? capturedBody = null;
        string? capturedAuth = null;

        using var httpClient = new HttpClient(new StubHttpHandler(req =>
        {
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedBody = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"data\":{\"health\":\"healthy\"}}", Encoding.UTF8, "application/json")
            };
        }));

        using var satClient = new SatisfactoryHttpsClient(httpClient);
        using var router = new RemoteAdminRouter(satisfactoryClient: satClient);
        var profile = new ServerProfile { GameId = "satisfactory", GamePort = 7777 };

        var okResult = await router.ProbeSatisfactoryHealthCheckAsync(profile, timeoutSeconds: 5);
        Assert.True(okResult.IsSupported);
        Assert.True(okResult.IsResponsive);
        Assert.Null(capturedAuth);
        Assert.Contains("\"HealthCheck\"", capturedBody);
    }
}

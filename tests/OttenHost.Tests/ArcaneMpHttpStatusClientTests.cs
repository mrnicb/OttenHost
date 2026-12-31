using System.Net;
using System.Text;
using OttenHost.Services.RemoteAdmin;
using Xunit;

namespace OttenHost.Tests;

public sealed class ArcaneMpHttpStatusClientTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    [Theory]
    [InlineData("""{"players": 5, "maxplayers": 32, "name": "Arcane Realm"}""", 5, 32, "Arcane Realm")]
    [InlineData("""{"players": ["Alice", "Bob"], "maxPlayers": 16, "serverName": "My HMP"}""", 2, 16, "My HMP")]
    [InlineData("""{"onlinePlayers": 12, "max_players": 64, "hostname": "EU-1"}""", 12, 64, "EU-1")]
    [InlineData("""{"currentPlayers": 3, "slots": 10}""", 3, 10, null)]
    [InlineData("""{"clients": [{"id": 1}, {"id": 2}, {"id": 3}], "maxClients": 20}""", 3, 20, null)]
    [InlineData("""{"server": {"playerCount": 7, "maxPlayers": 40, "name": "Wrapped"}}""", 7, 40, "Wrapped")]
    [InlineData("""{"players": {"online": 4, "max": 24}, "name": "NestedPlayers"}""", 4, 24, "NestedPlayers")]
    public void TryParseStatusJson_ParsesCommonPayloadShapes(
        string json,
        int expectedPlayers,
        int expectedMaxPlayers,
        string? expectedName)
    {
        var ok = ArcaneMpHttpStatusClient.TryParseStatusJson(json, out var snapshot);

        Assert.True(ok);
        Assert.True(snapshot.IsReachable);
        Assert.Equal(expectedPlayers, snapshot.PlayerCount);
        Assert.Equal(expectedMaxPlayers, snapshot.MaxPlayers);
        Assert.Equal(expectedName, snapshot.ServerName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"unrelated": true}""")]
    public void TryParseStatusJson_ReturnsFalseForInvalidOrUnrelatedPayloads(string json)
    {
        var ok = ArcaneMpHttpStatusClient.TryParseStatusJson(json, out var snapshot);
        Assert.False(ok);
        Assert.False(snapshot.IsReachable);
    }

    [Fact]
    public async Task ProbeAsync_FallsBackFromInfoToStatusEndpoint()
    {
        var requestedPaths = new List<string>();
        using var handler = new StubHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            requestedPaths.Add(path);
            if (path == "/status")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"playerCount": 9, "maxPlayers": 50, "name": "Fallback Server"}""", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var client = new ArcaneMpHttpStatusClient(http);

        var snapshot = await client.ProbeAsync("127.0.0.1", 27016);

        Assert.True(snapshot.IsReachable);
        Assert.Equal(9, snapshot.PlayerCount);
        Assert.Equal(50, snapshot.MaxPlayers);
        Assert.Equal("Fallback Server", snapshot.ServerName);
        Assert.Equal(["/info", "/status"], requestedPaths);
    }

    [Fact]
    public async Task ProbeAsync_ReturnsUnreachableWithoutThrowing_ForInvalidOrClosedPort()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(400) };
        var client = new ArcaneMpHttpStatusClient(http);

        var invalidPort = await client.ProbeAsync("127.0.0.1", 0);
        Assert.False(invalidPort.IsReachable);
        Assert.Null(invalidPort.PlayerCount);

        // Port 1 on loopback is guaranteed closed/unreachable without throwing
        var unreachable = await client.ProbeAsync("127.0.0.1", 1);
        Assert.False(unreachable.IsReachable);
        Assert.Null(unreachable.PlayerCount);
    }
}

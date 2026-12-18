using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OttenHost.Core.Models;

namespace OttenHost.Services.RemoteAdmin;

/// <summary>
/// Palworld official HTTP REST API client (Basic auth admin:AdminPassword on RestApiPort).
/// </summary>
public sealed class PalworldRestClient : IRemoteAdminClient
{
    private readonly HttpClient _httpClient;

    public PalworldRestClient(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
    }

    public async Task<string> SendCommandAsync(ServerProfile profile, string command, CancellationToken cancellationToken = default)
    {
        if (!profile.RestApiEnabled || profile.RestApiPort <= 0)
            throw new InvalidOperationException("Palworld REST-API ist nicht aktiviert.");

        var baseUri = $"http://127.0.0.1:{profile.RestApiPort}/v1/api";
        var trimmed = command.Trim();
        var parts = trimmed.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var verb = parts.Length > 0 ? parts[0].ToLowerInvariant() : string.Empty;
        var arg = parts.Length > 1 ? parts[1].Trim() : string.Empty;

        return verb switch
        {
            "info" => await SendGetAsync($"{baseUri}/info", profile.AdminPassword, cancellationToken),
            "showplayers" or "players" => await FormatPlayersAsync($"{baseUri}/players", profile.AdminPassword, cancellationToken),
            "save" => await SendPostAsync($"{baseUri}/save", profile.AdminPassword, new { }, cancellationToken),
            "broadcast" or "announce" => await SendPostAsync($"{baseUri}/announce", profile.AdminPassword, new { message = arg }, cancellationToken),
            "kickplayer" or "kick" => await SendPostAsync($"{baseUri}/kick", profile.AdminPassword, new { userid = arg, message = "Gekickt durch Admin" }, cancellationToken),
            "banplayer" or "ban" => await SendPostAsync($"{baseUri}/ban", profile.AdminPassword, new { userid = arg, message = "Gebannt durch Admin" }, cancellationToken),
            "shutdown" => await SendShutdownAsync($"{baseUri}/shutdown", profile.AdminPassword, arg, cancellationToken),
            _ => throw new NotSupportedException($"REST-API unterstützt Befehl '{command}' nicht direkt. Für freie Befehle RCON aktivieren.")
        };
    }

    private async Task<string> SendShutdownAsync(string url, string adminPassword, string arg, CancellationToken ct)
    {
        var waittime = 10;
        var message = "Server fährt herunter...";
        if (!string.IsNullOrWhiteSpace(arg))
        {
            var split = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (int.TryParse(split[0], out var seconds))
            {
                waittime = Math.Max(1, seconds);
                if (split.Length > 1)
                    message = split[1];
            }
            else
            {
                message = arg;
            }
        }

        return await SendPostAsync(url, adminPassword, new { waittime, message }, ct);
    }

    private async Task<string> FormatPlayersAsync(string url, string password, CancellationToken ct)
    {
        var json = await SendGetAsync(url, password, ct);
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("players", out var players) && players.ValueKind == JsonValueKind.Array)
            {
                var lines = new List<string> { "name, playeruid, userid" };
                foreach (var p in players.EnumerateArray())
                {
                    var name = p.TryGetProperty("name", out var n) ? n.GetString() : "?";
                    var uid = p.TryGetProperty("playerId", out var u) ? u.GetString() : "";
                    var userId = p.TryGetProperty("userId", out var id) ? id.GetString() : "";
                    lines.Add($"{name}, {uid}, {userId}");
                }
                return string.Join(Environment.NewLine, lines);
            }
        }
        catch
        {
            // Fall back to raw JSON
        }

        return json;
    }

    private async Task<string> SendGetAsync(string url, string password, CancellationToken ct)
    {
        using var req = CreateRequest(HttpMethod.Get, url, password);
        using var resp = await _httpClient.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        resp.EnsureSuccessStatusCode();
        return string.IsNullOrWhiteSpace(body) ? "OK" : body;
    }

    private async Task<string> SendPostAsync(string url, string password, object payload, CancellationToken ct)
    {
        using var req = CreateRequest(HttpMethod.Post, url, password);
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var resp = await _httpClient.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        resp.EnsureSuccessStatusCode();
        return string.IsNullOrWhiteSpace(body) ? "OK" : body;
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string password)
    {
        var req = new HttpRequestMessage(method, url);
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"admin:{password}"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        return req;
    }
}

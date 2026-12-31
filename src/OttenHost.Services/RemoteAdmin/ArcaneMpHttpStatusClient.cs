using System.Globalization;
using System.Text.Json;

namespace OttenHost.Services.RemoteAdmin;

public sealed record ArcaneMpStatusSnapshot(
    bool IsReachable,
    int? PlayerCount,
    int? MaxPlayers,
    string? ServerName);

/// <summary>
/// Lightweight, non-throwing HTTP status prober for ArcaneMP's optional TCP status endpoint (default port 27016).
/// </summary>
public sealed class ArcaneMpHttpStatusClient
{
    private static readonly string[] ProbePaths = ["/info", "/status", "/"];

    private static readonly string[] PlayerCountKeys =
    [
        "players",
        "playerCount",
        "onlinePlayers",
        "currentPlayers",
        "connectedPlayers",
        "numPlayers",
        "clients"
    ];

    private static readonly string[] MaxPlayerKeys =
    [
        "maxplayers",
        "maxPlayers",
        "max_players",
        "maxClients",
        "slots"
    ];

    private static readonly string[] ServerNameKeys =
    [
        "name",
        "serverName",
        "server_name",
        "hostname",
        "title"
    ];

    private readonly HttpClient _httpClient;

    public ArcaneMpHttpStatusClient(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
    }

    public async Task<ArcaneMpStatusSnapshot> ProbeAsync(string host, int port, CancellationToken ct = default)
    {
        if (port is <= 0 or > 65535)
            return new ArcaneMpStatusSnapshot(false, null, null, null);

        var safeHost = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();
        var reachableWithoutPayload = false;

        foreach (var path in ProbePaths)
        {
            var url = $"http://{safeHost}:{port}{path}";
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    continue;

                reachableWithoutPayload = true;
                var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (TryParseStatusJson(body, out var parsed))
                    return parsed;
            }
            catch (HttpRequestException)
            {
                // Port/host unreachable: abort remaining fallback paths immediately.
                return new ArcaneMpStatusSnapshot(false, null, null, null);
            }
            catch (OperationCanceledException)
            {
                return new ArcaneMpStatusSnapshot(false, null, null, null);
            }
            catch
            {
                return new ArcaneMpStatusSnapshot(false, null, null, null);
            }
        }

        return new ArcaneMpStatusSnapshot(reachableWithoutPayload, null, null, null);
    }

    public static bool TryParseStatusJson(string? json, out ArcaneMpStatusSnapshot snapshot)
    {
        snapshot = new ArcaneMpStatusSnapshot(false, null, null, null);
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            if (TryExtractSnapshot(doc.RootElement, out snapshot))
                return true;

            foreach (var wrapperName in new[] { "server", "data", "info", "status" })
            {
                if (TryGetPropertyIgnoreCase(doc.RootElement, wrapperName, out var nested) &&
                    nested.ValueKind == JsonValueKind.Object &&
                    TryExtractSnapshot(nested, out snapshot))
                {
                    return true;
                }
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryExtractSnapshot(JsonElement obj, out ArcaneMpStatusSnapshot snapshot)
    {
        int? playerCount = null;
        int? maxPlayers = null;
        string? serverName = null;

        foreach (var key in PlayerCountKeys)
        {
            if (!TryGetPropertyIgnoreCase(obj, key, out var el))
                continue;

            if (TryReadPlayerCount(el, out var count, out var nestedMax))
            {
                playerCount = count;
                if (nestedMax.HasValue && !maxPlayers.HasValue)
                    maxPlayers = nestedMax;
                break;
            }
        }

        foreach (var key in MaxPlayerKeys)
        {
            if (TryGetPropertyIgnoreCase(obj, key, out var el) && TryReadInt(el, out var max))
            {
                maxPlayers = max;
                break;
            }
        }

        foreach (var key in ServerNameKeys)
        {
            if (TryGetPropertyIgnoreCase(obj, key, out var el) && el.ValueKind == JsonValueKind.String)
            {
                var str = el.GetString();
                if (!string.IsNullOrWhiteSpace(str))
                {
                    serverName = str;
                    break;
                }
            }
        }

        if (playerCount.HasValue || maxPlayers.HasValue || !string.IsNullOrWhiteSpace(serverName))
        {
            snapshot = new ArcaneMpStatusSnapshot(true, playerCount, maxPlayers, serverName);
            return true;
        }

        snapshot = new ArcaneMpStatusSnapshot(false, null, null, null);
        return false;
    }

    private static bool TryReadPlayerCount(JsonElement element, out int count, out int? nestedMax)
    {
        count = 0;
        nestedMax = null;

        if (TryReadInt(element, out count))
            return true;

        if (element.ValueKind == JsonValueKind.Array)
        {
            count = element.GetArrayLength();
            return true;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            if (TryGetPropertyIgnoreCase(element, "max", out var maxEl) && TryReadInt(maxEl, out var maxVal))
                nestedMax = maxVal;

            foreach (var subKey in new[] { "online", "current", "count", "list", "items" })
            {
                if (!TryGetPropertyIgnoreCase(element, subKey, out var subEl))
                    continue;

                if (TryReadInt(subEl, out count))
                    return true;

                if (subEl.ValueKind == JsonValueKind.Array)
                {
                    count = subEl.GetArrayLength();
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryReadInt(JsonElement element, out int value)
    {
        value = 0;
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value) && value >= 0)
            return true;

        if (element.ValueKind == JsonValueKind.String &&
            int.TryParse(element.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) &&
            value >= 0)
        {
            return true;
        }

        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}

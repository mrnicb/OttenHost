using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OttenHost.Core.Models;

namespace OttenHost.Services.RemoteAdmin;

/// <summary>
/// Satisfactory 1.0+ Dedicated Server HTTPS JSON API client (/api/v1 on GamePort TCP, Bearer Token auth).
/// Accepts self-signed certificates on loopback and private LAN server hosts.
/// </summary>
public sealed class SatisfactoryHttpsClient : IRemoteAdminClient, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    public SatisfactoryHttpsClient(HttpClient? httpClient = null)
    {
        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsClient = false;
            return;
        }

        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = static (req, _, _, errors) =>
            {
                if (errors == System.Net.Security.SslPolicyErrors.None)
                    return true;

                var host = req.RequestUri?.Host;
                if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (IPAddress.TryParse(host, out var ip))
                {
                    if (IPAddress.IsLoopback(ip))
                        return true;

                    // Allow private LAN subnets (10.x, 172.16-31.x, 192.168.x) for self-hosted servers
                    var bytes = ip.GetAddressBytes();
                    if (bytes.Length == 4 &&
                        (bytes[0] == 10 ||
                         (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                         (bytes[0] == 192 && bytes[1] == 168)))
                        return true;
                }

                return false;
            }
        };

        _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        _ownsClient = true;
    }

    public async Task<string> SendCommandAsync(ServerProfile profile, string command, CancellationToken cancellationToken = default)
    {
        var port = profile.GamePort > 0 ? profile.GamePort : 7777;
        var token = !string.IsNullOrWhiteSpace(profile.SatisfactoryApiToken)
            ? profile.SatisfactoryApiToken.Trim()
            : profile.AdminPassword.Trim();

        var trimmed = command.Trim();
        var parts = trimmed.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var verb = parts.Length > 0 ? parts[0] : "QueryServerState";
        var arg = parts.Length > 1 ? parts[1].Trim() : string.Empty;

        string functionName;
        object? data = null;

        if (verb.Equals("HealthCheck", StringComparison.OrdinalIgnoreCase))
        {
            functionName = "HealthCheck";
            data = new { ClientCustomData = "OttenHost" };
        }
        else if (verb.Equals("QueryServerState", StringComparison.OrdinalIgnoreCase) ||
                 verb.Equals("status", StringComparison.OrdinalIgnoreCase))
        {
            functionName = "QueryServerState";
        }
        else if (verb.Equals("SaveGame", StringComparison.OrdinalIgnoreCase) ||
                 verb.Equals("save", StringComparison.OrdinalIgnoreCase))
        {
            functionName = "SaveGame";
            data = new { SaveName = string.IsNullOrWhiteSpace(arg) ? $"OttenHost_{DateTime.Now:yyyyMMdd_HHmmss}" : arg };
        }
        else if (verb.Equals("Shutdown", StringComparison.OrdinalIgnoreCase))
        {
            functionName = "Shutdown";
        }
        else
        {
            functionName = "RunCommand";
            data = new { Command = trimmed };
        }

        var url = $"https://127.0.0.1:{port}/api/v1";
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        if (!string.IsNullOrWhiteSpace(token))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var payloadJson = data is null
            ? JsonSerializer.Serialize(new { function = functionName })
            : JsonSerializer.Serialize(new { function = functionName, data });

        req.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
        using var resp = await _httpClient.SendAsync(req, cancellationToken);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        resp.EnsureSuccessStatusCode();
        return string.IsNullOrWhiteSpace(body) ? "OK" : body;
    }

    public void Dispose()
    {
        if (_ownsClient)
            _httpClient.Dispose();
    }
}

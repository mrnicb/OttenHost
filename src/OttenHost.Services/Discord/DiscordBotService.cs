using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using OttenHost.Core.Models;

namespace OttenHost.Services.Discord;

public interface IDiscordCommandHandler
{
    Task<string> HandleStatusCommandAsync();
    Task<string> HandleStartCommandAsync(string serverQuery);
    Task<string> HandleStopCommandAsync(string serverQuery);
    Task<string> HandleRestartCommandAsync(string serverQuery);
    Task<string> HandleUpdateCommandAsync(string serverQuery);
}

/// <summary>
/// Lightweight modular Discord Gateway v10 WebSocket bot for remote server control.
/// </summary>
public sealed class DiscordBotService : IDisposable
{
    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private CancellationTokenSource? _cts;
    private Task? _runTask;
    private IDiscordCommandHandler? _handler;
    private DiscordBotSettings _settings = new();

    public bool IsConnected { get; private set; }
    public string StatusText { get; private set; } = "Deaktiviert";

    public event Action<string>? StatusChanged;

    public void Start(DiscordBotSettings settings, IDiscordCommandHandler handler)
    {
        Stop();
        _settings = settings;
        _handler = handler;

        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.BotToken))
        {
            UpdateStatus(false, settings.Enabled ? "Kein Bot-Token konfiguriert" : "Deaktiviert");
            return;
        }

        _cts = new CancellationTokenSource();
        _runTask = Task.Run(() => RunGatewayLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        UpdateStatus(false, "Gestoppt");
    }

    private async Task RunGatewayLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                UpdateStatus(false, "Verbinde mit Discord Gateway...");
                using var ws = new ClientWebSocket();
                await ws.ConnectAsync(new Uri("wss://gateway.discord.gg/?v=10&encoding=json"), ct);

                var helloJson = await ReceiveMessageAsync(ws, ct);
                if (helloJson is null)
                    continue;

                var heartbeatMs = 41250;
                using (var doc = JsonDocument.Parse(helloJson))
                {
                    if (doc.RootElement.TryGetProperty("d", out var d) && d.TryGetProperty("heartbeat_interval", out var hb))
                        heartbeatMs = hb.GetInt32();
                }

                // Send Identify (Intents: Guilds (1) | GuildMessages (512) | MessageContent (32768) = 33281)
                var identify = new
                {
                    op = 2,
                    d = new
                    {
                        token = _settings.BotToken.Trim(),
                        intents = 33281,
                        properties = new { os = "windows", browser = "OttenHost", device = "OttenHost" }
                    }
                };
                await SendJsonAsync(ws, identify, ct);

                long? lastSeq = null;
                using var hbCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var hbTask = Task.Run(async () =>
                {
                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(heartbeatMs));
                    while (await timer.WaitForNextTickAsync(hbCts.Token))
                    {
                        await SendJsonAsync(ws, new { op = 1, d = lastSeq }, hbCts.Token);
                    }
                }, hbCts.Token);

                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var payload = await ReceiveMessageAsync(ws, ct);
                    if (payload is null)
                        break;

                    using var doc = JsonDocument.Parse(payload);
                    if (doc.RootElement.TryGetProperty("s", out var seqEl) && seqEl.ValueKind == JsonValueKind.Number)
                        lastSeq = seqEl.GetInt64();

                    var op = doc.RootElement.TryGetProperty("op", out var opEl) ? opEl.GetInt32() : -1;
                    var t = doc.RootElement.TryGetProperty("t", out var tEl) ? tEl.GetString() : null;

                    if (op == 0 && t == "READY")
                    {
                        UpdateStatus(true, "Verbunden & bereit");
                    }
                    else if (op == 0 && t == "MESSAGE_CREATE" && doc.RootElement.TryGetProperty("d", out var msgData))
                    {
                        _ = HandleMessageCreateAsync(msgData, ct);
                    }
                }

                hbCts.Cancel();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                UpdateStatus(false, $"Fehler: {ex.Message} (Reconnect in 10s)");
                try { await Task.Delay(10000, ct); } catch { break; }
            }
        }
    }

    private async Task HandleMessageCreateAsync(JsonElement msgData, CancellationToken ct)
    {
        try
        {
            if (msgData.TryGetProperty("author", out var author))
            {
                if (author.TryGetProperty("bot", out var isBot) && isBot.GetBoolean())
                    return;
            }

            var content = msgData.TryGetProperty("content", out var cEl) ? cEl.GetString() : null;
            var channelId = msgData.TryGetProperty("channel_id", out var chEl) ? chEl.GetString() : null;
            var authorId = msgData.TryGetProperty("author", out var aEl) && aEl.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;

            if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(channelId))
                return;

            var prefix = string.IsNullOrWhiteSpace(_settings.CommandPrefix) ? "!" : _settings.CommandPrefix.Trim();
            if (!content.StartsWith(prefix, StringComparison.Ordinal))
                return;

            if (!IsIdAllowed(_settings.AllowedChannelIds, channelId) || !IsIdAllowed(_settings.AllowedUserIds, authorId))
                return;

            var cmdLine = content[prefix.Length..].Trim();
            var parts = cmdLine.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || _handler is null)
                return;

            var verb = parts[0].ToLowerInvariant();
            var arg = parts.Length > 1 ? parts[1].Trim() : string.Empty;

            var reply = verb switch
            {
                "status" => await _handler.HandleStatusCommandAsync(),
                "start" => await _handler.HandleStartCommandAsync(arg),
                "stop" => await _handler.HandleStopCommandAsync(arg),
                "restart" => await _handler.HandleRestartCommandAsync(arg),
                "update" => await _handler.HandleUpdateCommandAsync(arg),
                "help" => $"**OttenHost Befehle:** `{prefix}status`, `{prefix}start <name>`, `{prefix}stop <name>`, `{prefix}restart <name>`, `{prefix}update <name>`",
                _ => string.Empty
            };

            if (!string.IsNullOrWhiteSpace(reply))
                await SendChannelMessageAsync(channelId, reply, ct);
        }
        catch
        {
            // Keep bot resilient against malformed payloads
        }
    }

    private async Task SendChannelMessageAsync(string channelId, string content, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://discord.com/api/v10/channels/{channelId}/messages");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bot", _settings.BotToken.Trim());
        req.Content = new StringContent(JsonSerializer.Serialize(new { content }), Encoding.UTF8, "application/json");
        using var resp = await _httpClient.SendAsync(req, ct);
    }

    private static bool IsIdAllowed(string allowListCsv, string? actualId)
    {
        if (string.IsNullOrWhiteSpace(allowListCsv))
            return true;

        if (string.IsNullOrWhiteSpace(actualId))
            return false;

        var allowed = allowListCsv.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries);
        return allowed.Contains(actualId, StringComparer.OrdinalIgnoreCase);
    }

    private static async Task SendJsonAsync(ClientWebSocket ws, object payload, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private static async Task<string?> ReceiveMessageAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;

            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
                return Encoding.UTF8.GetString(ms.ToArray());
        }
    }

    private void UpdateStatus(bool connected, string status)
    {
        IsConnected = connected;
        StatusText = status;
        StatusChanged?.Invoke(status);
    }

    public void Dispose()
    {
        Stop();
        _httpClient.Dispose();
    }
}

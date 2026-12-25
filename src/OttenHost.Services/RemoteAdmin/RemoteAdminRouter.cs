using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.Services.RemoteAdmin;

public sealed record WatchdogPingResult(bool IsSupported, bool IsResponsive, string Reason);

public sealed record MinecraftStatusResult(
    int? OnlinePlayers,
    int MaxPlayers,
    string? VersionName,
    IReadOnlyList<OnlinePlayerInfo> SamplePlayers);

public sealed class RemoteAdminRouter : IDisposable
{
    private readonly SourceRconClient _rcon = new();
    private readonly TelnetAdminClient _telnet = new();
    private readonly PalworldRestClient _palRest = new();
    private readonly SatisfactoryHttpsClient _satisfactoryApi;
    private readonly HttpClient _httpProbeClient;
    private readonly bool _ownsHttpProbeClient;

    public RemoteAdminRouter(SatisfactoryHttpsClient? satisfactoryClient = null, HttpClient? httpProbeClient = null)
    {
        _satisfactoryApi = satisfactoryClient ?? new SatisfactoryHttpsClient();
        if (httpProbeClient is not null)
        {
            _httpProbeClient = httpProbeClient;
            _ownsHttpProbeClient = false;
        }
        else
        {
            _httpProbeClient = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            _ownsHttpProbeClient = true;
        }
    }

    public bool IsConfigured(ServerProfile profile, IGameDefinition game)
    {
        return ResolveProtocol(profile, game) != RemoteAdminProtocol.None;
    }

    public RemoteAdminProtocol ResolveProtocol(ServerProfile profile, IGameDefinition game)
    {
        if (IsProtocolReady(profile, game.PrimaryRemoteAdmin))
            return game.PrimaryRemoteAdmin;

        if (IsProtocolReady(profile, game.SecondaryRemoteAdmin))
            return game.SecondaryRemoteAdmin;

        return RemoteAdminProtocol.None;
    }

    public async Task<string> ExecuteCommandAsync(
        ServerProfile profile,
        IGameDefinition game,
        string command,
        CancellationToken cancellationToken = default)
    {
        var protocol = ResolveProtocol(profile, game);
        return protocol switch
        {
            RemoteAdminProtocol.SourceRcon => await _rcon.SendCommandAsync(profile, command, cancellationToken),
            RemoteAdminProtocol.Telnet => await _telnet.SendCommandAsync(profile, command, cancellationToken),
            RemoteAdminProtocol.PalworldRestApi => await ExecutePalworldWithFallbackAsync(profile, command, cancellationToken),
            RemoteAdminProtocol.SatisfactoryHttpsApi => await _satisfactoryApi.SendCommandAsync(profile, command, cancellationToken),
            _ => throw new InvalidOperationException($"Für {game.DisplayName} ist aktuell kein Remote-Admin (RCON/Telnet/REST/API) aktiviert.")
        };
    }

    public async Task<int?> GetPlayerCountAsync(
        ServerProfile profile,
        IGameDefinition game,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(game.Id, "minecraft", StringComparison.OrdinalIgnoreCase) && profile.GamePort > 0)
        {
            var status = await QueryMinecraftStatusAsync("127.0.0.1", profile.GamePort, 3, cancellationToken).ConfigureAwait(false);
            if (status?.OnlinePlayers is { } onlineCount)
                return onlineCount;
        }

        var listCmd = game.GetPlayerListCommand();
        if (string.IsNullOrWhiteSpace(listCmd) || !IsConfigured(profile, game))
            return null;

        try
        {
            var response = await ExecuteCommandAsync(profile, game, listCmd, cancellationToken).ConfigureAwait(false);
            return game.TryParsePlayerCount(response);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> SendGracefulShutdownSequenceAsync(
        ServerProfile profile,
        IGameDefinition game,
        string warningMessage,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured(profile, game))
            return false;

        var anySucceeded = false;
        foreach (var cmd in game.GetGracefulShutdownCommands(warningMessage))
        {
            try
            {
                await ExecuteCommandAsync(profile, game, cmd, cancellationToken).ConfigureAwait(false);
                anySucceeded = true;
                await Task.Delay(750, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort during shutdown
            }
        }

        return anySucceeded;
    }

    public async Task<WatchdogPingResult> PingServerAsync(
        ServerProfile profile,
        IGameDefinition game,
        CancellationToken cancellationToken = default)
    {
        if (IsConfigured(profile, game))
        {
            var probeCmd = game.GetPlayerListCommand() ?? "info";
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                await ExecuteCommandAsync(profile, game, probeCmd, timeoutCts.Token).ConfigureAwait(false);
                return new WatchdogPingResult(IsSupported: true, IsResponsive: true, "OK");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new WatchdogPingResult(IsSupported: true, IsResponsive: false, ex.Message);
            }
        }

        if (string.Equals(game.Id, "minecraft", StringComparison.OrdinalIgnoreCase) && profile.GamePort > 0)
            return await ProbeMinecraftStatusPingAsync("127.0.0.1", profile.GamePort, 5, cancellationToken).ConfigureAwait(false);

        if (game.SupportsWebAdmin && profile.WebAdminPort > 0)
            return await ProbeHttpEndpointAsync($"http://127.0.0.1:{profile.WebAdminPort}/", 5, cancellationToken).ConfigureAwait(false);

        if (game.SupportsSatisfactoryApi && profile.GamePort > 0)
            return await ProbeSatisfactoryHealthCheckAsync(profile, 5, cancellationToken).ConfigureAwait(false);

        // Note: ASA runs over EOS (no Steam A2S) - RCON is the reliable health-check path.
        return new WatchdogPingResult(IsSupported: false, IsResponsive: true, "Kein Health-Check-Protokoll (RCON/REST/Telnet) aktiviert.");
    }

    public async Task<WatchdogPingResult> ProbeSatisfactoryHealthCheckAsync(
        ServerProfile profile,
        int timeoutSeconds = 5,
        CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            await _satisfactoryApi.SendCommandAsync(profile, "HealthCheck", timeoutCts.Token).ConfigureAwait(false);
            return new WatchdogPingResult(IsSupported: true, IsResponsive: true, "HealthCheck OK");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new WatchdogPingResult(IsSupported: true, IsResponsive: false, $"Satisfactory HealthCheck: {ex.Message}");
        }
    }

    public async Task<WatchdogPingResult> ProbeHttpEndpointAsync(
        string url,
        int timeoutSeconds = 5,
        CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = await _httpProbeClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            // Any HTTP status (incl. 200/302/401/403) proves the web server is responding.
            return new WatchdogPingResult(IsSupported: true, IsResponsive: true, $"HTTP {(int)resp.StatusCode}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new WatchdogPingResult(IsSupported: true, IsResponsive: false, $"HTTP-Probe ({url}): {ex.Message}");
        }
    }

    /// <summary>
    /// Performs a full Minecraft Server List Ping (Status handshake + request) over TCP and parses the status JSON.
    /// </summary>
    public static async Task<MinecraftStatusResult?> QueryMinecraftStatusAsync(
        string host,
        int port,
        int timeoutSeconds = 5,
        CancellationToken cancellationToken = default)
    {
        if (port <= 0 || port > 65535 || string.IsNullOrWhiteSpace(host))
            return null;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var ct = timeoutCts.Token;

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, ct).ConfigureAwait(false);
            await using var stream = client.GetStream();

            // Handshake packet: packetId=0x00, protocolVersion=-1 (universal), host string, port (ushort BE), nextState=1 (status)
            using var handshakeBody = new MemoryStream();
            WriteVarInt(handshakeBody, 0x00);
            WriteVarInt(handshakeBody, -1);
            var hostBytes = Encoding.UTF8.GetBytes(host);
            WriteVarInt(handshakeBody, hostBytes.Length);
            handshakeBody.Write(hostBytes, 0, hostBytes.Length);
            handshakeBody.WriteByte((byte)((port >> 8) & 0xFF));
            handshakeBody.WriteByte((byte)(port & 0xFF));
            WriteVarInt(handshakeBody, 0x01);

            var bodyBytes = handshakeBody.ToArray();
            using var packet = new MemoryStream();
            WriteVarInt(packet, bodyBytes.Length);
            packet.Write(bodyBytes, 0, bodyBytes.Length);
            // Status Request packet: length=1, packetId=0x00
            packet.WriteByte(0x01);
            packet.WriteByte(0x00);

            var toSend = packet.ToArray();
            await stream.WriteAsync(toSend, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            var packetLength = await ReadVarIntAsync(stream, ct).ConfigureAwait(false);
            if (packetLength <= 0)
                return null;

            var packetId = await ReadVarIntAsync(stream, ct).ConfigureAwait(false);
            if (packetId != 0x00)
                return null;

            var jsonLength = await ReadVarIntAsync(stream, ct).ConfigureAwait(false);
            if (jsonLength <= 0 || jsonLength > 1024 * 1024)
                return null;

            var jsonBytes = new byte[jsonLength];
            await stream.ReadExactlyAsync(jsonBytes.AsMemory(0, jsonLength), ct).ConfigureAwait(false);

            using var doc = JsonDocument.Parse(jsonBytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            var hasVersion = root.TryGetProperty("version", out var versionEl) && versionEl.ValueKind == JsonValueKind.Object;
            var hasPlayers = root.TryGetProperty("players", out var playersEl) && playersEl.ValueKind == JsonValueKind.Object;
            if (!hasVersion && !hasPlayers)
                return null;

            int? onlinePlayers = null;
            var maxPlayers = 0;
            var samplePlayers = new List<OnlinePlayerInfo>();

            if (hasPlayers)
            {
                if (playersEl.TryGetProperty("online", out var onlineEl) && onlineEl.TryGetInt32(out var onlineVal))
                    onlinePlayers = onlineVal;

                if (playersEl.TryGetProperty("max", out var maxEl) && maxEl.TryGetInt32(out var maxVal))
                    maxPlayers = maxVal;

                if (playersEl.TryGetProperty("sample", out var sampleEl) && sampleEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in sampleEl.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                            continue;

                        var name = item.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                            ? nameEl.GetString()?.Trim()
                            : null;
                        if (string.IsNullOrWhiteSpace(name))
                            continue;

                        var id = item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                            ? idEl.GetString()?.Trim() ?? string.Empty
                            : string.Empty;

                        samplePlayers.Add(new OnlinePlayerInfo
                        {
                            Name = name,
                            PlayerId = string.IsNullOrWhiteSpace(id) ? name : id,
                            Details = "Minecraft Server-Ping"
                        });
                    }
                }
            }

            string? versionName = null;
            if (hasVersion &&
                versionEl.TryGetProperty("name", out var verNameEl) &&
                verNameEl.ValueKind == JsonValueKind.String)
            {
                versionName = verNameEl.GetString();
            }

            return new MinecraftStatusResult(onlinePlayers, maxPlayers, versionName, samplePlayers);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Performs a lightweight Minecraft Server List Ping (Status handshake + request) over TCP.
    /// </summary>
    public static async Task<WatchdogPingResult> ProbeMinecraftStatusPingAsync(
        string host,
        int port,
        int timeoutSeconds = 5,
        CancellationToken cancellationToken = default)
    {
        var status = await QueryMinecraftStatusAsync(host, port, timeoutSeconds, cancellationToken).ConfigureAwait(false);
        return status is not null
            ? new WatchdogPingResult(IsSupported: true, IsResponsive: true, "Minecraft Status OK")
            : new WatchdogPingResult(IsSupported: true, IsResponsive: false, $"Minecraft Status-Ping ({port}): Keine gültige Antwort.");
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
                throw new EndOfStreamException("Verbindung während Status-Ping geschlossen.");

            var value = single[0] & 0x7F;
            result |= value << (7 * numRead);
            numRead++;
            if (numRead > 5)
                throw new InvalidDataException("VarInt ist zu lang.");

            if ((single[0] & 0x80) == 0)
                return result;
        }
    }

    public void Dispose()
    {
        if (_ownsHttpProbeClient)
            _httpProbeClient.Dispose();
    }

    private async Task<string> ExecutePalworldWithFallbackAsync(ServerProfile profile, string command, CancellationToken ct)
    {
        try
        {
            return await _palRest.SendCommandAsync(profile, command, ct);
        }
        catch (NotSupportedException) when (profile.RconEnabled && profile.RconPort > 0)
        {
            return await _rcon.SendCommandAsync(profile, command, ct);
        }
    }

    private static bool IsProtocolReady(ServerProfile profile, RemoteAdminProtocol protocol) => protocol switch
    {
        RemoteAdminProtocol.SourceRcon => profile.RconEnabled && profile.RconPort > 0,
        RemoteAdminProtocol.Telnet => profile.TelnetEnabled && profile.RconPort > 0,
        RemoteAdminProtocol.PalworldRestApi => profile.RestApiEnabled && profile.RestApiPort > 0 && !string.IsNullOrWhiteSpace(profile.AdminPassword),
        RemoteAdminProtocol.SatisfactoryHttpsApi => profile.GamePort > 0 && (!string.IsNullOrWhiteSpace(profile.SatisfactoryApiToken) || !string.IsNullOrWhiteSpace(profile.AdminPassword)),
        _ => false
    };
}

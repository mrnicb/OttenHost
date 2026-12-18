using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using OttenHost.Core.Models;

namespace OttenHost.Services.RemoteAdmin;

/// <summary>
/// Valve Source RCON TCP client (used by ARK: Survival Ascended and Palworld).
/// </summary>
public sealed class SourceRconClient : IRemoteAdminClient
{
    public const int PacketTypeResponseValue = 0;
    public const int PacketTypeExecCommand = 2;
    public const int PacketTypeAuthResponse = 2;
    public const int PacketTypeAuth = 3;

    public static byte[] EncodePacket(int requestId, int type, string body)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body ?? string.Empty);
        var packetSize = 4 + 4 + bodyBytes.Length + 2; // id + type + body + 2 null terminators
        var buffer = new byte[4 + packetSize];

        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0, 4), packetSize);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4, 4), requestId);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(8, 4), type);
        bodyBytes.CopyTo(buffer.AsSpan(12));
        buffer[^2] = 0;
        buffer[^1] = 0;
        return buffer;
    }

    public static bool TryDecodePacket(ReadOnlySpan<byte> buffer, out int requestId, out int type, out string body, out int bytesConsumed)
    {
        requestId = 0;
        type = 0;
        body = string.Empty;
        bytesConsumed = 0;

        if (buffer.Length < 4)
            return false;

        var packetSize = BinaryPrimitives.ReadInt32LittleEndian(buffer[..4]);
        if (packetSize < 10 || buffer.Length < 4 + packetSize)
            return false;

        requestId = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(4, 4));
        type = BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(8, 4));

        var bodyLength = packetSize - 10;
        body = bodyLength > 0 ? Encoding.UTF8.GetString(buffer.Slice(12, bodyLength)) : string.Empty;
        bytesConsumed = 4 + packetSize;
        return true;
    }

    public async Task<string> SendCommandAsync(ServerProfile profile, string command, CancellationToken cancellationToken = default)
    {
        if (!profile.RconEnabled || profile.RconPort <= 0)
            throw new InvalidOperationException("RCON ist für diesen Server nicht aktiviert.");

        using var tcp = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));

        await tcp.ConnectAsync("127.0.0.1", profile.RconPort, timeoutCts.Token);
        await using var stream = tcp.GetStream();

        var authId = 1001;
        var authPacket = EncodePacket(authId, PacketTypeAuth, profile.AdminPassword);
        await stream.WriteAsync(authPacket, timeoutCts.Token);
        await stream.FlushAsync(timeoutCts.Token);

        var authResponse = await ReadUntilResponseAsync(stream, authId, timeoutCts.Token);
        if (authResponse.RequestId == -1)
            throw new UnauthorizedAccessException("RCON-Authentifizierung fehlgeschlagen (Admin-Passwort prüfen).");

        var cmdId = 1002;
        var cmdPacket = EncodePacket(cmdId, PacketTypeExecCommand, command);
        await stream.WriteAsync(cmdPacket, timeoutCts.Token);
        await stream.FlushAsync(timeoutCts.Token);

        // Send an empty ResponseValue probe to delimit multi-packet responses cleanly.
        var probePacket = EncodePacket(cmdId + 1, PacketTypeResponseValue, string.Empty);
        await stream.WriteAsync(probePacket, timeoutCts.Token);
        await stream.FlushAsync(timeoutCts.Token);

        var sb = new StringBuilder();
        var buffer = new List<byte>(4096);
        var recv = new byte[4096];

        while (true)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(recv, timeoutCts.Token);
            }
            catch (OperationCanceledException) when (sb.Length > 0)
            {
                break;
            }

            if (read == 0)
                break;

            buffer.AddRange(recv.AsSpan(0, read));
            while (TryDecodePacket(buffer.ToArray(), out var id, out _, out var body, out var consumed))
            {
                buffer.RemoveRange(0, consumed);
                if (id == cmdId + 1)
                    return sb.ToString().Trim();

                if (id == cmdId && !string.IsNullOrEmpty(body))
                    sb.Append(body);
            }
        }

        return sb.ToString().Trim();
    }

    private static async Task<(int RequestId, string Body)> ReadUntilResponseAsync(NetworkStream stream, int expectedId, CancellationToken ct)
    {
        var buffer = new List<byte>(1024);
        var recv = new byte[1024];

        while (true)
        {
            var read = await stream.ReadAsync(recv, ct);
            if (read == 0)
                throw new IOException("RCON-Verbindung unerwartet geschlossen.");

            buffer.AddRange(recv.AsSpan(0, read));
            while (TryDecodePacket(buffer.ToArray(), out var id, out var type, out var body, out var consumed))
            {
                buffer.RemoveRange(0, consumed);
                if (type == PacketTypeAuthResponse && (id == expectedId || id == -1))
                    return (id, body);
            }
        }
    }
}

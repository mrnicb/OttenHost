using System.Net.Sockets;
using System.Text;
using OttenHost.Core.Models;

namespace OttenHost.Services.RemoteAdmin;

/// <summary>
/// 7 Days to Die Telnet console client.
/// </summary>
public sealed class TelnetAdminClient : IRemoteAdminClient
{
    public async Task<string> SendCommandAsync(ServerProfile profile, string command, CancellationToken cancellationToken = default)
    {
        if (!profile.TelnetEnabled || profile.RconPort <= 0)
            throw new InvalidOperationException("Telnet ist für diesen Server nicht aktiviert.");

        using var tcp = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(8));

        await tcp.ConnectAsync("127.0.0.1", profile.RconPort, cts.Token);
        await using var stream = tcp.GetStream();

        var initialBanner = await ReadAvailableAsync(stream, TimeSpan.FromMilliseconds(700), cts.Token);
        if (initialBanner.Contains("Please enter password", StringComparison.OrdinalIgnoreCase))
        {
            var pwdBytes = Encoding.UTF8.GetBytes(profile.AdminPassword + "\r\n");
            await stream.WriteAsync(pwdBytes, cts.Token);
            await stream.FlushAsync(cts.Token);

            var authReply = await ReadAvailableAsync(stream, TimeSpan.FromMilliseconds(800), cts.Token);
            if (authReply.Contains("Password incorrect", StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Telnet-Passwort ist falsch.");
        }

        var cmdBytes = Encoding.UTF8.GetBytes(command + "\r\n");
        await stream.WriteAsync(cmdBytes, cts.Token);
        await stream.FlushAsync(cts.Token);

        var output = await ReadAvailableAsync(stream, TimeSpan.FromMilliseconds(900), cts.Token);
        return output.Trim();
    }

    private static async Task<string> ReadAvailableAsync(NetworkStream stream, TimeSpan idleWait, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new byte[4096];
        var deadline = DateTime.UtcNow + idleWait;

        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (stream.DataAvailable)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read <= 0)
                    break;

                sb.Append(Encoding.UTF8.GetString(buffer, 0, read));
                deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(200);
            }
            else
            {
                await Task.Delay(35, ct);
            }
        }

        return sb.ToString();
    }
}

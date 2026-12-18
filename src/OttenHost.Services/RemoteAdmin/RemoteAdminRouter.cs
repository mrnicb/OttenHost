using System.Net.Sockets;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.Services.RemoteAdmin;

public sealed record WatchdogPingResult(bool IsSupported, bool IsResponsive, string Reason);

public sealed class RemoteAdminRouter
{
    private readonly SourceRconClient _rcon = new();
    private readonly TelnetAdminClient _telnet = new();
    private readonly PalworldRestClient _palRest = new();
    private readonly SatisfactoryHttpsClient _satisfactoryApi = new();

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
        var listCmd = game.GetPlayerListCommand();
        if (string.IsNullOrWhiteSpace(listCmd) || !IsConfigured(profile, game))
            return null;

        try
        {
            var response = await ExecuteCommandAsync(profile, game, listCmd, cancellationToken);
            return game.TryParsePlayerCount(response);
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
            return await ProbeTcpPortAsync(profile.GamePort, 5, cancellationToken).ConfigureAwait(false);

        if (game.SupportsWebAdmin && profile.WebAdminPort > 0)
            return await ProbeTcpPortAsync(profile.WebAdminPort, 5, cancellationToken).ConfigureAwait(false);

        if (game.SupportsSatisfactoryApi && profile.GamePort > 0)
            return await ProbeTcpPortAsync(profile.GamePort, 5, cancellationToken).ConfigureAwait(false);

        return new WatchdogPingResult(IsSupported: false, IsResponsive: true, "Kein Health-Check-Protokoll (RCON/REST/Telnet) aktiviert.");
    }

    private static async Task<WatchdogPingResult> ProbeTcpPortAsync(int port, int timeoutSeconds, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", port, timeoutCts.Token).ConfigureAwait(false);
            return new WatchdogPingResult(IsSupported: true, IsResponsive: true, "TCP OK");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new WatchdogPingResult(IsSupported: true, IsResponsive: false, $"TCP-Port {port}: {ex.Message}");
        }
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

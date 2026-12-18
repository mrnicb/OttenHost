using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.Services.RemoteAdmin;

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

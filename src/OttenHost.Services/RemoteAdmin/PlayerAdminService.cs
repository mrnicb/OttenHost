using System.Text.RegularExpressions;
using OttenHost.Core.Games;
using OttenHost.Core.Models;

namespace OttenHost.Services.RemoteAdmin;

/// <summary>
/// Queries online player lists across RCON, Telnet, REST API, and HTTPS API and executes kick/ban/message commands.
/// </summary>
public sealed partial class PlayerAdminService
{
    private readonly RemoteAdminRouter _router;

    public PlayerAdminService(RemoteAdminRouter router)
    {
        _router = router;
    }

    public async Task<List<OnlinePlayerInfo>> GetOnlinePlayersAsync(
        ServerProfile profile,
        IGameDefinition game,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(game.Id, "minecraft", StringComparison.OrdinalIgnoreCase))
        {
            var cmd = game.GetPlayerListCommand();
            if (!string.IsNullOrWhiteSpace(cmd) && _router.IsConfigured(profile, game))
            {
                try
                {
                    var raw = await _router.ExecuteCommandAsync(profile, game, cmd, cancellationToken).ConfigureAwait(false);
                    return ParsePlayers(game.Id, raw);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Fall back to Minecraft Server List Ping when RCON is unreachable
                }
            }

            if (profile.GamePort > 0)
            {
                var status = await RemoteAdminRouter.QueryMinecraftStatusAsync("127.0.0.1", profile.GamePort, 3, cancellationToken).ConfigureAwait(false);
                if (status is not null)
                    return status.SamplePlayers.ToList();
            }

            return [];
        }

        var listCmd = game.GetPlayerListCommand();
        if (string.IsNullOrWhiteSpace(listCmd) || !_router.IsConfigured(profile, game))
            return [];

        var response = await _router.ExecuteCommandAsync(profile, game, listCmd, cancellationToken).ConfigureAwait(false);
        return ParsePlayers(game.Id, response);
    }

    public async Task<string> KickPlayerAsync(
        ServerProfile profile,
        IGameDefinition game,
        OnlinePlayerInfo player,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        var target = ResolveTargetIdentifier(game.Id, player);
        var cmd = game.Id.ToLowerInvariant() switch
        {
            "asa" or "palworld" => $"KickPlayer {target}",
            "minecraft" => string.IsNullOrWhiteSpace(reason) ? $"kick {target}" : $"kick {target} {reason.Trim()}",
            "7dtd" => string.IsNullOrWhiteSpace(reason) ? $"kick {target}" : $"kick {target} \"{reason.Trim().Replace("\"", "'")}\"",
            _ => $"kick {target}"
        };

        return await _router.ExecuteCommandAsync(profile, game, cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> BanPlayerAsync(
        ServerProfile profile,
        IGameDefinition game,
        OnlinePlayerInfo player,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        var target = ResolveTargetIdentifier(game.Id, player);
        var cmd = game.Id.ToLowerInvariant() switch
        {
            "asa" or "palworld" => $"BanPlayer {target}",
            "minecraft" => string.IsNullOrWhiteSpace(reason) ? $"ban {target}" : $"ban {target} {reason.Trim()}",
            "7dtd" => string.IsNullOrWhiteSpace(reason) ? $"ban add {target} 10 years" : $"ban add {target} 10 years \"{reason.Trim().Replace("\"", "'")}\"",
            _ => $"ban {target}"
        };

        return await _router.ExecuteCommandAsync(profile, game, cmd, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> SendMessageAsync(
        ServerProfile profile,
        IGameDefinition game,
        string message,
        OnlinePlayerInfo? targetPlayer = null,
        CancellationToken cancellationToken = default)
    {
        var cleanMsg = message.Trim().Replace("\r", " ").Replace("\n", " ");
        if (string.IsNullOrWhiteSpace(cleanMsg))
            return string.Empty;

        string cmd;
        if (targetPlayer is not null && string.Equals(game.Id, "minecraft", StringComparison.OrdinalIgnoreCase))
        {
            cmd = $"tell {targetPlayer.Name} {cleanMsg}";
        }
        else if (targetPlayer is not null && string.Equals(game.Id, "7dtd", StringComparison.OrdinalIgnoreCase))
        {
            var target = string.IsNullOrWhiteSpace(targetPlayer.PlayerId) ? targetPlayer.Name : targetPlayer.PlayerId;
            cmd = $"pm {target} \"{cleanMsg.Replace("\"", "'")}\"";
        }
        else if (targetPlayer is not null && string.Equals(game.Id, "asa", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(targetPlayer.PlayerId))
        {
            cmd = $"ServerChatTo \"{targetPlayer.PlayerId}\" {cleanMsg}";
        }
        else
        {
            cmd = game.Id.ToLowerInvariant() switch
            {
                "asa" or "palworld" => $"Broadcast {cleanMsg}",
                "minecraft" => $"say {cleanMsg}",
                "7dtd" => $"say \"{cleanMsg.Replace("\"", "'")}\"",
                _ => $"Broadcast {cleanMsg}"
            };
        }

        return await _router.ExecuteCommandAsync(profile, game, cmd, cancellationToken).ConfigureAwait(false);
    }

    public static List<OnlinePlayerInfo> ParsePlayers(string gameId, string response)
    {
        var list = new List<OnlinePlayerInfo>();
        if (string.IsNullOrWhiteSpace(response))
            return list;

        var idLower = gameId.ToLowerInvariant();
        if (idLower == "asa")
        {
            foreach (Match m in AsaPlayerRegex().Matches(response))
            {
                list.Add(new OnlinePlayerInfo
                {
                    Name = m.Groups["name"].Value.Trim(),
                    PlayerId = m.Groups["id"].Value.Trim(),
                    Details = $"EOS-ID: {m.Groups["id"].Value.Trim()}"
                });
            }
            return list;
        }

        if (idLower == "palworld")
        {
            var lines = response.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.StartsWith("name,", StringComparison.OrdinalIgnoreCase))
                    continue;

                var cols = line.Split(',').Select(c => c.Trim()).ToArray();
                if (cols.Length >= 2 && !string.IsNullOrWhiteSpace(cols[0]))
                {
                    var userId = cols.Length >= 3 && !string.IsNullOrWhiteSpace(cols[2]) ? cols[2] : cols[1];
                    list.Add(new OnlinePlayerInfo
                    {
                        Name = cols[0],
                        PlayerId = userId,
                        Details = cols.Length >= 3 ? $"UID: {cols[1]} · User: {cols[2]}" : $"ID: {cols[1]}"
                    });
                }
            }
            return list;
        }

        if (idLower == "minecraft")
        {
            var cleaned = MinecraftFormattingRegex().Replace(response, string.Empty).Trim();
            var listBody = string.Empty;

            var headerMatch = MinecraftListHeaderRegex().Match(cleaned);
            if (headerMatch.Success)
            {
                listBody = cleaned[(headerMatch.Index + headerMatch.Length)..];
            }
            else
            {
                var lastColon = cleaned.LastIndexOf(':');
                if (lastColon >= 0 && lastColon + 1 < cleaned.Length)
                    listBody = cleaned[(lastColon + 1)..];
            }

            // Handle multi-line Bukkit/Essentials group prefixes like "default: Steve, Alex"
            if (listBody.Contains('\n') || listBody.Contains('\r'))
            {
                var segments = listBody
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(line =>
                    {
                        var groupColon = line.IndexOf(':');
                        return groupColon >= 0 ? line[(groupColon + 1)..] : line;
                    });
                listBody = string.Join(",", segments);
            }

            foreach (var rawName in listBody.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var name = rawName.Trim();
                if (string.IsNullOrWhiteSpace(name) ||
                    name is "-" or "(none)" or "none" ||
                    name.Equals("no players online", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("no players", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                list.Add(new OnlinePlayerInfo
                {
                    Name = name,
                    PlayerId = name,
                    Details = "Minecraft Spieler"
                });
            }
            return list;
        }

        if (idLower == "7dtd")
        {
            foreach (Match m in SevenDaysPlayerRegex().Matches(response))
            {
                var entityId = m.Groups["id"].Value.Trim();
                var name = m.Groups["name"].Value.Trim();
                var platformId = m.Groups["pltfid"].Success ? m.Groups["pltfid"].Value.Trim() : entityId;
                list.Add(new OnlinePlayerInfo
                {
                    Name = name,
                    PlayerId = string.IsNullOrWhiteSpace(platformId) ? entityId : platformId,
                    Details = $"Entity {entityId} · {platformId}"
                });
            }
            return list;
        }

        // Generic line parser
        foreach (var rawLine in response.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (!string.IsNullOrWhiteSpace(line) && !line.Contains("No Players", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(new OnlinePlayerInfo
                {
                    Name = line,
                    PlayerId = line,
                    Details = string.Empty
                });
            }
        }

        return list;
    }

    private static string ResolveTargetIdentifier(string gameId, OnlinePlayerInfo player)
    {
        return gameId.ToLowerInvariant() switch
        {
            "minecraft" => player.Name,
            _ => string.IsNullOrWhiteSpace(player.PlayerId) ? player.Name : player.PlayerId
        };
    }

    [GeneratedRegex(@"(?:\x1B\[[0-9;]*[A-Za-z]|§.)")]
    private static partial Regex MinecraftFormattingRegex();

    [GeneratedRegex(@"(?:There are\s+\d+\s+of a max(?:\s+of)?\s+\d+(?:\s+players?\s+online)?|Online\s+players?\s*\(\s*\d+\s*/\s*\d+\s*\))\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex MinecraftListHeaderRegex();

    [GeneratedRegex(@"^\s*\d+\.\s+(?<name>.+?),\s*(?<id>[A-Za-z0-9_\-]+)\s*$", RegexOptions.Multiline)]
    private static partial Regex AsaPlayerRegex();

    [GeneratedRegex(@"^\s*\d+\.\s+id=(?<id>\d+),\s*(?<name>[^,\r\n]+)(?:,[^\r\n]*?pltfid=(?<pltfid>[^\s,\r\n]+))?[^\r\n]*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex SevenDaysPlayerRegex();
}

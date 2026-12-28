using System.Text.RegularExpressions;
using OttenHost.Core.Models;

namespace OttenHost.Services.Process;

public sealed partial class ServerProcessManager
{
    private const int MaxLogLinesPerServer = 2000;

    public IReadOnlyList<LogLine> GetLogs(string serverId)
    {
        if (!_servers.TryGetValue(serverId, out var managed))
            return [];

        lock (managed.LogLock)
        {
            return managed.Logs.ToList();
        }
    }

    public IReadOnlyList<OnlinePlayerInfo> GetTrackedConsolePlayers(string serverId)
    {
        if (!_servers.TryGetValue(serverId, out var managed))
            return [];

        lock (managed.ConsolePlayersLock)
        {
            return managed.ConsolePlayers
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Select(n => new OnlinePlayerInfo
                {
                    Name = n,
                    PlayerId = n,
                    Details = "Konsole (Live-Tracking)"
                })
                .ToList();
        }
    }

    public bool HasActiveLogTailers(string serverId)
    {
        if (!_servers.TryGetValue(serverId, out var managed))
            return false;

        return managed.Tailers.Count > 0;
    }

    public static (string? Joined, string? Left) TryParseMinecraftConsolePlayerEvent(string? rawLine)
    {
        if (string.IsNullOrWhiteSpace(rawLine))
            return (null, null);

        var cleaned = ConsoleFormattingCodesRegex().Replace(rawLine, string.Empty).Trim();
        if (cleaned.Length == 0)
            return (null, null);

        // Strip standard Minecraft / Paper / Forge / NeoForge log header up to "]: "
        var body = MinecraftLogHeaderRegex().Replace(cleaned, string.Empty).Trim();
        if (body.Length == 0 || body.StartsWith('<'))
            return (null, null);

        var joinMatch = MinecraftPlayerJoinedRegex().Match(body);
        if (joinMatch.Success)
            return (joinMatch.Groups["name"].Value, null);

        var leaveMatch = MinecraftPlayerLeftRegex().Match(body);
        if (leaveMatch.Success)
            return (null, leaveMatch.Groups["name"].Value);

        var lostMatch = MinecraftPlayerLostConnectionRegex().Match(body);
        if (lostMatch.Success)
            return (null, lostMatch.Groups["name"].Value);

        return (null, null);
    }

    public void ClearLogs(string serverId)
    {
        if (_servers.TryGetValue(serverId, out var managed))
        {
            lock (managed.LogLock)
                managed.Logs.Clear();
        }
    }

    public void AppendSystemLog(string serverId, string message, LogSource source = LogSource.System, LogLevel level = LogLevel.Info)
    {
        if (!_servers.TryGetValue(serverId, out var managed))
            return;

        AppendLog(managed, new LogLine
        {
            Timestamp = DateTimeOffset.Now,
            Source = source,
            Level = level,
            Message = message
        });
    }

    private static void TrackMinecraftConsolePlayerEvent(ManagedServer managed, string line)
    {
        var (joined, left) = TryParseMinecraftConsolePlayerEvent(line);
        if (joined is null && left is null)
            return;

        lock (managed.ConsolePlayersLock)
        {
            if (joined is not null)
                managed.ConsolePlayers.Add(joined);
            if (left is not null)
                managed.ConsolePlayers.Remove(left);
        }
    }

    private static void ClearTrackedConsolePlayers(ManagedServer managed)
    {
        lock (managed.ConsolePlayersLock)
            managed.ConsolePlayers.Clear();
    }

    private void StartLogTailers(ManagedServer managed)
    {
        StopLogTailers(managed);
        foreach (var logPath in managed.Game.GetLogFilePaths(managed.Profile))
        {
            var tailer = new LogFileTailer(logPath, line =>
            {
                if (managed.Game.SupportsJavaRuntime)
                    TrackMinecraftConsolePlayerEvent(managed, line);

                var level = line.Contains("error", StringComparison.OrdinalIgnoreCase)
                    ? LogLevel.Error
                    : line.Contains("warn", StringComparison.OrdinalIgnoreCase)
                        ? LogLevel.Warning
                        : LogLevel.Info;
                AppendLog(managed, new LogLine { Source = LogSource.LogFile, Level = level, Message = line });
            });
            tailer.Start(startFromEnd: true);
            managed.Tailers.Add(tailer);
        }
    }

    private static void StopLogTailers(ManagedServer managed)
    {
        foreach (var t in managed.Tailers)
            t.Dispose();
        managed.Tailers.Clear();
    }

    private void AppendLog(ManagedServer managed, LogLine line)
    {
        lock (managed.LogLock)
        {
            managed.Logs.Enqueue(line);
            while (managed.Logs.Count > MaxLogLinesPerServer)
                managed.Logs.Dequeue();
        }

        LogAppended?.Invoke(managed.Profile.Id, line);
    }

    [GeneratedRegex(@"(?:\x1B\[[0-9;]*[A-Za-z]|§.)")]
    private static partial Regex ConsoleFormattingCodesRegex();

    [GeneratedRegex(@"^\[[^\]]*\](?:\s+\[[^\]]*\])*:\s*")]
    private static partial Regex MinecraftLogHeaderRegex();

    [GeneratedRegex(@"^(?<name>\.?[A-Za-z0-9_]{1,32})\s+joined the game\s*$")]
    private static partial Regex MinecraftPlayerJoinedRegex();

    [GeneratedRegex(@"^(?<name>\.?[A-Za-z0-9_]{1,32})\s+left the game\s*$")]
    private static partial Regex MinecraftPlayerLeftRegex();

    [GeneratedRegex(@"^(?<name>\.?[A-Za-z0-9_]{1,32})\s+lost connection\s*:")]
    private static partial Regex MinecraftPlayerLostConnectionRegex();
}

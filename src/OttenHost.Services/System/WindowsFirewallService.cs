using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using SystemProcess = System.Diagnostics.Process;

namespace OttenHost.Services.Firewall;

/// <summary>
/// Generates and applies Windows Defender Firewall inbound UDP/TCP rules per server profile via elevated netsh.
/// </summary>
public sealed partial class WindowsFirewallService
{
    public IReadOnlyList<FirewallPortRule> GetRequiredRules(ServerProfile profile, IGameDefinition game)
    {
        var raw = game.GetFirewallPortRules(profile);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var distinct = new List<FirewallPortRule>();

        foreach (var rule in raw)
        {
            if (rule.Port is <= 0 or > 65535)
                continue;

            var protocol = rule.Protocol.Trim().ToUpperInvariant();
            if (protocol is not ("UDP" or "TCP"))
                continue;

            var key = $"{protocol}:{rule.Port}";
            if (seen.Add(key))
                distinct.Add(rule with { Protocol = protocol });
        }

        return distinct;
    }

    public static string BuildRuleName(ServerProfile profile, FirewallPortRule rule)
    {
        var safeName = UnsafeNameCharsRegex().Replace(profile.Name ?? "Server", " ").Trim();
        safeName = WhitespaceRegex().Replace(safeName, " ");
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "Server";
        if (safeName.Length > 48)
            safeName = safeName[..48].Trim();

        return $"OttenHost - {safeName} ({rule.Protocol.ToUpperInvariant()} {rule.Port})";
    }

    public IReadOnlyList<string> BuildNetshCommands(ServerProfile profile, IGameDefinition game)
    {
        var rules = GetRequiredRules(profile, game);
        var commands = new List<string>(rules.Count * 2);

        foreach (var rule in rules)
        {
            var ruleName = BuildRuleName(profile, rule);
            commands.Add($"netsh advfirewall firewall delete rule name=\"{ruleName}\" >nul 2>&1");
            commands.Add($"netsh advfirewall firewall add rule name=\"{ruleName}\" dir=in action=allow protocol={rule.Protocol} localport={rule.Port} profile=any");
        }

        return commands;
    }

    public async Task<(bool Success, bool Cancelled, string Message)> ApplyRulesElevatedAsync(
        ServerProfile profile,
        IGameDefinition game,
        CancellationToken cancellationToken = default)
    {
        var commands = BuildNetshCommands(profile, game);
        if (commands.Count == 0)
            return (false, false, "Keine aktiven Ports für eine Firewall-Regel konfiguriert.");

        var tempCmd = Path.Combine(Path.GetTempPath(), $"ottenhost-fw-{Guid.NewGuid():N}.cmd");
        try
        {
            var script = new StringBuilder();
            script.AppendLine("@echo off");
            foreach (var cmd in commands)
                script.AppendLine(cmd);
            File.WriteAllText(tempCmd, script.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{tempCmd}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = SystemProcess.Start(psi);
            if (proc is null)
                return (false, false, "Firewall-Befehl konnte nicht gestartet werden.");

            await proc.WaitForExitAsync(cancellationToken);
            if (proc.ExitCode == 0)
            {
                var ruleCount = commands.Count / 2;
                return (true, false, $"{ruleCount} Windows-Firewall-Regel(n) (UDP/TCP getrennt) erfolgreich eingerichtet.");
            }

            return (false, false, $"netsh wurde mit ExitCode {proc.ExitCode} beendet.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, true, "UAC-Abfrage durch Benutzer abgebrochen.");
        }
        catch (Exception ex)
        {
            return (false, false, ex.Message);
        }
        finally
        {
            try { if (File.Exists(tempCmd)) File.Delete(tempCmd); } catch { }
        }
    }

    [GeneratedRegex(@"[^A-Za-z0-9 _.\-]")]
    private static partial Regex UnsafeNameCharsRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}

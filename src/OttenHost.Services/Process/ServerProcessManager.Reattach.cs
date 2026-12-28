using OttenHost.Core.Games;
using OttenHost.Core.Models;
using SystemProcess = System.Diagnostics.Process;

namespace OttenHost.Services.Process;

public sealed partial class ServerProcessManager
{
    public int ReattachRunningServers(IEnumerable<ServerProfile> profiles)
    {
        var savedEntries = _dataStore?.LoadRuntimeState() ?? [];
        var savedByServer = savedEntries
            .Where(e => !string.IsNullOrWhiteSpace(e.ServerId))
            .ToDictionary(e => e.ServerId, StringComparer.OrdinalIgnoreCase);

        var claimedPids = new HashSet<int>();
        foreach (var existing in _servers.Values)
        {
            if (existing.Process is { HasExited: false } ep)
                claimedPids.Add(ep.Id);
        }

        int reattachedCount = 0;
        foreach (var profile in profiles)
        {
            var managed = GetOrCreateManaged(profile);
            if (managed.Process is { HasExited: false })
                continue;

            SystemProcess? matchedProc = null;
            string matchTier = "running-servers.json";

            // Tier 1: Primary match via running-servers.json (or legacy runtime-state.json fallback)
            if (savedByServer.TryGetValue(profile.Id, out var saved) && !claimedPids.Contains(saved.Pid))
            {
                matchedProc = TryVerifyProcessByPid(saved, profile.InstallDirectory);
            }

            // Tier 2 (Fallback 1): ExecutablePath or CommandLine contains profile.InstallDirectory
            if (matchedProc is null)
            {
                matchedProc = TryFindServerProcessUnderInstallDir(profile.InstallDirectory, managed.Game, claimedPids);
                if (matchedProc is not null)
                    matchTier = "Pfad/CommandLine";
            }

            // Tier 3 (Fallback 2): Java / Forge / NeoForge listening on TCP GamePort
            if (matchedProc is null && managed.Game.SupportsJavaRuntime && profile.GamePort > 0)
            {
                matchedProc = TryFindJavaProcessByListeningPort(profile.GamePort, claimedPids);
                if (matchedProc is not null)
                    matchTier = $"TCP-Port {profile.GamePort}";
            }

            if (matchedProc is null)
                continue;

            AttachExistingProcess(managed, matchedProc, matchTier);
            claimedPids.Add(matchedProc.Id);
            reattachedCount++;
        }

        PersistRuntimeState();
        return reattachedCount;
    }

    public static bool IsTrackedProcessMatch(
        TrackedProcessEntry saved,
        int candidatePid,
        string? candidateExecutablePath,
        long? candidateStartTimeUtcTicks,
        string expectedInstallDir,
        string? candidateProcessName = null)
    {
        if (saved.Pid <= 0 || candidatePid != saved.Pid)
            return false;

        if (saved.StartTimeUtcTicks > 0)
        {
            if (!candidateStartTimeUtcTicks.HasValue)
                return false;

            var deltaTicks = Math.Abs(candidateStartTimeUtcTicks.Value - saved.StartTimeUtcTicks);
            if (deltaTicks > TimeSpan.FromSeconds(2).Ticks)
                return false;
        }

        if (IsPathMatchingServer(candidateExecutablePath, saved.ExecutablePath, expectedInstallDir))
            return true;

        // When either executable path is unavailable (e.g. access denied or not yet readable on MainModule),
        // fall back to matching ProcessName (alongside Pid and StartTimeUtcTicks ±2s).
        if ((string.IsNullOrWhiteSpace(candidateExecutablePath) || string.IsNullOrWhiteSpace(saved.ExecutablePath)) &&
            !string.IsNullOrWhiteSpace(candidateProcessName) &&
            !string.IsNullOrWhiteSpace(saved.ProcessName) &&
            string.Equals(candidateProcessName, saved.ProcessName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    public static bool CommandLineMatchesInstallDir(string? commandLine, string? installDirectory)
    {
        if (string.IsNullOrWhiteSpace(commandLine) || string.IsNullOrWhiteSpace(installDirectory))
            return false;

        var normalizedDir = NormalizePathSafe(installDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (normalizedDir.Length == 0)
            return false;

        var searchIndex = 0;
        while (searchIndex < commandLine.Length)
        {
            var idx = commandLine.IndexOf(normalizedDir, searchIndex, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return false;

            var endIdx = idx + normalizedDir.Length;
            var validEnd = endIdx == commandLine.Length ||
                           commandLine[endIdx] is '\\' or '/' or '"' or '\'' or ' ' or '\t' or ';' or ',';
            if (validEnd)
                return true;

            searchIndex = idx + 1;
        }

        return false;
    }

    public static bool IsPathMatchingServer(string? candidateExecutablePath, string? savedExecutablePath, string expectedInstallDir)
    {
        if (string.IsNullOrWhiteSpace(candidateExecutablePath))
            return false;

        var normalizedCandidate = NormalizePathSafe(candidateExecutablePath);
        if (!string.IsNullOrWhiteSpace(savedExecutablePath))
        {
            var normalizedSaved = NormalizePathSafe(savedExecutablePath);
            if (string.Equals(normalizedCandidate, normalizedSaved, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (!string.IsNullOrWhiteSpace(expectedInstallDir))
        {
            var normalizedDir = NormalizePathSafe(expectedInstallDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (normalizedCandidate.StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private void AttachExistingProcess(ManagedServer managed, SystemProcess proc, string? matchTier = null)
    {
        try
        {
            proc.EnableRaisingEvents = true;
            proc.Exited += (sender, e) => _ = HandleProcessExitedAsync(managed, sender as SystemProcess);
        }
        catch
        {
            // Ignore if process exited during subscription
        }

        managed.IntentionalStop = false;
        managed.Process = proc;
        managed.HasRedirectedStdIn = false;
        managed.HasRedirectedStdOut = false;
        managed.State.Status = ServerStatus.Online;
        managed.State.ProcessId = proc.Id;
        managed.State.LastError = null;
        managed.State.MaxPlayers = managed.Profile.MaxPlayers;
        var startTicks = TryGetStartTimeUtcTicks(proc);
        managed.State.StartedAt = startTicks.HasValue ? new DateTimeOffset(startTicks.Value, TimeSpan.Zero) : DateTimeOffset.UtcNow;
        managed.LastTotalProcessorTime = TimeSpan.Zero;
        managed.LastCpuSampleUtc = DateTime.UtcNow;
        managed.State.MemoryMb = ProcessMemoryMetrics.MeasureProcessTreeMemoryMb(proc);

        StartLogTailers(managed);
        var tierSuffix = string.IsNullOrWhiteSpace(matchTier) ? string.Empty : $", {matchTier}";
        AppendSystemLog(managed.Profile.Id, $"Laufenden Server-Prozess nach App-Neustart wieder eingebunden (PID {proc.Id}{tierSuffix}).", LogSource.System);
        _appLog?.Info("Process", $"Re-attached running server '{managed.Profile.Name}' (PID {proc.Id}{tierSuffix}).");
        NotifyState(managed);
    }

    private bool TryPromoteWrapperChild(ManagedServer managed)
    {
        var current = managed.Process;
        var currentPid = current?.Id;
        var currentExe = current is not null ? TryGetExecutablePath(current) : null;
        var currentExited = current is null || SafeHasExited(current);

        // Only promote if wrapper exited OR if a distinct real server process (game.ProcessName) is running under InstallDirectory
        var gameProcName = managed.Game.ProcessName;
        var currentName = currentExe is not null ? Path.GetFileNameWithoutExtension(currentExe) : null;
        if (!currentExited &&
            !string.IsNullOrWhiteSpace(currentName) &&
            string.Equals(currentName, gameProcName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var claimed = GetClaimedPidsExcluding(managed.Profile.Id);
        if (currentPid.HasValue)
            claimed.Add(currentPid.Value);

        var child = TryFindServerProcessUnderInstallDir(managed.Profile.InstallDirectory, managed.Game, claimed);
        if (child is null)
            return false;

        try { current?.Dispose(); } catch { }

        AttachExistingProcess(managed, child);
        PersistRuntimeState();
        return true;
    }

    private HashSet<int> GetClaimedPidsExcluding(string excludedServerId)
    {
        var set = new HashSet<int>();
        foreach (var kv in _servers)
        {
            if (string.Equals(kv.Key, excludedServerId, StringComparison.OrdinalIgnoreCase))
                continue;

            if (kv.Value.Process is { HasExited: false } p)
                set.Add(p.Id);
        }

        return set;
    }

    private static SystemProcess? TryVerifyProcessByPid(TrackedProcessEntry saved, string expectedInstallDir)
    {
        SystemProcess? proc = null;
        try
        {
            proc = SystemProcess.GetProcessById(saved.Pid);
            if (proc.HasExited)
            {
                proc.Dispose();
                return null;
            }

            var exePath = TryGetExecutablePath(proc);
            var startTicks = TryGetStartTimeUtcTicks(proc);
            var procName = TryGetProcessName(proc);
            if (IsTrackedProcessMatch(saved, proc.Id, exePath, startTicks, expectedInstallDir, procName))
                return proc;

            proc.Dispose();
            return null;
        }
        catch
        {
            proc?.Dispose();
            return null;
        }
    }

    private static SystemProcess? TryFindServerProcessUnderInstallDir(
        string installDir,
        IGameDefinition game,
        HashSet<int> claimedPids)
    {
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            return null;

        var candidateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(game.ProcessName))
            candidateNames.Add(game.ProcessName);
        if (game.SupportsJavaRuntime)
        {
            candidateNames.Add("java");
            candidateNames.Add("javaw");
        }
        if (!string.IsNullOrWhiteSpace(game.ServerExecutableRelativePath))
            candidateNames.Add(Path.GetFileNameWithoutExtension(game.ServerExecutableRelativePath));
        if (!string.IsNullOrWhiteSpace(game.FallbackExecutableRelativePath))
            candidateNames.Add(Path.GetFileNameWithoutExtension(game.FallbackExecutableRelativePath));

        SystemProcess? matched = null;
        foreach (var procName in candidateNames)
        {
            SystemProcess[] procs;
            try
            {
                procs = SystemProcess.GetProcessesByName(procName);
            }
            catch
            {
                continue;
            }

            foreach (var p in procs)
            {
                if (matched is not null || claimedPids.Contains(p.Id) || SafeHasExited(p))
                {
                    p.Dispose();
                    continue;
                }

                var exePath = TryGetExecutablePath(p);
                var isMatch = IsPathMatchingServer(exePath, savedExecutablePath: null, installDir);
                if (!isMatch)
                {
                    var cmdLine = WindowsPortProcessInspector.TryGetProcessCommandLine(p.Id);
                    isMatch = CommandLineMatchesInstallDir(cmdLine, installDir);
                }

                if (isMatch)
                {
                    matched = p;
                }
                else
                {
                    p.Dispose();
                }
            }

            if (matched is not null)
                break;
        }

        return matched;
    }

    private static SystemProcess? TryFindJavaProcessByListeningPort(int gamePort, HashSet<int> claimedPids)
    {
        var listeners = WindowsPortProcessInspector.GetListenersForPort(gamePort, isTcp: true);
        foreach (var listener in listeners)
        {
            if (claimedPids.Contains(listener.Pid))
                continue;

            var isJava = string.Equals(listener.ProcessName, "java", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(listener.ProcessName, "javaw", StringComparison.OrdinalIgnoreCase);
            if (!isJava)
                continue;

            try
            {
                var proc = SystemProcess.GetProcessById(listener.Pid);
                if (!SafeHasExited(proc))
                    return proc;

                proc.Dispose();
            }
            catch
            {
                // Process exited between lookup and attach
            }
        }

        return null;
    }

    private void PersistRuntimeState()
    {
        if (_dataStore is null)
            return;

        try
        {
            var entries = new List<TrackedProcessEntry>();
            foreach (var m in _servers.Values)
            {
                var proc = m.Process;
                if (proc is null || SafeHasExited(proc))
                    continue;

                entries.Add(new TrackedProcessEntry
                {
                    ServerId = m.Profile.Id,
                    Pid = proc.Id,
                    ExecutablePath = TryGetExecutablePath(proc) ?? ResolveExecutablePath(m.Profile, m.Game),
                    InstallDirectory = m.Profile.InstallDirectory,
                    ProcessName = TryGetProcessName(proc) ?? m.Game.ProcessName,
                    StartTimeUtcTicks = TryGetStartTimeUtcTicks(proc) ?? 0
                });
            }

            _dataStore.SaveRuntimeState(entries);
        }
        catch (Exception ex)
        {
            _appLog?.Warn("Process", $"Konnte running-servers.json nicht speichern: {ex.Message}");
        }
    }

    private static string? TryGetExecutablePath(SystemProcess proc)
    {
        try
        {
            var mainModulePath = proc.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(mainModulePath))
                return mainModulePath;
        }
        catch
        {
            // MainModule can throw Win32Exception (ERROR_PARTIAL_COPY / AccessDenied) right after Process.Start
        }

        try
        {
            return WindowsPortProcessInspector.TryGetProcessExecutablePath(proc.Id);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryGetProcessName(SystemProcess proc)
    {
        try { return proc.ProcessName; }
        catch { return null; }
    }

    private static long? TryGetStartTimeUtcTicks(SystemProcess proc)
    {
        try { return proc.StartTime.ToUniversalTime().Ticks; }
        catch { return null; }
    }

    private static bool SafeHasExited(SystemProcess proc)
    {
        try { return proc.HasExited; }
        catch { return true; }
    }

    private static string NormalizePathSafe(string path)
    {
        try { return Path.GetFullPath(path.Trim()); }
        catch { return path.Trim(); }
    }
}

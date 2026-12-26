using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using OttenHost.Core.Config;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Backup;
using OttenHost.Services.Config;
using OttenHost.Services.Diagnostics;
using OttenHost.Services.Discord;
using OttenHost.Services.Java;
using OttenHost.Services.RemoteAdmin;
using OttenHost.Services.SteamCmd;
using OttenHost.Services.Storage;
using OttenHost.Services.Tasks;
using OttenHost.Services.Telemetry;
using SystemProcess = System.Diagnostics.Process;

namespace OttenHost.Services.Process;

public sealed partial class ServerProcessManager : IDisposable
{
    private const int MaxLogLinesPerServer = 2000;

    private sealed class ManagedServer
    {
        public required ServerProfile Profile { get; set; }
        public required IGameDefinition Game { get; set; }
        public required ServerRuntimeState State { get; set; }
        public SystemProcess? Process { get; set; }
        public bool HasRedirectedStdIn { get; set; }
        public bool HasRedirectedStdOut { get; set; }
        public List<LogFileTailer> Tailers { get; } = [];
        public Queue<LogLine> Logs { get; } = new();
        public object LogLock { get; } = new();
        public HashSet<string> ConsolePlayers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public object ConsolePlayersLock { get; } = new();
        public bool IntentionalStop { get; set; }
        public bool PreserveCrashHistoryOnNextStop { get; set; }
        public List<DateTimeOffset> RecentCrashTimestampsUtc { get; } = [];
        public TimeSpan LastTotalProcessorTime { get; set; }
        public DateTime LastCpuSampleUtc { get; set; }
        public DateTime LastPlayerPollUtc { get; set; }
        public DateTime LastTelemetrySampleUtc { get; set; }
    }

    private readonly GameDefinitionRegistry _registry;
    private readonly RemoteAdminRouter _remoteAdmin;
    private readonly SteamCmdService _steamCmd;
    private readonly DiscordWebhookService _discordWebhook;
    private readonly Func<AppSettings> _getSettings;
    private readonly BackupService? _backupService;
    private readonly JsonDataStore? _dataStore;
    private readonly AppLogService? _appLog;
    private readonly JavaRuntimeService? _javaRuntime;
    private readonly BackgroundTaskService? _backgroundTasks;
    private readonly TelemetryHistoryService? _telemetry;
    private readonly PreStartConfigSyncService _preStartConfigSync;
    private readonly ConcurrentDictionary<string, ManagedServer> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _monitorCts = new();
    private readonly Task _monitorTask;

    public event Action<string, ServerRuntimeState>? StateChanged;
    public event Action<string, LogLine>? LogAppended;
    public event Action<string>? BackupCreated;
    public event Action<string, TelemetrySample>? TelemetrySampled;
    public event Action<string, string>? CrashLoopPaused;

    public ServerProcessManager(
        GameDefinitionRegistry registry,
        RemoteAdminRouter remoteAdmin,
        SteamCmdService steamCmd,
        DiscordWebhookService discordWebhook,
        Func<AppSettings> getSettings,
        BackupService? backupService = null,
        JsonDataStore? dataStore = null,
        AppLogService? appLog = null,
        JavaRuntimeService? javaRuntime = null,
        BackgroundTaskService? backgroundTasks = null,
        TelemetryHistoryService? telemetry = null,
        PreStartConfigSyncService? preStartConfigSync = null)
    {
        _registry = registry;
        _remoteAdmin = remoteAdmin;
        _steamCmd = steamCmd;
        _discordWebhook = discordWebhook;
        _getSettings = getSettings;
        _backupService = backupService;
        _dataStore = dataStore;
        _appLog = appLog;
        _javaRuntime = javaRuntime;
        _backgroundTasks = backgroundTasks;
        _telemetry = telemetry;
        _preStartConfigSync = preStartConfigSync ?? new PreStartConfigSyncService();
        _monitorTask = Task.Run(() => MonitorLoopAsync(_monitorCts.Token));
    }

    public ServerRuntimeState GetState(ServerProfile profile)
    {
        var managed = GetOrCreateManaged(profile);
        return CloneState(managed.State);
    }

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

    public async Task<bool> TrySendConsoleCommandAsync(
        string serverId,
        string command,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Contains('\r') || command.Contains('\n'))
            return false;

        if (!_servers.TryGetValue(serverId, out var managed))
            return false;

        var proc = managed.Process;
        if (!managed.Game.SupportsJavaRuntime || proc is null || SafeHasExited(proc) || !managed.HasRedirectedStdIn)
            return false;

        try
        {
            await proc.StandardInput.WriteLineAsync(command.AsMemory(), cancellationToken).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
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

    public void SyncProfile(ServerProfile profile)
    {
        var managed = GetOrCreateManaged(profile);
        managed.Profile = profile;
        managed.State.MaxPlayers = profile.MaxPlayers;
        if (_registry.GetById(profile.GameId) is { } game)
            managed.Game = game;
    }

    public void SetStatus(string serverId, ServerStatus status, string? error = null)
    {
        if (!_servers.TryGetValue(serverId, out var managed))
            return;

        managed.State.Status = status;
        managed.State.LastError = error;
        NotifyState(managed);
    }

    public void ClearUpdateAvailable(string serverId, string? installedBuildId = null)
    {
        if (!_servers.TryGetValue(serverId, out var managed))
            return;

        managed.State.UpdateAvailable = false;
        if (!string.IsNullOrWhiteSpace(installedBuildId))
        {
            managed.State.LatestBuildId = installedBuildId;
            managed.Profile.InstalledBuildId = installedBuildId;
        }

        NotifyState(managed);
    }

    public string ResolveExecutablePath(ServerProfile profile, IGameDefinition game)
    {
        if (!string.IsNullOrWhiteSpace(profile.ExecutableOverride) && File.Exists(profile.ExecutableOverride))
            return profile.ExecutableOverride;

        var primary = Path.Combine(profile.InstallDirectory, game.ServerExecutableRelativePath);
        if (File.Exists(primary))
            return primary;

        if (!string.IsNullOrWhiteSpace(game.FallbackExecutableRelativePath))
        {
            var fallback = Path.Combine(profile.InstallDirectory, game.FallbackExecutableRelativePath);
            if (File.Exists(fallback))
                return fallback;
        }

        return primary;
    }

    public async Task StartServerAsync(ServerProfile profile, CancellationToken cancellationToken = default)
    {
        await Task.Run(async () =>
        {
            var game = _registry.GetById(profile.GameId)
                ?? throw new InvalidOperationException($"Unbekannte Game-ID: {profile.GameId}");

            var managed = GetOrCreateManaged(profile);
            managed.Profile = profile;
            managed.Game = game;

            if (managed.State.Status is ServerStatus.Online or ServerStatus.Starting or ServerStatus.Updating or ServerStatus.Installing)
                return;

            try
            {
                if (profile.AutoUpdateOnStart && game.UsesSteamCmd)
                {
                    if (!profile.AllowSteamCmdUpdates)
                    {
                        AppendSystemLog(profile.Id, "Auto-Update vor Start übersprungen (SteamCMD-Updates für diese verknüpfte Installation deaktiviert).", LogSource.SteamCmd);
                    }
                    else
                    {
                        managed.State.Status = ServerStatus.Updating;
                        NotifyState(managed);
                        AppendSystemLog(profile.Id, "Auto-Update vor Start wird ausgeführt...", LogSource.SteamCmd);
                        var prog = new Progress<SteamCmdProgress>(p =>
                            AppendSystemLog(profile.Id, $"[{p.Percent:F0}%] {p.Message}", LogSource.SteamCmd));
                        await _steamCmd.InstallOrUpdateServerAsync(profile, game, profile.ValidateOnUpdate, prog,
                            line => AppendSystemLog(profile.Id, line, LogSource.SteamCmd), cancellationToken).ConfigureAwait(false);
                    }
                }

                managed.IntentionalStop = false;
                ClearTrackedConsolePlayers(managed);
                managed.State.Status = ServerStatus.Starting;
                managed.State.LastError = null;
                managed.State.MaxPlayers = profile.MaxPlayers;
                managed.State.PlayerCount = null;
                NotifyState(managed);

                string exePath;
                string workingDir;
                int? resolvedJavaMajor = null;

                if (game.SupportsJavaRuntime)
                {
                    var inspection = MinecraftLoaderInspector.InspectDirectory(profile.InstallDirectory);

                    var eulaPath = Path.Combine(profile.InstallDirectory, "eula.txt");
                    if (profile.EulaAccepted)
                    {
                        Directory.CreateDirectory(profile.InstallDirectory);
                        await File.WriteAllTextAsync(eulaPath, "# Akzeptiert über OttenHost\neula=true\n", cancellationToken).ConfigureAwait(false);
                    }
                    else if (!File.Exists(eulaPath) || !(await File.ReadAllTextAsync(eulaPath, cancellationToken).ConfigureAwait(false)).Contains("eula=true", StringComparison.OrdinalIgnoreCase))
                    {
                        const string eulaMsg = "Minecraft EULA nicht akzeptiert. Bitte aktiviere 'Minecraft EULA akzeptieren (eula.txt)' in den Server-Einstellungen.";
                        managed.State.Status = ServerStatus.Error;
                        managed.State.LastError = eulaMsg;
                        AppendSystemLog(profile.Id, eulaMsg, LogSource.System, LogLevel.Error);
                        _appLog?.Warn("MinecraftStart", $"Abbruch bei '{profile.Name}': EULA nicht akzeptiert.");
                        NotifyState(managed);
                        throw new InvalidOperationException(eulaMsg);
                    }

                    if (inspection.NeedsFirstTimeInstall)
                    {
                        AppendSystemLog(profile.Id, $"FTB-Erstinstallation erkannt ({inspection.BootstrapScriptPath}) – richte Server automatisch ein...", LogSource.System);
                        _appLog?.Info("MinecraftBootstrap", $"Starte automatische Erstinstallation für '{profile.Name}' über '{inspection.BootstrapScriptPath}'.");
                        inspection = await RunMinecraftBootstrapAsync(profile, cancellationToken).ConfigureAwait(false);

                        if (inspection.NeedsFirstTimeInstall)
                        {
                            const string bootstrapFailedMsg = "Erstinstallation abgeschlossen, aber es wurden noch keine Server-Dateien (run.bat / win_args.txt / Server-JAR) gefunden. Bitte prüfe die Konsole.";
                            managed.State.Status = ServerStatus.Error;
                            managed.State.LastError = bootstrapFailedMsg;
                            AppendSystemLog(profile.Id, bootstrapFailedMsg, LogSource.System, LogLevel.Error);
                            NotifyState(managed);
                            throw new InvalidOperationException(bootstrapFailedMsg);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(inspection.Loader) && string.IsNullOrWhiteSpace(profile.MinecraftLoader))
                        profile.MinecraftLoader = inspection.Loader;
                    if (!string.IsNullOrWhiteSpace(inspection.MinecraftVersion) && string.IsNullOrWhiteSpace(profile.MinecraftVersion))
                        profile.MinecraftVersion = inspection.MinecraftVersion;

                    var syncResult = _preStartConfigSync.SyncBeforeStart(profile, game);
                    foreach (var log in syncResult.ChangeLogs)
                        AppendSystemLog(profile.Id, log, LogSource.System);

                    EnsureGamePortAvailable(managed, profile, game);

                    var presetRequiresJava25 = MinecraftJvmPresets.RequiresJava25(profile.JvmPreset);
                    var requiresJava25 = presetRequiresJava25 || inspection.RequiresJava25 || MinecraftLoaderInspector.RequiresJava25FromDirectory(profile.InstallDirectory);
                    var recommendedJava = requiresJava25
                        ? 25
                        : JavaRuntimeService.RecommendJavaMajorVersion(profile.MinecraftVersion, profile.MinecraftLoader, profile.InstallDirectory, profile.Name);

                    var targetJava = profile.JavaMajorVersion > 0
                        ? profile.JavaMajorVersion
                        : recommendedJava;

                    if (syncResult.EnforcedJavaMajor is int enforcedJava && targetJava < enforcedJava)
                    {
                        var enforcedMsg = $"JVM-Preset '{profile.JvmPreset}' erfordert mindestens Java {enforcedJava}: erzwinge Java {enforcedJava} statt Java {targetJava}.";
                        AppendSystemLog(profile.Id, enforcedMsg, LogSource.System, LogLevel.Warning);
                        _appLog?.Warn("MinecraftStart", enforcedMsg);
                        targetJava = enforcedJava;
                    }

                    if (requiresJava25 && targetJava < 25)
                    {
                        var overrideMsg = presetRequiresJava25
                            ? $"JVM-Preset 'Java25Compact' erfordert Java 25: erzwinge Java 25 statt Java {targetJava}."
                            : $"Flag 'UseCompactObjectHeaders' oder Minecraft 26.1+/ATM11 erkannt: erzwinge Java 25 statt Java {targetJava}.";
                        AppendSystemLog(profile.Id, overrideMsg, LogSource.System, LogLevel.Warning);
                        _appLog?.Warn("MinecraftStart", overrideMsg);
                        targetJava = 25;
                    }

                    _appLog?.Info("MinecraftStart",
                        $"Vorbereitung '{profile.Name}': Loader={inspection.Loader}, MC={profile.MinecraftVersion}, Ziel-Java={targetJava}, RequiresJava25={requiresJava25}, Modus={inspection.LaunchMode}, Ziel={inspection.LaunchTarget}");

                    exePath = await ResolveJavaWithProgressAsync(profile, targetJava, cancellationToken).ConfigureAwait(false);
                    var actualJava = JavaRuntimeService.GetJavaMajorVersion(exePath) ?? targetJava;
                    resolvedJavaMajor = actualJava;
                    var resolvedJavaMsg = $"Verwende Java {actualJava} (Ziel: Java {targetJava}) -> {exePath}";
                    AppendSystemLog(profile.Id, resolvedJavaMsg, LogSource.System);
                    _appLog?.Info("MinecraftStart", resolvedJavaMsg);

                    workingDir = profile.InstallDirectory;
                }
                else
                {
                    exePath = ResolveExecutablePath(profile, game);
                    if (!File.Exists(exePath))
                    {
                        var msg = $"Server-Executable nicht gefunden: {exePath}";
                        managed.State.Status = ServerStatus.Error;
                        managed.State.LastError = msg;
                        AppendSystemLog(profile.Id, msg, LogSource.System, LogLevel.Error);
                        NotifyState(managed);
                        throw new FileNotFoundException(msg, exePath);
                    }

                    var syncResult = _preStartConfigSync.SyncBeforeStart(profile, game);
                    foreach (var log in syncResult.ChangeLogs)
                        AppendSystemLog(profile.Id, log, LogSource.System);

                    EnsureGamePortAvailable(managed, profile, game);

                    workingDir = Path.GetDirectoryName(exePath) ?? profile.InstallDirectory;
                }

                var args = game is MinecraftGameDefinition mcGame && resolvedJavaMajor.HasValue
                    ? mcGame.BuildLaunchArguments(profile, resolvedJavaMajor.Value)
                    : game.BuildLaunchArguments(profile);
                AppendSystemLog(profile.Id, $"Starte {exePath} {args}", LogSource.System);
                if (game.SupportsJavaRuntime)
                {
                    _appLog?.Info("MinecraftStart", $"Starte '{profile.Name}': Exe='{exePath}', WorkingDir='{workingDir}', Args='{args}'");
                }

                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = args,
                    WorkingDirectory = workingDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = game.SupportsJavaRuntime,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                var process = new SystemProcess { StartInfo = psi, EnableRaisingEvents = true };
                var fatalJvmErrorReported = false;
                void HandleServerLine(string line, LogSource src, LogLevel defaultLevel)
                {
                    var isJvmFatal = line.Contains("Could not create the Java Virtual Machine", StringComparison.OrdinalIgnoreCase) ||
                                     line.Contains("Unrecognized VM option", StringComparison.OrdinalIgnoreCase);
                    if (isJvmFatal && !fatalJvmErrorReported)
                    {
                        fatalJvmErrorReported = true;
                        const string fatalHint = "JVM-Startfehler erkannt (z. B. UseCompactObjectHeaders mit Java < 25). Stelle sicher, dass Java 25 verwendet wird.";
                        managed.State.LastError = fatalHint;
                        AppendSystemLog(profile.Id, fatalHint, LogSource.System, LogLevel.Error);
                        _appLog?.Error("MinecraftStart", $"{fatalHint} Zeile: {line}");
                    }

                    if (managed.Game.SupportsJavaRuntime)
                        TrackMinecraftConsolePlayerEvent(managed, line);

                    AppendLog(managed, new LogLine
                    {
                        Source = src,
                        Level = isJvmFatal ? LogLevel.Error : defaultLevel,
                        Message = line
                    });
                }

                process.OutputDataReceived += (_, e) =>
                {
                    if (e.Data is not null)
                        HandleServerLine(e.Data, LogSource.Stdout, LogLevel.Info);
                };
                process.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data is not null)
                        HandleServerLine(e.Data, LogSource.Stderr, LogLevel.Warning);
                };
                process.Exited += (sender, e) => _ = HandleProcessExitedAsync(managed, sender as SystemProcess);

                if (!process.Start())
                    throw new InvalidOperationException("Serverprozess konnte nicht gestartet werden.");

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                // Always stop any lingering LogFile tailers from a previous re-attached session
                // before binding the freshly launched process with redirected Stdout.
                StopLogTailers(managed);

                managed.Process = process;
                managed.HasRedirectedStdIn = psi.RedirectStandardInput;
                managed.HasRedirectedStdOut = psi.RedirectStandardOutput;
                managed.State.ProcessId = process.Id;
                managed.State.StartedAt = DateTimeOffset.UtcNow;
                managed.LastTotalProcessorTime = TimeSpan.Zero;
                managed.LastCpuSampleUtc = DateTime.UtcNow;

                // Java/Minecraft already streams its full console output over stdout/stderr pipes;
                // only tail latest.log on re-attach after an app restart to avoid duplicate bursts.
                if (!(game.SupportsJavaRuntime && managed.HasRedirectedStdOut))
                    StartLogTailers(managed);

                PersistRuntimeState();
                _appLog?.Info("Process", $"Server gestartet: {profile.Name} (PID {process.Id})");

                // Transition Starting -> Online once process survives initial boot check (and handle wrapper-EXE child handoff)
                _ = Task.Run(async () =>
                {
                    await Task.Delay(3500, CancellationToken.None).ConfigureAwait(false);
                    TryPromoteWrapperChild(managed);

                    var activeProc = managed.Process;
                    if (activeProc is not null && !activeProc.HasExited && managed.State.Status == ServerStatus.Starting)
                    {
                        managed.State.Status = ServerStatus.Online;
                        NotifyState(managed);
                        await _discordWebhook.SendEventAsync(_getSettings().DiscordWebhook, "Server gestartet",
                            $"**{profile.Name}** ({game.DisplayName}) ist jetzt online auf Port `{profile.GamePort}`.", 0x22C55E).ConfigureAwait(false);
                    }
                }, CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (managed.State.Status is ServerStatus.Starting or ServerStatus.Updating or ServerStatus.Installing)
                {
                    managed.State.Status = ServerStatus.Error;
                    managed.State.LastError = ex.Message;
                    NotifyState(managed);
                }

                _appLog?.Error("Process", $"Fehler beim Starten von '{profile.Name}'.", ex);
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> ResolveJavaWithProgressAsync(ServerProfile profile, int targetJava, CancellationToken cancellationToken)
    {
        if (_javaRuntime is null)
            return "java.exe";

        var existing = await _javaRuntime.FindJavaExecutableAsync(targetJava, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(existing))
        {
            AppendSystemLog(profile.Id, $"Verwende Java {targetJava}: {existing}", LogSource.System);
            return existing;
        }

        if (_backgroundTasks is not null)
        {
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _backgroundTasks.StartJob($"Java {targetJava} für {profile.Name} laden", "Java", isCancellable: true, async (reporter, jobCt) =>
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, jobCt);
                try
                {
                    var prog = new Progress<(double Percent, string Message)>(p =>
                    {
                        reporter.Report(p.Percent, p.Message);
                        AppendSystemLog(profile.Id, $"[Java {targetJava}] [{p.Percent:F0}%] {p.Message}", LogSource.System);
                    });
                    var path = await _javaRuntime.EnsureJavaRuntimeAsync(
                        targetJava,
                        prog,
                        msg => AppendSystemLog(profile.Id, msg, LogSource.System),
                        linkedCts.Token).ConfigureAwait(false);
                    tcs.TrySetResult(path);
                }
                catch (OperationCanceledException oce)
                {
                    tcs.TrySetCanceled(oce.CancellationToken);
                    throw;
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                    throw;
                }
            });

            return await tcs.Task.ConfigureAwait(false);
        }

        var directProg = new Progress<(double Percent, string Message)>(p =>
            AppendSystemLog(profile.Id, $"[Java {targetJava}] [{p.Percent:F0}%] {p.Message}", LogSource.System));
        return await _javaRuntime.EnsureJavaRuntimeAsync(
            targetJava,
            directProg,
            msg => AppendSystemLog(profile.Id, msg, LogSource.System),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<MinecraftServerInspection> RunMinecraftBootstrapAsync(
        ServerProfile profile,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(async () =>
        {
            var managed = GetOrCreateManaged(profile);
            var inspection = MinecraftLoaderInspector.InspectDirectory(profile.InstallDirectory);
            if (string.IsNullOrWhiteSpace(inspection.BootstrapScriptPath))
                throw new InvalidOperationException("Kein Bootstrap-Skript (startserver.bat / start.bat / serverinstall_*.exe) im Serverordner gefunden.");

            var scriptPath = Path.Combine(profile.InstallDirectory, inspection.BootstrapScriptPath);
            if (!File.Exists(scriptPath))
                throw new FileNotFoundException($"Bootstrap-Skript nicht gefunden: {scriptPath}", scriptPath);

            var targetJava = MinecraftLoaderInspector.RequiresJava25FromDirectory(profile.InstallDirectory)
                ? 25
                : (profile.JavaMajorVersion > 0
                    ? profile.JavaMajorVersion
                    : JavaRuntimeService.RecommendJavaMajorVersion(profile.MinecraftVersion, profile.MinecraftLoader, profile.InstallDirectory, profile.Name));

            string? javaExe = null;
            if (_javaRuntime is not null)
            {
                javaExe = await ResolveJavaWithProgressAsync(profile, targetJava, cancellationToken).ConfigureAwait(false);
                var actualJava = JavaRuntimeService.GetJavaMajorVersion(javaExe) ?? targetJava;
                _appLog?.Info("MinecraftBootstrap", $"Bootstrap nutzt Java {actualJava}: {javaExe}");
            }

            async Task ExecuteBootstrapProcessAsync(IBackgroundJobReporter? reporter, CancellationToken ct)
            {
                reporter?.Report(10, $"FTB-Server wird eingerichtet ({inspection.BootstrapScriptPath})...", isIndeterminate: true);
                AppendSystemLog(profile.Id, $"Starte FTB-Erstinstallation: {inspection.BootstrapScriptPath}", LogSource.System);

                var isExe = scriptPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                var psi = new ProcessStartInfo
                {
                    FileName = isExe ? scriptPath : "cmd.exe",
                    Arguments = isExe ? "--auto" : $"/c \"\"{scriptPath}\"\"",
                    WorkingDirectory = profile.InstallDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = true
                };

                if (!string.IsNullOrWhiteSpace(javaExe))
                {
                    var javaBin = Path.GetDirectoryName(javaExe);
                    var javaHome = javaBin is not null ? Directory.GetParent(javaBin)?.FullName : null;
                    if (!string.IsNullOrWhiteSpace(javaBin))
                    {
                        var existingPath = psi.Environment.TryGetValue("PATH", out var p) ? p : Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                        psi.Environment["PATH"] = $"{javaBin}{Path.PathSeparator}{existingPath}";
                    }
                    if (!string.IsNullOrWhiteSpace(javaHome))
                        psi.Environment["JAVA_HOME"] = javaHome;
                }

                using var proc = new SystemProcess { StartInfo = psi };
                var redirectionErrors = 0;
                var jvmFatalError = false;
                var abortedReason = string.Empty;

                void InspectBootstrapLine(string line, LogSource src, LogLevel defaultLevel)
                {
                    AppendLog(managed, new LogLine { Source = src, Level = defaultLevel, Message = line });
                    if (src == LogSource.Stdout)
                        reporter?.Report(50, $"FTB-Server wird eingerichtet: {line}", isIndeterminate: true);

                    if (line.Contains("Die Eingabeumleitung wird nicht unterstützt", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("Input redirection is not supported", StringComparison.OrdinalIgnoreCase))
                    {
                        if (Interlocked.Increment(ref redirectionErrors) >= 2 && string.IsNullOrEmpty(abortedReason))
                        {
                            abortedReason = "Batch-Endlosschleife erkannt ('TIMEOUT / Eingabeumleitung wird nicht unterstützt').";
                            try { proc.Kill(entireProcessTree: true); } catch { }
                        }
                    }
                    else if (line.Contains("Could not create the Java Virtual Machine", StringComparison.OrdinalIgnoreCase) ||
                             line.Contains("Unrecognized VM option", StringComparison.OrdinalIgnoreCase))
                    {
                        jvmFatalError = true;
                        abortedReason = "JVM-Startfehler im Bootstrap-Skript (vermutlich falsche Java-Version für UseCompactObjectHeaders / 26.1+).";
                        try { proc.Kill(entireProcessTree: true); } catch { }
                    }
                }

                proc.OutputDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                        InspectBootstrapLine(e.Data, LogSource.Stdout, LogLevel.Info);
                };
                proc.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                        InspectBootstrapLine(e.Data, LogSource.Stderr, LogLevel.Warning);
                };

                if (!proc.Start())
                    throw new InvalidOperationException($"Bootstrap-Prozess konnte nicht gestartet werden: {scriptPath}");

                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                try
                {
                    // Unblock potential trailing "pause" / key prompts cleanly
                    await proc.StandardInput.WriteLineAsync().ConfigureAwait(false);
                    proc.StandardInput.Close();
                }
                catch { }

                try
                {
                    await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw;
                }

                if (jvmFatalError || !string.IsNullOrEmpty(abortedReason))
                {
                    _appLog?.Error("MinecraftBootstrap", $"Bootstrap abgebrochen: {abortedReason}");
                    AppendSystemLog(profile.Id, abortedReason, LogSource.System, LogLevel.Error);
                    throw new InvalidOperationException(abortedReason);
                }

                if (proc.ExitCode != 0)
                {
                    _appLog?.Warn("MinecraftBootstrap", $"Bootstrap '{inspection.BootstrapScriptPath}' beendet mit ExitCode {proc.ExitCode}.");
                    AppendSystemLog(profile.Id, $"Bootstrap beendet mit ExitCode {proc.ExitCode}.", LogSource.System, LogLevel.Warning);
                }
                else
                {
                    AppendSystemLog(profile.Id, "FTB-Erstinstallation abgeschlossen.", LogSource.System);
                }
            }

            if (_backgroundTasks is not null)
            {
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _backgroundTasks.StartJob($"FTB-Erstinstallation: {profile.Name}", "Minecraft", isCancellable: true, async (reporter, jobCt) =>
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, jobCt);
                    try
                    {
                        await ExecuteBootstrapProcessAsync(reporter, linked.Token).ConfigureAwait(false);
                        tcs.TrySetResult();
                    }
                    catch (OperationCanceledException oce)
                    {
                        tcs.TrySetCanceled(oce.CancellationToken);
                        throw;
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                        throw;
                    }
                });

                await tcs.Task.ConfigureAwait(false);
            }
            else
            {
                await ExecuteBootstrapProcessAsync(null, cancellationToken).ConfigureAwait(false);
            }

            var refreshed = MinecraftLoaderInspector.InspectDirectory(profile.InstallDirectory);
            profile.MinecraftLoader = refreshed.Loader;
            if (!string.IsNullOrWhiteSpace(refreshed.MinecraftVersion))
                profile.MinecraftVersion = refreshed.MinecraftVersion;
            if (refreshed.SuggestedMinRamMb.HasValue && profile.MinRamMb == 2048)
                profile.MinRamMb = refreshed.SuggestedMinRamMb.Value;
            if (refreshed.SuggestedMaxRamMb.HasValue && profile.MaxRamMb == 6144)
                profile.MaxRamMb = refreshed.SuggestedMaxRamMb.Value;

            _appLog?.Info("MinecraftBootstrap",
                $"Erneute Inspektion nach Bootstrap für '{profile.Name}': Loader={refreshed.Loader}, MC={refreshed.MinecraftVersion}, NeedsFirstTimeInstall={refreshed.NeedsFirstTimeInstall}");

            return refreshed;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopServerAsync(ServerProfile profile, bool force = false, CancellationToken cancellationToken = default)
    {
        if (!_servers.TryGetValue(profile.Id, out var managed) || managed.Process is null || SafeHasExited(managed.Process))
        {
            if (_servers.TryGetValue(profile.Id, out var staleManaged))
                CleanupProcessResources(staleManaged);
            SetStatus(profile.Id, ServerStatus.Offline);
            return;
        }

        managed.IntentionalStop = true;
        managed.State.Status = ServerStatus.Stopping;
        NotifyState(managed);

        var process = managed.Process;
        if (!force)
        {
            var gracefulInitiated = false;
            var tryRemoteAdmin = _remoteAdmin.IsConfigured(profile, managed.Game) &&
                                 (!managed.Game.SupportsJavaRuntime || IsMinecraftRconEnabledInProperties(profile));

            if (tryRemoteAdmin)
            {
                AppendSystemLog(profile.Id, "Sende Save-/Shutdown-Sequenz über Remote-Admin...", LogSource.Rcon);
                gracefulInitiated = await _remoteAdmin.SendGracefulShutdownSequenceAsync(
                    profile,
                    managed.Game,
                    "Server wird in Kürze durch OttenHost heruntergefahren. Fortschritt wird gespeichert.",
                    cancellationToken).ConfigureAwait(false);

                if (!gracefulInitiated && managed.Game.SupportsJavaRuntime)
                {
                    if (managed.HasRedirectedStdIn)
                    {
                        AppendSystemLog(profile.Id, "RCON nicht erreichbar – weiche auf direkte Java-Konsoleneingabe (StandardInput) aus.", LogSource.System, LogLevel.Warning);
                    }
                    else
                    {
                        AppendSystemLog(profile.Id, "RCON nicht erreichbar und StandardInput ist bei diesem re-attachten Prozess nicht verfügbar.", LogSource.System, LogLevel.Warning);
                    }
                }
            }

            if (!gracefulInitiated && managed.Game.SupportsJavaRuntime && !SafeHasExited(process) && managed.HasRedirectedStdIn)
            {
                try
                {
                    AppendSystemLog(profile.Id, "Sende 'save-all' & 'stop' an Minecraft-Konsole (StandardInput)...", LogSource.System);
                    await process.StandardInput.WriteLineAsync("save-all").ConfigureAwait(false);
                    await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);

                    // Wait briefly for save-all to flush before issuing stop
                    for (var i = 0; i < 6 && !SafeHasExited(process); i++)
                        await Task.Delay(200, cancellationToken).ConfigureAwait(false);

                    if (!SafeHasExited(process))
                    {
                        await process.StandardInput.WriteLineAsync("stop").ConfigureAwait(false);
                        await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
                    }

                    gracefulInitiated = true;
                }
                catch (Exception ex)
                {
                    AppendSystemLog(profile.Id, $"Konnte 'stop' nicht über StandardInput senden: {ex.Message}", LogSource.System, LogLevel.Warning);
                }
            }

            if (!gracefulInitiated && !managed.HasRedirectedStdIn && !SafeHasExited(process))
            {
                // Re-attached process has no redirected StandardInput and RCON failed/is disabled.
                var closeAttempted = false;
                try
                {
                    if (process.MainWindowHandle != IntPtr.Zero)
                        closeAttempted = process.CloseMainWindow();
                }
                catch
                {
                    closeAttempted = false;
                }

                if (closeAttempted)
                {
                    AppendSystemLog(profile.Id, "Kein RCON/StandardInput verfügbar (re-attachter Prozess) – sende CloseMainWindow und warte auf Beenden...", LogSource.System, LogLevel.Warning);
                    var waitSec = Math.Clamp(_getSettings().GracefulShutdownTimeoutSeconds, 3, 15);
                    using var closeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    closeCts.CancelAfter(TimeSpan.FromSeconds(waitSec));
                    try
                    {
                        await process.WaitForExitAsync(closeCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        AppendSystemLog(profile.Id, "Prozess hat auf CloseMainWindow nicht reagiert – beende Prozessbaum.", LogSource.System, LogLevel.Warning);
                    }
                }
                else
                {
                    AppendSystemLog(profile.Id, "Kein RCON/StandardInput oder Hauptfenster verfügbar (re-attachter Prozess) – beende Prozessbaum.", LogSource.System, LogLevel.Warning);
                }
            }

            if (gracefulInitiated && !SafeHasExited(process))
            {
                var timeoutSeconds = Math.Max(managed.Game.SupportsJavaRuntime ? 15 : 5, _getSettings().GracefulShutdownTimeoutSeconds);
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                waitCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                try
                {
                    await process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    AppendSystemLog(profile.Id, "Graceful Shutdown Timeout erreicht – beende gesamten Prozessbaum.", LogSource.System, LogLevel.Warning);
                }
            }
        }

        if (!SafeHasExited(process))
        {
            try
            {
                process.Kill(entireProcessTree: true);
                using var killCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await process.WaitForExitAsync(killCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (!SafeHasExited(process))
                {
                    var errMsg = $"Server-Prozess (PID {process.Id}) konnte nicht beendet werden: {ex.Message}";
                    managed.State.Status = ServerStatus.Error;
                    managed.State.LastError = errMsg;
                    AppendSystemLog(profile.Id, errMsg, LogSource.System, LogLevel.Error);
                    NotifyState(managed);
                    throw new InvalidOperationException(errMsg, ex);
                }
            }
        }

        if (!SafeHasExited(process))
        {
            var errMsg = $"Server-Prozess (PID {process.Id}) läuft weiterhin – Stopp nicht abgeschlossen.";
            managed.State.Status = ServerStatus.Error;
            managed.State.LastError = errMsg;
            AppendSystemLog(profile.Id, errMsg, LogSource.System, LogLevel.Error);
            NotifyState(managed);
            throw new InvalidOperationException(errMsg);
        }

        CleanupProcessResources(managed);
        managed.State.Status = ServerStatus.Offline;
        managed.State.ProcessId = null;
        managed.State.CpuPercent = 0;
        managed.State.MemoryMb = 0;
        managed.State.PlayerCount = null;
        managed.State.StartedAt = null;
        PersistRuntimeState();
        NotifyState(managed);

        AppendSystemLog(profile.Id, "Server gestoppt.", LogSource.System);
        await _discordWebhook.SendEventAsync(_getSettings().DiscordWebhook, "Server gestoppt",
            $"**{profile.Name}** wurde sauber gestoppt.", 0x94A3B8);

        if (profile.BackupSchedule.BackupOnStop && _backupService is not null)
        {
            try
            {
                var entry = await _backupService.CreateBackupAsync(profile, managed.Game, trigger: "Beim Stoppen", isServerRunning: false, cancellationToken: cancellationToken);
                AppendSystemLog(profile.Id, $"Backup beim Stoppen erstellt: {entry.FileName}", LogSource.System);
                BackupCreated?.Invoke(profile.Id);
            }
            catch (Exception ex)
            {
                AppendSystemLog(profile.Id, $"Backup beim Stoppen fehlgeschlagen: {ex.Message}", LogSource.System, LogLevel.Warning);
            }
        }
    }

    private static bool IsMinecraftRconEnabledInProperties(ServerProfile profile)
    {
        try
        {
            var propsPath = Path.Combine(profile.InstallDirectory, "server.properties");
            if (!File.Exists(propsPath))
                return profile.RconEnabled;

            var parsed = new JavaPropertiesConfigAdapter().Parse(File.ReadAllText(propsPath));
            if (parsed.TryGetValue("enable-rcon", out var val) && bool.TryParse(val, out var enabled))
                return enabled;
        }
        catch { }

        return profile.RconEnabled;
    }

    public async Task RestartServerAsync(ServerProfile profile, CancellationToken cancellationToken = default)
    {
        SystemProcess? oldProc = null;
        int? oldPid = null;
        if (_servers.TryGetValue(profile.Id, out var managed) && managed.Process is { } current && !SafeHasExited(current))
        {
            oldProc = current;
            try { oldPid = current.Id; } catch { }
        }

        await StopServerAsync(profile, force: false, cancellationToken).ConfigureAwait(false);

        if (oldProc is not null && !SafeHasExited(oldProc))
        {
            var errMsg = $"Neustart abgebrochen: Alter Prozess (PID {oldPid?.ToString() ?? "?"}) läuft noch.";
            AppendSystemLog(profile.Id, errMsg, LogSource.System, LogLevel.Error);
            throw new InvalidOperationException(errMsg);
        }

        if (_servers.TryGetValue(profile.Id, out var afterStop) && afterStop.Process is { } lingering && !SafeHasExited(lingering))
        {
            var errMsg = $"Neustart abgebrochen: Alter Prozess (PID {lingering.Id}) wurde nicht vollständig beendet.";
            AppendSystemLog(profile.Id, errMsg, LogSource.System, LogLevel.Error);
            throw new InvalidOperationException(errMsg);
        }

        await Task.Delay(1500, cancellationToken).ConfigureAwait(false);
        await StartServerAsync(profile, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> HandleHangDetectedAsync(
        ServerProfile profile,
        int consecutiveFailures,
        string lastReason,
        CancellationToken cancellationToken = default)
    {
        if (!_servers.TryGetValue(profile.Id, out var managed) || managed.State.Status != ServerStatus.Online)
            return true;

        var summary = $"Hang-Watchdog: Server reagiert seit {consecutiveFailures} Prüfungen nicht ({lastReason}).";
        AppendSystemLog(profile.Id, summary, LogSource.System, LogLevel.Error);
        _appLog?.Warn("Watchdog", $"{profile.Name}: {summary}");

        var now = DateTimeOffset.UtcNow;
        if (ShouldPauseForCrashLoop(managed.RecentCrashTimestampsUtc, now))
        {
            const string pauseReason = "Hang-Watchdog pausiert: 3 Abstürze/Hänger innerhalb von 5 Minuten (Crash-Loop-Schutz).";
            managed.State.LastError = pauseReason;
            AppendSystemLog(profile.Id, pauseReason, LogSource.System, LogLevel.Error);
            _appLog?.Error("Watchdog", $"Crash-loop protection paused Hang-Watchdog restarts for '{profile.Name}'.");
            NotifyState(managed);
            CrashLoopPaused?.Invoke(profile.Id, $"Hang-Watchdog für \"{profile.Name}\" wegen Crash-Loop pausiert (3× in 5 Min.).");
            await _discordWebhook.SendEventAsync(_getSettings().DiscordWebhook, "Hang-Watchdog pausiert (Crash-Loop)",
                $"**{profile.Name}** ist innerhalb von 5 Minuten 3× abgestürzt oder eingefroren. Automatische Neustarts wurden pausiert.", 0xF59E0B).ConfigureAwait(false);
            return false;
        }

        AppendSystemLog(profile.Id, $"Hang-Watchdog startet Server sauber neu ({managed.RecentCrashTimestampsUtc.Count}/3 im 5-Minuten-Fenster)...", LogSource.System, LogLevel.Warning);
        await _discordWebhook.SendEventAsync(_getSettings().DiscordWebhook, "Server reagiert nicht (Hang-Watchdog)",
            $"**{profile.Name}** antwortete {consecutiveFailures}× in Folge nicht (`{lastReason}`). Neustart wird ausgeführt ({managed.RecentCrashTimestampsUtc.Count}/3).", 0xF59E0B).ConfigureAwait(false);

        managed.PreserveCrashHistoryOnNextStop = true;
        try
        {
            await StopServerAsync(profile, force: false, cancellationToken).ConfigureAwait(false);
            await Task.Delay(1500, cancellationToken).ConfigureAwait(false);
            await StartServerAsync(profile, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            managed.PreserveCrashHistoryOnNextStop = false;
        }

        return true;
    }

    public async Task StopAllRunningAsync()
    {
        var running = _servers.Values
            .Where(m => m.Process is { HasExited: false })
            .Select(m => StopServerAsync(m.Profile, force: false))
            .ToList();

        await Task.WhenAll(running);
    }

    public bool HasAnyRunningServer()
        => _servers.Values.Any(m => m.State.Status is ServerStatus.Online or ServerStatus.Starting or ServerStatus.Stopping);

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

    private void EnsureGamePortAvailable(ManagedServer managed, ServerProfile profile, IGameDefinition game)
    {
        if (profile.GamePort <= 0)
            return;

        var isTcp = string.Equals(game.Id, "minecraft", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(game.Id, "satisfactory", StringComparison.OrdinalIgnoreCase);

        var ownedPid = managed.Process is { HasExited: false } p ? p.Id : (int?)null;
        var listeners = WindowsPortProcessInspector.GetListenersForPort(profile.GamePort, isTcp);
        foreach (var listener in listeners)
        {
            if (ownedPid.HasValue && listener.Pid == ownedPid.Value)
                continue;

            var proto = isTcp ? "TCP" : "UDP";
            var msg = $"Port {profile.GamePort} ({proto}) ist bereits durch '{listener.ProcessName}' (PID {listener.Pid}) belegt. Bitte stoppe den Prozess oder ändere den Game-Port.";
            managed.State.Status = ServerStatus.Error;
            managed.State.LastError = msg;
            AppendSystemLog(profile.Id, msg, LogSource.System, LogLevel.Error);
            _appLog?.Error("PortConflict", $"{profile.Name}: {msg}");
            NotifyState(managed);
            throw new InvalidOperationException(msg);
        }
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
        try { return proc.MainModule?.FileName; }
        catch { return null; }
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

    private async Task HandleProcessExitedAsync(ManagedServer managed, SystemProcess? senderProcess = null)
    {
        if (senderProcess is not null && managed.Process is not null && !ReferenceEquals(managed.Process, senderProcess))
            return;

        // Before flagging a crash, verify whether a wrapper launcher (e.g. PalServer.exe) handed off to its real server child process
        if (!managed.IntentionalStop)
        {
            await Task.Delay(750);
            if (TryPromoteWrapperChild(managed))
                return;
        }

        var exitCode = 0;
        try { exitCode = managed.Process?.ExitCode ?? 0; } catch { }

        CleanupProcessResources(managed);
        var wasIntentional = managed.IntentionalStop;

        managed.State.ProcessId = null;
        managed.State.CpuPercent = 0;
        managed.State.MemoryMb = 0;
        managed.State.PlayerCount = null;
        managed.State.StartedAt = null;
        PersistRuntimeState();

        if (wasIntentional)
        {
            if (!managed.PreserveCrashHistoryOnNextStop)
                managed.RecentCrashTimestampsUtc.Clear();
            managed.PreserveCrashHistoryOnNextStop = false;
            managed.State.Status = ServerStatus.Offline;
            NotifyState(managed);
            return;
        }

        managed.State.Status = ServerStatus.Error;
        managed.State.LastError = $"Unerwartet beendet (ExitCode {exitCode}).";
        AppendSystemLog(managed.Profile.Id, managed.State.LastError, LogSource.System, LogLevel.Error);
        _appLog?.Warn("Process", $"Server '{managed.Profile.Name}' exited unexpectedly (ExitCode {exitCode}).");
        NotifyState(managed);

        await _discordWebhook.SendEventAsync(_getSettings().DiscordWebhook, "Server abgestürzt!",
            $"**{managed.Profile.Name}** ist unerwartet abgestürzt (ExitCode `{exitCode}`).", 0xEF4444);

        if (managed.Profile.AutoRestartOnCrash)
        {
            var now = DateTimeOffset.UtcNow;
            if (ShouldPauseForCrashLoop(managed.RecentCrashTimestampsUtc, now))
            {
                const string pauseReason = "Auto-Restart pausiert: 3 Abstürze innerhalb von 5 Minuten (Crash-Loop-Schutz).";
                managed.State.LastError = pauseReason;
                AppendSystemLog(managed.Profile.Id, pauseReason, LogSource.System, LogLevel.Error);
                _appLog?.Error("Process", $"Crash-loop protection paused Auto-Restart for '{managed.Profile.Name}'.");
                NotifyState(managed);
                CrashLoopPaused?.Invoke(managed.Profile.Id, $"Auto-Restart für \"{managed.Profile.Name}\" wegen Crash-Loop pausiert (3× in 5 Min.).");
                await _discordWebhook.SendEventAsync(_getSettings().DiscordWebhook, "Auto-Restart pausiert (Crash-Loop)",
                    $"**{managed.Profile.Name}** ist innerhalb von 5 Minuten 3× abgestürzt. Auto-Restart wurde zum Schutz pausiert.", 0xF59E0B);
            }
            else
            {
                AppendSystemLog(managed.Profile.Id, $"Auto-Restart nach Absturz in 5 Sekunden ({managed.RecentCrashTimestampsUtc.Count}/3 im 5-Minuten-Fenster)...", LogSource.System, LogLevel.Warning);
                await Task.Delay(5000);
                try
                {
                    await StartServerAsync(managed.Profile);
                }
                catch (Exception ex)
                {
                    AppendSystemLog(managed.Profile.Id, $"Auto-Restart fehlgeschlagen: {ex.Message}", LogSource.System, LogLevel.Error);
                }
            }
        }
    }

    public static bool ShouldPauseForCrashLoop(
        List<DateTimeOffset> recentCrashTimestampsUtc,
        DateTimeOffset nowUtc,
        int maxCrashesInWindow = 3,
        TimeSpan? window = null)
    {
        var effectiveWindow = window ?? TimeSpan.FromMinutes(5);
        recentCrashTimestampsUtc.RemoveAll(ts => (nowUtc - ts) > effectiveWindow);
        recentCrashTimestampsUtc.Add(nowUtc);
        return recentCrashTimestampsUtc.Count >= maxCrashesInWindow;
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(ct))
        {
            var activeRootPids = new HashSet<int>();
            foreach (var m in _servers.Values)
            {
                var p = m.Process;
                if (p is not null && !SafeHasExited(p))
                    activeRootPids.Add(p.Id);
            }

            if (activeRootPids.Count == 0)
                continue;

            var processSnapshot = ProcessMemoryMetrics.CaptureWindowsProcessSnapshot();

            foreach (var managed in _servers.Values)
            {
                var proc = managed.Process;
                if (proc is null || proc.HasExited)
                    continue;

                try
                {
                    proc.Refresh();
                    var nowUtc = DateTime.UtcNow;
                    var totalCpu = proc.TotalProcessorTime;
                    var elapsedMs = (nowUtc - managed.LastCpuSampleUtc).TotalMilliseconds;

                    if (elapsedMs > 200 && managed.LastTotalProcessorTime != TimeSpan.Zero)
                    {
                        var cpuUsedMs = (totalCpu - managed.LastTotalProcessorTime).TotalMilliseconds;
                        var cpuPct = cpuUsedMs / (Environment.ProcessorCount * elapsedMs) * 100.0;
                        managed.State.CpuPercent = Math.Clamp(Math.Round(cpuPct, 1), 0, 100);
                    }

                    managed.LastTotalProcessorTime = totalCpu;
                    managed.LastCpuSampleUtc = nowUtc;

                    HashSet<int>? excludedPids = null;
                    if (activeRootPids.Count > 1)
                    {
                        excludedPids = new HashSet<int>(activeRootPids);
                        excludedPids.Remove(proc.Id);
                    }

                    managed.State.MemoryMb = ProcessMemoryMetrics.MeasureProcessTreeMemoryMb(proc, processSnapshot, excludedPids);

                    if ((nowUtc - managed.LastPlayerPollUtc).TotalSeconds >= 15 && managed.State.Status == ServerStatus.Online)
                    {
                        managed.LastPlayerPollUtc = nowUtc;
                        _ = PollPlayersAsync(managed);
                    }

                    if ((nowUtc - managed.LastTelemetrySampleUtc).TotalSeconds >= 15 && managed.State.Status == ServerStatus.Online)
                    {
                        managed.LastTelemetrySampleUtc = nowUtc;
                        var sample = new TelemetrySample
                        {
                            TimestampUtc = new DateTimeOffset(nowUtc, TimeSpan.Zero),
                            CpuPercent = managed.State.CpuPercent,
                            MemoryMb = managed.State.MemoryMb,
                            PlayerCount = managed.State.PlayerCount ?? 0
                        };
                        _telemetry?.RecordSample(managed.Profile.Id, sample);
                        TelemetrySampled?.Invoke(managed.Profile.Id, sample);
                    }

                    if (managed.RecentCrashTimestampsUtc.Count > 0 &&
                        managed.State.Status == ServerStatus.Online &&
                        managed.State.StartedAt.HasValue &&
                        (DateTimeOffset.UtcNow - managed.State.StartedAt.Value) >= TimeSpan.FromMinutes(2))
                    {
                        managed.RecentCrashTimestampsUtc.Clear();
                    }

                    NotifyState(managed);
                }
                catch
                {
                    // Process exited mid-refresh
                }
            }
        }
    }

    private async Task PollPlayersAsync(ManagedServer managed)
    {
        var count = await _remoteAdmin.GetPlayerCountAsync(managed.Profile, managed.Game).ConfigureAwait(false);
        if (count.HasValue)
        {
            managed.State.PlayerCount = count.Value;
            NotifyState(managed);
        }
        else if (string.Equals(managed.Game.Id, "minecraft", StringComparison.OrdinalIgnoreCase) &&
                 managed.State.Status == ServerStatus.Online)
        {
            int trackedCount;
            lock (managed.ConsolePlayersLock)
                trackedCount = managed.ConsolePlayers.Count;

            managed.State.PlayerCount = trackedCount;
            NotifyState(managed);
        }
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

    private static void CleanupProcessResources(ManagedServer managed)
    {
        StopLogTailers(managed);
        ClearTrackedConsolePlayers(managed);
        managed.HasRedirectedStdIn = false;
        managed.HasRedirectedStdOut = false;
        try { managed.Process?.Dispose(); } catch { }
        managed.Process = null;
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

    private ManagedServer GetOrCreateManaged(ServerProfile profile)
    {
        return _servers.GetOrAdd(profile.Id, _ =>
        {
            var game = _registry.GetById(profile.GameId) ?? new ArkAscendedGameDefinition();
            return new ManagedServer
            {
                Profile = profile,
                Game = game,
                State = new ServerRuntimeState
                {
                    ServerId = profile.Id,
                    Status = ServerStatus.Offline,
                    MaxPlayers = profile.MaxPlayers
                }
            };
        });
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

    private void NotifyState(ManagedServer managed)
    {
        StateChanged?.Invoke(managed.Profile.Id, CloneState(managed.State));
    }

    private static ServerRuntimeState CloneState(ServerRuntimeState s) => new()
    {
        ServerId = s.ServerId,
        Status = s.Status,
        ProcessId = s.ProcessId,
        CpuPercent = s.CpuPercent,
        MemoryMb = s.MemoryMb,
        PlayerCount = s.PlayerCount,
        MaxPlayers = s.MaxPlayers,
        UpdateAvailable = s.UpdateAvailable,
        LatestBuildId = s.LatestBuildId,
        LastError = s.LastError,
        StartedAt = s.StartedAt
    };

    public void Dispose()
    {
        _monitorCts.Cancel();
        foreach (var m in _servers.Values)
            StopLogTailers(m);
        _monitorCts.Dispose();
    }
}

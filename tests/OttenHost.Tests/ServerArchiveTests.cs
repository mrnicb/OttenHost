using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.GameDefinitions;
using OttenHost.Services.Archive;
using OttenHost.Services.Storage;
using Xunit;
using ZstdSharp;

namespace OttenHost.Tests;

public sealed class ServerArchiveTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly AppPaths _paths;
    private readonly GameDefinitionRegistry _registry = new();
    private readonly ServerArchiveService _archiveService;

    public ServerArchiveTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"OttenHost_ArchiveTests_{Guid.NewGuid():N}");
        _paths = new AppPaths(explicitDataRoot: _tempRoot, forcePortable: false);
        _paths.EnsureDirectoriesExist();
        _archiveService = new ServerArchiveService(_paths, () => new AppSettings(), new TrashService(_paths, new JsonDataStore(_paths)));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup locks
        }
    }

    [Theory]
    [InlineData(ArchiveFormat.TarZst, ArchiveCompressionPreset.Balanced)]
    [InlineData(ArchiveFormat.Zip, ArchiveCompressionPreset.Maximum)]
    public async Task ArchiveAndRestore_FullRoundTrip_SkipsLogsCacheAndLockFiles(ArchiveFormat format, ArchiveCompressionPreset preset)
    {
        var serverDir = Path.Combine(_paths.DefaultServersDir, $"Mc_{format}");
        Directory.CreateDirectory(Path.Combine(serverDir, "world"));
        Directory.CreateDirectory(Path.Combine(serverDir, "logs"));
        Directory.CreateDirectory(Path.Combine(serverDir, "cache"));
        Directory.CreateDirectory(Path.Combine(serverDir, "crash-reports"));

        File.WriteAllText(Path.Combine(serverDir, "server.properties"), "motd=TestServer\nserver-port=25565\n");
        File.WriteAllText(Path.Combine(serverDir, "world", "level.dat"), "world-bytes-12345");
        File.WriteAllText(Path.Combine(serverDir, "world", "session.lock"), "locked");
        File.WriteAllText(Path.Combine(serverDir, "logs", "latest.log"), "noisy-log");
        File.WriteAllText(Path.Combine(serverDir, "cache", "tmp.bin"), "cache-bytes");
        File.WriteAllText(Path.Combine(serverDir, "crash-reports", "crash.txt"), "crash");

        var profile = new ServerProfile
        {
            Id = $"mc-{format}",
            Name = $"MC {format}",
            GameId = "minecraft",
            InstallDirectory = serverDir,
            AdminPassword = "SuperSecretRconPassword!"
        };
        var game = _registry.GetById("minecraft")!;

        var archiveResult = await _archiveService.ArchiveServerAsync(
            profile,
            game,
            ArchiveMode.Full,
            format,
            preset,
            note: "Before 1.21 update",
            isServerRunning: false,
            allActiveProfiles: [profile],
            deleteSourceDirectory: true);

        Assert.True(File.Exists(archiveResult.ArchiveFullPath));
        Assert.EndsWith(ServerArchiveService.GetExtension(format), archiveResult.ArchiveFullPath);
        Assert.True(archiveResult.SourceDirectoryDeleted);
        Assert.False(Directory.Exists(serverDir));
        Assert.Single(_archiveService.ListArchives());

        // Restore cleanly to original path
        var restoreResult = await _archiveService.RestoreArchiveAsync(
            archiveResult.ArchiveFullPath,
            existingActiveProfiles: [],
            trashedEntries: [],
            resolveGame: id => _registry.GetById(id),
            deleteArchiveAfterRestore: false);

        Assert.False(restoreResult.NeedsSteamCmdUpdate);
        Assert.True(File.Exists(Path.Combine(serverDir, "server.properties")));
        Assert.Equal("world-bytes-12345", File.ReadAllText(Path.Combine(serverDir, "world", "level.dat")));
        Assert.False(File.Exists(Path.Combine(serverDir, "world", "session.lock")));
        Assert.False(File.Exists(Path.Combine(serverDir, "logs", "latest.log")));
        Assert.False(File.Exists(Path.Combine(serverDir, "cache", "tmp.bin")));
        Assert.False(File.Exists(Path.Combine(serverDir, "crash-reports", "crash.txt")));
        Assert.True(File.Exists(archiveResult.ArchiveFullPath));

        if (OperatingSystem.IsWindows())
            Assert.Equal("SuperSecretRconPassword!", restoreResult.RestoredProfile.AdminPassword);
    }

    [Fact]
    public async Task ArchiveServer_CompactSteamCmd_SkipsBinariesKeepsSavesAndSetsUpdateFlag()
    {
        var serverDir = Path.Combine(_paths.DefaultServersDir, "AsaCompact");
        var binDir = Path.Combine(serverDir, "ShooterGame", "Binaries", "Win64");
        var saveDir = Path.Combine(serverDir, "ShooterGame", "Saved", "SavedArks", "TheIsland_WP");
        var cfgDir = Path.Combine(serverDir, "ShooterGame", "Saved", "Config", "WindowsServer");
        Directory.CreateDirectory(binDir);
        Directory.CreateDirectory(saveDir);
        Directory.CreateDirectory(cfgDir);

        File.WriteAllBytes(Path.Combine(binDir, "ArkAscendedServer.exe"), new byte[64 * 1024]);
        File.WriteAllText(Path.Combine(saveDir, "TheIsland_WP.ark"), "ark-save-data");
        File.WriteAllText(Path.Combine(cfgDir, "GameUserSettings.ini"), "[ServerSettings]\nSessionName=Cluster\n");

        var profile = new ServerProfile
        {
            Id = "asa-compact",
            Name = "ASA Compact",
            GameId = "asa",
            MapName = "TheIsland_WP",
            InstallDirectory = serverDir
        };
        var game = _registry.GetById("asa")!;

        var archiveResult = await _archiveService.ArchiveServerAsync(
            profile,
            game,
            ArchiveMode.Compact,
            ArchiveFormat.TarZst,
            ArchiveCompressionPreset.Balanced,
            note: "Compact test",
            isServerRunning: false,
            allActiveProfiles: [profile],
            deleteSourceDirectory: true);

        var restoreResult = await _archiveService.RestoreArchiveAsync(
            archiveResult.ArchiveFullPath,
            [],
            [],
            id => _registry.GetById(id));

        Assert.True(restoreResult.NeedsSteamCmdUpdate);
        Assert.False(File.Exists(Path.Combine(binDir, "ArkAscendedServer.exe")));
        Assert.True(File.Exists(Path.Combine(saveDir, "TheIsland_WP.ark")));
        Assert.True(File.Exists(Path.Combine(cfgDir, "GameUserSettings.ini")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildSanitizedProfileSnapshot_NeverContainsPlaintextSecrets(bool isPortable)
    {
        var profile = new ServerProfile
        {
            Id = "sec-1",
            Name = "Secret Server",
            GameId = "minecraft",
            AdminPassword = "PLAIN_ADMIN_SECRET",
            ServerPassword = "PLAIN_SERVER_SECRET",
            SatisfactoryApiToken = "PLAIN_API_TOKEN",
            ExtraLaunchArgs = "-Dsecret=PLAIN_LAUNCH_ARG",
            ExtraProperties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["CustomApiKey"] = "PLAIN_CUSTOM_KEY",
                ["HarmlessSetting"] = "keep-me"
            }
        };

        var sanitized = ServerArchiveService.BuildSanitizedProfileSnapshot(profile, isPortable);
        var json = JsonSerializer.Serialize(sanitized);

        Assert.DoesNotContain("PLAIN_ADMIN_SECRET", json);
        Assert.DoesNotContain("PLAIN_SERVER_SECRET", json);
        Assert.DoesNotContain("PLAIN_API_TOKEN", json);
        Assert.DoesNotContain("PLAIN_LAUNCH_ARG", json);
        Assert.DoesNotContain("PLAIN_CUSTOM_KEY", json);
        Assert.Equal("keep-me", sanitized.ExtraProperties["HarmlessSetting"]);

        if (!isPortable && OperatingSystem.IsWindows())
            Assert.StartsWith(SecretProtector.Prefix, sanitized.AdminPassword);
        else
            Assert.Equal(string.Empty, sanitized.AdminPassword);
    }

    [Fact]
    public async Task ArchiveServer_SharedInstallDirectory_DoesNotDeleteFiles_AndRestoreRejectsExistingTarget()
    {
        var sharedDir = Path.Combine(_paths.DefaultServersDir, "SharedArchiveDir");
        Directory.CreateDirectory(sharedDir);
        var keepFile = Path.Combine(sharedDir, "server.properties");
        File.WriteAllText(keepFile, "motd=Shared\n");

        var profile1 = new ServerProfile { Id = "p1", Name = "Server One", GameId = "minecraft", InstallDirectory = sharedDir };
        var profile2 = new ServerProfile { Id = "p2", Name = "Server Two", GameId = "minecraft", InstallDirectory = sharedDir };
        var game = _registry.GetById("minecraft")!;

        var res = await _archiveService.ArchiveServerAsync(
            profile1,
            game,
            ArchiveMode.Full,
            ArchiveFormat.Zip,
            ArchiveCompressionPreset.Balanced,
            note: null,
            isServerRunning: false,
            allActiveProfiles: [profile1, profile2],
            deleteSourceDirectory: true);

        Assert.False(res.SourceDirectoryDeleted);
        Assert.NotEmpty(res.Warnings);
        Assert.True(File.Exists(keepFile));

        // Restoring to the already-used path must fail (never silently overwrite)
        var restoreEx = await Assert.ThrowsAsync<ServerArchiveException>(() =>
            _archiveService.RestoreArchiveAsync(res.ArchiveFullPath, [profile2], [], id => _registry.GetById(id)));
        Assert.Equal(ArchiveErrorCode.InstallPathUsedByActiveProfile, restoreEx.ErrorCode);
    }

    [Fact]
    public async Task ArchiveServer_CancelledToken_RemovesTempFileAndLeavesServerIntact()
    {
        var serverDir = Path.Combine(_paths.DefaultServersDir, "CancelMc");
        Directory.CreateDirectory(serverDir);
        var marker = Path.Combine(serverDir, "level.dat");
        File.WriteAllText(marker, "still-here");

        var profile = new ServerProfile { Id = "cancel-1", Name = "Cancel Mc", GameId = "minecraft", InstallDirectory = serverDir };
        var game = _registry.GetById("minecraft")!;

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _archiveService.ArchiveServerAsync(
                profile,
                game,
                ArchiveMode.Full,
                ArchiveFormat.TarZst,
                ArchiveCompressionPreset.Balanced,
                note: null,
                isServerRunning: false,
                allActiveProfiles: [profile],
                deleteSourceDirectory: true,
                cancellationToken: cts.Token));

        Assert.True(File.Exists(marker));
        Assert.Empty(Directory.GetFiles(_paths.DefaultArchivesDir, "*.tmp"));
    }

    [Fact]
    public async Task RestoreArchive_RejectsZipSlipTraversal_InZipAndTarZst()
    {
        var manifest = new ServerArchiveManifest
        {
            ArchiveId = "evil-1",
            ServerName = "Evil",
            GameId = "minecraft",
            ProfileSnapshot = new ServerProfile
            {
                Id = "evil-p",
                Name = "Evil",
                GameId = "minecraft",
                InstallDirectory = Path.Combine(_paths.DefaultServersDir, "EvilDest")
            }
        };
        var manifestBytes = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(manifest));

        // 1) Malicious ZIP
        var evilZip = Path.Combine(_paths.DefaultArchivesDir, "evil.zip");
        using (var fs = File.Create(evilZip))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            using (var ms = zip.CreateEntry(ServerArchiveService.ManifestEntryName).Open())
                ms.Write(manifestBytes);
            using (var es = zip.CreateEntry("files/../../escape.txt").Open())
                es.Write("pwned"u8);
        }

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _archiveService.RestoreArchiveAsync(evilZip, [], [], id => _registry.GetById(id)));

        // 2) Malicious TAR.ZST
        var evilTarZst = Path.Combine(_paths.DefaultArchivesDir, "evil.tar.zst");
        using (var fs = File.Create(evilTarZst))
        using (var zstd = new CompressionStream(fs, level: 3))
        using (var tar = new TarWriter(zstd, TarEntryFormat.Pax, leaveOpen: false))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, ServerArchiveService.ManifestEntryName)
            {
                DataStream = new MemoryStream(manifestBytes)
            });
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "files/../../escape.txt")
            {
                DataStream = new MemoryStream("pwned"u8.ToArray())
            });
        }

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            _archiveService.RestoreArchiveAsync(evilTarZst, [], [], id => _registry.GetById(id)));

        Assert.False(File.Exists(Path.Combine(_paths.DefaultServersDir, "escape.txt")));
    }

    [Fact]
    public void FormatSavings_FormatsReductionClearly()
    {
        var text = ServerArchiveService.FormatSavings(1000, 250);
        Assert.Contains("-75 %", text);
        Assert.Contains("→", text);
    }

    [Fact]
    public async Task ArchiveServer_ConcurrentDuplicateCall_ThrowsAlreadyArchiving()
    {
        var serverDir = Path.Combine(_paths.DefaultServersDir, "ConcurrentMc");
        Directory.CreateDirectory(serverDir);
        for (var i = 0; i < 40; i++)
        {
            var payload = new byte[128 * 1024];
            new Random(i).NextBytes(payload);
            File.WriteAllBytes(Path.Combine(serverDir, $"chunk_{i}.bin"), payload);
        }

        var profile = new ServerProfile { Id = "concurrent-1", Name = "Concurrent MC", GameId = "minecraft", InstallDirectory = serverDir };
        var game = _registry.GetById("minecraft")!;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new Progress<ArchiveProgress>(_ => started.TrySetResult());

        var firstTask = _archiveService.ArchiveServerAsync(
            profile,
            game,
            ArchiveMode.Full,
            ArchiveFormat.TarZst,
            ArchiveCompressionPreset.Maximum,
            note: null,
            isServerRunning: false,
            allActiveProfiles: [profile],
            deleteSourceDirectory: false,
            progress: progress);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(_archiveService.IsArchiving(profile.Id));

        var ex = await Assert.ThrowsAsync<ServerArchiveException>(() =>
            _archiveService.ArchiveServerAsync(
                profile,
                game,
                ArchiveMode.Full,
                ArchiveFormat.TarZst,
                ArchiveCompressionPreset.Balanced,
                note: null,
                isServerRunning: false,
                allActiveProfiles: [profile],
                deleteSourceDirectory: false));

        Assert.Equal(ArchiveErrorCode.AlreadyArchiving, ex.ErrorCode);
        Assert.Contains(profile.Name, ex.FormatArgs);

        await firstTask;
        Assert.False(_archiveService.IsArchiving(profile.Id));
    }

    [Fact]
    public async Task ArchiveAndRestore_StructuredErrors_UseEnglishFallbackAndExpectedCodes()
    {
        var profile = new ServerProfile
        {
            Id = "err-1",
            Name = "Error Server",
            GameId = "minecraft",
            InstallDirectory = Path.Combine(_paths.DefaultServersDir, "DoesNotExist")
        };
        var game = _registry.GetById("minecraft")!;

        var offlineEx = await Assert.ThrowsAsync<ServerArchiveException>(() =>
            _archiveService.ArchiveServerAsync(
                profile,
                game,
                ArchiveMode.Full,
                ArchiveFormat.TarZst,
                ArchiveCompressionPreset.Balanced,
                note: null,
                isServerRunning: true,
                allActiveProfiles: [profile]));
        Assert.Equal(ArchiveErrorCode.ServerMustBeOffline, offlineEx.ErrorCode);
        Assert.DoesNotContain("Offline sein", offlineEx.Message);

        var dirEx = await Assert.ThrowsAsync<ServerArchiveException>(() =>
            _archiveService.ArchiveServerAsync(
                profile,
                game,
                ArchiveMode.Full,
                ArchiveFormat.TarZst,
                ArchiveCompressionPreset.Balanced,
                note: null,
                isServerRunning: false,
                allActiveProfiles: [profile]));
        Assert.Equal(ArchiveErrorCode.InstallDirectoryNotFound, dirEx.ErrorCode);

        var formatEx = Assert.Throws<ServerArchiveException>(() => ServerArchiveService.DetectFormat("server.rar"));
        Assert.Equal(ArchiveErrorCode.UnsupportedFormat, formatEx.ErrorCode);

        var missingEx = await Assert.ThrowsAsync<ServerArchiveException>(() =>
            _archiveService.RestoreArchiveAsync(
                Path.Combine(_paths.DefaultArchivesDir, "missing.tar.zst"),
                [],
                [],
                id => _registry.GetById(id)));
        Assert.Equal(ArchiveErrorCode.ArchiveFileNotFound, missingEx.ErrorCode);
    }
}

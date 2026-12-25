using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OttenHost.Core;
using OttenHost.Core.Models;
using OttenHost.Services.Archive;
using OttenHost.Services.Storage;
using OttenHost.ViewModels;
using OttenHost.Views;

namespace OttenHost.Services;

/// <summary>
/// Captures crisp v0.6.0 screenshots of the real running OttenHost WPF app
/// using an isolated temporary demo data directory so user data is never touched.
/// Triggered only via <c>--demo-screenshots=&lt;outputDir&gt;</c>.
/// </summary>
public static class DemoScreenshotRunner
{
    public static string? TryGetOutputDirectory(string[]? args)
    {
        var arg = args?.FirstOrDefault(a => a.StartsWith("--demo-screenshots=", StringComparison.OrdinalIgnoreCase));
        if (arg is null)
            return null;

        var raw = arg["--demo-screenshots=".Length..].Trim().Trim('"');
        return string.IsNullOrWhiteSpace(raw) ? null : Path.GetFullPath(raw);
    }

    public static async Task RunAsync(Application app, string outputDirectory)
    {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        Directory.CreateDirectory(outputDirectory);

        var tempRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), $"OttenHostDemo_{Guid.NewGuid():N}");
        var paths = new AppPaths(explicitDataRoot: tempRoot, forcePortable: true);
        paths.EnsureDirectoriesExist();

        try
        {
            SeedDemoData(paths);

            var vm = new MainViewModel([$"--data-dir={tempRoot}", "--portable"]);
            var window = new MainWindow(vm, startMinimized: false)
            {
                Width = 1440,
                Height = 900,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 40,
                Top = 40,
                WindowState = WindowState.Normal,
                ShowInTaskbar = false
            };
            app.MainWindow = window;
            window.Show();

            // Wait for MainWindow initialization & lazy view creation
            await WaitIdleAsync(window.Dispatcher, 600);

            // Pre-fetch Steam artwork in background (gracefully falls back to vector icons if offline)
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await Task.WhenAll(
                    vm.ArtworkService.EnsureSteamArtworkAsync(2399830, cts.Token),
                    vm.ArtworkService.EnsureSteamArtworkAsync(1623730, cts.Token),
                    vm.ArtworkService.EnsureSteamArtworkAsync(526870, cts.Token));
            }
            catch
            {
                // Vector fallback stays active when offline
            }

            // Apply realistic live runtime metrics (without starting real game processes)
            vm.BackgroundTasks.CancelAllJobs();
            ApplyDemoRuntimeMetrics(vm, paths);
            await WaitIdleAsync(window.Dispatcher, 350);
            vm.ActiveBackgroundJobs.Clear();
            vm.IsToastVisible = false;
            vm.NavigateDashboard();
            await WaitIdleAsync(window.Dispatcher, 350);

            // 1. Dashboard
            SaveWindowPng(window, Path.Combine(outputDirectory, "dashboard.png"));

            // 2. Server Detail (Minecraft ATM10 - Hero Header, ToggleSwitches, JVM Preset Info)
            var mcCard = vm.Servers.FirstOrDefault(s => string.Equals(s.GameId, "minecraft", StringComparison.OrdinalIgnoreCase))
                         ?? vm.Servers.FirstOrDefault();
            if (mcCard is not null)
            {
                vm.SelectServer(mcCard);
                await WaitIdleAsync(window.Dispatcher, 400);
                var detailView = FindVisualChild<ServerDetailView>(window);
                var outerTabs = detailView is not null ? FindVisualChild<TabControl>(detailView) : null;
                if (outerTabs is not null)
                    outerTabs.SelectedIndex = 0;
                await WaitIdleAsync(window.Dispatcher, 300);
                SaveWindowPng(window, Path.Combine(outputDirectory, "server-detail.png"));

                // 3. Config Editor (GUI & Raw)
                if (outerTabs is not null)
                    outerTabs.SelectedIndex = 1;
                mcCard.ConfigEditor.LoadSelectedFile();
                await WaitIdleAsync(window.Dispatcher, 500);
                SaveWindowPng(window, Path.Combine(outputDirectory, "config-editor.png"));
            }

            // 4. Backups & Archived Servers Tab
            vm.NavigateBackups();
            await WaitIdleAsync(window.Dispatcher, 300);
            SeedDemoArchiveItems(vm, paths);
            var backupsView = FindVisualChild<BackupsView>(window);
            var backupsTabs = backupsView is not null ? FindVisualChild<TabControl>(backupsView) : null;
            if (backupsTabs is not null && backupsTabs.Items.Count > 1)
                backupsTabs.SelectedIndex = 1;
            await WaitIdleAsync(window.Dispatcher, 400);
            SaveWindowPng(window, Path.Combine(outputDirectory, "backups.png"));

            // 5. Clusters
            vm.NavigateClusters();
            vm.Clusters.Refresh();
            await WaitIdleAsync(window.Dispatcher, 400);
            SaveWindowPng(window, Path.Combine(outputDirectory, "clusters.png"));

            // 6. Settings (Theme Dropdown + Custom Color Editor)
            vm.NavigateSettings();
            vm.SelectedThemePreset = AppThemePreset.Custom;
            await WaitIdleAsync(window.Dispatcher, 400);
            SaveWindowPng(window, Path.Combine(outputDirectory, "settings-themes.png"));

            window.Hide();
            app.Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Demo screenshot capture failed: {ex}");
            app.Shutdown(1);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup locks
            }
        }
    }

    private static void SeedDemoData(AppPaths paths)
    {
        var store = new JsonDataStore(paths);

        var settings = new AppSettings
        {
            UiLanguage = "en",
            ThemePreset = AppThemePreset.Midnight,
            CustomTheme = new CustomThemeColors
            {
                AccentHex = "#2563EB",
                CanvasHex = "#0B0F19",
                SurfaceHex = "#161F33",
                SidebarHex = "#101624"
            },
            DefaultServersDirectory = paths.DefaultServersDir,
            DefaultBackupsDirectory = paths.DefaultBackupsDir,
            DefaultArchivesDirectory = paths.DefaultArchivesDir,
            AutoCheckAppUpdates = false,
            AutoCheckSteamCmdUpdates = false,
            WindowWidth = 1440,
            WindowHeight = 900,
            SidebarWidth = 272,
            SidebarCollapsed = false,
            DashboardViewMode = "Cards"
        };
        store.SaveSettings(settings);

        var mcDir = Path.Combine(paths.DefaultServersDir, "Minecraft_ATM10");
        var asaIslandDir = Path.Combine(paths.DefaultServersDir, "ASA_TheIsland");
        var asaScorchedDir = Path.Combine(paths.DefaultServersDir, "ASA_ScorchedEarth");
        var palDir = Path.Combine(paths.DefaultServersDir, "Palworld_Coop");
        var satDir = Path.Combine(paths.DefaultServersDir, "Satisfactory_1_0");
        var clusterDir = Path.Combine(paths.DataRoot, "clusters", "OttenCluster");

        foreach (var dir in new[] { mcDir, asaIslandDir, asaScorchedDir, palDir, satDir, clusterDir })
            Directory.CreateDirectory(dir);

        // Minecraft demo config + pixel-art grass/emerald server-icon.png
        CreateDemoMinecraftIcon(Path.Combine(mcDir, "server-icon.png"));
        File.WriteAllText(Path.Combine(mcDir, "eula.txt"), "eula=true\n");
        File.WriteAllText(Path.Combine(mcDir, "server.properties"), """
            # OttenHost Demo Server Properties
            motd=OttenHost All the Mods 10 (v0.6.0)
            server-port=25565
            query.port=25565
            max-players=20
            difficulty=normal
            gamemode=survival
            pvp=true
            view-distance=12
            simulation-distance=8
            online-mode=true
            white-list=true
            enable-rcon=true
            rcon.port=25575
            rcon.password=DemoRconPass
            level-name=world
            allow-flight=true
            """);

        // ASA demo config
        var asaCfgDir = Path.Combine(asaIslandDir, "ShooterGame", "Saved", "Config", "WindowsServer");
        Directory.CreateDirectory(asaCfgDir);
        File.WriteAllText(Path.Combine(asaCfgDir, "GameUserSettings.ini"), """
            [ServerSettings]
            SessionName=OttenHost Cluster – The Island
            MaxPlayers=32
            ServerAdminPassword=DemoAdmin
            RCONEnabled=True
            RCONPort=27020
            DifficultyOffset=1.0
            XPMultiplier=2.0
            TamingSpeedMultiplier=3.0
            HarvestAmountMultiplier=2.5
            """);

        // Palworld demo config
        var palCfgDir = Path.Combine(palDir, "Pal", "Saved", "Config", "WindowsServer");
        Directory.CreateDirectory(palCfgDir);
        File.WriteAllText(Path.Combine(palCfgDir, "PalWorldSettings.ini"), """
            [/Script/Pal.PalGameWorldSettings]
            OptionSettings=(Difficulty=None,ServerPlayerMaxNum=16,ServerName="OttenHost Palworld Coop",PublicPort=8211,RCONEnabled=True,RCONPort=25575,ExpRate=1.500000,PalCaptureRate=1.200000)
            """);

        var profiles = new List<ServerProfile>
        {
            new()
            {
                Id = "demo-mc-atm10",
                Name = "Minecraft – ATM10",
                GameId = "minecraft",
                InstallDirectory = mcDir,
                MapName = "world",
                GamePort = 25565,
                QueryPort = 25565,
                RconPort = 25575,
                RconEnabled = true,
                MaxPlayers = 20,
                JavaMajorVersion = 21,
                JvmPreset = "AikarsFlags",
                MinRamMb = 4096,
                MaxRamMb = 10240,
                EulaAccepted = true,
                MinecraftVersion = "1.21.1",
                MinecraftLoader = "NeoForge",
                IsPinned = true,
                AllowSteamCmdUpdates = false
            },
            new()
            {
                Id = "demo-asa-island",
                Name = "ASA – The Island",
                GameId = "asa",
                InstallDirectory = asaIslandDir,
                MapName = "TheIsland_WP",
                GamePort = 7777,
                QueryPort = 27015,
                RconPort = 27020,
                RconEnabled = true,
                MaxPlayers = 32,
                ClusterId = "OttenCluster",
                ClusterDirectory = clusterDir,
                Mods = "929420,928793,933099",
                IsPinned = true
            },
            new()
            {
                Id = "demo-asa-scorched",
                Name = "ASA – Scorched Earth",
                GameId = "asa",
                InstallDirectory = asaScorchedDir,
                MapName = "ScorchedEarth_WP",
                GamePort = 7779,
                QueryPort = 27017,
                RconPort = 27022,
                RconEnabled = true,
                MaxPlayers = 32,
                ClusterId = "OttenCluster",
                ClusterDirectory = clusterDir,
                Mods = "929420,928793,933099"
            },
            new()
            {
                Id = "demo-palworld",
                Name = "Palworld – Coop",
                GameId = "palworld",
                InstallDirectory = palDir,
                MapName = "Pal",
                GamePort = 8211,
                QueryPort = 27019,
                RconPort = 25585,
                RestApiPort = 8212,
                RconEnabled = true,
                RestApiEnabled = true,
                MaxPlayers = 16
            },
            new()
            {
                Id = "demo-satisfactory",
                Name = "Satisfactory – Factory 1.0",
                GameId = "satisfactory",
                InstallDirectory = satDir,
                MapName = "Persistent_Level",
                GamePort = 7781,
                QueryPort = 0,
                RconPort = 0,
                RconEnabled = false,
                ReliablePort = 8888,
                MaxPlayers = 8
            }
        };
        store.SaveProfiles(profiles);

        // Cluster definition
        var clusters = new List<ClusterDefinition>
        {
            new()
            {
                Id = "demo-cluster-1",
                Name = "OttenCluster (Cross-ARK)",
                ClusterId = "OttenCluster",
                ClusterDirectory = clusterDir,
                GameId = "asa",
                ServerIds = ["demo-asa-island", "demo-asa-scorched"],
                StartStaggerSeconds = 45
            }
        };
        store.SaveClusters(clusters);

        // Seed archived server entries for the Archived Servers tab
        var archiveFileName = "ASA_Valguero_2026-12-20_21-15.tar.zst";
        var archivePath = Path.Combine(paths.DefaultArchivesDir, archiveFileName);
        File.WriteAllBytes(archivePath, new byte[4096]);
        var mcArchiveFileName = "MC_ATM9_2026-11-28_18-40.zip";
        File.WriteAllBytes(Path.Combine(paths.DefaultArchivesDir, mcArchiveFileName), new byte[4096]);

        var archiveIndex = new List<ServerArchiveManifest>
        {
            new()
            {
                ArchiveId = "demo-arch-1",
                ServerName = "ASA – Valguero",
                GameId = "asa",
                GameDisplayName = "ARK: Survival Ascended",
                ArchivedAtUtc = DateTimeOffset.UtcNow.AddDays(-5),
                Mode = ArchiveMode.Compact,
                Format = ArchiveFormat.TarZst,
                CompressionPreset = ArchiveCompressionPreset.Balanced,
                Note = "Before Genesis transfer",
                OriginalSizeBytes = 1_932_735_283L,
                ArchiveSizeBytes = 432_013_312L,
                ArchiveFileName = archiveFileName,
                IncludedFileCount = 148
            },
            new()
            {
                ArchiveId = "demo-arch-2",
                ServerName = "Minecraft – ATM9",
                GameId = "minecraft",
                GameDisplayName = "Minecraft (CurseForge / Java)",
                ArchivedAtUtc = DateTimeOffset.UtcNow.AddDays(-27),
                Mode = ArchiveMode.Full,
                Format = ArchiveFormat.Zip,
                CompressionPreset = ArchiveCompressionPreset.Maximum,
                Note = "Migrated to ATM10",
                OriginalSizeBytes = 6_871_947_673L,
                ArchiveSizeBytes = 2_469_606_195L,
                ArchiveFileName = mcArchiveFileName,
                IncludedFileCount = 2419
            }
        };
        File.WriteAllText(
            Path.Combine(paths.DefaultArchivesDir, ServerArchiveService.IndexFileName),
            JsonSerializer.Serialize(archiveIndex, new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));
    }

    private static void ApplyDemoRuntimeMetrics(MainViewModel vm, AppPaths paths)
    {
        foreach (var card in vm.Servers)
        {
            switch (card.Id)
            {
                case "demo-mc-atm10":
                    card.Status = ServerStatus.Online;
                    card.PlayerCount = 6;
                    card.CpuPercent = 14.2;
                    card.MemoryMb = 4820;
                    card.LastBackupDisplay = "Today, 20:00";
                    card.NextBackupDisplay = "In 1h 25m";
                    break;
                case "demo-asa-island":
                    card.Status = ServerStatus.Online;
                    card.PlayerCount = 4;
                    card.CpuPercent = 22.8;
                    card.MemoryMb = 7450;
                    card.LastBackupDisplay = "Today, 19:30";
                    card.NextBackupDisplay = "In 55m";
                    break;
                case "demo-palworld":
                    card.Status = ServerStatus.Online;
                    card.PlayerCount = 3;
                    card.CpuPercent = 11.5;
                    card.MemoryMb = 3620;
                    card.LastBackupDisplay = "Today, 18:00";
                    card.NextBackupDisplay = "In 1h 55m";
                    break;
            }
        }

        vm.IsSteamCmdInstalled = true;
        vm.TotalServersCount = vm.Servers.Count;
        vm.OnlineServersCount = vm.Servers.Count(s => s.Status == ServerStatus.Online);
        vm.TotalPlayersCount = vm.Servers.Sum(s => s.PlayerCount ?? 0);
        vm.PortConflictsCount = 0;

        // Refresh sidebar Online/Offline filter counts
        vm.SetSidebarFilterOnline();
        vm.SetSidebarFilterAll();
        vm.Clusters.Refresh();
        vm.RefreshAllBackups();
        SeedDemoArchiveItems(vm, paths);
    }

    private static void SeedDemoArchiveItems(MainViewModel vm, AppPaths paths)
    {
        vm.Archives.Archives.Clear();
        vm.Archives.Archives.Add(new ArchivedServerItemViewModel(
            new ServerArchiveManifest
            {
                ArchiveId = "demo-arch-1",
                ServerName = "ASA – Valguero",
                GameId = "asa",
                GameDisplayName = "ARK: Survival Ascended",
                ArchivedAtUtc = DateTimeOffset.UtcNow.AddDays(-5),
                Mode = ArchiveMode.Compact,
                Format = ArchiveFormat.TarZst,
                CompressionPreset = ArchiveCompressionPreset.Balanced,
                Note = "Before Genesis transfer",
                OriginalSizeBytes = 1_932_735_283L,
                ArchiveSizeBytes = 432_013_312L,
                ArchiveFileName = "ASA_Valguero_2026-12-20_21-15.tar.zst",
                IncludedFileCount = 148
            },
            Path.Combine(paths.DefaultArchivesDir, "ASA_Valguero_2026-12-20_21-15.tar.zst"),
            steamClientAppId: 2399830));

        vm.Archives.Archives.Add(new ArchivedServerItemViewModel(
            new ServerArchiveManifest
            {
                ArchiveId = "demo-arch-2",
                ServerName = "Minecraft – ATM9",
                GameId = "minecraft",
                GameDisplayName = "Minecraft (CurseForge / Java)",
                ArchivedAtUtc = DateTimeOffset.UtcNow.AddDays(-27),
                Mode = ArchiveMode.Full,
                Format = ArchiveFormat.Zip,
                CompressionPreset = ArchiveCompressionPreset.Maximum,
                Note = "Migrated to ATM10",
                OriginalSizeBytes = 6_871_947_673L,
                ArchiveSizeBytes = 2_469_606_195L,
                ArchiveFileName = "MC_ATM9_2026-11-28_18-40.zip",
                IncludedFileCount = 2419
            },
            Path.Combine(paths.DefaultArchivesDir, "MC_ATM9_2026-11-28_18-40.zip"),
            steamClientAppId: 0));
    }

    private static void CreateDemoMinecraftIcon(string targetPath)
    {
        const int size = 64;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(11, 28, 22)), null, new Rect(0, 0, size, size), 10, 10);
            var top = StreamGeometryFromPoints(new(32, 10), new(54, 22), new(32, 34), new(10, 22));
            var left = StreamGeometryFromPoints(new(10, 22), new(32, 34), new(32, 54), new(10, 42));
            var right = StreamGeometryFromPoints(new(54, 22), new(32, 34), new(32, 54), new(54, 42));
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(52, 211, 153)), null, top);
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(120, 53, 15)), null, left);
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(146, 64, 14)), null, right);
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(16, 185, 129)), null,
                StreamGeometryFromPoints(new(10, 22), new(32, 34), new(32, 41), new(10, 29)));
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(5, 150, 105)), null,
                StreamGeometryFromPoints(new(54, 22), new(32, 34), new(32, 41), new(54, 29)));
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(targetPath);
        encoder.Save(fs);
    }

    private static StreamGeometry StreamGeometryFromPoints(params Point[] pts)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(pts[0], isFilled: true, isClosed: true);
            for (var i = 1; i < pts.Length; i++)
                ctx.LineTo(pts[i], isStroked: false, isSmoothJoin: false);
        }
        g.Freeze();
        return g;
    }

    private static async Task WaitIdleAsync(Dispatcher dispatcher, int delayMs)
    {
        await Task.Delay(delayMs);
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void SaveWindowPng(Window window, string filePath)
    {
        var content = window.Content as FrameworkElement ?? window;
        var width = Math.Max(1, (int)Math.Round(content.ActualWidth > 0 ? content.ActualWidth : window.Width));
        var height = Math.Max(1, (int)Math.Round(content.ActualHeight > 0 ? content.ActualHeight : window.Height));

        content.Measure(new Size(width, height));
        content.Arrange(new Rect(0, 0, width, height));
        content.UpdateLayout();

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(content);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(filePath);
        encoder.Save(fs);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
                return typed;

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
                return nested;
        }

        return null;
    }
}

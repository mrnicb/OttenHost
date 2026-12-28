using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OttenHost.Controls;
using OttenHost.Core.Games;
using OttenHost.Core.Models;
using OttenHost.Localization;
using OttenHost.Services.Backup;
using OttenHost.Services.Java;
using OttenHost.Services.SteamCmd;

namespace OttenHost.Views;

public partial class MinecraftLoaderInstallDialog : Window
{
    private readonly ServerProfile _profile;
    private readonly IGameDefinition _game;
    private readonly MinecraftLoaderInstallerService _installerService;
    private readonly BackupService? _backupService;
    private readonly Func<bool>? _isServerRunning;
    private readonly Action<MinecraftLoaderInstallResult>? _onInstalled;
    private readonly ObservableCollection<string> _logs = [];

    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _buildLoadCts;
    private CancellationTokenSource? _installCts;
    private bool _isInitializing = true;
    private bool _isInstalling;
    private bool _hasExistingFiles;

    public MinecraftLoaderInstallResult? InstallResult { get; private set; }
    public bool InstalledSuccessfully { get; private set; }

    public MinecraftLoaderInstallDialog(
        ServerProfile profile,
        IGameDefinition game,
        MinecraftLoaderInstallerService installerService,
        BackupService? backupService = null,
        Func<bool>? isServerRunning = null,
        Action<MinecraftLoaderInstallResult>? onInstalled = null)
    {
        InitializeComponent();
        DarkTitleBarHelper.Enable(this);

        _profile = profile;
        _game = game;
        _installerService = installerService;
        _backupService = backupService;
        _isServerRunning = isServerRunning;
        _onInstalled = onInstalled;

        LogListBox.ItemsSource = _logs;
        SubtitleText.Text = $"{Loc.Get("Mc_LoaderDialog_Subtitle")}\n{profile.Name} · {profile.InstallDirectory}";

        _hasExistingFiles = DetectExistingServerFiles(profile.InstallDirectory);
        if (_hasExistingFiles && _backupService is not null)
        {
            PreBackupCheck.Visibility = Visibility.Visible;
            PreBackupCheck.IsChecked = true;
        }

        LoaderCombo.ItemsSource = Enum.GetValues<MinecraftLoaderType>();
        LoaderCombo.SelectedItem = ParseInitialLoader(profile.MinecraftLoader);

        _isInitializing = false;
        Closing += Dialog_Closing;

        _ = LoadMinecraftVersionsAsync();
    }

    private static bool DetectExistingServerFiles(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return false;

        try
        {
            return Directory.EnumerateFileSystemEntries(dir).Any();
        }
        catch
        {
            return false;
        }
    }

    private static MinecraftLoaderType ParseInitialLoader(string? loaderName)
    {
        if (!string.IsNullOrWhiteSpace(loaderName) &&
            Enum.TryParse<MinecraftLoaderType>(loaderName.Trim(), ignoreCase: true, out var parsed))
        {
            return parsed;
        }

        return MinecraftLoaderType.Paper;
    }

    private MinecraftLoaderType SelectedLoader
        => LoaderCombo.SelectedItem is MinecraftLoaderType lt ? lt : MinecraftLoaderType.Paper;

    private string SelectedMcVersion
        => McVersionCombo.SelectedItem as string ?? string.Empty;

    private string SelectedBuildVersion
        => BuildCombo.SelectedItem as string ?? string.Empty;

    private async Task LoadMinecraftVersionsAsync()
    {
        if (_isInstalling)
            return;

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        var loader = SelectedLoader;
        var includeSnapshots = SnapshotsCheck.IsChecked == true;

        HideBanner();
        InstallBtn.IsEnabled = false;
        McVersionCombo.ItemsSource = null;
        BuildCombo.ItemsSource = null;
        JavaHintText.Visibility = Visibility.Collapsed;
        StatusText.Text = Loc.Get("Mc_LoaderLoadingVersions");
        InstallProgressBar.IsIndeterminate = true;
        PercentText.Text = "…";

        try
        {
            var versions = await _installerService.GetMinecraftVersionsAsync(loader, includeSnapshots, ct);
            if (ct.IsCancellationRequested)
                return;

            McVersionCombo.ItemsSource = versions;
            if (versions.Count > 0)
            {
                var preferred = !string.IsNullOrWhiteSpace(_profile.MinecraftVersion)
                    ? versions.FirstOrDefault(v => string.Equals(v, _profile.MinecraftVersion, StringComparison.OrdinalIgnoreCase))
                    : null;
                McVersionCombo.SelectedItem = preferred ?? versions[0];
            }
            else
            {
                StatusText.Text = string.Empty;
                InstallProgressBar.IsIndeterminate = false;
                PercentText.Text = "0 %";
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by another selection change
        }
        catch (Exception ex)
        {
            InstallProgressBar.IsIndeterminate = false;
            PercentText.Text = "0 %";
            StatusText.Text = string.Empty;
            ShowBanner(Loc.Format("Mc_LoaderOfflineError", ex.Message), isError: true);
        }
    }

    private async Task LoadBuildsAsync()
    {
        if (_isInstalling)
            return;

        var mcVer = SelectedMcVersion;
        if (string.IsNullOrWhiteSpace(mcVer))
        {
            BuildCombo.ItemsSource = null;
            InstallBtn.IsEnabled = false;
            JavaHintText.Visibility = Visibility.Collapsed;
            return;
        }

        _buildLoadCts?.Cancel();
        _buildLoadCts?.Dispose();
        _buildLoadCts = new CancellationTokenSource();
        var ct = _buildLoadCts.Token;

        var loader = SelectedLoader;
        HideBanner();
        InstallBtn.IsEnabled = false;
        BuildCombo.ItemsSource = null;
        BuildCombo.IsEnabled = loader != MinecraftLoaderType.Vanilla;
        StatusText.Text = Loc.Get("Mc_LoaderLoadingVersions");
        InstallProgressBar.IsIndeterminate = true;
        PercentText.Text = "…";

        var recommendedJava = MinecraftLoaderInspector.RecommendJavaMajorVersion(mcVer, loader.ToString());
        JavaHintText.Text = Loc.Format("Mc_LoaderJavaHint", loader, mcVer, recommendedJava);
        JavaHintText.Visibility = Visibility.Visible;

        try
        {
            var builds = await _installerService.GetLoaderVersionsAsync(loader, mcVer, ct);
            if (ct.IsCancellationRequested)
                return;

            BuildCombo.ItemsSource = builds;
            if (builds.Count > 0)
                BuildCombo.SelectedIndex = 0;

            InstallProgressBar.IsIndeterminate = false;
            InstallProgressBar.Value = 0;
            PercentText.Text = "0 %";
            StatusText.Text = string.Empty;
            InstallBtn.IsEnabled = builds.Count > 0 || loader == MinecraftLoaderType.Vanilla;
        }
        catch (OperationCanceledException)
        {
            // Superseded
        }
        catch (Exception ex)
        {
            InstallProgressBar.IsIndeterminate = false;
            PercentText.Text = "0 %";
            StatusText.Text = string.Empty;
            ShowBanner(Loc.Format("Mc_LoaderOfflineError", ex.Message), isError: true);
        }
    }

    private void LoaderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
            _ = LoadMinecraftVersionsAsync();
    }

    private void SnapshotsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isInitializing)
            _ = LoadMinecraftVersionsAsync();
    }

    private void McVersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
            _ = LoadBuildsAsync();
    }

    private void BuildCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInstalling)
            InstallBtn.IsEnabled = !string.IsNullOrWhiteSpace(SelectedMcVersion) &&
                                   (SelectedLoader == MinecraftLoaderType.Vanilla || !string.IsNullOrWhiteSpace(SelectedBuildVersion));
    }

    private void ReloadVersions_Click(object sender, RoutedEventArgs e)
    {
        _ = LoadMinecraftVersionsAsync();
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        CancellationTokenSource? installCts = null;
        var startedInstall = false;

        try
        {
            if (_isInstalling)
                return;

            if (_isServerRunning?.Invoke() == true)
            {
                DarkMessageDialog.Show(
                    this,
                    Loc.Get("Mc_LoaderRunningWarning"),
                    Loc.Get("Mc_LoaderDialog_Header"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var loader = SelectedLoader;
            var mcVersion = SelectedMcVersion;
            var buildVersion = loader == MinecraftLoaderType.Vanilla ? "release" : SelectedBuildVersion;

            if (string.IsNullOrWhiteSpace(mcVersion))
                return;

            _installCts?.Cancel();
            installCts = new CancellationTokenSource();
            _installCts = installCts;
            var ct = installCts.Token;

            SetInstallingState(true);
            startedInstall = true;
            HideBanner();
            _logs.Clear();
            StageBadge.Visibility = Visibility.Visible;

            if (_hasExistingFiles && _backupService is not null && PreBackupCheck.IsChecked == true)
            {
                var backupMsg = Loc.Get("Mc_LoaderBackupStage");
                StageText.Text = Loc.Get("Mc_LoaderStageBackup");
                StatusText.Text = backupMsg;
                InstallProgressBar.IsIndeterminate = true;
                PercentText.Text = "…";
                AppendLog(backupMsg);

                var note = Loc.Format("Mc_PreBackupNote", loader, mcVersion);
                var entry = await _backupService.CreateBackupAsync(
                    _profile,
                    _game,
                    trigger: "PreLoaderInstall",
                    note: note,
                    isServerRunning: false,
                    cancellationToken: ct);
                AppendLog($"{Loc.Get("Mc_LoaderStageBackup")}: {entry.FileName}");
            }

            var progress = new DirectProgress<MinecraftInstallProgress>(p =>
            {
                Dispatcher.InvokeAsync(() =>
                {
                    StageText.Text = p.Stage;
                    StatusText.Text = p.Message;
                    InstallProgressBar.IsIndeterminate = p.IsIndeterminate;
                    if (!p.IsIndeterminate)
                        InstallProgressBar.Value = Math.Clamp(p.Percent, 0, 100);
                    PercentText.Text = p.IsIndeterminate ? "…" : SteamCmdService.FormatPercent(p.Percent);
                });
            });

            var result = await _installerService.InstallLoaderAsync(
                _profile.InstallDirectory,
                loader,
                mcVersion,
                buildVersion,
                progress,
                line => Dispatcher.InvokeAsync(() => AppendLog(line)),
                ct);

            InstallResult = result;

            if (result.Success)
            {
                InstalledSuccessfully = true;
                _profile.MinecraftLoader = result.Loader.ToString();
                _profile.MinecraftVersion = result.MinecraftVersion;
                _onInstalled?.Invoke(result);

                InstallProgressBar.IsIndeterminate = false;
                InstallProgressBar.Value = 100;
                PercentText.Text = "100 %";
                StageText.Text = Loc.Get("Dialog_OK");
                StatusText.Text = result.Message;

                DarkMessageDialog.Show(
                    this,
                    Loc.Format("Mc_LoaderCompleteToast", result.Loader, result.MinecraftVersion, result.RecommendedJavaMajor),
                    Loc.Get("Mc_LoaderDialog_Header"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            else
            {
                ShowBanner(result.Message, isError: true);
                StageText.Text = Loc.Get("Status_Error");
                StatusText.Text = result.Message;
                InstallProgressBar.IsIndeterminate = false;
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog(Loc.Get("Mc_LoaderCancelledLog"));
            StageText.Text = Loc.Get("Common_Cancel");
            StatusText.Text = Loc.Get("Mc_LoaderCancelledLog");
            InstallProgressBar.IsIndeterminate = false;
        }
        catch (Exception ex)
        {
            AppendLog(Loc.Format("Mc_LoaderErrorLog", ex.Message));
            ShowBanner(ex.Message, isError: true);
            StageText.Text = Loc.Get("Status_Error");
            StatusText.Text = ex.Message;
            InstallProgressBar.IsIndeterminate = false;
            DarkMessageDialog.Show(
                this,
                Loc.Format("Mc_LoaderInstallError", ex.Message),
                Loc.Get("Mc_LoaderDialog_Header"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            if (installCts is not null)
            {
                if (ReferenceEquals(_installCts, installCts))
                    _installCts = null;
                installCts.Dispose();
            }

            if (startedInstall)
                SetInstallingState(false);
        }
    }

    private void CancelInstall_Click(object sender, RoutedEventArgs e)
    {
        _installCts?.Cancel();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledSuccessfully)
            DialogResult = true;
        else
            Close();
    }

    private void Dialog_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isInstalling)
        {
            var confirm = DarkMessageDialog.Show(
                Loc.Get("Mc_LoaderCancelConfirm"),
                Loc.Get("Mc_LoaderDialog_Header"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }

            _installCts?.Cancel();
        }

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _buildLoadCts?.Cancel();
        _buildLoadCts?.Dispose();
    }

    private void SetInstallingState(bool installing)
    {
        _isInstalling = installing;
        LoaderCombo.IsEnabled = !installing;
        McVersionCombo.IsEnabled = !installing;
        BuildCombo.IsEnabled = !installing && SelectedLoader != MinecraftLoaderType.Vanilla;
        SnapshotsCheck.IsEnabled = !installing;
        ReloadVersionsBtn.IsEnabled = !installing;
        PreBackupCheck.IsEnabled = !installing;
        InstallBtn.IsEnabled = !installing && !string.IsNullOrWhiteSpace(SelectedMcVersion);
        CancelBtn.Visibility = installing ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AppendLog(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;

        _logs.Add(line);
        while (_logs.Count > 500)
            _logs.RemoveAt(0);
        LogListBox.ScrollIntoView(_logs[^1]);
    }

    private void ShowBanner(string text, bool isError)
    {
        BannerText.Text = text;
        BannerBorder.BorderBrush = isError
            ? (System.Windows.Media.Brush)FindResource("DangerRedBrush")
            : (System.Windows.Media.Brush)FindResource("WarningAmberBrush");
        BannerBorder.Visibility = Visibility.Visible;
    }

    private void HideBanner()
    {
        BannerBorder.Visibility = Visibility.Collapsed;
        BannerText.Text = string.Empty;
    }
}

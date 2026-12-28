using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OttenHost.Core;
using OttenHost.Localization;
using OttenHost.Services;
using OttenHost.ViewModels;
using OttenHost.Views;

namespace OttenHost;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly TrayIconService _trayIcon;
    private bool _allowClose;
    private bool _isClosingFlowActive;
    private bool _isClosingFinal;
    private bool _resourcesDisposed;
    private bool _initialized;
    private bool _shownTrayBalloonThisSession;

    public MainWindow(MainViewModel viewModel, bool startMinimized = false)
    {
        InitializeComponent();
        OttenHost.Controls.DarkTitleBarHelper.Enable(this);
        _viewModel = viewModel;
        DataContext = viewModel;

        _trayIcon = new TrayIconService(
            onOpenRequested: () => _ = Dispatcher.InvokeAsync(RestoreFromTrayOrBackground),
            onStartAllRequested: () => _ = Dispatcher.InvokeAsync(() => _viewModel.StartAllServersCommand.ExecuteAsync(null)),
            onStopAllRequested: () => _ = Dispatcher.InvokeAsync(() => _viewModel.StopAllServersCommand.ExecuteAsync(null)),
            onExitRequested: () => _ = Dispatcher.InvokeAsync(RequestExitFromTray));
        _trayIcon.UpdateStatus(_viewModel.OnlineServersCount, _viewModel.TotalServersCount);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.OpenNewServerRequested += OpenNewServerWizard;
        viewModel.OpenServerImportRequested += OpenServerImportWizard;
        Loaded += async (_, _) => await EnsureInitializedAsync();
        PreviewKeyDown += MainWindow_PreviewKeyDown;

        RestoreWindowPlacement(startMinimized);
        SyncSidebarColumnWidth();

        if (startMinimized)
        {
            WindowState = WindowState.Minimized;
            ShowInTaskbar = false;
        }
        else if (_viewModel.Settings.WindowMaximized)
        {
            SourceInitialized += (_, _) => WindowState = WindowState.Maximized;
        }
    }

    private void RestoreWindowPlacement(bool startMinimized)
    {
        var s = _viewModel.Settings;
        if (!s.WindowLeft.HasValue || !s.WindowTop.HasValue || !s.WindowWidth.HasValue || !s.WindowHeight.HasValue)
            return;

        var screens = new List<RectBounds>
        {
            new(SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth,
                SystemParameters.VirtualScreenHeight)
        };
        var primary = new RectBounds(
            SystemParameters.WorkArea.Left,
            SystemParameters.WorkArea.Top,
            SystemParameters.WorkArea.Width,
            SystemParameters.WorkArea.Height);

        var clamped = WindowPlacementHelper.ClampToVirtualWorkArea(
            new RectBounds(s.WindowLeft.Value, s.WindowTop.Value, s.WindowWidth.Value, s.WindowHeight.Value),
            screens,
            primary,
            MinWidth,
            MinHeight);

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = clamped.Left;
        Top = clamped.Top;
        Width = clamped.Width;
        Height = clamped.Height;

        if (startMinimized)
            ShowInTaskbar = false;
    }

    private void SaveWindowPlacement()
    {
        try
        {
            var bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;

            if (bounds.Width >= 400 && bounds.Height >= 300 && double.IsFinite(bounds.Left) && double.IsFinite(bounds.Top))
            {
                _viewModel.Settings.WindowLeft = bounds.Left;
                _viewModel.Settings.WindowTop = bounds.Top;
                _viewModel.Settings.WindowWidth = bounds.Width;
                _viewModel.Settings.WindowHeight = bounds.Height;
                _viewModel.Settings.WindowMaximized = WindowState == WindowState.Maximized;
                _viewModel.DataStore.SaveSettings(_viewModel.Settings);
            }
        }
        catch
        {
            // Best-effort window placement persistence
        }
    }

    private void SyncSidebarColumnWidth()
    {
        SidebarColumn.Width = new GridLength(_viewModel.IsSidebarCollapsed ? 64 : _viewModel.SidebarWidth);
    }

    private void SidebarSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_viewModel.IsSidebarCollapsed)
            _viewModel.UpdateSidebarWidth(SidebarColumn.Width.Value);
    }

    public void InitializeInBackgroundAsync()
    {
        _ = EnsureInitializedAsync();
    }

    private async Task EnsureInitializedAsync()
    {
        if (_initialized)
            return;

        _initialized = true;
        await _viewModel.InitializeAsync();
        _trayIcon.UpdateStatus(_viewModel.OnlineServersCount, _viewModel.TotalServersCount);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.OnlineServersCount) or nameof(MainViewModel.TotalServersCount))
            _trayIcon.UpdateStatus(_viewModel.OnlineServersCount, _viewModel.TotalServersCount);
        else if (e.PropertyName is nameof(MainViewModel.IsSidebarCollapsed) or nameof(MainViewModel.SidebarWidth))
            SyncSidebarColumnWidth();
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isClosingFinal || _isClosingFlowActive)
            return;

        var modifiers = Keyboard.Modifiers;
        if (e.Key == Key.S && modifiers == ModifierKeys.Control)
        {
            if (HandleShortcutSave())
                e.Handled = true;
        }
        else if (e.Key == Key.F && modifiers == ModifierKeys.Control)
        {
            if (FocusActiveSearchBox())
                e.Handled = true;
        }
        else if (e.Key == Key.K && modifiers == ModifierKeys.Control)
        {
            FocusSidebarSearchBox();
            e.Handled = true;
        }
        else if (e.Key == Key.N && modifiers == ModifierKeys.Control)
        {
            _viewModel.OpenNewServerWizardCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.OemComma && modifiers == ModifierKeys.Control)
        {
            _viewModel.ShowSettingsCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && modifiers == ModifierKeys.None)
        {
            _viewModel.RefreshAllViewsCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && modifiers == ModifierKeys.None)
        {
            if (HandleShortcutEscape())
                e.Handled = true;
        }
    }

    private void FocusSidebarSearchBox()
    {
        if (_viewModel.IsSidebarCollapsed)
        {
            _viewModel.ToggleSidebarCommand.Execute(null);
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                SidebarSearchBox.BringIntoView();
                SidebarSearchBox.Focus();
                SidebarSearchBox.SelectAll();
            }));
            return;
        }

        SidebarSearchBox.BringIntoView();
        SidebarSearchBox.Focus();
        SidebarSearchBox.SelectAll();
    }

    private bool HandleShortcutSave()
    {
        if (_viewModel.IsSettingsActive)
        {
            _viewModel.SaveGlobalSettingsCommand.Execute(null);
            return true;
        }

        if (_viewModel.IsClustersActive)
        {
            _viewModel.Clusters.SaveClusterCommand.Execute(null);
            return true;
        }

        if (_viewModel.IsServerDetailActive && _viewModel.SelectedServer is { } server)
        {
            var tab = FindVisibleVisualChild<TabControl>(this);
            var header = (tab?.SelectedItem as TabItem)?.Header?.ToString() ?? string.Empty;
            if (header.Contains("Konfiguration", StringComparison.OrdinalIgnoreCase) ||
                header.Contains("Configuration", StringComparison.OrdinalIgnoreCase))
            {
                server.ConfigEditor.SaveConfigCommand.Execute(null);
                return true;
            }
            if (header.Contains("Mods", StringComparison.OrdinalIgnoreCase) && server.SupportsMods)
            {
                _ = server.SaveAsaModsCommand.ExecuteAsync(null);
                return true;
            }
            _ = server.SaveProfileSettingsCommand.ExecuteAsync(null);
            return true;
        }

        return false;
    }

    private bool FocusActiveSearchBox()
    {
        var targetNames = new HashSet<string>(StringComparer.Ordinal);
        if (_viewModel.IsDashboardActive)
            targetNames.Add("DashboardSearchBox");
        else if (_viewModel.IsBlueprintsActive)
            targetNames.Add("BlueprintSearchBox");
        else if (_viewModel.IsServerDetailActive)
        {
            targetNames.Add("ConfigSearchBox");
            targetNames.Add("AsaModSearchBox");
            targetNames.Add("MinecraftModSearchBox");
        }

        foreach (var box in FindVisibleVisualChildren<TextBox>(this))
        {
            if (targetNames.Contains(box.Name))
            {
                box.Focus();
                box.SelectAll();
                return true;
            }
        }

        return false;
    }

    private bool HandleShortcutEscape()
    {
        if (Keyboard.FocusedElement is TextBox focusedBox && !string.IsNullOrEmpty(focusedBox.Text) &&
            focusedBox.Name is "SidebarSearchBox" or "DashboardSearchBox" or "ConfigSearchBox" or "AsaModSearchBox" or "MinecraftModSearchBox" or "BlueprintSearchBox")
        {
            focusedBox.Text = string.Empty;
            return true;
        }

        if (_viewModel.IsServerDetailActive && _viewModel.SelectedServer is { ConfigEditor.IsDiffPanelVisible: true } srv)
        {
            srv.ConfigEditor.IsDiffPanelVisible = false;
            return true;
        }

        if (_viewModel.IsToastVisible)
        {
            _viewModel.DismissToastCommand.Execute(null);
            return true;
        }

        return false;
    }

    private static T? FindVisibleVisualChild<T>(DependencyObject parent) where T : FrameworkElement
        => FindVisibleVisualChildren<T>(parent).FirstOrDefault();

    private static IEnumerable<T> FindVisibleVisualChildren<T>(DependencyObject parent) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement fe && !fe.IsVisible)
                continue;

            if (child is T typed)
                yield return typed;

            foreach (var sub in FindVisibleVisualChildren<T>(child))
                yield return sub;
        }
    }

    public void RestoreFromTrayOrBackground()
    {
        if (_isClosingFinal || _allowClose || _resourcesDisposed)
            return;

        ShowInTaskbar = true;
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void RequestExitFromTray()
    {
        if (_isClosingFinal || _isClosingFlowActive || _resourcesDisposed)
            return;

        if (!IsLoaded)
        {
            _isClosingFlowActive = true;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => _ = RunCloseConfirmationFlowAsync(isUnloadedExit: true)));
            return;
        }

        Close();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (_isClosingFinal || _allowClose || _isClosingFlowActive || _resourcesDisposed)
            return;

        if (WindowState == WindowState.Minimized && _viewModel.Settings.MinimizeToTray)
        {
            Hide();
            ShowInTaskbar = false;
            if (!_shownTrayBalloonThisSession)
            {
                _shownTrayBalloonThisSession = true;
                _trayIcon.ShowBalloon("OttenHost", "Läuft im System-Tray weiter. Klicke doppelt auf das Symbol zum Öffnen.");
            }
        }
    }

    private void OpenNewServerWizard()
    {
        if (_isClosingFinal || _isClosingFlowActive)
            return;

        var wizard = new NewServerWizardWindow(new NewServerWizardViewModel(_viewModel))
        {
            Owner = this
        };
        wizard.ShowDialog();

        if (Equals(wizard.Tag, "SWITCH_ASAM"))
            OpenServerImportWizard();
    }

    private void OpenServerImportWizard()
    {
        if (_isClosingFinal || _isClosingFlowActive)
            return;

        var wizard = new ServerImportWizardWindow(new ServerImportWizardViewModel(_viewModel))
        {
            Owner = this
        };
        wizard.ShowDialog();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_allowClose)
        {
            _isClosingFinal = true;
            DisposeWindowResources();
            base.OnClosing(e);
            return;
        }

        if (_isClosingFlowActive)
        {
            e.Cancel = true;
            return;
        }

        if (!_viewModel.ProcessManager.HasAnyRunningServer() && !_viewModel.BackgroundTasks.HasActiveJobs)
        {
            _isClosingFinal = true;
            DisposeWindowResources();
            base.OnClosing(e);
            return;
        }

        // Defer confirmation dialogs, async server stops, and the final Close() outside OnClosing
        e.Cancel = true;
        _isClosingFlowActive = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => _ = RunCloseConfirmationFlowAsync(isUnloadedExit: false)));
    }

    private async Task RunCloseConfirmationFlowAsync(bool isUnloadedExit)
    {
        try
        {
            var hasRunningServers = _viewModel.ProcessManager.HasAnyRunningServer();
            var hasActiveJobs = _viewModel.BackgroundTasks.HasActiveJobs;

            if (hasRunningServers)
            {
                var jobNote = hasActiveJobs
                    ? $"\n\n{Loc.Get("Close_ActiveJobsNote")}"
                    : string.Empty;

                var res = DarkMessageDialog.Show(
                    isUnloadedExit ? null : this,
                    $"{Loc.Format("Close_RunningServersMsg", jobNote)}",
                    Loc.Get("Close_AppTitle"),
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (res == MessageBoxResult.Cancel)
                {
                    _isClosingFlowActive = false;
                    return;
                }

                if (res == MessageBoxResult.Yes)
                {
                    await _viewModel.ProcessManager.StopAllRunningAsync();
                }
            }
            else if (hasActiveJobs)
            {
                var activeCount = Math.Max(1, _viewModel.ActiveBackgroundJobs.Count);
                var archiveNote = _viewModel.Archives.HasActiveArchiveJobs
                    ? $"\n\n{Loc.Get("Close_ActiveArchiveCleanupNote")}"
                    : string.Empty;

                var confirmJobs = DarkMessageDialog.Show(
                    isUnloadedExit ? null : this,
                    Loc.Format("Close_ActiveJobsConfirmMsg", activeCount, archiveNote),
                    Loc.Get("Close_ActiveJobsTitle"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (confirmJobs != MessageBoxResult.Yes)
                {
                    _isClosingFlowActive = false;
                    return;
                }
            }

            if (_viewModel.BackgroundTasks.HasActiveJobs)
            {
                _viewModel.BackgroundTasks.CancelAllJobs();
                // Allow brief graceful cancellation so temporary archive files (.tmp) are removed cleanly.
                for (var i = 0; i < 15 && _viewModel.BackgroundTasks.HasActiveJobs; i++)
                {
                    await Task.Delay(100);
                }
            }
            else
            {
                _viewModel.BackgroundTasks.CancelAllJobs();
            }

            _allowClose = true;
            _isClosingFinal = true;

            if (isUnloadedExit)
            {
                DisposeWindowResources();
                Application.Current?.Shutdown();
            }
            else
            {
                Close();
            }
        }
        catch
        {
            _isClosingFlowActive = false;
            throw;
        }
    }

    private void DisposeWindowResources()
    {
        if (_resourcesDisposed)
            return;

        _resourcesDisposed = true;
        SaveWindowPlacement();
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _trayIcon.Dispose();
        _viewModel.Dispose();
    }
}

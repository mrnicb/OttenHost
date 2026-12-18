using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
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

        if (startMinimized)
        {
            WindowState = WindowState.Minimized;
            ShowInTaskbar = false;
        }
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
                    ? "\n\nHinweis: Laufende Hintergrund-Jobs (Kopie/Update/Backup) werden beim Schließen abgebrochen."
                    : string.Empty;

                var res = DarkMessageDialog.Show(
                    isUnloadedExit ? null : this,
                    $"Es laufen aktuell noch Dedicated Server.{jobNote}\n\nJa = Alle Server sauber speichern & stoppen, dann schließen\nNein = App schließen (Server laufen weiter)\nAbbrechen = Geöffnet lassen",
                    "OttenHost beenden",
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
                var activeCount = _viewModel.ActiveBackgroundJobs.Count;
                var confirmJobs = DarkMessageDialog.Show(
                    isUnloadedExit ? null : this,
                    $"Es laufen aktuell noch {activeCount} Hintergrund-Vorgang/-Vorgänge (z. B. Kopie, Update oder Backup).\n\nMöchtest du diese abbrechen und OttenHost schließen?",
                    "Aktive Hintergrund-Jobs",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (confirmJobs != MessageBoxResult.Yes)
                {
                    _isClosingFlowActive = false;
                    return;
                }
            }

            _viewModel.BackgroundTasks.CancelAllJobs();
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
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _trayIcon.Dispose();
        _viewModel.Dispose();
    }
}

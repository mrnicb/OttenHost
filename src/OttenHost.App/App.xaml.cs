using System.IO;
using System.Windows;
using System.Windows.Threading;
using OttenHost.Core;
using OttenHost.Services;
using OttenHost.Services.Diagnostics;
using OttenHost.Services.Updates;
using OttenHost.ViewModels;
using OttenHost.Views;

namespace OttenHost;

public partial class App : Application
{
    private SingleInstanceService? _singleInstance;
    private AppLogService? _appLog;

    protected override void OnStartup(StartupEventArgs e)
    {
        var demoOutDir = DemoScreenshotRunner.TryGetOutputDirectory(e.Args);
        if (demoOutDir is not null)
        {
            base.OnStartup(e);
            _ = DemoScreenshotRunner.RunAsync(this, demoOutDir);
            return;
        }

        var paths = new AppPaths(args: e.Args);
        paths.EnsureDirectoriesExist();
        _appLog = new AppLogService(paths);
        AppUpdateService.CleanupOldExecutable(Environment.ProcessPath, Path.Combine(paths.DataRoot, "updates"));

        RegisterGlobalExceptionHandlers();

        _singleInstance = new SingleInstanceService();
        if (!_singleInstance.IsPrimaryInstance)
        {
            _singleInstance.SignalPrimaryInstance();
            _appLog.Info("Startup", "Zweite Instanz gestartet – bestehendes Fenster wird aktiviert.");
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown(0);
            return;
        }

        base.OnStartup(e);

        var startMinimized = e.Args.Any(a =>
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
        var mainVm = new MainViewModel(e.Args, _appLog);
        var window = new MainWindow(mainVm, startMinimized);
        MainWindow = window;

        _singleInstance.StartListening(() => Dispatcher.Invoke(window.RestoreFromTrayOrBackground));
        _appLog.Info("Startup", $"OttenHost gestartet (Minimized={startMinimized}, Portable={paths.IsPortable}).");

        if (startMinimized)
        {
            window.InitializeInBackgroundAsync();
        }
        else
        {
            window.Show();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _appLog?.Info("Shutdown", "OttenHost wird beendet.");
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            _appLog?.Error("UnhandledDispatcherException", "Unbehandelter UI-Fehler.", args.Exception);
            var message = $"Ein unerwarteter Fehler ist aufgetreten und wurde protokolliert:\n{args.Exception.Message}";
            try
            {
                DarkMessageDialog.Show(message, "OttenHost – Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch
            {
                MessageBox.Show(
                    message,
                    "OttenHost – Fehler",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            _appLog?.Error("UnhandledDomainException", "Unbehandelter AppDomain-Fehler.", args.ExceptionObject as Exception);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _appLog?.Error("UnobservedTaskException", "Unbeobachteter Hintergrund-Task-Fehler.", args.Exception);
            args.SetObserved();
        };
    }
}

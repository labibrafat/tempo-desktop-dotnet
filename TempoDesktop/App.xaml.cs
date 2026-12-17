using System.IO;
using System.Threading;
using System.Windows;

namespace TempoDesktop;

public partial class App : System.Windows.Application
{
    private static Mutex? _mutex;
    private const string MutexName = "TempoDesktopSync_User_Mutex";

    private static void LogStartup(string msg)
    {
        try
        {
            string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempoDesktop");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(Path.Combine(logDir, "startup.log"), $"[{DateTime.Now:HH:mm:ss.fff}] {msg}\n");
        }
        catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        LogStartup("OnStartup started");

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            LogStartup($"AppDomain exception: {args.ExceptionObject}");
            LogCrash("AppDomain", args.ExceptionObject as Exception);
        };

        DispatcherUnhandledException += (s, args) =>
        {
            LogStartup($"Dispatcher exception: {args.Exception}");
            LogCrash("Dispatcher", args.Exception);
            args.Handled = true;
        };

        try
        {
            LogStartup("Acquiring mutex");
            _mutex = new Mutex(true, MutexName, out bool createdNew);
            LogStartup($"Mutex acquired: createdNew={createdNew}");
            if (!createdNew)
            {
                LogStartup("Mutex already owned; shutting down");
                System.Windows.MessageBox.Show(
                    "Tempo Desktop Sync is already running. Check your system tray near the clock.",
                    "Tempo Desktop",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);

                Shutdown();
                return;
            }

            LogStartup("Creating MainWindow");
            var mainWindow = new MainWindow();
            MainWindow = mainWindow;
            LogStartup("Showing MainWindow");
            mainWindow.Show();
            LogStartup("MainWindow.Show completed");
        }
        catch (Exception ex)
        {
            LogStartup($"Startup error: {ex}");
            LogCrash("Startup", ex);
            System.Windows.MessageBox.Show($"Startup error: {ex.Message}", "Tempo Desktop Error", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    private static void LogCrash(string category, Exception? ex)
    {
        if (ex == null) return;
        try
        {
            string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempoDesktop");
            Directory.CreateDirectory(logDir);
            string logFile = Path.Combine(logDir, "crash.log");
            File.AppendAllText(logFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{category}] {ex}\n\n");
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _mutex?.ReleaseMutex();
            _mutex?.Dispose();
        }
        catch { }
        base.OnExit(e);
    }
}

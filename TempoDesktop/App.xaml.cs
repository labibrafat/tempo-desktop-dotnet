using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Interop;

namespace TempoDesktop;

public partial class App : System.Windows.Application
{
    private const string MutexName = "TempoDesktopSync_User_Mutex";
    private const string ActivateEventName = "TempoDesktopSync_Activate_Event";
    private const long MaxLogBytes = 512 * 1024; // 512 KB

    private static readonly object LogLock = new();
    private static Mutex? _mutex;
    private static EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWaitHandle;
    private volatile bool _isExiting;

    internal static void AppendCappedLog(string fileName, string line)
    {
        try
        {
            lock (LogLock)
            {
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempoDesktop");
                Directory.CreateDirectory(logDir);
                string logPath = Path.Combine(logDir, fileName);

                if (File.Exists(logPath) && new FileInfo(logPath).Length > MaxLogBytes)
                {
                    string oldPath = logPath + ".old";
                    File.Move(logPath, oldPath, overwrite: true);
                }

                File.AppendAllText(logPath, line);
            }
        }
        catch { }
    }

    internal static bool IsFatalException(Exception? ex)
    {
        while (ex != null)
        {
            if (ex is OutOfMemoryException or StackOverflowException or AccessViolationException or ThreadAbortException)
                return true;
            ex = ex.InnerException;
        }
        return false;
    }

    private static void LogStartup(string msg) =>
        AppendCappedLog("startup.log", $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {msg}\n");

    internal static void LogCrash(string category, Exception? ex)
    {
        if (ex == null) return;
        AppendCappedLog("crash.log", $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{category}] {ex}\n\n");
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
            args.Handled = !IsFatalException(args.Exception);
        };

        try
        {
            _mutex = new Mutex(true, MutexName, out bool createdNew);
            if (!createdNew)
            {
                // Signal the already-running instance to show its window, then exit silently
                try
                {
                    using var existingEvent = EventWaitHandle.OpenExisting(ActivateEventName);
                    existingEvent.Set();
                }
                catch { }

                Shutdown();
                return;
            }

            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

            var mainWindow = new MainWindow();
            MainWindow = mainWindow;

            // Listen for Windows logoff/shutdown so we flush pending plays cleanly
            SessionEnding += (s, args) =>
            {
                mainWindow.AllowClose = true;
                mainWindow.Close();
            };

            // Register a non-blocking wait handle to bring the window to front if user relaunches the app
            _activateWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                _activateEvent,
                (_, timedOut) =>
                {
                    if (!timedOut && !_isExiting)
                    {
                        Dispatcher.BeginInvoke(() => mainWindow.ShowWindow());
                    }
                },
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);

            if (startMinimized)
            {
                LogStartup("Starting minimized to system tray");
                new WindowInteropHelper(mainWindow).EnsureHandle();
                _ = mainWindow.StartBackgroundServicesAsync();
            }
            else
            {
                LogStartup("Showing MainWindow");
                mainWindow.Show();
                LogStartup("MainWindow.Show completed");
            }
        }
        catch (Exception ex)
        {
            LogStartup($"Startup error: {ex}");
            LogCrash("Startup", ex);
            System.Windows.MessageBox.Show($"Startup error: {ex.Message}", "Tempo Desktop Error", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _isExiting = true;
            _activateWaitHandle?.Unregister(null);
            _activateWaitHandle = null;
            _activateEvent?.Dispose();
            _mutex?.ReleaseMutex();
            _mutex?.Dispose();
        }
        catch { }
        base.OnExit(e);
    }
}

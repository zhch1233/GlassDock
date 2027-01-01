using System.IO;
using System.Windows;
using GlassDock.Services;

namespace GlassDock;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "Global\\GlassDock_SingleInstance_Mutex_v1";
    private Mutex? _instanceMutex;
    private bool _ownsMutex;
    private DockController? _controller;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, exArgs) =>
        {
            LogCrash(exArgs.Exception);
            exArgs.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            try { _controller?.NativeTrayControl.RestoreNativeTray(); } catch { }
            try { _controller?.NativeTaskbarApps.RestoreAllTabs(); } catch { }
            if (exArgs.ExceptionObject is Exception ex)
                LogCrash(ex);
        };

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { _controller?.NativeTrayControl.RestoreNativeTray(); } catch { }
            try { _controller?.NativeTaskbarApps.RestoreAllTabs(); } catch { }
        };

        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            MessageBox.Show(
                "GlassDock 已在后台运行中，请点击任务栏右下角托盘图标打开工具栏或配置界面。",
                "GlassDock",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        bool startedViaAutostart = e.Args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
        bool openSettingsOnStart = e.Args.Any(a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase));
        bool openUpdatesOnStart = e.Args.Any(a => a.Equals("--updates", StringComparison.OrdinalIgnoreCase));
        bool skipFirstRun = e.Args.Any(a => a.Equals("--skip-firstrun", StringComparison.OrdinalIgnoreCase));

        _controller = new DockController();
        await _controller.InitializeAsync(startedViaAutostart, skipFirstRun);

        if (openSettingsOnStart || openUpdatesOnStart)
        {
            _controller.OpenSettingsWindow(openUpdatesTab: openUpdatesOnStart);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _controller?.NativeTrayControl.RestoreNativeTray(); } catch { }
        try { _controller?.NativeTaskbarApps.RestoreAllTabs(); } catch { }
        _controller?.Dispose();
        if (_ownsMutex)
        {
            try { _instanceMutex?.ReleaseMutex(); } catch { }
        }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GlassDock");
            Directory.CreateDirectory(dir);
            string logPath = Path.Combine(dir, "crash.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n");
        }
        catch
        {
            // Ignore logging failures.
        }
    }
}

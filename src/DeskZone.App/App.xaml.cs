using System.Windows;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using DeskZone.Shell;
using DeskZone.Storage;
using MessageBox = System.Windows.MessageBox;

namespace DeskZone.App;

public partial class App : System.Windows.Application
{
    // All builds share the same user data and desktop panel, so they must also
    // share one instance lock. Keep the existing release name for compatibility.
    private const string SingleInstanceMutexName = "Local\\DeskZone.SingleInstance";
    private const string LegacyDebugMutexName = "Local\\DeskZone.Debug.SingleInstance";
    private const string QuitEventName = "Local\\DeskZone.Quit";
    private const int ShowWindowRestoreCommand = 9;
    private const int ShowWindowShowCommand = 5;
    private static readonly uint ShowExistingMessage = RegisterWindowMessage("DeskZone.ShowExisting");
    private static readonly uint QuitExistingMessage = RegisterWindowMessage("DeskZone.QuitExisting");
    private static Mutex? _singleInstanceMutex;
    private static Mutex? _legacyDebugMutex;
    private static EventWaitHandle? _quitEvent;

    public LocalBackend Backend { get; private set; } = null!;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string messageName);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parentHandle, EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr windowHandle, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr windowHandle, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr windowHandle, int command);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr windowHandle);

    private delegate bool EnumWindowsProc(IntPtr windowHandle, IntPtr lParam);

    public static uint ShowExistingMessageId => ShowExistingMessage;
    public static uint QuitExistingMessageId => QuitExistingMessage;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppLog.Info($"DeskZone 启动，版本 {typeof(App).Assembly.GetName().Version}，进程 {Environment.ProcessId}。");

        if (e.Args.Any(argument => string.Equals(argument, "--quit", StringComparison.OrdinalIgnoreCase)))
        {
            if (!TrySignalQuitEvent())
            {
                SignalExistingInstance(QuitExistingMessage, showExisting: false);
            }

            Shutdown();
            return;
        }

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            SignalExistingInstance();
            Shutdown();
            return;
        }

        // Also reserve the old Debug lock so pre-fix preview executables cannot
        // create another panel beside an updated Debug or installed build.
        _legacyDebugMutex = new Mutex(true, LegacyDebugMutexName, out var legacyCreatedNew);
        if (!legacyCreatedNew)
        {
            SignalExistingInstance();
            Shutdown();
            return;
        }

        // Create the quit event before initializing the backend so the
        // installer can request a graceful exit even during a slow startup.
        _quitEvent = new EventWaitHandle(
            initialState: false,
            EventResetMode.AutoReset,
            QuitEventName);

        try
        {
            var shortcutTargetResolver = new WindowsShortcutTargetResolver();
            Backend = LocalBackend.CreateDefault(shortcutTargetResolver);
            await Backend.InitializeAsync();

            var window = new MainWindow(
                Backend,
                new WindowsShellService(),
                new WindowsDesktopHostService(),
                shortcutTargetResolver);
            MainWindow = window;
            StartQuitWatcher(window);
            window.Show();
        }
        catch (Exception ex)
        {
            AppLog.Error("本地数据初始化失败", ex);
            MessageBox.Show(
                $"DeskZone 本地数据初始化失败。\n\n{ex.Message}\n\n应用尚未执行任何文件整理操作。\n\n日志：{AppLog.DirectoryPath}",
                "DeskZone 启动失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("界面线程未处理异常", e.Exception);
        e.Handled = true;
        try
        {
            MessageBox.Show(
                $"DeskZone 遇到未处理错误，已记录到日志：\n{AppLog.DirectoryPath}\n\n应用将退出，请重新启动。",
                "DeskZone 运行异常",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // Ignore a secondary failure while reporting the original one.
        }

        try
        {
            Current.Shutdown(-1);
        }
        catch
        {
            // The process will exit after the dispatcher unwinds.
        }
    }

    private static void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        AppLog.Error("进程未处理异常", e.ExceptionObject as Exception);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLog.Error("未观察的任务异常", e.Exception);
        e.SetObserved();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppLog.Info($"DeskZone 退出，代码 {e.ApplicationExitCode}。");
        Backend?.Dispose();
        _quitEvent?.Dispose();
        _quitEvent = null;
        _legacyDebugMutex?.Dispose();
        _legacyDebugMutex = null;
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        base.OnExit(e);
    }

    private static bool TrySignalQuitEvent()
    {
        try
        {
            using var quitEvent = EventWaitHandle.OpenExisting(QuitEventName);
            quitEvent.Set();
            return true;
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void StartQuitWatcher(MainWindow window)
    {
        var quitEvent = _quitEvent;
        if (quitEvent is null)
        {
            return;
        }

        var thread = new Thread(() =>
        {
            try
            {
                while (quitEvent.WaitOne())
                {
                    if (window.Dispatcher.HasShutdownStarted)
                    {
                        return;
                    }

                    try
                    {
                        window.Dispatcher.BeginInvoke(new Action(window.RequestExitFromExternal));
                    }
                    catch (InvalidOperationException)
                    {
                        return;
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // The application is already shutting down.
            }
        })
        {
            IsBackground = true,
            Name = "DeskZone quit watcher"
        };
        thread.Start();
    }

    private static void SignalExistingInstance() =>
        SignalExistingInstance(ShowExistingMessage, showExisting: true);

    private static void SignalExistingInstance(uint message, bool showExisting)
    {
        var currentProcessId = (uint)Environment.ProcessId;

        EnumWindows((windowHandle, _) =>
        {
            TrySignalWindow(windowHandle, currentProcessId, message, showExisting);

            EnumChildWindows(windowHandle, (childHandle, _) =>
            {
                TrySignalWindow(childHandle, currentProcessId, message, showExisting);

                // Keep walking: the first matching child may be a hidden
                // helper window, and the real WPF panel can be a later child.
                return true;
            }, IntPtr.Zero);

            return true;
        }, IntPtr.Zero);
    }

    private static bool TrySignalWindow(
        IntPtr windowHandle,
        uint currentProcessId,
        uint message,
        bool showExisting)
    {
        if (windowHandle == IntPtr.Zero ||
            GetWindowThreadProcessId(windowHandle, out var processId) == 0 ||
            processId == currentProcessId)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            if (!string.Equals(process.ProcessName, "DeskZone", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        catch
        {
            return false;
        }

        if (showExisting)
        {
            // A pinned taskbar shortcut starts a second process. Restore the existing
            // window immediately, then let its WPF hook repair the current mode/parent.
            _ = ShowWindow(windowHandle, ShowWindowRestoreCommand);
            _ = ShowWindow(windowHandle, ShowWindowShowCommand);
        }

        var signaled = PostMessage(windowHandle, message, IntPtr.Zero, IntPtr.Zero);
        if (signaled && showExisting && GetParent(windowHandle) == IntPtr.Zero)
        {
            _ = SetForegroundWindow(windowHandle);
        }

        return signaled;
    }
}

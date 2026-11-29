using System.Threading;
using System.Windows;
using System.Windows.Threading;
using SshTunnels.Services;
using SshTunnels.ViewModels;
using SshTunnels.Views;

namespace SshTunnels;

public partial class App : Application
{
    private const string MutexName = @"Local\SshTunnels.SingleInstance";
    private const string ActivateEventName = @"Local\SshTunnels.Activate";

    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _activateEvent;
    private Thread? _activateThread;
    private ConfigService? _configService;
    private KnownHostsStore? _knownHosts;
    private MainViewModel? _viewModel;
    private TrayService? _tray;
    private MainWindow? _mainWindow;
    private bool _exitRequested;
    private bool _disposed;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
            _ownsMutex = createdNew;
            if (!createdNew)
            {
                SignalExistingInstance();
                Shutdown(0);
                return;
            }

            InitializeApplication(e.Args);
        }
        catch (Exception ex)
        {
            Log.Error("程序启动失败：" + ex);
            MessageBox.Show("程序启动失败：\n" + ex.GetBaseException().Message, "SSH 隧道管理器",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void InitializeApplication(string[] args)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (eventArgs.ExceptionObject is Exception ex)
            {
                Log.Error("未处理的异常：" + ex);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        {
            Log.Error("未观察的任务异常：" + eventArgs.Exception.Message);
            eventArgs.SetObserved();
        };
        SessionEnding += OnSessionEnding;

        _configService = new ConfigService();
        Log.Initialize(_configService.LogDirectory);
        Log.Info("SSH 隧道管理器启动。");

        var config = _configService.Load();
        _knownHosts = new KnownHostsStore(_configService.KnownHostsPath);
        var autostart = new AutostartService();

        // 开发/便携运行时刷新启动文件夹中的快捷方式目标。
        if (autostart.IsEnabled())
        {
            try
            {
                autostart.EnsureUpToDate();
            }
            catch (Exception ex)
            {
                Log.Warn("刷新开机自启快捷方式失败：" + ex.Message);
            }
        }

        _viewModel = new MainViewModel(_configService, config, _knownHosts, autostart);
        _tray = new TrayService(_viewModel);
        _viewModel.Notify = _tray.ShowNotification;

        _tray.OpenRequested += (_, _) => Dispatcher.BeginInvoke(new Action(ShowMainWindow));
        _tray.SettingsRequested += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            ShowMainWindow();
            _mainWindow?.ShowSettingsDialog();
        }));
        _tray.ExitRequested += (_, _) => _ = RequestExitAsync();
        _viewModel.ExitRequested += (_, _) => _ = RequestExitAsync();

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName, out _);
        StartActivationListener();

        _mainWindow = new MainWindow(_viewModel);
        MainWindow = _mainWindow;

        var quiet = args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase)
                                  || a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)
                                  || a.Equals("--tray", StringComparison.OrdinalIgnoreCase));

        if (!quiet)
        {
            _mainWindow.Show();
        }
        else
        {
            // 开机自启/后台启动时窗口从未显示过，同样回收初始工作集。
            MemoryTrimService.TrimAfterHide(() => _mainWindow?.IsTrayHidden == true);
        }

        Dispatcher.BeginInvoke(new Action(() =>
        {
            _viewModel?.StartAutoConnectTunnels();
            if (quiet && config.Settings.ShowNotifications && _tray is not null)
            {
                _tray.ShowNotification("SSH 隧道管理器", "已在后台启动，双击托盘图标打开主界面。");
            }
        }), DispatcherPriority.ApplicationIdle);
    }

    private void StartActivationListener()
    {
        _activateThread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    if (_activateEvent is null || !_activateEvent.WaitOne())
                    {
                        return;
                    }
                }
                catch
                {
                    return;
                }

                Dispatcher.BeginInvoke(new Action(ShowMainWindow));
            }
        })
        {
            IsBackground = true,
            Name = "SshTunnels.ActivateListener",
        };
        _activateThread.Start();
    }

    private static void SignalExistingInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ActivateEventName, out var handle))
            {
                using (handle)
                {
                    handle.Set();
                }
            }
        }
        catch
        {
            // 已有实例无法唤醒时不阻塞新实例退出。
        }
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            return;
        }

        if (_mainWindow.IsTrayHidden)
        {
            _mainWindow.ShowFromTray();
        }
        else
        {
            _mainWindow.Activate();
        }
    }

    /// <summary>保存配置、断开隧道并退出程序。可由窗口、托盘菜单调用。</summary>
    public async Task RequestExitAsync()
    {
        if (_exitRequested)
        {
            return;
        }

        _exitRequested = true;
        Log.Info("正在退出：保存配置并断开隧道…");

        try
        {
            if (_viewModel is not null)
            {
                await _viewModel.ShutdownAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error("退出时断开隧道失败：" + ex.Message);
        }

        try
        {
            _tray?.Dispose();
            _tray = null;
        }
        catch
        {
            // 托盘清理失败不阻止退出。
        }

        if (_mainWindow is not null)
        {
            _mainWindow.AllowClose();
            _mainWindow.Close();
        }

        Shutdown(0);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("界面线程异常：" + e.Exception);

        if (!_exitRequested)
        {
            try
            {
                _tray?.ShowNotification("SSH 隧道管理器发生错误",
                    e.Exception.Message.Length > 180 ? e.Exception.Message[..180] : e.Exception.Message);
            }
            catch
            {
                // 通知失败时忽略。
            }
        }

        e.Handled = true;
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        try
        {
            // 注销/关机时不要再被“关闭到托盘”逻辑取消。
            _mainWindow?.AllowClose();
            _viewModel?.ShutdownAsync().Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // 系统注销/关机时不再阻塞。
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_disposed)
        {
            base.OnExit(e);
            return;
        }

        _disposed = true;

        try
        {
            _tray?.Dispose();
        }
        catch
        {
            // 忽略。
        }

        try
        {
            _viewModel?.Dispose();
            _knownHosts = null;
        }
        catch
        {
            // 忽略。
        }

        try
        {
            _activateEvent?.Set();
            _activateEvent?.Dispose();
        }
        catch
        {
            // 忽略。
        }

        if (_ownsMutex)
        {
            try
            {
                _mutex?.ReleaseMutex();
            }
            catch
            {
                // 忽略。
            }
        }

        _mutex?.Dispose();
        _mutex = null;
        base.OnExit(e);
    }
}

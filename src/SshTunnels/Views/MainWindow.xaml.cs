using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using SshTunnels.Services;
using SshTunnels.ViewModels;

namespace SshTunnels.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _allowClose;
    private bool _trayHintShown;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();

        viewModel.SettingsRequested += OnSettingsRequested;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closing += OnClosing;
        StateChanged += OnStateChanged;
        Closed += OnClosed;
    }

    /// <summary>窗口当前是否处于托盘隐藏状态。</summary>
    public bool IsTrayHidden => !IsVisible || WindowState == WindowState.Minimized;

    public void ShowFromTray()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    /// <summary>允许程序退出时真正关闭窗口。</summary>
    public void AllowClose() => _allowClose = true;

    private void OnSettingsRequested(object? sender, EventArgs e) => ShowSettingsDialog();

    /// <summary>打开全局设置窗口（托盘菜单也会调用）。</summary>
    public void ShowSettingsDialog()
    {
        var dialog = new SettingsWindow(_viewModel)
        {
            Owner = IsVisible ? this : null,
        };
        if (dialog.Owner is null)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        dialog.ShowDialog();
        _viewModel.ApplySettings();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        e.Cancel = true;
        if (_viewModel.Settings.MinimizeToTrayOnClose)
        {
            Hide();
            MemoryTrimService.TrimAfterHide(() => IsTrayHidden);
            ShowTrayHint();
        }
        else if (Application.Current is App app)
        {
            _ = app.RequestExitAsync();
        }
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _viewModel.Settings.MinimizeToTrayOnMinimize)
        {
            Hide();
            MemoryTrimService.TrimAfterHide(() => IsTrayHidden);
            ShowTrayHint();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.LogText) || LogBox is null)
        {
            return;
        }

        Dispatcher.BeginInvoke(new Action(() => LogBox.ScrollToEnd()), DispatcherPriority.Background);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _viewModel.SettingsRequested -= OnSettingsRequested;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void ShowTrayHint()
    {
        if (_trayHintShown)
        {
            return;
        }

        _trayHintShown = true;
        _viewModel.Notify?.Invoke("SSH 隧道管理器", "程序已最小化到托盘。右键托盘图标可连接、断开隧道或退出。");
    }
}


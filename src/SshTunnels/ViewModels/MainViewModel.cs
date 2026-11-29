using System.Windows.Threading;
using SshTunnels.Models;
using SshTunnels.Services;

namespace SshTunnels.ViewModels;

/// <summary>主界面视图模型：隧道集合、增删改、连接控制、配置保存、日志。</summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private const int MaxLogLines = 600;

    private readonly ConfigService _configService;
    private readonly AppConfig _config;
    private readonly KnownHostsStore _knownHosts;
    private readonly AutostartService _autostart;
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _totpTimer;
    private readonly List<string> _logBuffer = new();

    private TunnelItemViewModel? _selectedTunnel;
    private string _statusText = "就绪";
    private string _logText = "";
    private bool _isLogPanelExpanded;
    private bool _shuttingDown;
    private bool _disposed;

    public MainViewModel(
        ConfigService configService,
        AppConfig config,
        KnownHostsStore knownHosts,
        AutostartService autostart)
    {
        _configService = configService;
        _config = config;
        _knownHosts = knownHosts;
        _autostart = autostart;
        _isLogPanelExpanded = config.Settings.ShowLogPanel;

        foreach (var tunnel in config.Tunnels)
        {
            Tunnels.Add(CreateItem(tunnel));
        }

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveNow();
        };

        _totpTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _totpTimer.Tick += (_, _) => SelectedTunnel?.RefreshTotp();
        _totpTimer.Start();

        foreach (var line in Log.RecentLines)
        {
            _logBuffer.Add(line);
        }

        _logText = string.Join(Environment.NewLine, _logBuffer);
        Log.LineAdded += OnLogLineAdded;

        if (!string.IsNullOrEmpty(configService.LastError))
        {
            _statusText = configService.LastError;
        }

        SelectedTunnel = Tunnels.FirstOrDefault();

        NewTunnelCommand = new RelayCommand(NewTunnel);
        DuplicateTunnelCommand = new RelayCommand(DuplicateSelected);
        DeleteTunnelCommand = new RelayCommand(DeleteSelected);
        ConnectCommand = new RelayCommand(ConnectSelected);
        DisconnectCommand = new RelayCommand(async () => await DisconnectSelectedAsync());
        ReconnectCommand = new RelayCommand(async () =>
        {
            await DisconnectSelectedAsync();
            ConnectSelected();
        });
        ConnectAllCommand = new RelayCommand(ConnectAll);
        DisconnectAllCommand = new RelayCommand(async () => await DisconnectAllAsync());
        SaveCommand = new RelayCommand(SaveNow);
        ToggleLogPanelCommand = new RelayCommand(() => IsLogPanelExpanded = !IsLogPanelExpanded);
        ClearLogCommand = new RelayCommand(ClearLog);
        OpenSettingsCommand = new RelayCommand(() => SettingsRequested?.Invoke(this, EventArgs.Empty));
        OpenConfigFolderCommand = new RelayCommand(() => OpenFolder(_configService.DataDirectory));
        OpenLogFolderCommand = new RelayCommand(() => OpenFolder(_configService.LogDirectory));
        ClearKnownHostsCommand = new RelayCommand(ClearKnownHosts);
        ExitCommand = new RelayCommand(() => ExitRequested?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>请求打开设置窗口。</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>请求退出程序。</summary>
    public event EventHandler? ExitRequested;

    /// <summary>隧道列表、名称或状态发生变化，托盘据此刷新菜单。</summary>
    public event EventHandler? TunnelsChanged;

    public ObservableCollection<TunnelItemViewModel> Tunnels { get; } = new();

    public AppSettings Settings => _config.Settings;

    public bool AutoStartEnabled
    {
        get => _autostart.IsEnabled();
        set
        {
            try
            {
                _autostart.SetEnabled(value);
                Log.Info(value ? "已启用开机自启（启动文件夹快捷方式）。" : "已关闭开机自启。");
            }
            catch (Exception ex)
            {
                Log.Error(ex.Message);
                var owner = Application.Current?.MainWindow;
                if (owner is not null && owner.IsVisible)
                {
                    MessageBox.Show(owner, ex.Message, "开机自启设置失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else
                {
                    MessageBox.Show(ex.Message, "开机自启设置失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(AutostartHint));
        }
    }

    public string AutostartHint => _autostart.IsEnabled()
        ? "已添加到启动文件夹：" + _autostart.ShortcutPath
        : "未启用开机自启。";

    public int KnownHostsCount => _knownHosts.Count;

    public string ConfigPath => _configService.ConfigPath;

    public string DataDirectory => _configService.DataDirectory;

    public string LogDirectory => _configService.LogDirectory;

    public string AppVersion
    {
        get
        {
            var version = typeof(MainViewModel).Assembly.GetName().Version;
            return version is null ? "v1.0.0" : $"v{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    public TunnelItemViewModel? SelectedTunnel
    {
        get => _selectedTunnel;
        set
        {
            if (ReferenceEquals(_selectedTunnel, value))
            {
                return;
            }

            _selectedTunnel = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelection));
            value?.RefreshTotp();
        }
    }

    public bool HasSelection => SelectedTunnel is not null;

    public bool HasTunnels => Tunnels.Count > 0;

    public string TunnelCountText => Tunnels.Count == 0 ? "暂无隧道" : $"{Tunnels.Count} 条隧道";

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string LogText
    {
        get => _logText;
        private set => SetProperty(ref _logText, value);
    }

    public bool IsLogPanelExpanded
    {
        get => _isLogPanelExpanded;
        set
        {
            if (!SetProperty(ref _isLogPanelExpanded, value))
            {
                return;
            }

            Settings.ShowLogPanel = value;
            ScheduleSave();
        }
    }

    public RelayCommand NewTunnelCommand { get; }
    public RelayCommand DuplicateTunnelCommand { get; }
    public RelayCommand DeleteTunnelCommand { get; }
    public RelayCommand ConnectCommand { get; }
    public RelayCommand DisconnectCommand { get; }
    public RelayCommand ReconnectCommand { get; }
    public RelayCommand ConnectAllCommand { get; }
    public RelayCommand DisconnectAllCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand ToggleLogPanelCommand { get; }
    public RelayCommand ClearLogCommand { get; }
    public RelayCommand OpenSettingsCommand { get; }
    public RelayCommand OpenConfigFolderCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public RelayCommand ClearKnownHostsCommand { get; }
    public RelayCommand ExitCommand { get; }

    /// <summary>托盘通知回调，由 TrayService 注入。</summary>
    public Action<string, string>? Notify { get; set; }

    public void StartAutoConnectTunnels()
    {
        var targets = Tunnels.Where(t => t.AutoConnect).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        Log.Info($"启动时自动连接 {targets.Count} 条隧道。");
        foreach (var item in targets)
        {
            item.TryConnect(showErrors: false);
        }
    }

    public void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveNow()
    {
        if (_disposed)
        {
            return;
        }

        _saveTimer.Stop();
        _config.Tunnels = Tunnels.Select(t => t.Config).ToList();
        _config.Settings.ShowLogPanel = IsLogPanelExpanded;

        if (!_configService.Save(_config))
        {
            StatusText = _configService.LastError ?? "保存配置失败。";
        }
    }

    public void ApplySettings()
    {
        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(AutoStartEnabled));
        OnPropertyChanged(nameof(AutostartHint));
        ScheduleSave();
        TunnelsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ShutdownAsync()
    {
        if (_shuttingDown)
        {
            return;
        }

        _shuttingDown = true;
        _totpTimer.Stop();
        SaveNow();

        var tasks = Tunnels.Where(t => t.IsActive).Select(t => t.DisconnectAsync()).ToArray();
        if (tasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(6)).ConfigureAwait(false);
            }
            catch
            {
                // 退出时不再等待超时的隧道。
            }
        }

        foreach (var item in Tunnels)
        {
            item.PropertyChanged -= OnItemPropertyChanged;
            item.Dispose();
        }
    }

    private TunnelItemViewModel CreateItem(TunnelConfig config)
    {
        var item = new TunnelItemViewModel(config, _knownHosts, _config.Settings, OnItemEdited);
        item.PropertyChanged += OnItemPropertyChanged;
        return item;
    }

    private void OnItemEdited(TunnelItemViewModel item)
    {
        ScheduleSave();
        TunnelsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TunnelItemViewModel.State)
            or nameof(TunnelItemViewModel.StateLabel)
            or nameof(TunnelItemViewModel.StatusText)
            or nameof(TunnelItemViewModel.Name)
            or nameof(TunnelItemViewModel.ForwardSummaryShort)
            or nameof(TunnelItemViewModel.AutoConnect))
        {
            TunnelsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void NewTunnel()
    {
        var item = CreateItem(TunnelConfig.CreateDefault(SuggestName()));
        Tunnels.Add(item);
        SelectedTunnel = item;
        NotifyCollectionState();
        ScheduleSave();
        StatusText = "已新建隧道，请在右侧填写服务器信息。";
        Log.Info("已新建隧道：" + item.Name);
        TunnelsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void DuplicateSelected()
    {
        if (SelectedTunnel is null)
        {
            return;
        }

        var clone = SelectedTunnel.Config.Clone();
        clone.Name = SuggestCopyName(SelectedTunnel.Name);
        var item = CreateItem(clone);
        Tunnels.Add(item);
        SelectedTunnel = item;
        NotifyCollectionState();
        ScheduleSave();
        StatusText = "已复制隧道。";
        Log.Info("已复制隧道：" + item.Name);
        TunnelsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void DeleteSelected()
    {
        var item = SelectedTunnel;
        if (item is null)
        {
            return;
        }

        var owner = Application.Current?.MainWindow;
        var result = owner is not null && owner.IsVisible
            ? MessageBox.Show(owner, $"确定删除隧道「{item.Name}」？\n此操作不会影响远程服务器。", "删除隧道",
                MessageBoxButton.YesNo, MessageBoxImage.Question)
            : MessageBox.Show($"确定删除隧道「{item.Name}」？", "删除隧道",
                MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        Tunnels.Remove(item);
        item.PropertyChanged -= OnItemPropertyChanged;
        item.Dispose();
        SelectedTunnel = Tunnels.FirstOrDefault();
        NotifyCollectionState();
        ScheduleSave();
        StatusText = "已删除隧道。";
        Log.Info("已删除隧道：" + item.Name);
        TunnelsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ConnectSelected()
    {
        if (SelectedTunnel is null)
        {
            return;
        }

        StatusText = $"正在连接「{SelectedTunnel.Name}」…";
        SelectedTunnel.TryConnect(showErrors: true);
    }

    private async Task DisconnectSelectedAsync()
    {
        if (SelectedTunnel is null)
        {
            return;
        }

        var name = SelectedTunnel.Name;
        await SelectedTunnel.DisconnectAsync();
        StatusText = $"已断开「{name}」。";
    }

    private void ConnectAll()
    {
        var started = 0;
        var invalid = 0;
        foreach (var item in Tunnels)
        {
            if (!TunnelValidator.TryValidate(item.Config, out _))
            {
                invalid++;
                continue;
            }

            if (!item.CanConnect)
            {
                continue;
            }

            item.TryConnect(showErrors: false);
            started++;
        }

        StatusText = invalid > 0
            ? $"正在连接 {started} 条隧道；{invalid} 条配置不完整，请检查。"
            : $"正在连接 {started} 条隧道…";
    }

    private async Task DisconnectAllAsync()
    {
        var active = Tunnels.Where(t => t.IsActive).Select(t => t.DisconnectAsync()).ToArray();
        await Task.WhenAll(active);
        StatusText = "已断开全部隧道。";
    }

    private void OnLogLineAdded(string line)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(() => AppendLog(line)));
            return;
        }

        AppendLog(line);
    }

    private void AppendLog(string line)
    {
        _logBuffer.Add(line);
        if (_logBuffer.Count > MaxLogLines)
        {
            _logBuffer.RemoveRange(0, _logBuffer.Count - MaxLogLines);
        }

        LogText = string.Join(Environment.NewLine, _logBuffer);
    }

    private void ClearLog()
    {
        _logBuffer.Clear();
        LogText = "";
    }

    private void ClearKnownHosts()
    {
        var count = _knownHosts.Count;
        if (count == 0)
        {
            MessageBox.Show("还没有记录任何主机密钥。", "主机密钥", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var owner = Application.Current?.MainWindow;
        var result = owner is not null && owner.IsVisible
            ? MessageBox.Show(owner, $"将删除全部 {count} 条主机密钥记录，下次连接会重新信任。是否继续？", "清除主机密钥",
                MessageBoxButton.YesNo, MessageBoxImage.Warning)
            : MessageBox.Show($"将删除全部 {count} 条主机密钥记录，下次连接会重新信任。是否继续？", "清除主机密钥",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        _knownHosts.Clear();
        foreach (var item in Tunnels)
        {
            item.RefreshHostKeyHint();
        }

        OnPropertyChanged(nameof(KnownHostsCount));
        StatusText = "已清除所有主机密钥记录。";
        Log.Info("已清除所有主机密钥记录。");
    }

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Error("打开文件夹失败：" + ex.Message);
            StatusText = "打开文件夹失败：" + ex.Message;
        }
    }

    private void NotifyCollectionState()
    {
        OnPropertyChanged(nameof(HasTunnels));
        OnPropertyChanged(nameof(TunnelCountText));
    }

    private string SuggestName()
    {
        const string baseName = "新建隧道";
        if (Tunnels.All(t => !string.Equals(t.Name, baseName, StringComparison.Ordinal)))
        {
            return baseName;
        }

        for (var i = 2; ; i++)
        {
            var candidate = $"{baseName} {i}";
            if (Tunnels.All(t => !string.Equals(t.Name, candidate, StringComparison.Ordinal)))
            {
                return candidate;
            }
        }
    }

    private string SuggestCopyName(string name)
    {
        var candidate = name + " 副本";
        if (Tunnels.All(t => !string.Equals(t.Name, candidate, StringComparison.Ordinal)))
        {
            return candidate;
        }

        for (var i = 2; ; i++)
        {
            var numbered = $"{candidate} {i}";
            if (Tunnels.All(t => !string.Equals(t.Name, numbered, StringComparison.Ordinal)))
            {
                return numbered;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Log.LineAdded -= OnLogLineAdded;
        _saveTimer.Stop();
        _totpTimer.Stop();

        foreach (var item in Tunnels)
        {
            item.PropertyChanged -= OnItemPropertyChanged;
            item.Dispose();
        }
    }
}

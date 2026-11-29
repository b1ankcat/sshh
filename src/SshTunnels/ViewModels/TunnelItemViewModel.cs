using Microsoft.Win32;
using SshTunnels.Models;
using SshTunnels.Services;

namespace SshTunnels.ViewModels;

/// <summary>隧道列表中的一项：包装配置 + 运行实例 + 界面状态。</summary>
public sealed class TunnelItemViewModel : ObservableObject, IDisposable
{
    private readonly Action<TunnelItemViewModel> _onEdited;
    private readonly KnownHostsStore _knownHosts;
    private readonly TunnelRuntime _runtime;
    private bool _disposed;

    private TunnelState _state = TunnelState.Stopped;
    private string _statusText = "未连接";
    private string _lastError = "";
    private string _lastActionError = "";
    private string _totpPreview = "";
    private string _totpHint = "";
    private double _totpFraction;

    public TunnelItemViewModel(
        TunnelConfig config,
        KnownHostsStore knownHosts,
        AppSettings settings,
        Action<TunnelItemViewModel> onEdited)
    {
        Config = config;
        _knownHosts = knownHosts;
        _onEdited = onEdited;
        _runtime = new TunnelRuntime(config, knownHosts, settings);
        _runtime.StateChanged += OnRuntimeStateChanged;
        _state = _runtime.State;
        _statusText = _runtime.StatusText;

        ConnectCommand = new RelayCommand(() => TryConnect(showErrors: true));
        DisconnectCommand = new RelayCommand(async () => await DisconnectAsync());
        ReconnectCommand = new RelayCommand(async () =>
        {
            await DisconnectAsync();
            TryConnect(showErrors: true);
        });
        BrowsePrivateKeyCommand = new RelayCommand(BrowsePrivateKey);
        RemoveHostKeyCommand = new RelayCommand(RemoveHostKey);
        RefreshTotp();
    }

    public TunnelConfig Config { get; }

    public RelayCommand ConnectCommand { get; }
    public RelayCommand DisconnectCommand { get; }
    public RelayCommand ReconnectCommand { get; }
    public RelayCommand BrowsePrivateKeyCommand { get; }
    public RelayCommand RemoveHostKeyCommand { get; }

    public static IReadOnlyList<Choice<AuthMode>> AuthModeChoices { get; } = new[]
    {
        new Choice<AuthMode>(AuthMode.Password, "密码"),
        new Choice<AuthMode>(AuthMode.PublicKey, "公钥"),
        new Choice<AuthMode>(AuthMode.PasswordAndTotp, "密码 + TOTP"),
        new Choice<AuthMode>(AuthMode.PublicKeyAndTotp, "公钥 + TOTP"),
    };

    public static IReadOnlyList<Choice<ForwardKind>> ForwardKindChoices { get; } = new[]
    {
        new Choice<ForwardKind>(ForwardKind.Local, "本地转发 (-L)"),
        new Choice<ForwardKind>(ForwardKind.Remote, "远程转发 (-R)"),
        new Choice<ForwardKind>(ForwardKind.Dynamic, "动态转发 / SOCKS5 (-D)"),
    };

    public static IReadOnlyList<Choice<TotpAlgorithm>> TotpAlgorithmChoices { get; } = new[]
    {
        new Choice<TotpAlgorithm>(TotpAlgorithm.Sha1, "SHA-1（默认）"),
        new Choice<TotpAlgorithm>(TotpAlgorithm.Sha256, "SHA-256"),
        new Choice<TotpAlgorithm>(TotpAlgorithm.Sha512, "SHA-512"),
    };

    public string Id => Config.Id;

    public string Name
    {
        get => Config.Name;
        set
        {
            if (Config.Name == value)
            {
                return;
            }

            Config.Name = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ServerDisplay));
            Edited();
        }
    }

    public string Host
    {
        get => Config.Host;
        set
        {
            if (Config.Host == value)
            {
                return;
            }

            Config.Host = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ServerDisplay));
            OnPropertyChanged(nameof(HostKeyHint));
            Edited();
        }
    }

    public int Port
    {
        get => Config.Port;
        set
        {
            if (Config.Port == value)
            {
                return;
            }

            Config.Port = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ServerDisplay));
            OnPropertyChanged(nameof(HostKeyHint));
            Edited();
        }
    }

    public string Username
    {
        get => Config.Username;
        set
        {
            if (Config.Username == value)
            {
                return;
            }

            Config.Username = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ServerDisplay));
            Edited();
        }
    }

    public AuthMode AuthMode
    {
        get => Config.AuthMode;
        set
        {
            if (Config.AuthMode == value)
            {
                return;
            }

            Config.AuthMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsPasswordAuth));
            OnPropertyChanged(nameof(IsKeyAuth));
            OnPropertyChanged(nameof(HasTotp));
            OnPropertyChanged(nameof(PasswordHint));
            RefreshTotp();
            Edited();
        }
    }

    public string Password
    {
        get => Config.Password;
        set
        {
            if (Config.Password == value)
            {
                return;
            }

            Config.Password = value;
            OnPropertyChanged();
            Edited();
        }
    }

    public string PrivateKeyPath
    {
        get => Config.PrivateKeyPath;
        set
        {
            if (Config.PrivateKeyPath == value)
            {
                return;
            }

            Config.PrivateKeyPath = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PrivateKeyFileName));
            Edited();
        }
    }

    public string PrivateKeyPassphrase
    {
        get => Config.PrivateKeyPassphrase;
        set
        {
            if (Config.PrivateKeyPassphrase == value)
            {
                return;
            }

            Config.PrivateKeyPassphrase = value;
            OnPropertyChanged();
            Edited();
        }
    }

    public string TotpSecret
    {
        get => Config.TotpSecret;
        set
        {
            if (Config.TotpSecret == value)
            {
                return;
            }

            Config.TotpSecret = value;
            OnPropertyChanged();
            RefreshTotp();
            Edited();
        }
    }

    public int TotpDigits
    {
        get => Config.TotpDigits;
        set
        {
            if (Config.TotpDigits == value)
            {
                return;
            }

            Config.TotpDigits = value;
            OnPropertyChanged();
            RefreshTotp();
            Edited();
        }
    }

    public int TotpPeriodSeconds
    {
        get => Config.TotpPeriodSeconds;
        set
        {
            if (Config.TotpPeriodSeconds == value)
            {
                return;
            }

            Config.TotpPeriodSeconds = value;
            OnPropertyChanged();
            RefreshTotp();
            Edited();
        }
    }

    public TotpAlgorithm TotpAlgorithm
    {
        get => Config.TotpAlgorithm;
        set
        {
            if (Config.TotpAlgorithm == value)
            {
                return;
            }

            Config.TotpAlgorithm = value;
            OnPropertyChanged();
            RefreshTotp();
            Edited();
        }
    }

    public ForwardKind ForwardKind
    {
        get => Config.ForwardKind;
        set
        {
            if (Config.ForwardKind == value)
            {
                return;
            }

            Config.ForwardKind = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsLocalForward));
            OnPropertyChanged(nameof(IsRemoteForward));
            OnPropertyChanged(nameof(IsDynamicForward));
            OnPropertyChanged(nameof(ForwardSummaryShort));
            Edited();
        }
    }

    public string LocalBindAddress
    {
        get => Config.LocalBindAddress;
        set
        {
            if (Config.LocalBindAddress == value)
            {
                return;
            }

            Config.LocalBindAddress = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ForwardSummaryShort));
            Edited();
        }
    }

    public int LocalBindPort
    {
        get => Config.LocalBindPort;
        set
        {
            if (Config.LocalBindPort == value)
            {
                return;
            }

            Config.LocalBindPort = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ForwardSummaryShort));
            Edited();
        }
    }

    public string RemoteBindAddress
    {
        get => Config.RemoteBindAddress;
        set
        {
            if (Config.RemoteBindAddress == value)
            {
                return;
            }

            Config.RemoteBindAddress = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ForwardSummaryShort));
            Edited();
        }
    }

    public int RemoteBindPort
    {
        get => Config.RemoteBindPort;
        set
        {
            if (Config.RemoteBindPort == value)
            {
                return;
            }

            Config.RemoteBindPort = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ForwardSummaryShort));
            Edited();
        }
    }

    public string TargetHost
    {
        get => Config.TargetHost;
        set
        {
            if (Config.TargetHost == value)
            {
                return;
            }

            Config.TargetHost = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ForwardSummaryShort));
            Edited();
        }
    }

    public int TargetPort
    {
        get => Config.TargetPort;
        set
        {
            if (Config.TargetPort == value)
            {
                return;
            }

            Config.TargetPort = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ForwardSummaryShort));
            Edited();
        }
    }

    public bool AutoConnect
    {
        get => Config.AutoConnect;
        set
        {
            if (Config.AutoConnect == value)
            {
                return;
            }

            Config.AutoConnect = value;
            OnPropertyChanged();
            Edited();
        }
    }

    public bool AutoReconnect
    {
        get => Config.AutoReconnect;
        set
        {
            if (Config.AutoReconnect == value)
            {
                return;
            }

            Config.AutoReconnect = value;
            OnPropertyChanged();
            Edited();
        }
    }

    public int ReconnectDelaySeconds
    {
        get => Config.ReconnectDelaySeconds;
        set
        {
            if (Config.ReconnectDelaySeconds == value)
            {
                return;
            }

            Config.ReconnectDelaySeconds = value;
            OnPropertyChanged();
            Edited();
        }
    }

    public int KeepAliveSeconds
    {
        get => Config.KeepAliveSeconds;
        set
        {
            if (Config.KeepAliveSeconds == value)
            {
                return;
            }

            Config.KeepAliveSeconds = value;
            OnPropertyChanged();
            Edited();
        }
    }

    public bool IsPasswordAuth => Config.UsesPassword;

    public bool IsKeyAuth => Config.UsesPublicKey;

    public bool HasTotp => Config.HasTotp;

    public bool IsLocalForward => Config.ForwardKind == ForwardKind.Local;

    public bool IsRemoteForward => Config.ForwardKind == ForwardKind.Remote;

    public bool IsDynamicForward => Config.ForwardKind == ForwardKind.Dynamic;

    public string ServerDisplay => string.IsNullOrWhiteSpace(Config.Host)
        ? "未设置服务器"
        : $"{Config.Username}@{Config.Host}:{Config.Port}";

    public string ForwardSummaryShort => Config.ForwardKind switch
    {
        ForwardKind.Local => $"本地 {Config.LocalBindPort} → {ShortTarget()}",
        ForwardKind.Remote => $"远程 {Config.RemoteBindPort} → {ShortTarget()}",
        ForwardKind.Dynamic => $"SOCKS5 {Config.LocalBindAddress}:{Config.LocalBindPort}",
        _ => "",
    };

    public string PrivateKeyFileName => string.IsNullOrWhiteSpace(Config.PrivateKeyPath)
        ? "未选择私钥文件"
        : Path.GetFileName(Config.PrivateKeyPath);

    public string PasswordHint => IsKeyAuth ? "公钥认证不需要密码。" : "密码使用 DPAPI 加密后保存在本机。";

    public string HostKeyHint
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Config.Host))
            {
                return "填写服务器地址后，首次连接会记录主机密钥。";
            }

            return _knownHosts.TryGet(Config.Host, Config.Port, out var entry)
                ? $"已记录 SHA256:{entry.FingerprintSha256}"
                : "尚未记录主机密钥，首次连接时将自动信任。";
        }
    }

    public TunnelState State => _state;

    public string StateLabel => _state.ToLabel();

    public string StateColor => _state.ToColor();

    public string StatusText => _statusText;

    public string LastError => _lastError;

    public string LastActionError
    {
        get => _lastActionError;
        private set => SetProperty(ref _lastActionError, value);
    }

    public bool IsConnected => _state == TunnelState.Connected;

    public bool IsActive => _state is TunnelState.Connecting or TunnelState.Connected or TunnelState.Reconnecting or TunnelState.Disconnecting;

    public bool CanConnect => _state is TunnelState.Stopped or TunnelState.Faulted;

    public bool CanDisconnect => _state is TunnelState.Connecting or TunnelState.Connected or TunnelState.Reconnecting;

    public string TotpPreview => _totpPreview;

    public string TotpHint => _totpHint;

    public double TotpFraction => _totpFraction;

    public TunnelRuntime Runtime => _runtime;

    public void TryConnect(bool showErrors)
    {
        if (!TunnelValidator.TryValidate(Config, out var error))
        {
            LastActionError = error;
            Log.Warn($"[{Config.Name}] {error}");
            if (showErrors)
            {
                var owner = Application.Current?.MainWindow;
                if (owner is not null && owner.IsVisible)
                {
                    MessageBox.Show(owner, error, "无法连接", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else
                {
                    MessageBox.Show(error, "无法连接", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }

            return;
        }

        LastActionError = "";
        OnPropertyChanged(nameof(HostKeyHint));
        _runtime.Connect();
    }

    public async Task DisconnectAsync()
    {
        try
        {
            await _runtime.DisconnectAsync();
        }
        catch (Exception ex)
        {
            Log.Error($"[{Config.Name}] 断开失败：{ex.Message}");
        }
    }

    public void RefreshTotp()
    {
        if (!HasTotp)
        {
            UpdateTotp("", "", 0);
            return;
        }

        if (!TotpService.TryParseSecret(Config.TotpSecret, out var settings, out var error))
        {
            UpdateTotp("------", error, 0);
            return;
        }

        var code = TotpService.GenerateCode(settings);
        var remaining = TotpService.RemainingSeconds(settings);
        UpdateTotp(TotpService.FormatCode(code), $"{remaining} 秒后刷新", remaining / (double)settings.PeriodSeconds);
    }

    private void UpdateTotp(string preview, string hint, double fraction)
    {
        if (_totpPreview == preview && _totpHint == hint && Math.Abs(_totpFraction - fraction) < 0.0001)
        {
            return;
        }

        _totpPreview = preview;
        _totpHint = hint;
        _totpFraction = fraction;
        OnPropertyChanged(nameof(TotpPreview));
        OnPropertyChanged(nameof(TotpHint));
        OnPropertyChanged(nameof(TotpFraction));
    }

    private void BrowsePrivateKey()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 SSH 私钥文件",
            Filter = "所有文件|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog() == true)
        {
            PrivateKeyPath = dialog.FileName;
        }
    }

    /// <summary>主机密钥库变化后刷新提示文本。</summary>
    public void RefreshHostKeyHint()
    {
        OnPropertyChanged(nameof(HostKeyHint));
    }

    private void RemoveHostKey()
    {
        if (string.IsNullOrWhiteSpace(Config.Host))
        {
            return;
        }

        if (_knownHosts.Remove(Config.Host, Config.Port))
        {
            Log.Info($"[{Config.Name}] 已清除 {Config.Host}:{Config.Port} 的主机密钥记录。");
        }
        else
        {
            Log.Info($"[{Config.Name}] 还没有记录 {Config.Host}:{Config.Port} 的主机密钥。");
        }

        OnPropertyChanged(nameof(HostKeyHint));
    }

    private void OnRuntimeStateChanged(TunnelRuntime runtime)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            ApplyRuntimeState(runtime);
        }
        else
        {
            dispatcher.BeginInvoke(new Action(() => ApplyRuntimeState(runtime)));
        }
    }

    private void ApplyRuntimeState(TunnelRuntime runtime)
    {
        if (_disposed)
        {
            return;
        }

        var stateChanged = _state != runtime.State;
        _state = runtime.State;
        _statusText = runtime.StatusText;
        _lastError = runtime.LastError;

        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StateLabel));
        OnPropertyChanged(nameof(StateColor));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(LastError));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanDisconnect));
        OnPropertyChanged(nameof(HostKeyHint));

        if (stateChanged)
        {
            OnPropertyChanged(nameof(StateLabel));
        }
    }

    private string ShortTarget()
    {
        var target = string.IsNullOrWhiteSpace(Config.TargetHost) ? "?" : Config.TargetHost;
        return $"{target}:{Config.TargetPort}";
    }

    private void Edited()
    {
        LastActionError = "";
        _onEdited(this);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _runtime.StateChanged -= OnRuntimeStateChanged;
        _runtime.Dispose();
    }
}

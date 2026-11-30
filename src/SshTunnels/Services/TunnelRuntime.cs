using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Common;
using SshTunnels.Models;

namespace SshTunnels.Services;

/// <summary>连接前的本地配置/私钥错误：遇到这类错误不再自动重试。</summary>
public sealed class TunnelSetupException : Exception
{
    public TunnelSetupException(string message) : base(message)
    {
    }

    public TunnelSetupException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>
/// 单条隧道的运行实例：负责 SSH 连接、三种端口转发、键盘交互（密码/TOTP）、
/// 主机密钥校验和断线自动重连。一个实例同一时间只维持一条 SSH 连接。
/// </summary>
public sealed class TunnelRuntime : IDisposable
{
    private static readonly Regex OtpPromptPattern = new(
        @"(?i)(verification\s*code|one[-\s]?time|otp|totp|authenticator|2fa|two[-\s]?factor|passcode|verification|token|安全码|验证码|动态码|动态密码|认证码|校验码|两步验证|双重认证)",
        RegexOptions.Compiled);

    private static readonly Regex PasswordPromptPattern = new(
        @"(?i)(password|passphrase|passcode?|密码|口令)",
        RegexOptions.Compiled);

    private static readonly Regex UsernamePromptPattern = new(
        @"(?i)(username|user\s*name|login|account|用户名|账号|登录名)",
        RegexOptions.Compiled);

    private readonly object _sync = new();
    private readonly AppSettings _settings;
    private readonly KnownHostsStore _knownHosts;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private SshClient? _client;
    private ForwardedPort? _port;
    private bool _wanted;
    private bool _disposed;
    private bool _hostKeyRejected;
    private TunnelState _state = TunnelState.Stopped;
    private string _statusText = "未连接";
    private string _lastError = "";
    private DateTimeOffset? _connectedAt;
    private string? _lastTotpCode;

    public TunnelRuntime(TunnelConfig config, KnownHostsStore knownHosts, AppSettings settings)
    {
        Config = config;
        _knownHosts = knownHosts;
        _settings = settings;
    }

    /// <summary>状态或状态描述变化（可能在后台线程触发）。</summary>
    public event Action<TunnelRuntime>? StateChanged;

    public TunnelConfig Config { get; }

    public TunnelState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public string StatusText
    {
        get
        {
            lock (_sync)
            {
                return _statusText;
            }
        }
    }

    public string LastError
    {
        get
        {
            lock (_sync)
            {
                return _lastError;
            }
        }
    }

    public DateTimeOffset? ConnectedAt
    {
        get
        {
            lock (_sync)
            {
                return _connectedAt;
            }
        }
    }

    public bool IsActive
    {
        get
        {
            lock (_sync)
            {
                return _loopTask is { IsCompleted: false };
            }
        }
    }

    public string ForwardSummary => Config.ForwardKind switch
    {
        ForwardKind.Local => $"本地 {Config.LocalBindAddress}:{Config.LocalBindPort} → {Config.TargetHost}:{Config.TargetPort}",
        ForwardKind.Remote => $"远程 {Config.RemoteBindAddress}:{Config.RemoteBindPort} → {Config.TargetHost}:{Config.TargetPort}",
        ForwardKind.Dynamic => $"SOCKS5 {Config.LocalBindAddress}:{Config.LocalBindPort}",
        _ => "",
    };

    public void Connect()
    {
        lock (_sync)
        {
            if (_disposed || _loopTask is { IsCompleted: false })
            {
                return;
            }

            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            _wanted = true;
            _hostKeyRejected = false;
            _lastError = "";
            var token = _cts.Token;
            _loopTask = Task.Run(() => RunLoopAsync(token), CancellationToken.None);
        }
    }

    public async Task DisconnectAsync()
    {
        Task? loop;
        CancellationTokenSource? cts;
        lock (_sync)
        {
            _wanted = false;
            loop = _loopTask;
            cts = _cts;
        }

        if (loop is null || loop.IsCompleted)
        {
            SetState(TunnelState.Stopped, "未连接", clearError: true);
            return;
        }

        SetState(TunnelState.Disconnecting, "正在断开…");

        try
        {
            cts?.Cancel();
        }
        catch
        {
            // 忽略取消异常。
        }

        try
        {
            _client?.Disconnect();
        }
        catch
        {
            // 连接可能尚未建立，忽略。
        }

        try
        {
            await loop.ConfigureAwait(false);
        }
        catch
        {
            // 后台循环内部已记录异常。
        }

        lock (_sync)
        {
            if (ReferenceEquals(_loopTask, loop))
            {
                _loopTask = null;
            }
        }

        SetState(TunnelState.Stopped, "未连接", clearError: true);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var attempt = 0;

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (!IsWanted())
                {
                    break;
                }

                // 自动重连时避免复用刚刚用过的 TOTP 验证码；部分服务器会拒绝重放。
                await WaitForFreshTotpWindowAsync(ct).ConfigureAwait(false);

                SshClient? client = null;
                ForwardedPort? port = null;
                WildcardForwardRelay? relay = null;

                try
                {
                    SetState(
                        TunnelState.Connecting,
                        attempt == 0 ? $"正在连接 {Config.Host}:{Config.Port}…" : $"正在重连（第 {attempt} 次）…",
                        clearError: true);

                    client = BuildClient();
                    lock (_sync)
                    {
                        _client = client;
                    }

                    await Task.Run(client.Connect, CancellationToken.None).ConfigureAwait(false);

                    ct.ThrowIfCancellationRequested();
                    if (!client.IsConnected)
                    {
                        throw new SshConnectionException("SSH 会话未建立。");
                    }

                    port = CreateForwardedPort();
                    client.AddForwardedPort(port);
                    port.Start();
                    relay = StartWildcardRelay(port);

                    lock (_sync)
                    {
                        _port = port;
                        _connectedAt = DateTimeOffset.Now;
                    }

                    attempt = 0;
                    SetState(TunnelState.Connected, "已连接 · " + ForwardSummary, clearError: true);
                    Log.Info($"[{Config.Name}] 已连接 {Config.Username}@{Config.Host}:{Config.Port}；{ForwardSummary}");

                    await WaitForDisconnectAsync(client, ct).ConfigureAwait(false);

                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }

                    lock (_sync)
                    {
                        _lastError = "SSH 连接已断开";
                        _connectedAt = null;
                    }

                    Log.Warn($"[{Config.Name}] SSH 连接已断开。");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }

                    var message = DescribeException(ex);
                    lock (_sync)
                    {
                        _lastError = message;
                        _connectedAt = null;
                    }

                    Log.Error($"[{Config.Name}] 连接失败：{message}");

                    if (IsFatal(ex))
                    {
                        lock (_sync)
                        {
                            _wanted = false;
                        }

                        SetState(TunnelState.Faulted, message);
                        break;
                    }
                }
                finally
                {
                    lock (_sync)
                    {
                        if (ReferenceEquals(_client, client))
                        {
                            _client = null;
                        }

                        if (ReferenceEquals(_port, port))
                        {
                            _port = null;
                        }
                    }

                    relay?.Dispose();
                    StopForward(client, port);
                    try { client?.Disconnect(); } catch { }
                    try { client?.Dispose(); } catch { }
                }

                if (!IsWanted() || ct.IsCancellationRequested)
                {
                    break;
                }

                if (!Config.AutoReconnect)
                {
                    lock (_sync)
                    {
                        _wanted = false;
                    }

                    SetState(TunnelState.Faulted, string.IsNullOrEmpty(_lastError) ? "连接已断开（未启用自动重连）" : _lastError);
                    break;
                }

                attempt++;
                var delay = ComputeReconnectDelay(attempt);
                SetState(TunnelState.Reconnecting, $"{FormatDelay(delay)}后重连（第 {attempt} 次）");
                Log.Info($"[{Config.Name}] {FormatDelay(delay)}后尝试第 {attempt} 次重连。");
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 用户主动断开。
        }
        catch (Exception ex)
        {
            Log.Error($"[{Config.Name}] 隧道后台异常：{ex.Message}");
        }
        finally
        {
            var currentState = TunnelState.Stopped;
            lock (_sync)
            {
                _connectedAt = null;
                _wanted = false;
                if (_state != TunnelState.Faulted)
                {
                    _state = TunnelState.Stopped;
                    _statusText = "未连接";
                }

                currentState = _state;
            }

            RaiseStateChanged();
            Log.Info($"[{Config.Name}] 隧道已停止（{currentState.ToLabel()}）。");
        }
    }

    private async Task WaitForFreshTotpWindowAsync(CancellationToken ct)
    {
        if (!Config.HasTotp || string.IsNullOrEmpty(_lastTotpCode))
        {
            return;
        }

        if (!TotpService.TryParseSecret(Config.TotpSecret, out var settings, out _))
        {
            return;
        }

        var currentCode = TotpService.GenerateCode(settings);
        if (!string.Equals(currentCode, _lastTotpCode, StringComparison.Ordinal))
        {
            return;
        }

        var waitSeconds = TotpService.RemainingSeconds(settings);
        if (waitSeconds <= 0 || waitSeconds > settings.PeriodSeconds)
        {
            waitSeconds = settings.PeriodSeconds;
        }

        SetState(
            TunnelState.Reconnecting,
            $"等待新的 TOTP 验证码（{waitSeconds} 秒）…");
        Log.Info($"[{Config.Name}] 自动重连需要使用新的 TOTP 验证码，等待 {waitSeconds} 秒进入下一周期。");

        // 多等 1 秒，避开周期边界。
        await Task.Delay(TimeSpan.FromSeconds(waitSeconds + 1), ct).ConfigureAwait(false);
    }

    private async Task WaitForDisconnectAsync(SshClient client, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!client.IsConnected)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
    }

    private SshClient BuildClient()
    {
        if (!TunnelValidator.TryValidate(Config, out var validationError))
        {
            throw new TunnelSetupException(validationError);
        }

        var methods = new List<AuthenticationMethod>();

        if (Config.UsesPassword)
        {
            if (Config.HasTotp)
            {
                // 仅使用 keyboard-interactive，避免服务器同时看到 password 与
                // keyboard-interactive 两种认证方式后在认证成功时立即断开。
                methods.Add(CreateKeyboardInteractive());
            }
            else if (!string.IsNullOrEmpty(Config.Password))
            {
                methods.Add(new PasswordAuthenticationMethod(Config.Username, Config.Password));
            }
        }
        else
        {
            PrivateKeyFile privateKey;
            try
            {
                privateKey = string.IsNullOrEmpty(Config.PrivateKeyPassphrase)
                    ? new PrivateKeyFile(Config.PrivateKeyPath)
                    : new PrivateKeyFile(Config.PrivateKeyPath, Config.PrivateKeyPassphrase);
            }
            catch (Exception ex)
            {
                throw new TunnelSetupException($"读取私钥失败：{ex.Message}", ex);
            }

            methods.Add(new PrivateKeyAuthenticationMethod(Config.Username, privateKey));

            if (Config.HasTotp)
            {
                methods.Add(CreateKeyboardInteractive());
            }
        }

        if (methods.Count == 0)
        {
            throw new TunnelSetupException("没有可用的认证方式，请填写密码或选择私钥。");
        }

        var connectionInfo = new ConnectionInfo(Config.Host, Config.Port, Config.Username, methods.ToArray())
        {
            Timeout = TimeSpan.FromSeconds(15),
        };

        var client = new SshClient(connectionInfo)
        {
            KeepAliveInterval = Config.KeepAliveSeconds > 0
                ? TimeSpan.FromSeconds(Config.KeepAliveSeconds)
                : Timeout.InfiniteTimeSpan,
        };

        client.HostKeyReceived += OnHostKeyReceived;
        client.ErrorOccurred += OnClientError;
        return client;
    }

    private KeyboardInteractiveAuthenticationMethod CreateKeyboardInteractive()
    {
        var method = new KeyboardInteractiveAuthenticationMethod(Config.Username);
        method.AuthenticationPrompt += OnAuthenticationPrompt;
        return method;
    }

    private void OnAuthenticationPrompt(object? sender, AuthenticationPromptEventArgs e)
    {
        try
        {
            foreach (var prompt in e.Prompts)
            {
                var request = prompt.Request ?? "";
                var response = ResolvePrompt(request);
                prompt.Response = response;
                Log.Info($"[{Config.Name}] 键盘交互提示“{Shorten(request, 60)}”：{(string.IsNullOrEmpty(response) ? "无可用应答" : "已自动应答")}");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[{Config.Name}] 处理键盘交互失败：{ex.Message}");
        }
    }

    private string ResolvePrompt(string request)
    {
        if (OtpPromptPattern.IsMatch(request))
        {
            var code = TryGetTotpCode();
            if (!string.IsNullOrEmpty(code))
            {
                return code;
            }
        }

        if (PasswordPromptPattern.IsMatch(request))
        {
            return Config.Password;
        }

        if (UsernamePromptPattern.IsMatch(request))
        {
            return Config.Username;
        }

        if (!string.IsNullOrEmpty(Config.Password))
        {
            return Config.Password;
        }

        if (Config.HasTotp)
        {
            return TryGetTotpCode() ?? "";
        }

        return "";
    }

    private string? TryGetTotpCode()
    {
        if (!Config.HasTotp)
        {
            return null;
        }

        if (!TotpService.TryParseSecret(Config.TotpSecret, out var settings, out var error))
        {
            Log.Error($"[{Config.Name}] TOTP 密钥无效：{error}");
            return null;
        }

        var remaining = TotpService.RemainingSeconds(settings);
        if (remaining <= 2)
        {
            Log.Info($"[{Config.Name}] TOTP 即将过期，等待 {remaining} 秒进入新周期。");
            Thread.Sleep(TimeSpan.FromSeconds(remaining));
        }

        var code = TotpService.GenerateCode(settings);
        _lastTotpCode = code;
        Log.Info($"[{Config.Name}] 已生成 TOTP 验证码（剩余 {TotpService.RemainingSeconds(settings)} 秒）。");
        return code;
    }

    private void OnHostKeyReceived(object? sender, HostKeyEventArgs e)
    {
        var fingerprint = e.FingerPrintSHA256;

        if (_knownHosts.TryGet(Config.Host, Config.Port, out var known) &&
            !string.IsNullOrWhiteSpace(known.FingerprintSha256))
        {
            if (KnownHostsStore.FingerprintsEqual(known.FingerprintSha256, fingerprint))
            {
                e.CanTrust = true;
                return;
            }

            e.CanTrust = false;
            _hostKeyRejected = true;
            var message = $"主机密钥与记录不一致（{Config.Host}:{Config.Port}），已拒绝连接。请确认服务器是否重装；如无误，可在「自动化」中重置该主机密钥。";
            lock (_sync)
            {
                _lastError = message;
            }

            Log.Error($"[{Config.Name}] {message} 已记录：SHA256:{known.FingerprintSha256}，本次：SHA256:{fingerprint}");
            return;
        }

        if (!_settings.AutoTrustNewHostKeys)
        {
            e.CanTrust = false;
            _hostKeyRejected = true;
            var message = $"首次连接 {Config.Host}:{Config.Port}，但当前未启用“自动信任新主机密钥”。";
            lock (_sync)
            {
                _lastError = message;
            }

            Log.Warn($"[{Config.Name}] {message}");
            return;
        }

        e.CanTrust = true;
        _knownHosts.Store(Config.Host, Config.Port, e.HostKeyName, fingerprint);
        Log.Info($"[{Config.Name}] 首次连接，已信任主机密钥 {e.HostKeyName} SHA256:{fingerprint}");
    }

    private void OnClientError(object? sender, ExceptionEventArgs e)
    {
        if (_disposed || e.Exception is null)
        {
            return;
        }

        Log.Warn($"[{Config.Name}] SSH 会话错误：{e.Exception.Message}");

        if (e.Exception is SshConnectionException connectionException)
        {
            Log.Warn($"[{Config.Name}] SSH 断开原因：{connectionException.DisconnectReason}");
        }

        if (e.Exception.InnerException is not null)
        {
            Log.Warn($"[{Config.Name}] SSH 底层异常：{e.Exception.InnerException.GetType().Name}: {e.Exception.InnerException.Message}");
        }
    }

    private ForwardedPort CreateForwardedPort()
    {
        return Config.ForwardKind switch
        {
            ForwardKind.Local => CreateLocalForwardedPort(),
            ForwardKind.Remote => new ForwardedPortRemote(
                ResolveAddress(Config.RemoteBindAddress, allowAny: true, "远程绑定地址"),
                (uint)Config.RemoteBindPort,
                ResolveAddress(Config.TargetHost, allowAny: false, "目标地址"),
                (uint)Config.TargetPort),
            ForwardKind.Dynamic => CreateDynamicForwardedPort(),
            _ => throw new TunnelSetupException("未知的端口转发类型。"),
        };
    }

    private ForwardedPortLocal CreateLocalForwardedPort()
    {
        var (host, port) = ResolveLocalBind();
        return new ForwardedPortLocal(host, port, Config.TargetHost, (uint)Config.TargetPort);
    }

    private ForwardedPortDynamic CreateDynamicForwardedPort()
    {
        var (host, port) = ResolveLocalBind();
        return new ForwardedPortDynamic(host, port);
    }

    /// <summary>
    /// 解析本地监听地址（本地转发 / 动态转发）。
    /// 通配地址（<c>0.0.0.0</c> / <c>::</c> / <c>*</c>）不能直接交给 SSH.NET：它在启动时对绑定地址调用
    /// Dns.GetHostAddresses，而 .NET 拒绝对通配地址做名字解析。这类地址改为让 SSH.NET 监听
    /// 127.0.0.1 的临时端口（端口 0），再由 <see cref="WildcardForwardRelay"/> 在所有网卡上监听用户端口。
    /// </summary>
    private (string Host, uint Port) ResolveLocalBind()
    {
        if (BindAddress.TryParseWildcard(Config.LocalBindAddress, out _))
        {
            return (IPAddress.Loopback.ToString(), 0);
        }

        return (
            ResolveAddress(Config.LocalBindAddress, allowAny: false, "本地监听地址").ToString(),
            (uint)Config.LocalBindPort);
    }

    /// <summary>通配监听时启动中继；普通监听返回 <see langword="null"/>，由 SSH.NET 自己监听。</summary>
    private WildcardForwardRelay? StartWildcardRelay(ForwardedPort port)
    {
        if (Config.ForwardKind == ForwardKind.Remote
            || !BindAddress.TryParseWildcard(Config.LocalBindAddress, out var wildcard))
        {
            return null;
        }

        var upstreamPort = port switch
        {
            ForwardedPortLocal local => (int)local.BoundPort,
            ForwardedPortDynamic socks => (int)socks.BoundPort,
            _ => 0,
        };

        if (upstreamPort is <= 0 or > 65535)
        {
            throw new TunnelSetupException("SSH.NET 没有返回本地转发端口，无法在通配地址上监听。");
        }

        var relay = new WildcardForwardRelay(
            wildcard,
            Config.LocalBindPort,
            new IPEndPoint(IPAddress.Loopback, upstreamPort));

        try
        {
            relay.Start();
        }
        catch (SocketException ex)
        {
            relay.Dispose();
            throw new TunnelSetupException(
                $"无法在 {Config.LocalBindAddress}:{Config.LocalBindPort} 上监听：{ex.Message}",
                ex);
        }

        Log.Info($"[{Config.Name}] 已在 {Config.LocalBindAddress}:{Config.LocalBindPort} 监听所有网卡（内部转发到 127.0.0.1:{upstreamPort}）。");
        return relay;
    }

    /// <summary>
    /// SSH.NET 的字符串绑定地址构造函数内部调用 Dns.GetHostAddresses，.NET 会拒绝
    /// 0.0.0.0/:: 这类通配地址；这里先解析成 IPAddress，远程转发可保留 Any，本地监听则给出明确提示。
    /// （本地转发的通配地址由 <see cref="ResolveLocalBind"/> + <see cref="WildcardForwardRelay"/> 处理。）
    /// </summary>
    private static IPAddress ResolveAddress(string value, bool allowAny, string fieldLabel)
    {
        value = (value ?? "").Trim();
        if (value.Length == 0)
        {
            throw new TunnelSetupException($"{fieldLabel}不能为空。");
        }

        IPAddress? address = null;
        if (IPAddress.TryParse(value, out var parsed))
        {
            address = parsed;
        }
        else
        {
            try
            {
                var addresses = Dns.GetHostAddresses(value);
                address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                    ?? addresses.FirstOrDefault();
            }
            catch (Exception ex) when (ex is SocketException or ArgumentException)
            {
                throw new TunnelSetupException($"{fieldLabel}无法解析：{value}", ex);
            }
        }

        if (address is null)
        {
            throw new TunnelSetupException($"{fieldLabel}无法解析：{value}");
        }

        if (!allowAny && (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)))
        {
            throw new TunnelSetupException($"{fieldLabel}不能使用 0.0.0.0 或 ::，请填写具体地址。");
        }

        return address;
    }

    private void StopForward(SshClient? client, ForwardedPort? port)
    {
        if (port is null)
        {
            return;
        }

        try { port.Stop(); } catch { }
        try { client?.RemoveForwardedPort(port); } catch { }
        try { port.Dispose(); } catch { }
    }

    private bool IsFatal(Exception exception)
    {
        if (_hostKeyRejected)
        {
            return true;
        }

        var baseException = exception is AggregateException aggregate
            ? aggregate.GetBaseException()
            : exception;

        return baseException switch
        {
            TunnelSetupException => true,
            SshAuthenticationException => true,
            SshException ssh when ssh.InnerException is SshAuthenticationException => true,
            _ => false,
        };
    }

    private string DescribeException(Exception exception)
    {
        lock (_sync)
        {
            if (_hostKeyRejected && !string.IsNullOrWhiteSpace(_lastError))
            {
                return _lastError;
            }
        }

        var baseException = exception is AggregateException aggregate
            ? aggregate.GetBaseException()
            : exception;

        return baseException switch
        {
            TunnelSetupException => baseException.Message,
            SshAuthenticationException => string.IsNullOrWhiteSpace(baseException.Message)
                ? "认证失败：用户名、密码、私钥或 TOTP 不正确。"
                : "认证失败：" + baseException.Message,
            SshOperationTimeoutException => "连接超时：服务器没有在预期时间内响应。",
            SocketException socket => "网络错误：" + socket.Message,
            SshConnectionException connection => "SSH 连接失败：" + connection.Message,
            TimeoutException => "连接超时。",
            _ => "连接失败：" + baseException.Message,
        };
    }

    private TimeSpan ComputeReconnectDelay(int attempt)
    {
        var baseSeconds = Math.Clamp(Config.ReconnectDelaySeconds, 1, 600);
        var exponential = baseSeconds * Math.Pow(1.6, Math.Max(0, attempt - 1));
        var capped = Math.Min(60d, exponential);
        var jitter = 0.9 + (Random.Shared.NextDouble() * 0.2);
        return TimeSpan.FromSeconds(Math.Max(1d, capped * jitter));
    }

    private static string FormatDelay(TimeSpan delay)
    {
        return delay.TotalSeconds < 60
            ? $"{Math.Max(1, (int)Math.Round(delay.TotalSeconds))} 秒"
            : $"{delay.TotalMinutes:0.0} 分钟";
    }

    private static string Shorten(string text, int maxLength)
    {
        var normalized = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return normalized.Length <= maxLength ? normalized : normalized[..maxLength] + "…";
    }

    private bool IsWanted()
    {
        lock (_sync)
        {
            return _wanted && !_disposed;
        }
    }

    private void SetState(TunnelState state, string statusText, bool clearError = false)
    {
        var changed = false;
        lock (_sync)
        {
            changed = _state != state || _statusText != statusText || (clearError && _lastError.Length > 0);
            _state = state;
            _statusText = statusText;
            if (clearError)
            {
                _lastError = "";
            }
        }

        if (changed)
        {
            RaiseStateChanged();
        }
    }

    private void RaiseStateChanged()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            StateChanged?.Invoke(this);
        }
        catch (Exception ex)
        {
            Log.Error($"处理隧道状态变化时出错：{ex.Message}");
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        SshClient? client;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _wanted = false;
            cts = _cts;
            client = _client;
        }

        try { cts?.Cancel(); } catch { }
        try { client?.Disconnect(); } catch { }
        try { client?.Dispose(); } catch { }
        try { cts?.Dispose(); } catch { }
    }
}

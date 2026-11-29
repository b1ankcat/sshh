namespace SshTunnels.Models;

/// <summary>一条可保存的 SSH 端口转发隧道配置（内存中的明文模型）。</summary>
public sealed class TunnelConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "新建隧道";

    // ---- SSH 连接 ----
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string Username { get; set; } = Environment.UserName;
    public AuthMode AuthMode { get; set; } = AuthMode.Password;
    public string Password { get; set; } = "";
    public string PrivateKeyPath { get; set; } = "";
    public string PrivateKeyPassphrase { get; set; } = "";
    public string TotpSecret { get; set; } = "";
    public int TotpDigits { get; set; } = 6;
    public int TotpPeriodSeconds { get; set; } = 30;
    public TotpAlgorithm TotpAlgorithm { get; set; } = TotpAlgorithm.Sha1;

    // ---- 端口转发 ----
    public ForwardKind ForwardKind { get; set; } = ForwardKind.Local;
    public string LocalBindAddress { get; set; } = "127.0.0.1";
    public int LocalBindPort { get; set; } = 8080;
    public string RemoteBindAddress { get; set; } = "127.0.0.1";
    public int RemoteBindPort { get; set; } = 8080;
    public string TargetHost { get; set; } = "127.0.0.1";
    public int TargetPort { get; set; } = 80;

    // ---- 自动化 ----
    public bool AutoConnect { get; set; }
    public bool AutoReconnect { get; set; } = true;
    public int ReconnectDelaySeconds { get; set; } = 5;
    public int KeepAliveSeconds { get; set; } = 30;

    public bool UsesPassword => AuthMode is AuthMode.Password or AuthMode.PasswordAndTotp;
    public bool UsesPublicKey => AuthMode is AuthMode.PublicKey or AuthMode.PublicKeyAndTotp;
    public bool HasTotp => AuthMode is AuthMode.PasswordAndTotp or AuthMode.PublicKeyAndTotp;

    public string DisplayTarget => string.IsNullOrWhiteSpace(Host) ? "未设置服务器" : $"{Username}@{Host}:{Port}";

    public TunnelConfig Clone(bool makeNewId = true) => new()
    {
        Id = makeNewId ? Guid.NewGuid().ToString("N") : Id,
        Name = Name,
        Host = Host,
        Port = Port,
        Username = Username,
        AuthMode = AuthMode,
        Password = Password,
        PrivateKeyPath = PrivateKeyPath,
        PrivateKeyPassphrase = PrivateKeyPassphrase,
        TotpSecret = TotpSecret,
        TotpDigits = TotpDigits,
        TotpPeriodSeconds = TotpPeriodSeconds,
        TotpAlgorithm = TotpAlgorithm,
        ForwardKind = ForwardKind,
        LocalBindAddress = LocalBindAddress,
        LocalBindPort = LocalBindPort,
        RemoteBindAddress = RemoteBindAddress,
        RemoteBindPort = RemoteBindPort,
        TargetHost = TargetHost,
        TargetPort = TargetPort,
        AutoConnect = AutoConnect,
        AutoReconnect = AutoReconnect,
        ReconnectDelaySeconds = ReconnectDelaySeconds,
        KeepAliveSeconds = KeepAliveSeconds,
    };

    public static TunnelConfig CreateDefault(string name = "新建隧道") => new()
    {
        Name = name,
        Host = "",
        Port = 22,
        Username = Environment.UserName,
        AuthMode = AuthMode.Password,
    };
}

/// <summary>config.json 对应的运行时配置。</summary>
public sealed class AppConfig
{
    public List<TunnelConfig> Tunnels { get; set; } = new();
    public AppSettings Settings { get; set; } = new();
}

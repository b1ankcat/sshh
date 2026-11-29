namespace SshTunnels.Models;

/// <summary>SSH 身份认证方式。</summary>
public enum AuthMode
{
    /// <summary>仅密码。</summary>
    Password,
    /// <summary>仅公钥。</summary>
    PublicKey,
    /// <summary>密码 + TOTP 动态验证码。</summary>
    PasswordAndTotp,
    /// <summary>公钥 + TOTP 动态验证码。</summary>
    PublicKeyAndTotp,
}

/// <summary>端口转发类型。</summary>
public enum ForwardKind
{
    /// <summary>本地转发（-L）。</summary>
    Local,
    /// <summary>远程转发（-R）。</summary>
    Remote,
    /// <summary>动态转发 / SOCKS5（-D）。</summary>
    Dynamic,
}

/// <summary>隧道运行状态。</summary>
public enum TunnelState
{
    Stopped,
    Connecting,
    Connected,
    Reconnecting,
    Disconnecting,
    Faulted,
}

/// <summary>TOTP 使用的 HMAC 算法。</summary>
public enum TotpAlgorithm
{
    Sha1,
    Sha256,
    Sha512,
}

public static class EnumLabels
{
    public static string ToLabel(this AuthMode mode) => mode switch
    {
        AuthMode.Password => "密码",
        AuthMode.PublicKey => "公钥",
        AuthMode.PasswordAndTotp => "密码 + TOTP",
        AuthMode.PublicKeyAndTotp => "公钥 + TOTP",
        _ => mode.ToString(),
    };

    public static string ToLabel(this ForwardKind kind) => kind switch
    {
        ForwardKind.Local => "本地转发 (-L)",
        ForwardKind.Remote => "远程转发 (-R)",
        ForwardKind.Dynamic => "动态转发 / SOCKS5 (-D)",
        _ => kind.ToString(),
    };

    public static string ToLabel(this TotpAlgorithm algorithm) => algorithm switch
    {
        TotpAlgorithm.Sha1 => "SHA-1",
        TotpAlgorithm.Sha256 => "SHA-256",
        TotpAlgorithm.Sha512 => "SHA-512",
        _ => algorithm.ToString(),
    };

    public static string ToLabel(this TunnelState state) => state switch
    {
        TunnelState.Stopped => "未连接",
        TunnelState.Connecting => "连接中",
        TunnelState.Connected => "已连接",
        TunnelState.Reconnecting => "重连中",
        TunnelState.Disconnecting => "断开中",
        TunnelState.Faulted => "错误",
        _ => state.ToString(),
    };

    public static string ToColor(this TunnelState state) => state switch
    {
        TunnelState.Stopped => "#94A3B8",
        TunnelState.Connecting => "#3B82F6",
        TunnelState.Connected => "#22C55E",
        TunnelState.Reconnecting => "#F59E0B",
        TunnelState.Disconnecting => "#F59E0B",
        TunnelState.Faulted => "#EF4444",
        _ => "#94A3B8",
    };
}

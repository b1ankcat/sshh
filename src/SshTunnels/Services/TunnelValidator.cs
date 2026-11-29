using System.Net;
using SshTunnels.Models;

namespace SshTunnels.Services;

/// <summary>连接前的本地配置校验，返回可直接展示的中文错误。</summary>
public static class TunnelValidator
{
    public static bool TryValidate(TunnelConfig config, out string error)
    {
        error = "";

        if (string.IsNullOrWhiteSpace(config.Name))
        {
            error = "请填写隧道名称。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(config.Host))
        {
            error = "请填写 SSH 服务器地址。";
            return false;
        }

        if (config.Host.Any(char.IsWhiteSpace))
        {
            error = "SSH 服务器地址不能包含空格。";
            return false;
        }

        if (!IsValidPort(config.Port))
        {
            error = "SSH 端口必须在 1 到 65535 之间。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(config.Username))
        {
            error = "请填写 SSH 用户名。";
            return false;
        }

        if (config.UsesPassword && string.IsNullOrEmpty(config.Password))
        {
            error = "当前认证方式需要填写密码。";
            return false;
        }

        if (config.UsesPublicKey)
        {
            if (string.IsNullOrWhiteSpace(config.PrivateKeyPath))
            {
                error = "当前认证方式需要选择私钥文件。";
                return false;
            }

            if (!File.Exists(config.PrivateKeyPath))
            {
                error = $"找不到私钥文件：{config.PrivateKeyPath}";
                return false;
            }
        }

        if (config.HasTotp && !TotpService.TryParseSecret(config.TotpSecret, out _, out var totpError))
        {
            error = "TOTP 设置无效：" + totpError;
            return false;
        }

        switch (config.ForwardKind)
        {
            case ForwardKind.Local:
                if (string.IsNullOrWhiteSpace(config.LocalBindAddress))
                {
                    error = "请填写本地监听地址。";
                    return false;
                }

                if (!IsValidPort(config.LocalBindPort))
                {
                    error = "本地监听端口必须在 1 到 65535 之间。";
                    return false;
                }

                if (IsWildcardAddress(config.LocalBindAddress))
                {
                    error = "本地监听地址不能使用 0.0.0.0 或 ::，请填写 127.0.0.1 或具体网卡地址。";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(config.TargetHost))
                {
                    error = "请填写转发目标地址。";
                    return false;
                }

                if (IsWildcardAddress(config.TargetHost))
                {
                    error = "转发目标地址不能使用 0.0.0.0 或 ::，请填写具体地址。";
                    return false;
                }

                if (!IsValidPort(config.TargetPort))
                {
                    error = "转发目标端口必须在 1 到 65535 之间。";
                    return false;
                }

                break;

            case ForwardKind.Remote:
                if (string.IsNullOrWhiteSpace(config.RemoteBindAddress))
                {
                    error = "请填写远程监听地址。";
                    return false;
                }

                if (!IsValidPort(config.RemoteBindPort))
                {
                    error = "远程监听端口必须在 1 到 65535 之间。";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(config.TargetHost))
                {
                    error = "请填写本地目标地址。";
                    return false;
                }

                if (IsWildcardAddress(config.TargetHost))
                {
                    error = "本地目标地址不能使用 0.0.0.0 或 ::，请填写具体地址。";
                    return false;
                }

                if (!IsValidPort(config.TargetPort))
                {
                    error = "本地目标端口必须在 1 到 65535 之间。";
                    return false;
                }

                break;

            case ForwardKind.Dynamic:
                if (string.IsNullOrWhiteSpace(config.LocalBindAddress))
                {
                    error = "请填写 SOCKS5 监听地址。";
                    return false;
                }

                if (!IsValidPort(config.LocalBindPort))
                {
                    error = "SOCKS5 监听端口必须在 1 到 65535 之间。";
                    return false;
                }

                if (IsWildcardAddress(config.LocalBindAddress))
                {
                    error = "SOCKS5 监听地址不能使用 0.0.0.0 或 ::，请填写 127.0.0.1 或具体网卡地址。";
                    return false;
                }

                break;
        }

        if (config.ReconnectDelaySeconds is < 1 or > 3600)
        {
            error = "重连间隔必须在 1 到 3600 秒之间。";
            return false;
        }

        if (config.KeepAliveSeconds is < 0 or > 3600)
        {
            error = "KeepAlive 间隔必须在 0 到 3600 秒之间（0 表示关闭）。";
            return false;
        }

        return true;
    }

    private static bool IsWildcardAddress(string host)
    {
        var text = host.Trim();
        if (text.StartsWith('[') && text.EndsWith(']'))
        {
            text = text[1..^1];
        }

        return text is "0.0.0.0" or "::" or "*"
            || (IPAddress.TryParse(text, out var address)
                && (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)));
    }

    private static bool IsValidPort(int port) => port is >= 1 and <= 65535;
}

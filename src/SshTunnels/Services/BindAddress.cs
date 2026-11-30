namespace SshTunnels.Services;

/// <summary>监听地址解析：识别 <c>0.0.0.0</c> / <c>::</c> / <c>*</c> 这类通配地址。</summary>
internal static class BindAddress
{
    /// <summary>
    /// 判断是否为通配地址，并返回与之对应的监听地址（IPv4 任意或 IPv6 任意）。
    /// 支持 <c>0.0.0.0</c>、<c>::</c>、<c>[::]</c>、<c>*</c> 四种写法。
    /// </summary>
    public static bool TryParseWildcard(string? value, out IPAddress address)
    {
        address = IPAddress.None;

        var text = (value ?? "").Trim();
        if (text.Length == 0)
        {
            return false;
        }

        if (text.StartsWith('[') && text.EndsWith(']'))
        {
            text = text[1..^1];
        }

        if (text == "*")
        {
            address = IPAddress.Any;
            return true;
        }

        if (!IPAddress.TryParse(text, out var parsed))
        {
            return false;
        }

        if (!parsed.Equals(IPAddress.Any) && !parsed.Equals(IPAddress.IPv6Any))
        {
            return false;
        }

        address = parsed;
        return true;
    }
}

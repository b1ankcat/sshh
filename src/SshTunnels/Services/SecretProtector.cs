using System.Security.Cryptography;

namespace SshTunnels.Services;

/// <summary>使用 Windows DPAPI（当前用户）加密敏感字段。密文带 dpapi: 前缀。</summary>
public static class SecretProtector
{
    private const string Prefix = "dpapi:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SshTunnels.v1");

    public static string Protect(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            return "";
        }

        try
        {
            var bytes = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(plainText),
                Entropy,
                DataProtectionScope.CurrentUser);
            return Prefix + Convert.ToBase64String(bytes);
        }
        catch (Exception ex)
        {
            Log.Error("加密配置字段失败：" + ex.Message);
            return "";
        }
    }

    public static string Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored))
        {
            return "";
        }

        if (!IsProtected(stored))
        {
            // 不支持早期明文配置：明文值一律拒绝读取，等待用户重新填写。
            Log.Error("检测到不支持的明文敏感字段，已拒绝读取；请在界面中重新填写。");
            return "";
        }

        try
        {
            var bytes = Convert.FromBase64String(stored[Prefix.Length..]);
            var plain = ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex)
        {
            Log.Warn("无法解密配置中的密码字段（可能由其他 Windows 账户保存）：" + ex.Message);
            return "";
        }
    }

    /// <summary>判断字段是否已经是 DPAPI 密文（以 dpapi: 开头）。</summary>
    public static bool IsProtected(string? stored)
        => !string.IsNullOrEmpty(stored) && stored.StartsWith(Prefix, StringComparison.Ordinal);
}

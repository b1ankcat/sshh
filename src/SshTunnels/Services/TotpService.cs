using System.Globalization;
using System.Security.Cryptography;
using SshTunnels.Models;

namespace SshTunnels.Services;

/// <summary>TOTP 参数（支持 otpauth:// 或裸 Base32 密钥）。</summary>
public sealed record TotpSettings(string Secret, int Digits, int PeriodSeconds, TotpAlgorithm Algorithm);

/// <summary>RFC 6238 TOTP 实现，支持 Base32 与 otpauth:// URI。</summary>
public static class TotpService
{
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>解析用户输入，失败时抛出 FormatException（消息可直接展示）。</summary>
    public static TotpSettings ParseSecret(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new FormatException("TOTP 密钥为空。");
        }

        var text = input.Trim();
        if (text.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase))
        {
            return ParseOtpAuthUri(text);
        }

        var normalized = NormalizeBase32(text);
        if (normalized.Length < 8)
        {
            throw new FormatException("TOTP 密钥太短，Base32 至少需要 8 个字符。");
        }

        return new TotpSettings(normalized, 6, 30, TotpAlgorithm.Sha1);
    }

    public static bool TryParseSecret(string? input, out TotpSettings settings, out string error)
    {
        try
        {
            settings = ParseSecret(input);
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            settings = new TotpSettings("", 6, 30, TotpAlgorithm.Sha1);
            error = ex.Message;
            return false;
        }
    }

    private static TotpSettings ParseOtpAuthUri(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            throw new FormatException("otpauth:// 链接格式不正确。");
        }

        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = pair.IndexOf('=');
            var key = index >= 0 ? pair[..index] : pair;
            var value = index >= 0 ? pair[(index + 1)..] : "";
            query[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value.Replace("+", " "));
        }

        if (!query.TryGetValue("secret", out var secret) || string.IsNullOrWhiteSpace(secret))
        {
            throw new FormatException("otpauth:// 链接中缺少 secret 参数。");
        }

        var digits = 6;
        if (query.TryGetValue("digits", out var digitsText) &&
            !int.TryParse(digitsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out digits))
        {
            throw new FormatException("otpauth:// 链接中的 digits 参数无效。");
        }

        var period = 30;
        if (query.TryGetValue("period", out var periodText) &&
            !int.TryParse(periodText, NumberStyles.Integer, CultureInfo.InvariantCulture, out period))
        {
            throw new FormatException("otpauth:// 链接中的 period 参数无效。");
        }

        var algorithm = TotpAlgorithm.Sha1;
        if (query.TryGetValue("algorithm", out var algorithmText) &&
            !Enum.TryParse(algorithmText.Replace("-", ""), ignoreCase: true, out algorithm))
        {
            throw new FormatException("otpauth:// 链接中的 algorithm 参数无效（支持 SHA1/SHA256/SHA512）。");
        }

        ValidateParameters(digits, period);
        return new TotpSettings(NormalizeBase32(secret), digits, period, algorithm);
    }

    private static void ValidateParameters(int digits, int period)
    {
        if (digits is < 6 or > 8)
        {
            throw new FormatException("TOTP 位数必须为 6、7 或 8。");
        }

        if (period is < 15 or > 120)
        {
            throw new FormatException("TOTP 周期必须在 15 到 120 秒之间。");
        }
    }

    public static string NormalizeBase32(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch) || ch == '-' || ch == '_')
            {
                continue;
            }

            var upper = char.ToUpperInvariant(ch);
            if (upper == '=')
            {
                continue;
            }

            if (!Base32Alphabet.Contains(upper))
            {
                throw new FormatException($"TOTP 密钥包含无效字符：“{ch}”。只应包含 Base32 字符 A-Z 和 2-7。");
            }

            builder.Append(upper);
        }

        var result = builder.ToString();
        if (result.Length == 0)
        {
            throw new FormatException("TOTP 密钥为空。");
        }

        return result;
    }

    public static byte[] Base32Decode(string text)
    {
        var normalized = NormalizeBase32(text);
        var output = new List<byte>(normalized.Length * 5 / 8);
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var ch in normalized)
        {
            var value = Base32Alphabet.IndexOf(ch);
            if (value < 0)
            {
                throw new FormatException($"无效的 Base32 字符：“{ch}”。");
            }

            buffer = (buffer << 5) | value;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bitsLeft -= 8;
                output.Add((byte)((buffer >> bitsLeft) & 0xFF));
            }
        }

        return output.ToArray();
    }

    /// <summary>生成当前时间对应的动态验证码。</summary>
    public static string GenerateCode(TotpSettings settings, DateTimeOffset? at = null)
    {
        return GenerateCode(settings.Secret, settings.Digits, settings.PeriodSeconds, settings.Algorithm, at);
    }

    public static string GenerateCode(
        string secret,
        int digits = 6,
        int periodSeconds = 30,
        TotpAlgorithm algorithm = TotpAlgorithm.Sha1,
        DateTimeOffset? at = null)
    {
        ValidateParameters(digits, periodSeconds);

        var key = Base32Decode(secret);
        if (key.Length == 0)
        {
            throw new FormatException("TOTP 密钥为空。");
        }

        var unixTime = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var counter = unixTime / periodSeconds;
        var counterBytes = new byte[8];
        for (var i = 7; i >= 0; i--)
        {
            counterBytes[i] = (byte)(counter & 0xFF);
            counter >>= 8;
        }

        using HMAC hmac = algorithm switch
        {
            TotpAlgorithm.Sha256 => new HMACSHA256(key),
            TotpAlgorithm.Sha512 => new HMACSHA512(key),
            _ => new HMACSHA1(key),
        };

        var hash = hmac.ComputeHash(counterBytes);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
                   | ((hash[offset + 1] & 0xFF) << 16)
                   | ((hash[offset + 2] & 0xFF) << 8)
                   | (hash[offset + 3] & 0xFF);

        var modulo = (int)Math.Pow(10, digits);
        var code = binary % modulo;
        return code.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
    }

    /// <summary>当前窗口剩余秒数（1..周期）。</summary>
    public static int RemainingSeconds(TotpSettings settings, DateTimeOffset? at = null)
    {
        var unixTime = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var elapsed = (int)(unixTime % settings.PeriodSeconds);
        return settings.PeriodSeconds - elapsed;
    }

    /// <summary>为了便于阅读，把 6 位码显示成 123 456。</summary>
    public static string FormatCode(string code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return "";
        }

        var split = (code.Length + 1) / 2;
        return code[..split] + " " + code[split..];
    }
}

using System.Text;
using SshTunnels.Models;
using SshTunnels.Services;

namespace SshTunnels.Tests;

public sealed class TotpServiceTests
{
    // RFC 6238 附录 B 的时间点与 8 位结果（SHA-1）。
    [Theory]
    [InlineData(59L, "94287082")]
    [InlineData(1111111109L, "07081804")]
    [InlineData(1111111111L, "14050471")]
    [InlineData(1234567890L, "89005924")]
    [InlineData(2000000000L, "69279037")]
    [InlineData(20000000000L, "65353130")]
    public void GenerateCode_MatchesRfc6238Sha1(long unixSeconds, string expected)
    {
        var secret = ToBase32(Encoding.ASCII.GetBytes("12345678901234567890"));

        var code = TotpService.GenerateCode(
            secret,
            digits: 8,
            periodSeconds: 30,
            algorithm: TotpAlgorithm.Sha1,
            at: DateTimeOffset.FromUnixTimeSeconds(unixSeconds));

        Assert.Equal(expected, code);
    }

    [Theory]
    [InlineData(TotpAlgorithm.Sha256, "12345678901234567890123456789012", 59L, "46119246")]
    [InlineData(TotpAlgorithm.Sha256, "12345678901234567890123456789012", 1111111109L, "68084774")]
    [InlineData(TotpAlgorithm.Sha512, "1234567890123456789012345678901234567890123456789012345678901234", 59L, "90693936")]
    [InlineData(TotpAlgorithm.Sha512, "1234567890123456789012345678901234567890123456789012345678901234", 20000000000L, "47863826")]
    public void GenerateCode_MatchesRfc6238Sha2(TotpAlgorithm algorithm, string rawSecret, long unixSeconds, string expected)
    {
        var code = TotpService.GenerateCode(
            ToBase32(Encoding.ASCII.GetBytes(rawSecret)),
            digits: 8,
            periodSeconds: 30,
            algorithm: algorithm,
            at: DateTimeOffset.FromUnixTimeSeconds(unixSeconds));

        Assert.Equal(expected, code);
    }

    [Fact]
    public void ParseSecret_NormalizesSpacesHyphensAndCase()
    {
        var settings = TotpService.ParseSecret("jbsw y3dp-ehpk 3pxp");

        Assert.Equal("JBSWY3DPEHPK3PXP", settings.Secret);
        Assert.Equal(6, settings.Digits);
        Assert.Equal(30, settings.PeriodSeconds);
        Assert.Equal(TotpAlgorithm.Sha1, settings.Algorithm);
    }

    [Fact]
    public void ParseSecret_ReadsOtpAuthUri()
    {
        var settings = TotpService.ParseSecret(
            "otpauth://totp/Example:alice?secret=JBSWY3DPEHPK3PXP&digits=8&period=60&algorithm=SHA256");

        Assert.Equal("JBSWY3DPEHPK3PXP", settings.Secret);
        Assert.Equal(8, settings.Digits);
        Assert.Equal(60, settings.PeriodSeconds);
        Assert.Equal(TotpAlgorithm.Sha256, settings.Algorithm);
    }

    [Theory]
    [InlineData("JBSWY3DPEHPK3PXP1")]
    [InlineData("NOT-BASE32!")]
    [InlineData("")]
    public void ParseSecret_RejectsInvalidInput(string input)
    {
        Assert.Throws<FormatException>(() => TotpService.ParseSecret(input));
    }

    [Fact]
    public void TryParseSecret_ReturnsReadableError()
    {
        Assert.False(TotpService.TryParseSecret("abc", out _, out var error));
        Assert.Contains("Base32", error);
    }

    [Fact]
    public void RemainingSeconds_ReportsCurrentWindow()
    {
        var settings = new TotpSettings("JBSWY3DPEHPK3PXP", 6, 30, TotpAlgorithm.Sha1);

        Assert.Equal(20, TotpService.RemainingSeconds(settings, DateTimeOffset.FromUnixTimeSeconds(10)));
        Assert.Equal(30, TotpService.RemainingSeconds(settings, DateTimeOffset.FromUnixTimeSeconds(0)));
        Assert.Equal(1, TotpService.RemainingSeconds(settings, DateTimeOffset.FromUnixTimeSeconds(29)));
    }

    [Theory]
    [InlineData("123456", "123 456")]
    [InlineData("12345678", "1234 5678")]
    [InlineData("", "")]
    public void FormatCode_SplitsForReadability(string code, string expected)
    {
        Assert.Equal(expected, TotpService.FormatCode(code));
    }

    private static string ToBase32(byte[] data)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var builder = new StringBuilder((data.Length * 8 + 4) / 5);
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var value in data)
        {
            buffer = (buffer << 8) | value;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                bitsLeft -= 5;
                builder.Append(alphabet[(buffer >> bitsLeft) & 0x1F]);
            }
        }

        if (bitsLeft > 0)
        {
            builder.Append(alphabet[(buffer << (5 - bitsLeft)) & 0x1F]);
        }

        return builder.ToString();
    }
}

using SshTunnels.Models;
using SshTunnels.Services;

namespace SshTunnels.Tests;

public sealed class TunnelValidatorTests
{
    [Fact]
    public void ValidConfiguration_Passes()
    {
        var config = CreateValid();
        Assert.True(TunnelValidator.TryValidate(config, out var error), error);
        Assert.Equal("", error);
    }

    [Fact]
    public void MissingHost_IsRejected()
    {
        var config = CreateValid();
        config.Host = " ";

        Assert.False(TunnelValidator.TryValidate(config, out var error));
        Assert.Contains("服务器地址", error);
    }

    [Fact]
    public void MissingPassword_IsRejectedForPasswordMode()
    {
        var config = CreateValid();
        config.Password = "";

        Assert.False(TunnelValidator.TryValidate(config, out var error));
        Assert.Contains("密码", error);
    }

    [Fact]
    public void MissingPrivateKeyFile_IsRejected()
    {
        var config = CreateValid();
        config.AuthMode = AuthMode.PublicKey;
        config.PrivateKeyPath = Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N"));

        Assert.False(TunnelValidator.TryValidate(config, out var error));
        Assert.Contains("找不到私钥文件", error);
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("[::]")]
    [InlineData("*")]
    public void WildcardLocalBindAddress_IsAcceptedForLocalForward(string address)
    {
        var config = CreateValid();
        config.ForwardKind = ForwardKind.Local;
        config.LocalBindAddress = address;

        Assert.True(TunnelValidator.TryValidate(config, out var error), error);
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("*")]
    public void WildcardLocalBindAddress_IsAcceptedForDynamicForward(string address)
    {
        var config = CreateValid();
        config.ForwardKind = ForwardKind.Dynamic;
        config.LocalBindAddress = address;

        Assert.True(TunnelValidator.TryValidate(config, out var error), error);
    }

    [Fact]
    public void WildcardTargetAddress_IsRejected()
    {
        var config = CreateValid();
        config.TargetHost = "0.0.0.0";

        Assert.False(TunnelValidator.TryValidate(config, out var error));
        Assert.Contains("目标地址", error);
    }

    [Fact]
    public void RemoteForward_AllowsWildcardBindAddress()
    {
        var config = CreateValid();
        config.ForwardKind = ForwardKind.Remote;
        config.RemoteBindAddress = "0.0.0.0";
        config.TargetHost = "127.0.0.1";

        Assert.True(TunnelValidator.TryValidate(config, out var error), error);
    }

    [Fact]
    public void InvalidTotpSecret_IsRejected()
    {
        var config = CreateValid();
        config.AuthMode = AuthMode.PasswordAndTotp;
        config.TotpSecret = "not base32!";

        Assert.False(TunnelValidator.TryValidate(config, out var error));
        Assert.Contains("TOTP", error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public void InvalidPort_IsRejected(int port)
    {
        var config = CreateValid();
        config.LocalBindPort = port;

        Assert.False(TunnelValidator.TryValidate(config, out var error));
        Assert.Contains("端口", error);
    }

    private static TunnelConfig CreateValid()
    {
        var config = TunnelConfig.CreateDefault("测试");
        config.Host = "127.0.0.1";
        config.Port = 2222;
        config.Username = "alice";
        config.Password = "secret";
        config.AuthMode = AuthMode.Password;
        config.ForwardKind = ForwardKind.Local;
        config.LocalBindAddress = "127.0.0.1";
        config.LocalBindPort = 18081;
        config.TargetHost = "127.0.0.1";
        config.TargetPort = 18080;
        return config;
    }
}

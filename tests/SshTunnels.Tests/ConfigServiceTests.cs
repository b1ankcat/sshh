using SshTunnels.Models;
using SshTunnels.Services;

namespace SshTunnels.Tests;

public sealed class ConfigServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "sshh-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Save_EncryptsSecrets_AndLoadRestoresThem()
    {
        var service = new ConfigService(_directory);
        var config = new AppConfig();
        config.Settings.MinimizeToTrayOnClose = false;
        config.Settings.ShowLogPanel = true;

        var tunnel = TunnelConfig.CreateDefault("测试隧道");
        tunnel.Host = "example.com";
        tunnel.Port = 2222;
        tunnel.Username = "alice";
        tunnel.AuthMode = AuthMode.PasswordAndTotp;
        tunnel.Password = "P@ssw0rd!";
        tunnel.TotpSecret = "JBSWY3DPEHPK3PXP";
        tunnel.TotpDigits = 8;
        tunnel.TotpPeriodSeconds = 60;
        tunnel.TotpAlgorithm = TotpAlgorithm.Sha256;
        tunnel.ForwardKind = ForwardKind.Dynamic;
        tunnel.LocalBindPort = 18082;
        tunnel.AutoConnect = true;
        tunnel.KeepAliveSeconds = 45;
        config.Tunnels.Add(tunnel);

        Assert.True(service.Save(config), service.LastError);

        var json = File.ReadAllText(service.ConfigPath);
        Assert.Contains("dpapi:", json);
        Assert.DoesNotContain("P@ssw0rd!", json);
        Assert.DoesNotContain("JBSWY3DPEHPK3PXP", json);
        Assert.False(File.Exists(service.ConfigPath + ".tmp"));

        var loaded = service.Load();
        var restored = Assert.Single(loaded.Tunnels);
        Assert.Equal(tunnel.Id, restored.Id);
        Assert.Equal("测试隧道", restored.Name);
        Assert.Equal("example.com", restored.Host);
        Assert.Equal(2222, restored.Port);
        Assert.Equal("alice", restored.Username);
        Assert.Equal(AuthMode.PasswordAndTotp, restored.AuthMode);
        Assert.Equal("P@ssw0rd!", restored.Password);
        Assert.Equal("JBSWY3DPEHPK3PXP", restored.TotpSecret);
        Assert.Equal(8, restored.TotpDigits);
        Assert.Equal(60, restored.TotpPeriodSeconds);
        Assert.Equal(TotpAlgorithm.Sha256, restored.TotpAlgorithm);
        Assert.Equal(ForwardKind.Dynamic, restored.ForwardKind);
        Assert.Equal(18082, restored.LocalBindPort);
        Assert.True(restored.AutoConnect);
        Assert.Equal(45, restored.KeepAliveSeconds);
        Assert.False(loaded.Settings.MinimizeToTrayOnClose);
        Assert.True(loaded.Settings.ShowLogPanel);
    }

    [Fact]
    public void Save_BacksUpPreviousConfig()
    {
        var service = new ConfigService(_directory);
        var config = new AppConfig();
        config.Tunnels.Add(TunnelConfig.CreateDefault("第一次"));

        Assert.True(service.Save(config), service.LastError);
        config.Tunnels[0].Name = "第二次";
        Assert.True(service.Save(config), service.LastError);

        Assert.True(File.Exists(service.ConfigPath + ".bak"));
        Assert.Contains("第一次", File.ReadAllText(service.ConfigPath + ".bak"));
    }

    [Fact]
    public void Load_WithBrokenJson_ReturnsEmptyAndBacksUp()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "config.json");
        File.WriteAllText(path, "{ this is not json");

        var service = new ConfigService(_directory);
        var config = service.Load();

        Assert.Empty(config.Tunnels);
        Assert.NotNull(service.LastError);
        Assert.NotEmpty(Directory.GetFiles(_directory, "config.broken-*.json"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch
        {
            // 测试清理失败不影响结果。
        }
    }
}

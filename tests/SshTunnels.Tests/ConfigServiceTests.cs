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
    public void Load_RejectsLegacyPlaintextSecrets_AndClearsThemFromDisk()
    {
        Directory.CreateDirectory(_directory);
        var legacyJson = LegacyConfigJson();
        var path = Path.Combine(_directory, "config.json");
        File.WriteAllText(path, legacyJson);
        File.WriteAllText(path + ".bak", legacyJson);
        File.WriteAllText(Path.Combine(_directory, "config.broken-20260101-000000.json"), legacyJson);

        var service = new ConfigService(_directory);
        var loaded = service.Load();

        var tunnel = Assert.Single(loaded.Tunnels);
        Assert.Empty(tunnel.Password);
        Assert.Empty(tunnel.TotpSecret);

        var migrated = File.ReadAllText(service.ConfigPath);
        Assert.DoesNotContain("LegacyPass!", migrated);
        Assert.DoesNotContain("JBSWY3DPEHPK3PXP", migrated);
        Assert.False(File.Exists(path + ".bak"));
        Assert.Empty(Directory.GetFiles(_directory, "config.broken-*.json"));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Save_WithLegacyPlaintextPreviousConfig_DoesNotKeepPlaintextBackup()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "config.json");
        File.WriteAllText(path, LegacyConfigJson());

        var service = new ConfigService(_directory);
        var config = new AppConfig();
        config.Tunnels.Add(TunnelConfig.CreateDefault("新配置"));

        Assert.True(service.Save(config), service.LastError);
        Assert.False(File.Exists(path + ".bak"));
        Assert.DoesNotContain("LegacyPass!", File.ReadAllText(service.ConfigPath));
    }

    private static string LegacyConfigJson() =>
        """
        {
          "version": 1,
          "settings": {},
          "tunnels": [
            {
              "id": "legacy1",
              "name": "旧版明文隧道",
              "host": "legacy.example.com",
              "port": 22,
              "username": "bob",
              "authMode": "PasswordAndTotp",
              "password": "LegacyPass!",
              "privateKeyPassphrase": "LegacyKeyPass!",
              "totpSecret": "JBSWY3DPEHPK3PXP",
              "totpDigits": 6,
              "totpPeriodSeconds": 30,
              "totpAlgorithm": "Sha1",
              "forwardKind": "Local",
              "localBindAddress": "127.0.0.1",
              "localBindPort": 8080,
              "remoteBindAddress": "127.0.0.1",
              "remoteBindPort": 8080,
              "targetHost": "127.0.0.1",
              "targetPort": 80,
              "autoConnect": false,
              "autoReconnect": true,
              "reconnectDelaySeconds": 5,
              "keepAliveSeconds": 30
            }
          ]
        }
        """;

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
        var backups = Directory.GetFiles(_directory, "config.broken-*.json.dpapi");
        Assert.NotEmpty(backups);
        Assert.StartsWith("dpapi:", File.ReadAllText(backups[0]));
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

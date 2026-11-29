using System.Text.Encodings.Web;
using SshTunnels.Models;

namespace SshTunnels.Services;

/// <summary>
/// config.json 的读写。敏感字段（密码、私钥口令、TOTP 密钥）保存时用 DPAPI 加密，
/// 文件整体放在 %AppData%\SshTunnels 下。
/// </summary>
public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public ConfigService(string? dataDirectory = null)
    {
        DataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SshTunnels")
            : dataDirectory;
        LogDirectory = Path.Combine(DataDirectory, "logs");
    }

    public string DataDirectory { get; }

    public string ConfigPath => Path.Combine(DataDirectory, "config.json");

    public string KnownHostsPath => Path.Combine(DataDirectory, "known_hosts.json");

    public string LogDirectory { get; }

    /// <summary>最近一次加载/保存的警告信息（用于状态栏提示）。</summary>
    public string? LastError { get; private set; }

    public AppConfig Load()
    {
        LastError = null;

        try
        {
            if (!File.Exists(ConfigPath))
            {
                var fresh = new AppConfig();
                Save(fresh);
                return fresh;
            }

            var json = File.ReadAllText(ConfigPath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new AppConfig();
            }

            var file = JsonSerializer.Deserialize<ConfigFile>(json, JsonOptions) ?? new ConfigFile();
            var config = ToRuntime(file);
            Log.Info($"已加载配置：{config.Tunnels.Count} 条隧道。");
            return config;
        }
        catch (Exception ex)
        {
            LastError = "读取配置失败：" + ex.Message;
            Log.Error($"读取配置失败：{ex.Message}");
            BackupBrokenConfig();
            return new AppConfig();
        }
    }

    public bool Save(AppConfig config)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            var file = ToDto(config);
            var json = JsonSerializer.Serialize(file, JsonOptions);
            var temp = ConfigPath + ".tmp";
            File.WriteAllText(temp, json, Utf8NoBom);

            if (File.Exists(ConfigPath))
            {
                try
                {
                    File.Copy(ConfigPath, ConfigPath + ".bak", overwrite: true);
                }
                catch
                {
                    // 备份失败不影响保存。
                }
            }

            File.Move(temp, ConfigPath, overwrite: true);
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            LastError = "保存配置失败：" + ex.Message;
            Log.Error($"保存配置失败：{ex.Message}");
            return false;
        }
    }

    private void BackupBrokenConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var backup = Path.Combine(DataDirectory, $"config.broken-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                File.Copy(ConfigPath, backup, overwrite: true);
                Log.Warn("已把损坏的配置文件备份到：" + backup);
            }
        }
        catch
        {
            // 忽略备份失败。
        }
    }

    private static AppConfig ToRuntime(ConfigFile file)
    {
        var config = new AppConfig();
        var settings = file.Settings;
        if (settings is not null)
        {
            config.Settings = new AppSettings
            {
                MinimizeToTrayOnClose = settings.MinimizeToTrayOnClose,
                MinimizeToTrayOnMinimize = settings.MinimizeToTrayOnMinimize,
                ShowNotifications = settings.ShowNotifications,
                AutoTrustNewHostKeys = settings.AutoTrustNewHostKeys,
                ShowLogPanel = settings.ShowLogPanel,
            };
        }

        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dto in file.Tunnels ?? new List<TunnelDto>())
        {
            if (dto is null)
            {
                continue;
            }

            var tunnel = new TunnelConfig
            {
                Id = string.IsNullOrWhiteSpace(dto.Id) ? Guid.NewGuid().ToString("N") : dto.Id.Trim(),
                Name = string.IsNullOrWhiteSpace(dto.Name) ? "未命名隧道" : dto.Name.Trim(),
                Host = dto.Host?.Trim() ?? "",
                Port = dto.Port,
                Username = dto.Username?.Trim() ?? "",
                AuthMode = ParseEnum(dto.AuthMode, AuthMode.Password),
                Password = SecretProtector.Unprotect(dto.Password),
                PrivateKeyPath = dto.PrivateKeyPath?.Trim() ?? "",
                PrivateKeyPassphrase = SecretProtector.Unprotect(dto.PrivateKeyPassphrase),
                TotpSecret = SecretProtector.Unprotect(dto.TotpSecret),
                TotpDigits = dto.TotpDigits,
                TotpPeriodSeconds = dto.TotpPeriodSeconds,
                TotpAlgorithm = ParseEnum(dto.TotpAlgorithm, TotpAlgorithm.Sha1),
                ForwardKind = ParseEnum(dto.ForwardKind, ForwardKind.Local),
                LocalBindAddress = string.IsNullOrWhiteSpace(dto.LocalBindAddress) ? "127.0.0.1" : dto.LocalBindAddress.Trim(),
                LocalBindPort = dto.LocalBindPort,
                RemoteBindAddress = string.IsNullOrWhiteSpace(dto.RemoteBindAddress) ? "127.0.0.1" : dto.RemoteBindAddress.Trim(),
                RemoteBindPort = dto.RemoteBindPort,
                TargetHost = string.IsNullOrWhiteSpace(dto.TargetHost) ? "127.0.0.1" : dto.TargetHost.Trim(),
                TargetPort = dto.TargetPort,
                AutoConnect = dto.AutoConnect,
                AutoReconnect = dto.AutoReconnect,
                ReconnectDelaySeconds = dto.ReconnectDelaySeconds,
                KeepAliveSeconds = dto.KeepAliveSeconds,
            };

            if (!usedIds.Add(tunnel.Id))
            {
                tunnel.Id = Guid.NewGuid().ToString("N");
                usedIds.Add(tunnel.Id);
            }

            config.Tunnels.Add(tunnel);
        }

        return config;
    }

    private static ConfigFile ToDto(AppConfig config)
    {
        var settings = config.Settings ?? new AppSettings();
        return new ConfigFile
        {
            Version = 1,
            Settings = new SettingsDto
            {
                MinimizeToTrayOnClose = settings.MinimizeToTrayOnClose,
                MinimizeToTrayOnMinimize = settings.MinimizeToTrayOnMinimize,
                ShowNotifications = settings.ShowNotifications,
                AutoTrustNewHostKeys = settings.AutoTrustNewHostKeys,
                ShowLogPanel = settings.ShowLogPanel,
            },
            Tunnels = config.Tunnels.Select(tunnel => new TunnelDto
            {
                Id = tunnel.Id,
                Name = tunnel.Name,
                Host = tunnel.Host,
                Port = tunnel.Port,
                Username = tunnel.Username,
                AuthMode = tunnel.AuthMode.ToString(),
                Password = SecretProtector.Protect(tunnel.Password),
                PrivateKeyPath = tunnel.PrivateKeyPath,
                PrivateKeyPassphrase = SecretProtector.Protect(tunnel.PrivateKeyPassphrase),
                TotpSecret = SecretProtector.Protect(tunnel.TotpSecret),
                TotpDigits = tunnel.TotpDigits,
                TotpPeriodSeconds = tunnel.TotpPeriodSeconds,
                TotpAlgorithm = tunnel.TotpAlgorithm.ToString(),
                ForwardKind = tunnel.ForwardKind.ToString(),
                LocalBindAddress = tunnel.LocalBindAddress,
                LocalBindPort = tunnel.LocalBindPort,
                RemoteBindAddress = tunnel.RemoteBindAddress,
                RemoteBindPort = tunnel.RemoteBindPort,
                TargetHost = tunnel.TargetHost,
                TargetPort = tunnel.TargetPort,
                AutoConnect = tunnel.AutoConnect,
                AutoReconnect = tunnel.AutoReconnect,
                ReconnectDelaySeconds = tunnel.ReconnectDelaySeconds,
                KeepAliveSeconds = tunnel.KeepAliveSeconds,
            }).ToList(),
        };
    }

    private static TEnum ParseEnum<TEnum>(string? value, TEnum fallback) where TEnum : struct, Enum
    {
        return Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) ? parsed : fallback;
    }

    private sealed class ConfigFile
    {
        public int Version { get; set; } = 1;
        public SettingsDto? Settings { get; set; } = new();
        public List<TunnelDto>? Tunnels { get; set; } = new();
    }

    private sealed class SettingsDto
    {
        public bool MinimizeToTrayOnClose { get; set; } = true;
        public bool MinimizeToTrayOnMinimize { get; set; } = true;
        public bool ShowNotifications { get; set; } = true;
        public bool AutoTrustNewHostKeys { get; set; } = true;
        public bool ShowLogPanel { get; set; }
    }

    private sealed class TunnelDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; } = "新建隧道";
        public string? Host { get; set; } = "";
        public int Port { get; set; } = 22;
        public string? Username { get; set; } = "";
        public string? AuthMode { get; set; } = "Password";
        public string? Password { get; set; }
        public string? PrivateKeyPath { get; set; }
        public string? PrivateKeyPassphrase { get; set; }
        public string? TotpSecret { get; set; }
        public int TotpDigits { get; set; } = 6;
        public int TotpPeriodSeconds { get; set; } = 30;
        public string? TotpAlgorithm { get; set; } = "Sha1";
        public string? ForwardKind { get; set; } = "Local";
        public string? LocalBindAddress { get; set; } = "127.0.0.1";
        public int LocalBindPort { get; set; } = 8080;
        public string? RemoteBindAddress { get; set; } = "127.0.0.1";
        public int RemoteBindPort { get; set; } = 8080;
        public string? TargetHost { get; set; } = "127.0.0.1";
        public int TargetPort { get; set; } = 80;
        public bool AutoConnect { get; set; }
        public bool AutoReconnect { get; set; } = true;
        public int ReconnectDelaySeconds { get; set; } = 5;
        public int KeepAliveSeconds { get; set; } = 30;
    }
}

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

            if (HasPlaintextSecrets(file, out var plaintextFields))
            {
                // 不再兼容明文密钥：不读取这些值，并把磁盘上的明文替换为加密空值。
                Log.Warn("检测到旧版明文敏感字段（" + string.Join("、", plaintextFields) + "），已按不兼容策略清除，请重新填写。");
                if (SaveCore(config, backupPrevious: false))
                {
                    Log.Warn("旧版明文敏感字段已从配置文件中清除。");
                }
                else
                {
                    Log.Error("旧版明文敏感字段清理失败：" + (LastError ?? "未知错误"));
                }
            }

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

    public bool Save(AppConfig config) => SaveCore(config, backupPrevious: true);

    private bool SaveCore(AppConfig config, bool backupPrevious)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            var file = ToDto(config);
            var json = JsonSerializer.Serialize(file, JsonOptions);
            var temp = ConfigPath + ".tmp";
            File.WriteAllText(temp, json, Utf8NoBom);

            if (backupPrevious && File.Exists(ConfigPath))
            {
                try
                {
                    var previousJson = File.ReadAllText(ConfigPath, Encoding.UTF8);
                    if (ContainsPlaintextSecrets(previousJson))
                    {
                        // 不把旧版明文配置复制成 .bak，避免安全加固后仍留下明文副本。
                        TryDelete(ConfigPath + ".bak");
                        Log.Warn("旧配置含明文敏感字段，已跳过明文备份。");
                    }
                    else
                    {
                        File.Copy(ConfigPath, ConfigPath + ".bak", overwrite: true);
                    }
                }
                catch
                {
                    // 备份失败不影响保存。
                }
            }

            File.Move(temp, ConfigPath, overwrite: true);
            ScrubLegacyPlaintextFiles();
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

    /// <summary>删除旧版遗留的、可能含明文敏感字段的备份文件。</summary>
    private void ScrubLegacyPlaintextFiles()
    {
        try
        {
            var candidates = new List<string> { ConfigPath + ".bak", ConfigPath + ".tmp" };
            try
            {
                candidates.AddRange(Directory.GetFiles(DataDirectory, "config.broken-*.json"));
            }
            catch
            {
                // 目录不存在或不可读时忽略。
            }

            foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                string json;
                try
                {
                    json = File.ReadAllText(path, Encoding.UTF8);
                }
                catch
                {
                    continue;
                }

                // 解析失败时按含敏感信息处理；宁可删除旧备份，也不留下潜在明文。
                if (!ContainsPlaintextSecrets(json))
                {
                    continue;
                }

                try
                {
                    File.Delete(path);
                    Log.Warn("已清理含明文敏感字段的旧备份：" + Path.GetFileName(path));
                }
                catch
                {
                    // 删除失败不影响正常使用。
                }
            }
        }
        catch
        {
            // 清理是尽力而为，不阻断配置保存。
        }
    }

    private static bool ContainsPlaintextSecrets(string json)
    {
        try
        {
            var file = JsonSerializer.Deserialize<ConfigFile>(json, JsonOptions);
            return HasPlaintextSecrets(file, out _);
        }
        catch
        {
            // 无法解析的旧文件可能含明文，安全优先。
            return true;
        }
    }

    private static bool HasPlaintextSecrets(ConfigFile? file, out List<string> fields)
    {
        fields = new List<string>();
        if (file?.Tunnels is null)
        {
            return false;
        }

        foreach (var tunnel in file.Tunnels)
        {
            if (tunnel is null)
            {
                continue;
            }

            if (IsPlaintextSecret(tunnel.Password))
            {
                fields.Add("密码");
            }

            if (IsPlaintextSecret(tunnel.PrivateKeyPassphrase))
            {
                fields.Add("私钥口令");
            }

            if (IsPlaintextSecret(tunnel.TotpSecret))
            {
                fields.Add("TOTP 密钥");
            }
        }

        // 去重，日志中只保留字段名称。
        fields = fields.Distinct().ToList();
        return fields.Count > 0;
    }

    private static bool IsPlaintextSecret(string? value)
        => !string.IsNullOrEmpty(value) && !SecretProtector.IsProtected(value);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 尽力而为。
        }
    }

    private void BackupBrokenConfig()
    {
        try
        {
            if (!File.Exists(ConfigPath))
            {
                return;
            }

            // 损坏配置无法解析字段，只能整文件用 DPAPI 加密备份，避免留下明文副本。
            var raw = File.ReadAllText(ConfigPath, Encoding.UTF8);
            var encrypted = SecretProtector.Protect(raw);
            if (string.IsNullOrEmpty(encrypted))
            {
                Log.Error("损坏配置无法加密，已跳过备份。");
                return;
            }

            var backup = Path.Combine(DataDirectory, $"config.broken-{DateTime.Now:yyyyMMdd-HHmmss}.json.dpapi");
            File.WriteAllText(backup, encrypted, Utf8NoBom);
            Log.Warn("已把损坏的配置文件加密备份到：" + backup);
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

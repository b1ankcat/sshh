using System.Text.Json.Serialization;

namespace SshTunnels.Services;

/// <summary>已信任主机密钥（known_hosts 侧车文件）。</summary>
public sealed class KnownHostEntry
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string KeyType { get; set; } = "";
    public string FingerprintSha256 { get; set; } = "";
    public DateTimeOffset FirstSeen { get; set; } = DateTimeOffset.Now;
}

/// <summary>简单的主机密钥存储，实现 TOFU（首次使用即信任）。</summary>
public sealed class KnownHostsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _sync = new();
    private readonly Dictionary<string, KnownHostEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _path;

    public KnownHostsStore(string path)
    {
        _path = path;
        Load();
    }

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _entries.Count;
            }
        }
    }

    public IReadOnlyList<KnownHostEntry> Entries
    {
        get
        {
            lock (_sync)
            {
                return _entries.Values.OrderBy(e => e.Host).ThenBy(e => e.Port).ToArray();
            }
        }
    }

    public static string MakeKey(string host, int port) => $"{host.Trim().ToLowerInvariant()}:{port}";

    public bool TryGet(string host, int port, out KnownHostEntry entry)
    {
        lock (_sync)
        {
            return _entries.TryGetValue(MakeKey(host, port), out entry!);
        }
    }

    public void Store(string host, int port, string keyType, string fingerprintSha256)
    {
        lock (_sync)
        {
            var key = MakeKey(host, port);
            if (_entries.TryGetValue(key, out var existing))
            {
                existing.KeyType = keyType;
                existing.FingerprintSha256 = fingerprintSha256;
            }
            else
            {
                _entries[key] = new KnownHostEntry
                {
                    Host = host.Trim(),
                    Port = port,
                    KeyType = keyType,
                    FingerprintSha256 = fingerprintSha256,
                    FirstSeen = DateTimeOffset.Now,
                };
            }

            SaveUnlocked();
        }
    }

    public bool Remove(string host, int port)
    {
        lock (_sync)
        {
            if (!_entries.Remove(MakeKey(host, port)))
            {
                return false;
            }

            SaveUnlocked();
            return true;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            SaveUnlocked();
        }
    }

    public static bool FingerprintsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        return NormalizeFingerprint(left) == NormalizeFingerprint(right);
    }

    private static string NormalizeFingerprint(string value)
    {
        var text = value.Trim();
        if (text.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase))
        {
            text = text[7..];
        }

        return text.TrimEnd('=');
    }

    private void Load()
    {
        if (string.IsNullOrWhiteSpace(_path) || !File.Exists(_path))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(_path, Encoding.UTF8);
            var list = JsonSerializer.Deserialize<List<KnownHostEntry>>(json, JsonOptions);
            if (list is null)
            {
                return;
            }

            foreach (var entry in list)
            {
                if (string.IsNullOrWhiteSpace(entry.Host) || entry.Port is < 1 or > 65535)
                {
                    continue;
                }

                _entries[MakeKey(entry.Host, entry.Port)] = entry;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"读取 known_hosts 失败（将重新开始记录）：{ex.Message}");
        }
    }

    private void SaveUnlocked()
    {
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(_entries.Values.ToList(), JsonOptions);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warn("保存 known_hosts 失败：" + ex.Message);
        }
    }
}

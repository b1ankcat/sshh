using System.Globalization;

namespace SshTunnels.Services;

/// <summary>
/// 轻量日志：内存中保留最近若干行供界面展示，同时按天写入日志文件。
/// 所有方法都是线程安全的，可从任意线程调用。
/// </summary>
public static class Log
{
    private const int MaxMemoryLines = 800;
    private static readonly object Sync = new();
    private static readonly List<string> Buffer = new();
    private static string? _filePath;
    private static bool _initialized;

    /// <summary>新增一行日志（已在 UI 线程之外时，订阅者自行调度）。</summary>
    public static event Action<string>? LineAdded;

    public static IReadOnlyList<string> RecentLines
    {
        get
        {
            lock (Sync)
            {
                return Buffer.ToArray();
            }
        }
    }

    public static void Initialize(string logDirectory)
    {
        try
        {
            Directory.CreateDirectory(logDirectory);
            _filePath = Path.Combine(logDirectory, $"app-{DateTime.Now:yyyyMMdd}.log");
            CleanupOldFiles(logDirectory);
            _initialized = true;
        }
        catch
        {
            _initialized = false;
        }
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", "警告：" + message);

    public static void Error(string message) => Write("ERROR", "错误：" + message);

    private static void Write(string level, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var now = DateTime.Now;
        var line = $"[{now:HH:mm:ss}] {message}";

        lock (Sync)
        {
            Buffer.Add(line);
            if (Buffer.Count > MaxMemoryLines)
            {
                Buffer.RemoveRange(0, Buffer.Count - MaxMemoryLines);
            }

            if (_initialized && _filePath is not null)
            {
                try
                {
                    File.AppendAllText(
                        _filePath,
                        $"[{now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}",
                        new UTF8Encoding(false));
                }
                catch
                {
                    // 写日志失败不应影响主流程。
                }
            }
        }

        try
        {
            LineAdded?.Invoke(line);
        }
        catch
        {
            // 订阅者异常不应影响主流程。
        }
    }

    private static void CleanupOldFiles(string directory)
    {
        try
        {
            var cutoff = DateTime.Now.AddDays(-14);
            foreach (var file in Directory.EnumerateFiles(directory, "app-*.log"))
            {
                if (File.GetLastWriteTime(file) < cutoff)
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch
        {
            // 忽略清理失败。
        }
    }

    public static string LevelText(string line) => line;
}

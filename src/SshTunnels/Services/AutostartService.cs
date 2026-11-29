using System.Runtime.InteropServices;

namespace SshTunnels.Services;

/// <summary>
/// 开机自启：在用户「启动」文件夹创建 .lnk 快捷方式。
/// 刻意不使用注册表 Run 项，避免触发系统策略限制。
/// </summary>
public sealed class AutostartService
{
    public const string ShortcutFileName = "SSH 隧道管理器.lnk";

    public string StartupDirectory => Environment.GetFolderPath(Environment.SpecialFolder.Startup);

    public string ShortcutPath => Path.Combine(StartupDirectory, ShortcutFileName);

    public bool IsEnabled()
    {
        try
        {
            return !string.IsNullOrEmpty(StartupDirectory) && File.Exists(ShortcutPath);
        }
        catch
        {
            return false;
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            CreateShortcut();
        }
        else
        {
            RemoveShortcut();
        }
    }

    /// <summary>如果已启用，则把快捷方式刷新为当前程序路径（程序被移动后仍有效）。</summary>
    public void EnsureUpToDate()
    {
        if (IsEnabled())
        {
            CreateShortcut();
        }
    }

    private void CreateShortcut()
    {
        if (string.IsNullOrEmpty(StartupDirectory))
        {
            throw new InvalidOperationException("找不到当前用户的启动文件夹。");
        }

        Directory.CreateDirectory(StartupDirectory);
        var (target, arguments) = ResolveLaunchCommand();

        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new PlatformNotSupportedException("无法创建 WScript.Shell COM 对象，当前系统可能禁用了脚本宿主。");

        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                throw new InvalidOperationException("无法创建 WScript.Shell 实例。");
            }

            dynamic dynamicShell = shell;
            shortcut = dynamicShell.CreateShortcut(ShortcutPath);
            dynamic link = shortcut;
            link.TargetPath = target;
            link.Arguments = arguments;
            link.WorkingDirectory = AppContext.BaseDirectory;
            link.WindowStyle = 7; // 最小化启动；程序本身收到 --autostart 后会直接隐藏在托盘
            link.Description = "SSH 隧道管理器 · 登录 Windows 后自动启动";
            link.IconLocation = ResolveIcon(target);
            link.Save();
        }
        catch (Exception ex) when (ex is not InvalidOperationException and not PlatformNotSupportedException)
        {
            throw new InvalidOperationException("创建开机启动快捷方式失败：" + ex.Message, ex);
        }
        finally
        {
            ReleaseComObject(shortcut);
            ReleaseComObject(shell);
        }
    }

    private void RemoveShortcut()
    {
        try
        {
            if (File.Exists(ShortcutPath))
            {
                File.Delete(ShortcutPath);
            }
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("删除开机启动快捷方式失败：" + ex.Message, ex);
        }
    }

    private static (string Target, string Arguments) ResolveLaunchCommand()
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            throw new InvalidOperationException("无法确定当前程序的可执行文件路径。");
        }

        // 单文件发布时不存在 Assembly.Location；用 BaseDirectory 处理 dotnet SshTunnels.dll 的开发期启动。
        var entryDll = Path.Combine(AppContext.BaseDirectory, "SshTunnels.dll");
        if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase)
            && File.Exists(entryDll))
        {
            return (processPath, $"\"{entryDll}\" --autostart");
        }

        return (processPath, "--autostart");
    }

    private static string ResolveIcon(string target)
    {
        var localIcon = Path.Combine(AppContext.BaseDirectory, "SshTunnels.exe");
        return File.Exists(localIcon) ? localIcon + ",0" : target + ",0";
    }

    private static void ReleaseComObject(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            try
            {
                Marshal.FinalReleaseComObject(value);
            }
            catch
            {
                // 忽略 COM 释放异常。
            }
        }
    }
}

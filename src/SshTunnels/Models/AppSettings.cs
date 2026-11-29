namespace SshTunnels.Models;

/// <summary>全局设置，随 config.json 一起保存。</summary>
public sealed class AppSettings
{
    /// <summary>关闭主窗口时最小化到托盘，而不是退出。</summary>
    public bool MinimizeToTrayOnClose { get; set; } = true;

    /// <summary>最小化窗口时隐藏到托盘。</summary>
    public bool MinimizeToTrayOnMinimize { get; set; } = true;

    /// <summary>显示托盘气泡通知。</summary>
    public bool ShowNotifications { get; set; } = true;

    /// <summary>首次连接某主机时自动信任并记录其密钥（TOFU）。</summary>
    public bool AutoTrustNewHostKeys { get; set; } = true;

    /// <summary>主界面日志面板是否展开。</summary>
    public bool ShowLogPanel { get; set; }

    public AppSettings Clone() => new()
    {
        MinimizeToTrayOnClose = MinimizeToTrayOnClose,
        MinimizeToTrayOnMinimize = MinimizeToTrayOnMinimize,
        ShowNotifications = ShowNotifications,
        AutoTrustNewHostKeys = AutoTrustNewHostKeys,
        ShowLogPanel = ShowLogPanel,
    };
}

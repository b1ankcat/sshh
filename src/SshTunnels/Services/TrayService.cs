using System.Drawing.Drawing2D;
using SshTunnels.Models;
using SshTunnels.ViewModels;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace SshTunnels.Services;

/// <summary>系统托盘图标与右键菜单。所有公开操作应在 WPF UI 线程调用。</summary>
public sealed class TrayService : IDisposable
{
    private readonly MainViewModel _viewModel;
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Dictionary<string, TunnelState> _lastStates = new();
    private readonly HashSet<TunnelItemViewModel> _subscribed = new();
    private readonly Dictionary<string, Drawing.Icon> _stateIcons = new();
    private readonly Dictionary<string, Drawing.Image> _statusDots = new();
    private readonly List<Stream> _iconStreams = new();
    private readonly Drawing.Font _boldFont;
    private readonly Drawing.Font _menuFont;
    private bool _disposed;

    public TrayService(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        _menuFont = new Drawing.Font("Microsoft YaHei UI", 9f);
        _boldFont = new Drawing.Font(_menuFont, Drawing.FontStyle.Bold);

        _menu = new Forms.ContextMenuStrip
        {
            Font = _menuFont,
            ShowImageMargin = true,
            DropShadowEnabled = true,
            BackColor = Drawing.Color.White,
            Renderer = new Forms.ToolStripProfessionalRenderer(new TrayColorTable()),
        };
        _menu.Opening += (_, _) => RebuildMenu();

        _notifyIcon = new Forms.NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = _menu,
            Text = "SSH 隧道管理器",
        };
        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                Raise(OpenRequested);
            }
        };

        _viewModel.TunnelsChanged += OnTunnelsChanged;
        foreach (var tunnel in _viewModel.Tunnels)
        {
            Subscribe(tunnel);
        }

        UpdateVisuals();
    }

    /// <summary>请求显示主界面。</summary>
    public event EventHandler? OpenRequested;

    /// <summary>请求打开设置窗口。</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>请求退出程序。</summary>
    public event EventHandler? ExitRequested;

    public void ShowNotification(string title, string message)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _notifyIcon.ShowBalloonTip(4000, title, message, Forms.ToolTipIcon.Info);
        }
        catch
        {
            // 通知失败不影响主流程。
        }
    }

    private void OnTunnelsChanged(object? sender, EventArgs e)
    {
        SyncSubscriptions();
        UpdateVisuals();
    }

    private void SyncSubscriptions()
    {
        var current = new HashSet<TunnelItemViewModel>(_viewModel.Tunnels);
        foreach (var removed in _subscribed.Where(t => !current.Contains(t)).ToList())
        {
            removed.PropertyChanged -= OnTunnelPropertyChanged;
            _subscribed.Remove(removed);
            _lastStates.Remove(removed.Config.Id);
        }

        foreach (var added in current.Where(t => !_subscribed.Contains(t)))
        {
            Subscribe(added);
        }
    }

    private void Subscribe(TunnelItemViewModel tunnel)
    {
        if (!_subscribed.Add(tunnel))
        {
            return;
        }

        tunnel.PropertyChanged += OnTunnelPropertyChanged;
        _lastStates[tunnel.Config.Id] = tunnel.State;
    }

    private void OnTunnelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TunnelItemViewModel.State) || sender is not TunnelItemViewModel tunnel)
        {
            return;
        }

        var previous = _lastStates.TryGetValue(tunnel.Config.Id, out var state) ? state : TunnelState.Stopped;
        if (previous == tunnel.State)
        {
            return;
        }

        _lastStates[tunnel.Config.Id] = tunnel.State;
        UpdateVisuals();

        if (!_viewModel.Settings.ShowNotifications)
        {
            return;
        }

        switch (tunnel.State)
        {
            case TunnelState.Connected:
                ShowNotification($"隧道已连接 · {tunnel.Name}",
                    string.IsNullOrWhiteSpace(tunnel.ForwardSummaryShort) ? tunnel.ServerDisplay : tunnel.ForwardSummaryShort);
                break;
            case TunnelState.Faulted:
                ShowNotification($"隧道未连接 · {tunnel.Name}",
                    string.IsNullOrWhiteSpace(tunnel.LastError) ? "请打开主界面查看详细日志。" : tunnel.LastError);
                break;
        }
    }

    private void RebuildMenu()
    {
        if (_disposed)
        {
            return;
        }

        var oldItems = _menu.Items.Cast<Forms.ToolStripItem>().ToList();
        _menu.Items.Clear();
        foreach (var old in oldItems)
        {
            old.Image = null;
            old.Dispose();
        }

        var header = new Forms.ToolStripMenuItem("SSH 隧道管理器")
        {
            Font = _boldFont,
            Enabled = false,
            ForeColor = Drawing.Color.FromArgb(15, 23, 42),
        };
        _menu.Items.Add(header);

        var connected = _viewModel.Tunnels.Count(t => t.State == TunnelState.Connected);
        var active = _viewModel.Tunnels.Count(t => t.IsActive);
        _menu.Items.Add(new Forms.ToolStripMenuItem(
            _viewModel.Tunnels.Count == 0
                ? "还没有保存的隧道"
                : $"已连接 {connected} / {_viewModel.Tunnels.Count} · 活动 {active}")
        {
            Enabled = false,
            ForeColor = Drawing.Color.FromArgb(83, 98, 122),
        });
        _menu.Items.Add(new Forms.ToolStripSeparator());

        if (_viewModel.Tunnels.Count == 0)
        {
            _menu.Items.Add(new Forms.ToolStripMenuItem("打开主界面新建隧道…")
            {
                Enabled = false,
                ForeColor = Drawing.Color.FromArgb(148, 163, 184),
            });
        }
        else
        {
            foreach (var tunnel in _viewModel.Tunnels)
            {
                AddTunnelItem(tunnel);
            }
        }

        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(CreateAction("全部连接", () => _viewModel.ConnectAllCommand.Execute(null),
            _viewModel.Tunnels.Any(t => t.CanConnect)));
        _menu.Items.Add(CreateAction("全部断开", () => _viewModel.DisconnectAllCommand.Execute(null),
            _viewModel.Tunnels.Any(t => t.IsActive)));
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(CreateAction("打开主界面", () => Raise(OpenRequested), true));
        _menu.Items.Add(CreateAction("设置…", () =>
        {
            Raise(OpenRequested);
            Raise(SettingsRequested);
        }, true));

        var autostart = new Forms.ToolStripMenuItem("开机自动启动")
        {
            CheckOnClick = true,
            Checked = _viewModel.AutoStartEnabled,
            ForeColor = Drawing.Color.FromArgb(15, 23, 42),
        };
        autostart.Click += (_, _) => _viewModel.AutoStartEnabled = autostart.Checked;
        _menu.Items.Add(autostart);

        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(CreateAction("退出", () => Raise(ExitRequested), true));
    }

    private void AddTunnelItem(TunnelItemViewModel tunnel)
    {
        var status = tunnel.State switch
        {
            TunnelState.Connected => "已连接",
            TunnelState.Connecting => "连接中…",
            TunnelState.Reconnecting => "重连中…",
            TunnelState.Disconnecting => "断开中…",
            TunnelState.Faulted => "未连接",
            _ => "已停止",
        };

        var item = new Forms.ToolStripMenuItem($"{tunnel.Name}    {status}")
        {
            Image = GetStatusDot(tunnel.StateColor),
            ImageScaling = Forms.ToolStripItemImageScaling.None,
            ForeColor = Drawing.Color.FromArgb(15, 23, 42),
            ToolTipText = tunnel.ServerDisplay,
        };

        item.Click += async (_, _) =>
        {
            try
            {
                if (tunnel.IsActive)
                {
                    await tunnel.DisconnectAsync();
                }
                else
                {
                    tunnel.TryConnect(showErrors: true);
                }
            }
            catch (Exception ex)
            {
                Log.Error("托盘操作失败：" + ex.Message);
            }
        };

        _menu.Items.Add(item);
    }

    private Forms.ToolStripMenuItem CreateAction(string text, Action action, bool enabled)
    {
        var item = new Forms.ToolStripMenuItem(text)
        {
            Enabled = enabled,
            ForeColor = enabled ? Drawing.Color.FromArgb(15, 23, 42) : Drawing.Color.FromArgb(148, 163, 184),
        };
        item.Click += (_, _) => action();
        return item;
    }

    private void UpdateVisuals()
    {
        if (_disposed)
        {
            return;
        }

        var connected = _viewModel.Tunnels.Count(t => t.State == TunnelState.Connected);
        var active = _viewModel.Tunnels.Count(t => t.IsActive);

        var iconName = connected > 0 && active == connected
            ? "tray-connected.ico"
            : active > 0
                ? "tray-partial.ico"
                : "tray-idle.ico";

        _notifyIcon.Icon = GetIcon(iconName);
        var text = _viewModel.Tunnels.Count == 0
            ? "SSH 隧道管理器"
            : $"SSH 隧道管理器 · 已连接 {connected}/{_viewModel.Tunnels.Count}";
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text;
    }

    private Drawing.Icon GetIcon(string fileName)
    {
        if (_stateIcons.TryGetValue(fileName, out var cached))
        {
            return cached;
        }

        var uri = new Uri("pack://application:,,,/Assets/" + fileName, UriKind.Absolute);
        var resource = System.Windows.Application.GetResourceStream(uri)
            ?? throw new InvalidOperationException("找不到托盘图标资源：" + fileName);
        using var source = resource.Stream;
        var buffer = new MemoryStream();
        source.CopyTo(buffer);
        buffer.Position = 0;
        _iconStreams.Add(buffer);
        var icon = new Drawing.Icon(buffer);
        _stateIcons[fileName] = icon;
        return icon;
    }

    private Drawing.Image GetStatusDot(string hexColor)
    {
        var key = hexColor.ToUpperInvariant();
        if (_statusDots.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var color = ParseColor(key);
        var bitmap = new Drawing.Bitmap(16, 16);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Drawing.Color.Transparent);
            using var halo = new Drawing.SolidBrush(Drawing.Color.FromArgb(40, color));
            graphics.FillEllipse(halo, 1, 1, 14, 14);
            using var brush = new Drawing.SolidBrush(color);
            graphics.FillEllipse(brush, 4, 4, 8, 8);
        }

        _statusDots[key] = bitmap;
        return bitmap;
    }

    private static Drawing.Color ParseColor(string hex)
    {
        try
        {
            return Drawing.ColorTranslator.FromHtml(hex);
        }
        catch
        {
            return Drawing.Color.FromArgb(148, 163, 184);
        }
    }

    private void Raise(EventHandler? handler)
    {
        if (!_disposed)
        {
            handler?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _viewModel.TunnelsChanged -= OnTunnelsChanged;
        foreach (var tunnel in _subscribed)
        {
            tunnel.PropertyChanged -= OnTunnelPropertyChanged;
        }

        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip = null;
        _notifyIcon.Dispose();
        _menu.Dispose();

        foreach (var icon in _stateIcons.Values)
        {
            icon.Dispose();
        }

        foreach (var dot in _statusDots.Values)
        {
            dot.Dispose();
        }

        foreach (var stream in _iconStreams)
        {
            stream.Dispose();
        }

        _boldFont.Dispose();
        _menuFont.Dispose();
    }

    /// <summary>让托盘右键菜单与主界面保持一致的浅色配色。</summary>
    private sealed class TrayColorTable : Forms.ProfessionalColorTable
    {
        private static readonly Drawing.Color Border = Drawing.Color.FromArgb(229, 234, 242);
        private static readonly Drawing.Color White = Drawing.Color.White;
        private static readonly Drawing.Color Hover = Drawing.Color.FromArgb(239, 246, 255);

        public override Drawing.Color MenuBorder => Border;
        public override Drawing.Color MenuItemBorder => Drawing.Color.FromArgb(191, 219, 254);
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override Drawing.Color ToolStripDropDownBackground => White;
        public override Drawing.Color ImageMarginGradientBegin => White;
        public override Drawing.Color ImageMarginGradientMiddle => White;
        public override Drawing.Color ImageMarginGradientEnd => White;
        public override Drawing.Color SeparatorDark => Border;
        public override Drawing.Color SeparatorLight => White;
        public override Drawing.Color CheckBackground => Hover;
        public override Drawing.Color CheckSelectedBackground => Hover;
        public override Drawing.Color CheckPressedBackground => Drawing.Color.FromArgb(219, 234, 254);
        public override Drawing.Color ButtonSelectedHighlight => Hover;
        public override Drawing.Color ButtonSelectedBorder => Drawing.Color.FromArgb(191, 219, 254);
    }
}

using System.IO;
using ClickFlow.App.Native;
using ClickFlow.Core.Models;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ClickFlow.App;

/// <summary>托盘菜单渲染所需的状态快照。</summary>
public sealed class TrayMenuState
{
    public ActiveTask Task { get; init; }
    public bool Paused { get; init; }
    public bool CanPlayback { get; init; }
    public IReadOnlyList<RecentMacroEntry> Recents { get; init; } = Array.Empty<RecentMacroEntry>();
}

/// <summary>
/// 系统托盘图标与右键菜单（开始连点 / 开始录制 / 回放最近宏 / 最近文件 / 退出）。
/// 只负责显示与转发点击事件，真正的任务控制仍由 MainWindow 完成。
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.ToolStripMenuItem _clickerItem;
    private readonly Forms.ToolStripMenuItem _recordItem;
    private readonly Forms.ToolStripMenuItem _playbackItem;
    private readonly Forms.ToolStripMenuItem _recentItem;
    private readonly Forms.ToolStripMenuItem _exitItem;
    private MemoryStream? _iconStream;
    private Drawing.Font? _scaledFont;
    private string? _recentItemsKey;
    private bool _disposed;

    /// <summary>左键单击托盘图标：显示 / 恢复主窗口。</summary>
    public event Action? ShowRequested;

    public event Action? ClickerToggleRequested;

    public event Action? RecordToggleRequested;

    public event Action? PlaybackRequested;

    public event Action<string>? RecentRequested;

    public event Action? ExitRequested;

    public TrayIcon()
    {
        _menu = new Forms.ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = false
        };
        ApplyDpiScaling();

        _clickerItem = new Forms.ToolStripMenuItem("开始连点");
        _recordItem = new Forms.ToolStripMenuItem("开始录制");
        _playbackItem = new Forms.ToolStripMenuItem("回放最近宏");
        _recentItem = new Forms.ToolStripMenuItem("最近文件");
        _exitItem = new Forms.ToolStripMenuItem("退出");

        _clickerItem.Click += (_, _) => ClickerToggleRequested?.Invoke();
        _recordItem.Click += (_, _) => RecordToggleRequested?.Invoke();
        _playbackItem.Click += (_, _) => PlaybackRequested?.Invoke();
        _exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _menu.Items.Add(_clickerItem);
        _menu.Items.Add(_recordItem);
        _menu.Items.Add(_playbackItem);
        _menu.Items.Add(_recentItem);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(_exitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "ClickFlow",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                ShowRequested?.Invoke();
        };
    }

    public void Update(TrayMenuState state)
    {
        if (_disposed) return;

        bool idle = state.Task == ActiveTask.None;

        _clickerItem.Text = state.Task == ActiveTask.Clicker ? "停止连点" : "开始连点";
        _clickerItem.Enabled = state.Task is ActiveTask.None or ActiveTask.Clicker;

        _recordItem.Text = state.Task == ActiveTask.Recording ? "停止录制" : "开始录制";
        _recordItem.Enabled = state.Task is ActiveTask.None or ActiveTask.Recording;

        _playbackItem.Text = state.Task == ActiveTask.Playback ? "停止回放" : "回放最近宏";
        _playbackItem.Enabled = state.Task == ActiveTask.Playback || (idle && state.CanPlayback);

        _recentItem.Enabled = idle;
        RebuildRecentItems(state.Recents, idle);

        string status = state.Task switch
        {
            ActiveTask.Clicker => state.Paused ? "连点已暂停" : "连点中",
            ActiveTask.Recording => "录制中",
            ActiveTask.Playback => state.Paused ? "回放已暂停" : "回放中",
            _ => "空闲"
        };
        string tip = $"ClickFlow · {status}";
        if (tip.Length > 63) tip = tip[..63];
        if (_notifyIcon.Text != tip)
            _notifyIcon.Text = tip;
    }

    public void ShowBalloon(string title, string text, bool warning = false)
    {
        if (_disposed) return;
        try
        {
            _notifyIcon.ShowBalloonTip(3200, title, text, warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            AppLog.Error("TrayIcon.ShowBalloon", ex);
        }
    }

    private void RebuildRecentItems(IReadOnlyList<RecentMacroEntry> recents, bool enabled)
    {
        string key = (enabled ? "1" : "0") + "|" + string.Join("\n", recents.Select(r => r.Path + "\t" + r.Name));
        if (key == _recentItemsKey) return;
        _recentItemsKey = key;

        _recentItem.DropDownItems.Clear();
        if (recents.Count == 0)
        {
            _recentItem.DropDownItems.Add(new Forms.ToolStripMenuItem("（暂无最近文件）") { Enabled = false });
            return;
        }

        foreach (var entry in recents)
        {
            string path = entry.Path;
            var item = new Forms.ToolStripMenuItem(Ellipsis(entry.Name, 32))
            {
                ToolTipText = path,
                Enabled = enabled
            };
            item.Click += (_, _) => RecentRequested?.Invoke(path);
            _recentItem.DropDownItems.Add(item);
        }
    }

    /// <summary>WinForms 菜单不会自动跟随 WPF 的每显示器 DPI，这里按系统 DPI 手动放大字号，避免高分屏下菜单过小。</summary>
    private void ApplyDpiScaling()
    {
        try
        {
            using var graphics = Drawing.Graphics.FromHwnd(IntPtr.Zero);
            float scale = graphics.DpiX / 96f;
            if (scale <= 1.01f) return;

            var baseFont = _menu.Font;
            _scaledFont = new Drawing.Font(baseFont.FontFamily, baseFont.SizeInPoints * scale, baseFont.Style, Drawing.GraphicsUnit.Point);
            _menu.Font = _scaledFont;
        }
        catch (Exception ex)
        {
            AppLog.Error("TrayIcon.ApplyDpiScaling", ex);
        }
    }

    private Drawing.Icon LoadIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/logo.ico"));
            if (resource?.Stream != null)
            {
                using (resource.Stream)
                {
                    _iconStream = new MemoryStream();
                    resource.Stream.CopyTo(_iconStream);
                }
                _iconStream.Position = 0;
                return new Drawing.Icon(_iconStream, Forms.SystemInformation.SmallIconSize);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("TrayIcon.LoadIcon", ex);
        }
        return (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
    }

    private static string Ellipsis(string text, int maxChars)
    {
        string single = (text ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        if (single.Length == 0) single = "未命名录制";
        if (single.Length > maxChars) single = single[..(maxChars - 1)] + "…";
        // ToolStrip 会把 & 当作助记符前缀
        return single.Replace("&", "&&");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            _iconStream?.Dispose();
            _scaledFont?.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Error("TrayIcon.Dispose", ex);
        }
    }
}

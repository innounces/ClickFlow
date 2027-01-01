using System.IO;
using System.Windows;
using ClickFlow.App.Native;
using ClickFlow.App.Views;
using ClickFlow.Core.Models;
using ClickFlow.Core.Serialization;
using ClickFlow.Core.Utilities;

namespace ClickFlow.App;

public partial class MainWindow
{
    private TrayIcon? _tray;
    private bool _hiddenToTray;
    private WindowState _preHiddenState = WindowState.Normal;
    private bool _exitRequested;
    private bool _closeChoiceOpen;

    // ===================== Tray lifecycle =====================

    private void InitTray()
    {
        if (_tray != null) return;
        try
        {
            _tray = new TrayIcon();
            _tray.ShowRequested += () => OnUi(ShowFromTray);
            _tray.ClickerToggleRequested += () => OnUi(OnTrayClickerToggle);
            _tray.RecordToggleRequested += () => OnUi(OnTrayRecordToggle);
            _tray.PlaybackRequested += () => OnUi(OnTrayPlaybackToggle);
            _tray.RecentRequested += path => OnUi(() => OpenRecentFromTray(path));
            _tray.ExitRequested += () => OnUi(RequestExit);
            UpdateTray();
        }
        catch (Exception ex)
        {
            AppLog.Error("InitTray", ex);
            _tray = null;
        }
    }

    private void OnUi(Action action)
    {
        if (_isClosing) return;
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.BeginInvoke(action);
    }

    private void UpdateTray()
    {
        if (_tray == null) return;
        var recents = _settings.RecentFiles ?? new List<RecentMacroEntry>();
        bool canPlayback = (_macro != null && _macro.EventCount > 0) || recents.Count > 0;
        _tray.Update(new TrayMenuState
        {
            Task = _activeTask,
            Paused = _paused,
            CanPlayback = canPlayback,
            Recents = recents.ToList()
        });
    }

    // ===================== Close choice / hide to tray =====================

    private void ShowCloseChoice()
    {
        if (_isClosing || _closeChoiceOpen) return;
        _closeChoiceOpen = true;
        try
        {
            EnsureWindowVisibleForDialog();
            var choice = MessageDialog.ShowChoice(
                this,
                "关闭 ClickFlow",
                "选择「最小化到托盘」后，ClickFlow 继续在后台运行，全局快捷键和正在运行的任务不受影响；选择「退出」将结束程序。",
                primaryText: "退出",
                secondaryText: "最小化到托盘",
                cancelText: "取消");
            if (choice == DialogChoice.Primary)
                RequestExit();
            else if (choice == DialogChoice.Secondary)
                HideToTray();
        }
        finally
        {
            _closeChoiceOpen = false;
        }
    }

    private void RequestExit()
    {
        if (_isClosing) return;
        _exitRequested = true;
        Close();
    }

    private void HideToTray()
    {
        if (_isClosing || _hiddenToTray) return;
        _preHiddenState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
        _hiddenToTray = true;
        Hide();
        UpdateTray();
        _tray?.ShowBalloon("ClickFlow 仍在后台运行", "点击托盘图标可恢复主窗口；全局快捷键在托盘状态下依然有效。");
    }

    private void ShowFromTray()
    {
        if (_isClosing) return;
        if (_hiddenToTray)
        {
            _hiddenToTray = false;
            Show();
            WindowState = _preHiddenState == WindowState.Minimized ? WindowState.Normal : _preHiddenState;
        }
        else if (WindowState == WindowState.Minimized)
        {
            WindowState = _preMinimizedState == WindowState.Minimized ? WindowState.Normal : _preMinimizedState;
            _minimizedByUs = false;
        }
        Activate();
        WindowActivation.BringToForeground(this);
        UpdateTray();
    }

    // ===================== Tray commands =====================

    private void OnTrayClickerToggle()
    {
        if (_pickingCoordinate) return;
        if (_activeTask == ActiveTask.Clicker) StopClicker();
        else if (_activeTask == ActiveTask.None) StartClicker();
    }

    private void OnTrayRecordToggle()
    {
        if (_pickingCoordinate) return;
        if (_activeTask == ActiveTask.Recording) StopRecording();
        else if (_activeTask == ActiveTask.None) StartRecording();
    }

    private void OnTrayPlaybackToggle()
    {
        if (_pickingCoordinate) return;
        if (_activeTask == ActiveTask.Playback)
        {
            StopPlayback();
            return;
        }
        if (_activeTask != ActiveTask.None) return;
        if (!PrepareRecentMacroForPlayback()) return;
        StartPlayback();
    }

    /// <summary>
    /// 为托盘「回放最近宏」准备内存中的宏：
    /// 优先使用当前内存里的宏（新录制未保存 / 有未保存修改 / 正好就是最近文件）；
    /// 否则从最近文件列表中按顺序找到第一个存在的文件加载。
    /// </summary>
    private bool PrepareRecentMacroForPlayback()
    {
        var recents = _settings.RecentFiles ?? new List<RecentMacroEntry>();
        string? latestPath = recents.Count > 0 ? recents[0].Path : null;

        if (_macro != null && _macro.EventCount > 0 &&
            (_currentMacroPath == null || _macroDirty || latestPath == null ||
             string.Equals(_currentMacroPath, latestPath, StringComparison.OrdinalIgnoreCase)))
            return true;

        foreach (var entry in recents.ToList())
        {
            if (!File.Exists(entry.Path))
            {
                RemoveRecentEntry(entry.Path, notify: true);
                continue;
            }

            if (!TryReadMacroFile(entry.Path, out var loaded, out string error))
            {
                EnsureWindowVisibleForDialog();
                MessageDialog.ShowError(this, "无法加载最近宏", error);
                return false;
            }

            ApplyLoadedMacro(loaded, entry.Path);
            TouchRecentMacro(entry.Path, loaded.Name);
            return true;
        }

        _tray?.ShowBalloon("还没有可回放的宏", "请先录制并保存一个宏，或在主窗口中打开录制文件。");
        return false;
    }

    private void OpenRecentFromTray(string path)
    {
        if (_activeTask != ActiveTask.None || _pickingCoordinate) return;
        if (!File.Exists(path))
        {
            RemoveRecentEntry(path, notify: true);
            return;
        }
        if (!ConfirmDiscardIfDirty("打开其他录制")) return;

        if (!TryReadMacroFile(path, out var loaded, out string error))
        {
            EnsureWindowVisibleForDialog();
            MessageDialog.ShowError(this, "无法打开录制文件", error);
            return;
        }

        ApplyLoadedMacro(loaded, path);
        TouchRecentMacro(path, loaded.Name);
        ShowFromTray();
        ShowToast($"已加载「{loaded.Name}」，共 {loaded.EventCount:N0} 个事件", ToastKind.Success);

        string? screenError = MacroValidator.ValidateForScreen(loaded, ScreenMetrics.GetVirtualScreen());
        if (screenError != null)
        {
            MessageDialog.Show(this, "提示：屏幕范围不匹配",
                "文件已加载，但当前无法直接回放：\n\n" + screenError, "知道了", null, warning: true);
        }
    }

    // ===================== Recent files =====================

    private void TouchRecentMacro(string path, string? name)
    {
        _settings.TouchRecentMacro(path, name);
        SaveSettingsQuietly();
        UpdateTray();
    }

    private void RemoveRecentEntry(string path, bool notify)
    {
        if (!_settings.RemoveRecentMacro(path)) return;
        SaveSettingsQuietly();
        UpdateTray();
        if (notify)
        {
            string fileName = Path.GetFileName(path);
            _tray?.ShowBalloon("最近文件已失效", $"找不到 {fileName}，已从最近文件列表移除。", warning: true);
        }
    }

    private void SaveSettingsQuietly()
    {
        try
        {
            SettingsStore.Save(_settings, _settingsPath);
        }
        catch (Exception ex)
        {
            AppLog.Error("SettingsStore.Save(recent)", ex);
        }
    }

    /// <summary>窗口隐藏在托盘时，用系统气泡提示任务结果（窗口内的 Toast 此时不可见）。</summary>
    private void NotifyHidden(string title, string text)
    {
        if (_hiddenToTray) _tray?.ShowBalloon(title, text);
    }
}

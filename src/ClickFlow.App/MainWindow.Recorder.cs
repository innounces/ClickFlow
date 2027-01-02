using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using ClickFlow.App.Native;
using ClickFlow.App.Views;
using ClickFlow.Core.Models;
using ClickFlow.Core.Playback;
using ClickFlow.Core.Serialization;
using ClickFlow.Core.Utilities;
using Microsoft.Win32;

namespace ClickFlow.App;

public partial class MainWindow
{
    // ===================== Recording =====================

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.Recording) StopRecording();
        else if (_activeTask == ActiveTask.None) StartRecording();
    }

    private bool ConfirmDiscardIfDirty(string action)
    {
        if (!_macroDirty || _macro == null || _macro.EventCount == 0) return true;
        EnsureWindowVisibleForDialog();
        return MessageDialog.Show(this, "录制尚未保存",
            $"当前录制「{_macro.Name}」还没有保存，{action}后内容将无法恢复。",
            "继续", "取消", warning: true);
    }

    private void StartRecording()
    {
        if (_activeTask != ActiveTask.None || _pickingCoordinate) return;
        if (!_hooks.IsInstalled)
        {
            EnsureWindowVisibleForDialog();
            MessageDialog.ShowError(this, "无法开始录制", "全局键盘/鼠标钩子未成功安装，录制功能不可用。请重新启动 ClickFlow。");
            return;
        }
        if (!ConfirmDiscardIfDirty("重新录制")) return;

        _clickerCompletedLatch = false;
        _macro = null;
        _currentMacroPath = null;
        _macroDirty = false;
        _eventRows.Clear();
        _uiEventCursor = 0;
        _recordingTotal = 0;

        EmptyTitle.Text = "等待你的第一个操作…";
        EmptyDesc.Text = "在目标窗口中移动鼠标、点击或输入，事件会实时出现在这里";
        EmptyDesc2.Text = $"按 {HotkeyNames.Describe(_settings.Hotkeys.GetBinding(HotkeyKind.RecordToggle))} 或点击「停止录制」结束录制";
        EventEmptyState.Visibility = Visibility.Visible;
        PreviewNoteText.Visibility = Visibility.Collapsed;
        TimelineCountText.Text = "0 个事件";

        _hooks.StartRecording(ScreenMetrics.GetPrimaryScreen(), ScreenMetrics.GetVirtualScreen());
        _recordingClock.Restart();
        _activeTask = ActiveTask.Recording;
        _paused = false;

        UpdateMacroSummary();
        ResetPlaybackUi();
        UpdateControlsState();
        UpdateStatusUi();
        MinimizeForTask();
        UpdateRecordingLiveSummary();
        UpdateHud();
    }

    private void StopRecording()
    {
        if (_activeTask != ActiveTask.Recording) return;

        MacroRecording? result;
        try
        {
            result = _hooks.StopRecording();
        }
        catch (Exception ex)
        {
            AppLog.Error("StopRecording", ex);
            result = null;
        }
        _recordingClock.Stop();
        _activeTask = ActiveTask.None;
        _paused = false;

        if (result == null || result.EventCount == 0)
        {
            _macro = null;
            _currentMacroPath = null;
            _macroDirty = false;
            ResetTimelineEmptyState();
            ResetPlaybackUi();
            UpdateMacroUi();
            UpdatePlaybackPlan();
            RestoreAfterTask();
            UpdateControlsState();
            UpdateStatusUi();
            UpdateHud();
            ShowToast("没有录制到任何操作，未生成录制", ToastKind.Info);
            NotifyHidden("录制结束", "没有录制到任何操作，未生成录制。");
            return;
        }

        result.Name = $"录制 {DateTime.Now:yyyy-MM-dd HH-mm-ss}";
        _macro = result;
        _currentMacroPath = null;
        _macroDirty = true;

        LoadTimelineFromMacro(result, tail: true);
        ResetPlaybackUi();
        UpdateMacroUi();
        UpdatePlaybackPlan();
        RestoreAfterTask();
        UpdateControlsState();
        UpdateStatusUi();
        UpdateHud();
        ShowToast($"录制完成，共 {result.EventCount:N0} 个事件", ToastKind.Success);
        NotifyHidden("录制完成", $"共 {result.EventCount:N0} 个事件，打开主窗口可保存或回放。");
    }

    private void PollRecordingEvents()
    {
        if (_activeTask != ActiveTask.Recording) return;

        var newEvents = _hooks.GetRecordingEventsFrom(_uiEventCursor, 600, out int total);
        _recordingTotal = total;
        TimelineCountText.Text = $"{total:N0} 个事件";

        if (newEvents.Count == 0) return;

        foreach (var ev in newEvents)
        {
            _eventRows.Add(EventRowFactory.Create(ev));
            _uiEventCursor++;
        }

        while (_eventRows.Count > PreviewLimit)
            _eventRows.RemoveAt(0);

        if (total > PreviewLimit)
        {
            PreviewNoteText.Text = $"仅显示最近 {PreviewLimit:N0} 个事件，共 {total:N0} 个";
            PreviewNoteText.Visibility = Visibility.Visible;
        }

        if (total > 0)
            EventEmptyState.Visibility = Visibility.Collapsed;

        if (_eventRows.Count > 0)
            EventList.ScrollIntoView(_eventRows[^1]);
    }

    private void UpdateRecordingLiveSummary()
    {
        if (_activeTask != ActiveTask.Recording) return;
        MacroSummaryText.Text = $"录制中 · {FormatDuration(_recordingClock.Elapsed.TotalMilliseconds)} · {_recordingTotal:N0} 个事件";
    }

    private void ResetTimelineEmptyState()
    {
        _eventRows.Clear();
        _uiEventCursor = 0;
        _recordingTotal = 0;
        EmptyTitle.Text = "还没有录制内容";
        EmptyDesc.Text = $"点击「开始录制」或按 {HotkeyNames.Describe(_settings.Hotkeys.GetBinding(HotkeyKind.RecordToggle))}，然后在目标窗口正常操作";
        EmptyDesc2.Text = "停止录制后，默认保存到软件目录的 recordings 文件夹";
        EventEmptyState.Visibility = Visibility.Visible;
        PreviewNoteText.Visibility = Visibility.Collapsed;
        TimelineCountText.Text = "0 个事件";
    }

    private void LoadTimelineFromMacro(MacroRecording macro, bool tail)
    {
        _eventRows.Clear();
        int total = macro.EventCount;
        int start = 0;
        int count = total;

        if (total > PreviewLimit)
        {
            start = tail ? total - PreviewLimit : 0;
            count = PreviewLimit;
            PreviewNoteText.Text = tail
                ? $"仅显示最近 {PreviewLimit:N0} 个事件，共 {total:N0} 个"
                : $"仅显示前 {PreviewLimit:N0} 个事件，共 {total:N0} 个";
            PreviewNoteText.Visibility = Visibility.Visible;
        }
        else
        {
            PreviewNoteText.Visibility = Visibility.Collapsed;
        }

        for (int i = start; i < start + count; i++)
            _eventRows.Add(EventRowFactory.Create(macro.Events[i]));

        TimelineCountText.Text = $"{total:N0} 个事件";
        EventEmptyState.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_eventRows.Count > 0)
        {
            var target = tail ? _eventRows[^1] : _eventRows[0];
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_isClosing && _eventRows.Count > 0)
                    EventList.ScrollIntoView(target);
            }), DispatcherPriority.Background);
        }
    }

    private void UpdateMacroUi()
    {
        UpdateMacroSummary();
    }

    private void UpdateMacroSummary()
    {
        if (_activeTask == ActiveTask.Recording)
        {
            MacroSummaryText.Text = $"录制中 · {FormatDuration(_recordingClock.Elapsed.TotalMilliseconds)} · {_recordingTotal:N0} 个事件";
            MacroDirtyBadge.Visibility = Visibility.Collapsed;
            return;
        }

        if (_macro == null || _macro.EventCount == 0)
        {
            MacroSummaryText.Text = "尚未录制";
            MacroDirtyBadge.Visibility = Visibility.Collapsed;
            return;
        }

        MacroSummaryText.Text = $"{_macro.Name} · {_macro.EventCount:N0} 个事件 · {FormatDuration(_macro.DurationMs)}";
        MacroDirtyBadge.Visibility = Visibility.Visible;
        if (_macroDirty)
        {
            MacroDirtyBadge.Background = Freeze("#FFF7ED");
            MacroDirtyText.Foreground = Freeze("#C2410C");
            MacroDirtyText.Text = "未保存";
        }
        else
        {
            MacroDirtyBadge.Background = Freeze("#ECFDF5");
            MacroDirtyText.Foreground = Freeze("#047857");
            MacroDirtyText.Text = "已保存";
        }
    }

    // ===================== Clear / Open / Save =====================

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        ClearRecording();
    }

    private void ClearRecording()
    {
        if (_activeTask != ActiveTask.None || _pickingCoordinate) return;
        if (_macro == null || _macro.EventCount == 0) return;
        if (!ConfirmDiscardIfDirty("清空录制")) return;

        _macro = null;
        _currentMacroPath = null;
        _macroDirty = false;
        ResetTimelineEmptyState();
        ResetPlaybackUi();
        UpdateMacroUi();
        UpdatePlaybackPlan();
        UpdateControlsState();
        UpdateStatusUi();
        ShowToast("已清空录制", ToastKind.Info);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        OpenRecording();
    }

    private void OpenRecording()
    {
        if (_activeTask != ActiveTask.None || _pickingCoordinate) return;
        if (!ConfirmDiscardIfDirty("打开其他录制")) return;

        var dialog = new OpenFileDialog
        {
            Title = "打开录制文件",
            Filter = "ClickFlow 录制文件 (*.clickflow.json;*.json)|*.clickflow.json;*.json|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = EnsureRecordingsDirectorySafe()
        };
        if (dialog.ShowDialog(this) != true) return;

        if (!TryReadMacroFile(dialog.FileName, out var loaded, out string error))
        {
            MessageDialog.ShowError(this, "无法打开录制文件", error);
            return;
        }

        ApplyLoadedMacro(loaded, dialog.FileName);
        TouchRecentMacro(dialog.FileName, loaded.Name);
        ShowToast($"已加载「{loaded.Name}」，共 {loaded.EventCount:N0} 个事件", ToastKind.Success);

        string? screenError = MacroValidator.ValidateForScreen(loaded, ScreenMetrics.GetVirtualScreen());
        if (screenError != null)
        {
            MessageDialog.Show(this, "提示：屏幕范围不匹配",
                "文件已加载，但当前无法直接回放：\n\n" + screenError, "知道了", null, warning: true);
        }
    }

    /// <summary>读取录制文件；失败时返回中文错误信息，不抛出异常。</summary>
    private static bool TryReadMacroFile(string path, out MacroRecording macro, out string error)
    {
        try
        {
            macro = MacroSerializer.Load(path);
            error = string.Empty;
            return true;
        }
        catch (MacroFormatException ex)
        {
            error = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "读取文件失败：" + ex.Message;
        }
        catch (Exception ex)
        {
            AppLog.Error("TryReadMacroFile", ex);
            error = "读取文件时发生错误：" + ex.Message;
        }
        macro = null!;
        return false;
    }

    /// <summary>把已读取的录制内容切换为当前宏，并刷新全部相关界面状态。</summary>
    private void ApplyLoadedMacro(MacroRecording loaded, string path)
    {
        _clickerCompletedLatch = false;
        _macro = loaded;
        _currentMacroPath = path;
        _macroDirty = false;

        LoadTimelineFromMacro(loaded, tail: false);
        ResetPlaybackUi();
        UpdateMacroUi();
        UpdatePlaybackPlan();
        UpdateControlsState();
        UpdateStatusUi();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveRecording();
    }

    private void SaveRecording()
    {
        if (_activeTask != ActiveTask.None || _pickingCoordinate) return;
        if (_macro == null || _macro.EventCount == 0) return;

        string? path = _currentMacroPath;
        if (string.IsNullOrEmpty(path))
        {
            var dialog = new SaveFileDialog
            {
                Title = "保存录制",
                Filter = "ClickFlow 录制文件 (*.clickflow.json)|*.clickflow.json|JSON 文件 (*.json)|*.json",
                DefaultExt = ".clickflow.json",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = SuggestMacroFileName(_macro),
                InitialDirectory = EnsureRecordingsDirectorySafe()
            };
            if (dialog.ShowDialog(this) != true) return;
            path = dialog.FileName;
        }

        try
        {
            MacroSerializer.Save(_macro, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MacroFormatException)
        {
            MessageDialog.ShowError(this, "保存失败", ex.Message);
            return;
        }
        catch (Exception ex)
        {
            AppLog.Error("SaveRecording", ex);
            MessageDialog.ShowError(this, "保存失败", "写入文件时发生错误：" + ex.Message);
            return;
        }

        _currentMacroPath = path;
        _macroDirty = false;
        UpdateMacroUi();
        UpdateControlsState();
        TouchRecentMacro(path, _macro.Name);
        ShowToast($"已保存到 {AppPaths.GetDisplayPath(path)}", ToastKind.Success);
    }

    private static string SuggestMacroFileName(MacroRecording macro)
    {
        string name = string.IsNullOrWhiteSpace(macro.Name) ? "ClickFlow 录制" : macro.Name.Trim();
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        if (name.Length > 80) name = name[..80];
        return name;
    }

    // ===================== Playback =====================

    private void PlaybackSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (LoopsField == null || PlaybackPlanText == null) return;
        UpdatePlaybackPlan();
        UpdateControlsState();
    }

    private void SpeedChip_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask == ActiveTask.Playback) return;
        if (TryReadDoubleTag(sender, out double value))
            SpeedField.SetValue(value);
    }

    private void StartPlayback_Click(object sender, RoutedEventArgs e)
    {
        StartPlayback();
    }

    private void PausePlayback_Click(object sender, RoutedEventArgs e)
    {
        TogglePause();
    }

    private void StopPlayback_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
    }

    private void UpdatePlaybackPlan()
    {
        if (PlaybackPlanText == null) return;

        // 修改循环/速度等设置后，回放状态卡回到待机显示，避免残留上一次运行的进度与时长。
        if (_activeTask != ActiveTask.Playback && PlaybackTimeText != null)
            ResetPlaybackUi();

        if (_macro == null || _macro.Events.Count == 0)
        {
            PlaybackPlanText.Text = "录制完成后可设置循环与速度";
            return;
        }

        bool infinite = InfiniteLoopCheck.IsChecked == true;
        if (!SpeedField.IsValid || (!infinite && !LoopsField.IsValid))
        {
            PlaybackPlanText.Text = "请先修正回放设置中的数值";
            return;
        }

        double speed = SpeedField.Value > 0 ? SpeedField.Value : 1;
        double loopMs = Math.Max(_macro.DurationMs, MacroPlayer.MinLoopPeriodMs) / speed;
        string playKey = HotkeyNames.Describe(_settings.Hotkeys.GetBinding(HotkeyKind.PlaybackToggle));

        if (infinite)
        {
            PlaybackPlanText.Text = $"无限循环 · {speed:0.##}× 速度 · 每轮约 {FormatDuration(loopMs)}，按 {playKey} 停止";
            return;
        }

        int loops = Math.Max(1, (int)Math.Round(LoopsField.Value));
        double totalMs = loopMs * loops;
        PlaybackPlanText.Text = loops == 1
            ? $"单次回放 · {speed:0.##}× 速度 · 预计约 {FormatDuration(totalMs)}"
            : $"{loops:N0} 轮 · {speed:0.##}× 速度 · 每轮约 {FormatDuration(loopMs)}，预计总耗时 {FormatDuration(totalMs)}";
    }

    private void ResetPlaybackUi()
    {
        if (PlaybackLoopText == null) return;
        PlaybackLoopText.Text = "—";
        PlaybackEventsText.Text = "0";
        PlaybackProgressBar.Value = 0;
        PlaybackProgressBar.Foreground = AccentBrush;
        PlaybackPercentText.Text = "0%";
        if (_macro != null && _macro.Events.Count > 0)
        {
            double speed = SpeedField.Value > 0 ? SpeedField.Value : 1;
            double loopMs = Math.Max(_macro.DurationMs, MacroPlayer.MinLoopPeriodMs) / speed;
            PlaybackTimeText.Text = $"00:00.0 / {FormatDuration(loopMs)}";
        }
        else
        {
            PlaybackTimeText.Text = "00:00.0 / 00:00.0";
        }
    }

    private void ShowPlaybackError(IEnumerable<string> errors)
    {
        EnsureWindowVisibleForDialog();
        MessageDialog.Show(this, "无法开始回放", string.Join("\n", errors), "知道了", null, warning: true);
    }

    private void StartPlayback()
    {
        if (_activeTask != ActiveTask.None || _pickingCoordinate) return;

        var errors = new List<string>();
        bool infinite = InfiniteLoopCheck.IsChecked == true;
        if (_macro == null || _macro.Events.Count == 0)
            errors.Add("没有可回放的事件，请先录制或打开录制文件");

        bool loopsOk = infinite || LoopsField.Commit();
        if (!infinite && !loopsOk) errors.Add("循环次数：" + LoopsField.ErrorMessage);
        bool speedOk = SpeedField.Commit();
        if (!speedOk) errors.Add("回放速度：" + SpeedField.ErrorMessage);

        PlaybackOptions? options = null;
        if (loopsOk && speedOk && _macro != null && _macro.Events.Count > 0)
        {
            options = new PlaybackOptions
            {
                Speed = SpeedField.Value,
                InfiniteLoop = infinite,
                LoopCount = infinite ? 1 : (int)Math.Round(LoopsField.Value)
            };
            var optionErrors = options.Validate(_macro);
            errors.AddRange(optionErrors);
            if (optionErrors.Count == 0)
            {
                string? screenError = MacroValidator.ValidateForScreen(_macro, ScreenMetrics.GetVirtualScreen());
                if (screenError != null) errors.Add(screenError);
            }
        }

        if (errors.Count > 0 || options == null || _macro == null)
        {
            ShowPlaybackError(errors.Count > 0 ? errors : new[] { "回放设置无效，请检查后重试" });
            return;
        }

        _clickerCompletedLatch = false;
        _playbackOptions = options;
        _playbackLoopPeriodMs = Math.Max(_macro.DurationMs, MacroPlayer.MinLoopPeriodMs) / options.Speed;
        _paused = false;
        _activeTask = ActiveTask.Playback;
        ResetPlaybackUi();

        try
        {
            _player.Start(_macro, options);
        }
        catch (Exception ex)
        {
            AppLog.Error("Player.Start", ex);
            _activeTask = ActiveTask.None;
            _playbackOptions = null;
            EnsureWindowVisibleForDialog();
            MessageDialog.ShowError(this, "无法开始回放", ex.Message);
            UpdateControlsState();
            UpdateStatusUi();
            UpdateHud();
            return;
        }

        UpdateControlsState();
        UpdateStatusUi();
        MinimizeForTask();
        UpdatePlaybackProgressUi();
        UpdateHud();
    }

    private void StopPlayback()
    {
        if (_activeTask != ActiveTask.Playback) return;
        try { _player.Stop(); } catch (Exception ex) { AppLog.Error("Player.Stop", ex); }
    }

    private void UpdatePlaybackProgressUi()
    {
        if (_activeTask != ActiveTask.Playback || _playbackOptions == null) return;

        var opts = _playbackOptions;
        long loop = Math.Max(1, _player.CurrentLoop);
        double elapsed = _player.ElapsedMs;
        double loopPeriod = _playbackLoopPeriodMs;
        double loopElapsed = Math.Clamp(elapsed - (loop - 1) * loopPeriod, 0, loopPeriod);
        double progress = loopPeriod > 0 ? Math.Clamp(loopElapsed / loopPeriod, 0, 1) : 0;

        PlaybackLoopText.Text = opts.InfiniteLoop ? $"第 {loop} 轮 / ∞" : $"第 {loop} / {opts.LoopCount:N0} 轮";
        PlaybackEventsText.Text = _player.EventsPlayed.ToString("N0");
        PlaybackProgressBar.Value = progress * 100.0;
        PlaybackProgressBar.Foreground = _paused ? WarningBrush : AccentBrush;
        PlaybackTimeText.Text = $"{FormatDuration(loopElapsed)} / {FormatDuration(loopPeriod)}";
        PlaybackPercentText.Text = $"{progress * 100.0:0}%";
    }

    private void HandlePlaybackFinished(PlaybackSummary summary)
    {
        if (_isClosing || _activeTask != ActiveTask.Playback) return;

        _activeTask = ActiveTask.None;
        _paused = false;
        var opts = _playbackOptions;

        long currentLoop = Math.Max(1, _player.CurrentLoop);
        if (opts != null)
        {
            if (opts.InfiniteLoop)
                PlaybackLoopText.Text = $"第 {currentLoop} 轮 / ∞";
            else if (summary.Reason == PlaybackStopReason.Completed)
                PlaybackLoopText.Text = $"{opts.LoopCount:N0} / {opts.LoopCount:N0} 轮";
            else
                PlaybackLoopText.Text = $"第 {Math.Min(currentLoop, opts.LoopCount)} / {opts.LoopCount:N0} 轮";
        }
        PlaybackEventsText.Text = summary.EventsPlayed.ToString("N0");

        switch (summary.Reason)
        {
            case PlaybackStopReason.Completed:
                PlaybackProgressBar.Value = 100;
                PlaybackProgressBar.Foreground = AccentBrush;
                PlaybackPercentText.Text = "100%";
                PlaybackTimeText.Text = $"{FormatDuration(_playbackLoopPeriodMs)} / {FormatDuration(_playbackLoopPeriodMs)}";
                break;
            case PlaybackStopReason.Stopped:
                PlaybackProgressBar.Foreground = WarningBrush;
                break;
            default:
                PlaybackProgressBar.Foreground = DangerBrush;
                break;
        }

        RestoreAfterTask();
        UpdateControlsState();
        UpdateStatusUi();
        UpdateHud();

        if (summary.Reason == PlaybackStopReason.Failed)
        {
            EnsureWindowVisibleForDialog();
            MessageDialog.ShowError(this, "回放已中断",
                (summary.ErrorMessage ?? "输入注入失败，回放已停止。") + "\n\n如果目标窗口以管理员身份运行，请尝试以管理员身份启动 ClickFlow。");
        }
        else if (summary.Reason == PlaybackStopReason.Completed)
        {
            ShowToast($"回放完成，共 {summary.LoopsCompleted} 轮 · {summary.EventsPlayed:N0} 个事件", ToastKind.Success);
            NotifyHidden("回放完成", $"共 {summary.LoopsCompleted} 轮 · {summary.EventsPlayed:N0} 个事件。");
        }
        else
        {
            ShowToast($"已停止回放，完成 {summary.LoopsCompleted} 轮", ToastKind.Info);
            NotifyHidden("回放已停止", $"完成 {summary.LoopsCompleted} 轮。");
        }
    }
}

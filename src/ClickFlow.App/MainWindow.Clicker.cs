using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClickFlow.App.Native;
using ClickFlow.App.Views;
using ClickFlow.Core.Clicker;
using ClickFlow.Core.Models;

namespace ClickFlow.App;

public partial class MainWindow
{
    // ===================== Clicker page events =====================

    private void ClickerOption_Changed(object sender, RoutedEventArgs e)
    {
        if (CursorCard == null || FixedCard == null) return;
        UpdateClickerVisuals();
        OnClickerConfigEdited();
    }

    private void ClickerLimit_Changed(object sender, RoutedEventArgs e)
    {
        if (CountPanel == null || DurationPanel == null) return;
        bool countMode = LimitCount.IsChecked == true;
        CountPanel.Visibility = countMode ? Visibility.Visible : Visibility.Collapsed;
        DurationPanel.Visibility = countMode ? Visibility.Collapsed : Visibility.Visible;
        OnClickerConfigEdited();
    }

    /// <summary>空闲状态下修改连点设置时，清除“已完成”状态并刷新目标提示。</summary>
    private void OnClickerConfigEdited()
    {
        if (_activeTask != ActiveTask.None || _pickingCoordinate) return;
        if (ClicksBigText == null || LimitCount == null) return;
        _clickerCompletedLatch = false;
        UpdateClickerIdleDisplay();
        UpdateStatusUi();
    }

    private void UpdateClickerIdleDisplay()
    {
        ClicksBigText.Text = "0";
        ClickerElapsedText.Text = "00:00.0";
        ClickerProgressBar.Value = 0;
        ClickerProgressBar.Foreground = AccentBrush;
        ClickerProgressPercent.Text = "0%";

        if (LimitCount.IsChecked == true)
            ClickerProgressLabel.Text = CountField.IsValid ? $"目标 {CountField.Value:N0} 次" : "等待开始";
        else
            ClickerProgressLabel.Text = DurationField.IsValid ? $"目标时长 {FormatDuration(DurationField.Value * 1000.0)}" : "等待开始";
    }

    private void CursorCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!PositionCursor.IsChecked == true)
        {
            PositionCursor.IsChecked = true;
        }
    }

    private void FixedCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (PositionFixed.IsChecked != true)
        {
            PositionFixed.IsChecked = true;
        }
    }

    private void UpdateClickerVisuals()
    {
        if (CursorCard == null || FixedCard == null || CoordXField == null) return;
        bool fixedMode = PositionFixed.IsChecked == true;

        CursorCard.Background = fixedMode ? CardNormalBrush : CardSelectedBrush;
        CursorCard.BorderBrush = fixedMode ? CardNormalBorder : CardSelectedBorder;
        FixedCard.Background = fixedMode ? CardSelectedBrush : CardNormalBrush;
        FixedCard.BorderBrush = fixedMode ? CardSelectedBorder : CardNormalBorder;
        CursorCard.Opacity = fixedMode ? 0.72 : 1.0;
        FixedCard.Opacity = fixedMode ? 1.0 : 0.80;

        CoordXField.IsEnabled = fixedMode;
        CoordYField.IsEnabled = fixedMode;
        PickCoordButton.IsEnabled = fixedMode && _hooks.IsInstalled;
    }

    private void IntervalChip_Click(object sender, RoutedEventArgs e)
    {
        if (TryReadDoubleTag(sender, out double value))
            IntervalField.SetValue(value);
    }

    private void CountChip_Click(object sender, RoutedEventArgs e)
    {
        if (TryReadDoubleTag(sender, out double value))
            CountField.SetValue(value);
    }

    private void DurationChip_Click(object sender, RoutedEventArgs e)
    {
        if (TryReadDoubleTag(sender, out double value))
            DurationField.SetValue(value);
    }

    private static bool TryReadDoubleTag(object sender, out double value)
    {
        value = 0;
        return sender is FrameworkElement { Tag: string tag } &&
               double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private MouseButtonKind GetSelectedMouseButton()
    {
        if (BtnRight.IsChecked == true) return MouseButtonKind.Right;
        if (BtnMiddle.IsChecked == true) return MouseButtonKind.Middle;
        if (BtnX1.IsChecked == true) return MouseButtonKind.X1;
        if (BtnX2.IsChecked == true) return MouseButtonKind.X2;
        return MouseButtonKind.Left;
    }

    // ===================== Coordinate picker =====================

    private void PickCoord_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask != ActiveTask.None || _pickingCoordinate) return;
        if (!_hooks.IsInstalled)
        {
            MessageDialog.ShowError(this, "无法拾取坐标", "全局鼠标监听未成功启动，请重新启动 ClickFlow。");
            return;
        }

        PositionFixed.IsChecked = true;
        _clickerCompletedLatch = false;
        _pickingCoordinate = true;
        _hooks.BeginCoordinatePick();
        UpdateClickerVisuals();
        UpdateControlsState();
        UpdateStatusUi();
        MinimizeForPicker();
        UpdateHud();
    }

    private void OnCoordinatePicked(int x, int y)
    {
        if (!_pickingCoordinate) return;
        _pickingCoordinate = false;
        RestoreAfterTask();
        PositionFixed.IsChecked = true;
        CoordXField.SetValue(x);
        CoordYField.SetValue(y);
        UpdateClickerVisuals();
        UpdateControlsState();
        UpdateStatusUi();
        UpdateHud();
        ShowToast($"已拾取坐标 ({x}, {y})", ToastKind.Success);
    }

    private void OnPickingCanceled()
    {
        if (!_pickingCoordinate) return;
        _pickingCoordinate = false;
        RestoreAfterTask();
        UpdateClickerVisuals();
        UpdateControlsState();
        UpdateStatusUi();
        UpdateHud();
        ShowToast("已取消坐标拾取", ToastKind.Info);
    }

    // ===================== Clicker start / pause / stop =====================

    private void StartClicker_Click(object sender, RoutedEventArgs e)
    {
        StartClicker();
    }

    private void PauseClicker_Click(object sender, RoutedEventArgs e)
    {
        TogglePause();
    }

    private void StopClicker_Click(object sender, RoutedEventArgs e)
    {
        StopClicker();
    }

    private bool TryBuildClickerOptions(out ClickerOptions? options)
    {
        options = null;
        var errors = new List<string>();

        if (!IntervalField.Commit())
            errors.Add("点击间隔：" + IntervalField.ErrorMessage);

        bool countMode = LimitCount.IsChecked == true;
        if (countMode)
        {
            if (!CountField.Commit())
                errors.Add("点击次数：" + CountField.ErrorMessage);
        }
        else
        {
            if (!DurationField.Commit())
                errors.Add("持续时长：" + DurationField.ErrorMessage);
        }

        bool fixedMode = PositionFixed.IsChecked == true;
        if (fixedMode)
        {
            if (!CoordXField.Commit())
                errors.Add("固定坐标 X：" + CoordXField.ErrorMessage);
            if (!CoordYField.Commit())
                errors.Add("固定坐标 Y：" + CoordYField.ErrorMessage);
        }

        if (errors.Count > 0)
        {
            ShowClickerError(errors);
            return false;
        }

        var candidate = new ClickerOptions
        {
            Button = GetSelectedMouseButton(),
            PositionMode = fixedMode ? ClickerPositionMode.Fixed : ClickerPositionMode.Cursor,
            X = (int)Math.Round(CoordXField.Value),
            Y = (int)Math.Round(CoordYField.Value),
            IntervalMs = IntervalField.Value,
            LimitMode = countMode ? ClickerLimitMode.Count : ClickerLimitMode.Duration,
            ClickCount = (int)Math.Round(CountField.Value),
            DurationMs = Math.Round(DurationField.Value * 1000.0, 3)
        };

        var validation = candidate.Validate(ScreenMetrics.GetVirtualScreen());
        if (validation.Count > 0)
        {
            ShowClickerError(validation);
            return false;
        }

        options = candidate;
        return true;
    }

    private void ShowClickerError(IEnumerable<string> errors)
    {
        EnsureWindowVisibleForDialog();
        MessageDialog.Show(this, "无法开始连点", string.Join("\n", errors), "知道了", null, warning: true);
    }

    private void StartClicker()
    {
        if (_activeTask != ActiveTask.None || _pickingCoordinate) return;
        if (!TryBuildClickerOptions(out var options) || options == null) return;

        _clickerCompletedLatch = false;
        _clickerOptions = options;
        _paused = false;
        _activeTask = ActiveTask.Clicker;
        ResetClickerStatsUi();

        try
        {
            _clicker.Start(options);
        }
        catch (Exception ex)
        {
            AppLog.Error("Clicker.Start", ex);
            _activeTask = ActiveTask.None;
            _clickerOptions = null;
            EnsureWindowVisibleForDialog();
            MessageDialog.ShowError(this, "无法开始连点", ex.Message);
            UpdateControlsState();
            UpdateStatusUi();
            UpdateHud();
            return;
        }

        UpdateControlsState();
        UpdateStatusUi();
        MinimizeForTask();
        UpdateClickerProgressUi();
        UpdateHud();
    }

    private void StopClicker()
    {
        if (_activeTask != ActiveTask.Clicker) return;
        try { _clicker.Stop(); } catch (Exception ex) { AppLog.Error("Clicker.Stop", ex); }
    }

    private void ResetClickerStatsUi()
    {
        ClicksBigText.Text = "0";
        ClickerElapsedText.Text = "00:00.0";
        ClickerProgressBar.Value = 0;
        ClickerProgressBar.Foreground = AccentBrush;
        ClickerProgressPercent.Text = "0%";

        if (_clickerOptions is { } opt)
        {
            ClickerProgressLabel.Text = opt.LimitMode == ClickerLimitMode.Count
                ? $"目标 {opt.ClickCount:N0} 次"
                : $"目标时长 {FormatDuration(opt.DurationMs)}";
        }
        else
        {
            ClickerProgressLabel.Text = "等待开始";
        }
    }

    private void UpdateClickerProgressUi(bool forceIdleDisplay = false)
    {
        if (_activeTask != ActiveTask.Clicker || _clickerOptions == null)
        {
            if (forceIdleDisplay)
            {
                ResetClickerStatsUi();
                ClickerProgressLabel.Text = "等待开始";
                ClickerProgressPercent.Text = "0%";
                ClickerProgressBar.Value = 0;
                ClickerProgressBar.Foreground = AccentBrush;
            }
            return;
        }

        var opt = _clickerOptions;
        int clicks = _clicker.ClicksCompleted;
        double elapsed = _clicker.ElapsedMs;

        double progress = opt.LimitMode == ClickerLimitMode.Count
            ? Math.Clamp((double)clicks / opt.ClickCount, 0, 1)
            : Math.Clamp(elapsed / opt.DurationMs, 0, 1);

        ClicksBigText.Text = clicks.ToString("N0");
        ClickerElapsedText.Text = FormatDuration(elapsed);
        ClickerProgressBar.Value = progress * 100.0;
        ClickerProgressBar.Foreground = _paused ? WarningBrush : AccentBrush;
        ClickerProgressPercent.Text = $"{progress * 100.0:0}%";

        if (opt.LimitMode == ClickerLimitMode.Count)
        {
            int remaining = Math.Max(0, opt.ClickCount - clicks);
            ClickerProgressLabel.Text = _paused
                ? $"已暂停 · 目标 {opt.ClickCount:N0} 次 · 剩余 {remaining:N0} 次"
                : $"目标 {opt.ClickCount:N0} 次 · 剩余 {remaining:N0} 次";
        }
        else
        {
            double remainingMs = Math.Max(0, opt.DurationMs - elapsed);
            ClickerProgressLabel.Text = _paused
                ? $"已暂停 · 目标 {FormatDuration(opt.DurationMs)} · 剩余 {FormatDuration(remainingMs)}"
                : $"目标时长 {FormatDuration(opt.DurationMs)} · 剩余 {FormatDuration(remainingMs)}";
        }
    }

    private void HandleClickerFinished(ClickerSummary summary)
    {
        if (_isClosing || _activeTask != ActiveTask.Clicker) return;

        _activeTask = ActiveTask.None;
        _paused = false;
        var opt = _clickerOptions;

        ClicksBigText.Text = summary.Clicks.ToString("N0");
        ClickerElapsedText.Text = FormatDuration(summary.ElapsedMs);

        double progress;
        if (opt != null)
        {
            progress = opt.LimitMode == ClickerLimitMode.Count
                ? Math.Clamp((double)summary.Clicks / opt.ClickCount, 0, 1)
                : Math.Clamp(summary.ElapsedMs / opt.DurationMs, 0, 1);
        }
        else
        {
            progress = 0;
        }

        switch (summary.Reason)
        {
            case RunStopReason.Completed:
                progress = 1.0;
                ClickerProgressBar.Foreground = AccentBrush;
                ClickerProgressLabel.Text = opt?.LimitMode == ClickerLimitMode.Duration
                    ? $"已完成 {FormatDuration(opt.DurationMs)} 持续点击"
                    : $"已完成 {summary.Clicks:N0} 次点击";
                break;
            case RunStopReason.Stopped:
                ClickerProgressBar.Foreground = WarningBrush;
                ClickerProgressLabel.Text = $"已停止 · 完成 {summary.Clicks:N0} 次点击";
                break;
            default:
                ClickerProgressBar.Foreground = DangerBrush;
                ClickerProgressLabel.Text = "运行失败";
                break;
        }

        ClickerProgressBar.Value = progress * 100.0;
        ClickerProgressPercent.Text = $"{progress * 100.0:0}%";
        _clickerCompletedLatch = summary.Reason == RunStopReason.Completed;

        RestoreAfterTask();
        UpdateControlsState();
        UpdateStatusUi();
        UpdateHud();

        if (summary.Reason == RunStopReason.Failed)
        {
            EnsureWindowVisibleForDialog();
            MessageDialog.ShowError(this, "连点已中断",
                (summary.ErrorMessage ?? "输入注入失败，连点已停止。") + "\n\n如果目标窗口以管理员身份运行，请尝试以管理员身份启动 ClickFlow。");
        }
        else if (summary.Reason == RunStopReason.Completed)
        {
            ShowToast($"连点完成，共点击 {summary.Clicks:N0} 次", ToastKind.Success);
            NotifyHidden("连点完成", $"共点击 {summary.Clicks:N0} 次。");
        }
        else
        {
            ShowToast($"已停止连点，共点击 {summary.Clicks:N0} 次", ToastKind.Info);
            NotifyHidden("连点已停止", $"共点击 {summary.Clicks:N0} 次。");
        }
    }
}

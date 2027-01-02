using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClickFlow.App.Native;
using ClickFlow.App.Views;
using ClickFlow.Core.Clicker;
using ClickFlow.Core.Models;
using ClickFlow.Core.Playback;
using ClickFlow.Core.Utilities;

namespace ClickFlow.App;

public enum ActiveTask
{
    None,
    Clicker,
    Recording,
    Playback
}

public enum ToastKind
{
    Info,
    Success,
    Warning
}

public partial class MainWindow : Window
{
    private const int PreviewLimit = 3000;

    private static readonly Brush AccentBrush = Freeze("#3B5BFF");
    private static readonly Brush SuccessBrush = Freeze("#10B981");
    private static readonly Brush WarningBrush = Freeze("#F59E0B");
    private static readonly Brush DangerBrush = Freeze("#EF4444");
    private static readonly Brush MutedBrush = Freeze("#94A3B8");
    private static readonly Brush CardSelectedBrush = Freeze("#F7F9FF");
    private static readonly Brush CardNormalBrush = Freeze("#FAFBFD");
    private static readonly Brush CardSelectedBorder = Freeze("#C7D4FF");
    private static readonly Brush CardNormalBorder = Freeze("#E2E8F0");

    private readonly ObservableCollection<EventRow> _eventRows = new();
    private readonly HookService _hooks;
    private readonly SendInputSimulator _simulator = new();
    private readonly ClickerEngine _clicker;
    private readonly MacroPlayer _player;
    private readonly HudWindow _hud;
    private readonly AppSettings _settings;
    private readonly string _settingsPath = SettingsStore.DefaultPath;
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _cursorTimer;
    private readonly DispatcherTimer _toastTimer;

    private ActiveTask _activeTask = ActiveTask.None;
    private bool _paused;
    private bool _pickingCoordinate;
    private bool _isClosing;
    private bool _minimizedByUs;
    private WindowState _preMinimizedState = WindowState.Normal;

    // 连点器
    private ClickerOptions? _clickerOptions;
    private bool _clickerCompletedLatch;

    // 录制器
    private MacroRecording? _macro;
    private string? _currentMacroPath;
    private bool _macroDirty;
    private readonly Stopwatch _recordingClock = new();
    private int _uiEventCursor;
    private int _recordingTotal;

    // 回放器
    private PlaybackOptions? _playbackOptions;
    private double _playbackLoopPeriodMs = 1;

    public MainWindow()
    {
        InitializeComponent();

        _settings = SettingsStore.Load(_settingsPath);
        _hud = new HudWindow();

        _hooks = new HookService();
        _hooks.UpdateHotkeys(_settings.Hotkeys);
        _hooks.HotkeyPressed += OnHotkeyPressed;
        _hooks.CoordinatePicked += OnCoordinatePicked;
        _hooks.PickingCanceled += OnPickingCanceled;

        _clicker = new ClickerEngine(_simulator);
        _clicker.Finished += s => Dispatcher.BeginInvoke(new Action(() => HandleClickerFinished(s)));

        _player = new MacroPlayer(_simulator);
        _player.Finished += s => Dispatcher.BeginInvoke(new Action(() => HandlePlaybackFinished(s)));

        EventList.ItemsSource = _eventRows;

        // 默认值
        IntervalField.SetValue(100, raiseEvent: false);
        CountField.SetValue(50, raiseEvent: false);
        DurationField.SetValue(10, raiseEvent: false);
        CoordXField.SetValue(800, raiseEvent: false);
        CoordYField.SetValue(450, raiseEvent: false);
        LoopsField.SetValue(1, raiseEvent: false);
        SpeedField.SetValue(1, raiseEvent: false);
        LoopsField.ValueChanged += (_, _) => UpdatePlaybackPlan();
        SpeedField.ValueChanged += (_, _) => UpdatePlaybackPlan();
        IntervalField.ValueChanged += (_, _) => OnClickerConfigEdited();
        CountField.ValueChanged += (_, _) => OnClickerConfigEdited();
        DurationField.ValueChanged += (_, _) => OnClickerConfigEdited();

        _uiTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _uiTimer.Tick += UiTimer_Tick;

        _cursorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _cursorTimer.Tick += CursorTimer_Tick;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2800) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBorder.Visibility = Visibility.Collapsed;
        };

        Loaded += MainWindow_Loaded;
        SourceInitialized += MainWindow_SourceInitialized;
        StateChanged += (_, _) => UpdateMaximizeIcon();
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int preference = 2; // DWMWCP_ROUND
            NativeMethods.DwmSetWindowAttribute(hwnd, 33, ref preference, sizeof(int));
        }
        catch
        {
            // 旧版 Windows 不支持圆角属性，忽略即可
        }
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _hooks.Install();
        }
        catch (Exception ex)
        {
            AppLog.Error("HookService.Install", ex);
            MessageDialog.ShowError(this, "全局监听启动失败",
                "无法安装全局键盘/鼠标钩子，快捷键、录制与坐标拾取将不可用。\n\n" +
                "请检查安全软件是否拦截了键盘/鼠标监听，然后重新启动 ClickFlow。\n\n详细信息：" + ex.Message);
        }

        // 默认录制目录：软件目录下的 recordings 文件夹（首次启动自动创建）
        RecordingsDirText.ToolTip = EnsureRecordingsDirectorySafe();
        InitTray();
        InitSearch();
        InitRag();
        InitTranslate();
        RefreshHotkeyLabels();
        UpdateClickerVisuals();
        UpdateClickerIdleDisplay();
        ResetTimelineEmptyState();
        ResetPlaybackUi();
        UpdateMacroUi();
        UpdatePlaybackPlan();
        UpdateControlsState();
        UpdateStatusUi();
        UpdateCursorLive();
        UpdateMaximizeIcon();

        _uiTimer.Start();
        _cursorTimer.Start();
    }

    // ===================== Shell =====================

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        ShowCloseChoice();
    }

    private void UpdateMaximizeIcon()
    {
        if (MaximizeIcon == null) return;
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeIcon.Data = (Geometry)FindResource(maximized ? "IconRestore" : "IconMaximize");
        MaximizeButton.ToolTip = maximized ? "还原" : "最大化";
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (ClickerPage == null || RecorderPage == null || SearchPage == null || RagPage == null || TranslatePage == null) return;
        string? page = (sender as FrameworkElement)?.Tag as string;
        ClickerPage.Visibility = page == "Clicker" ? Visibility.Visible : Visibility.Collapsed;
        RecorderPage.Visibility = page == "Recorder" ? Visibility.Visible : Visibility.Collapsed;
        SearchPage.Visibility = page == "Search" ? Visibility.Visible : Visibility.Collapsed;
        RagPage.Visibility = page == "Rag" ? Visibility.Visible : Visibility.Collapsed;
        TranslatePage.Visibility = page == "Translate" ? Visibility.Visible : Visibility.Collapsed;
        if (page == "Clicker") UpdateCursorLive();
        if (page == "Search") OnSearchPageShown();
        if (page == "Rag") OnRagPageShown();
        if (page == "Translate") OnTranslatePageShown();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTask != ActiveTask.None || _pickingCoordinate) return;

        _hooks.SuspendHotkeys(true);
        try
        {
            var dialog = new SettingsWindow(_settings) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.ResultSettings != null)
            {
                var updated = dialog.ResultSettings;
                _settings.Hotkeys = updated.Hotkeys;
                _settings.MinimizeOnStart = updated.MinimizeOnStart;
                _settings.ShowHud = updated.ShowHud;
                _hooks.UpdateHotkeys(_settings.Hotkeys);
                RefreshHotkeyLabels();
                UpdatePlaybackPlan();
                try
                {
                    SettingsStore.Save(_settings, _settingsPath);
                }
                catch (Exception ex)
                {
                    AppLog.Error("SettingsStore.Save", ex);
                    MessageDialog.ShowError(this, "设置保存失败", "快捷键已在本次运行中生效，但写入配置文件失败：\n" + ex.Message);
                    return;
                }
                ShowToast("快捷键与偏好设置已保存", ToastKind.Success);
            }
        }
        finally
        {
            _hooks.SuspendHotkeys(false);
        }
    }

    private void RefreshHotkeyLabels()
    {
        var keys = _settings.Hotkeys;
        string clicker = HotkeyNames.Describe(keys.GetBinding(HotkeyKind.ClickerToggle));
        string record = HotkeyNames.Describe(keys.GetBinding(HotkeyKind.RecordToggle));
        string playback = HotkeyNames.Describe(keys.GetBinding(HotkeyKind.PlaybackToggle));
        string pause = HotkeyNames.Describe(keys.GetBinding(HotkeyKind.PauseResume));
        string translate = HotkeyNames.Describe(keys.GetBinding(HotkeyKind.TranslateSelection));

        SideHotkeyClicker.Text = clicker;
        SideHotkeyRecorder.Text = record;
        SideHotkeyPlayback.Text = playback;
        SideHotkeyPause.Text = pause;
        if (SideHotkeyTranslate != null) SideHotkeyTranslate.Text = translate;
        if (TranslateSelectionHintText != null)
            TranslateSelectionHintText.Text = $"在浏览器、PDF 阅读器、Word 等任意软件中选中单词、短语或段落，按 {translate} 即可在光标旁弹出译文小窗，不打断阅读。";

        ClickerStartHotkeyText.Text = clicker;
        ClickerPauseHotkeyText.Text = pause;
        RecordButtonHotkeyText.Text = record;
        PlaybackStartHotkeyText.Text = playback;
        PlaybackPauseHotkeyText.Text = pause;

        if (SidebarTipText != null)
            SidebarTipText.Text = $"先录制操作，再用 {playback} 循环回放；按 {pause} 可暂停。";
        if (EmptyDesc != null && _activeTask == ActiveTask.None && _macro == null)
            EmptyDesc.Text = $"点击「开始录制」或按 {record}，然后在目标窗口正常操作";
    }

    private void OnHotkeyPressed(HotkeyAction action)
    {
        if (_isClosing) return;
        if (_pickingCoordinate)
        {
            if (action == HotkeyAction.PauseResume) { /* 拾取时忽略 */ }
            return;
        }

        switch (action)
        {
            case HotkeyAction.ClickerToggle:
                if (_activeTask == ActiveTask.Clicker) StopClicker();
                else if (_activeTask == ActiveTask.None) StartClicker();
                break;

            case HotkeyAction.RecordToggle:
                if (_activeTask == ActiveTask.Recording) StopRecording();
                else if (_activeTask == ActiveTask.None) StartRecording();
                break;

            case HotkeyAction.PlaybackToggle:
                if (_activeTask == ActiveTask.Playback) StopPlayback();
                else if (_activeTask == ActiveTask.None) StartPlayback();
                break;

            case HotkeyAction.PauseResume:
                TogglePause();
                break;

            case HotkeyAction.TranslateSelection:
                _ = TranslateSelectionFromHotkeyAsync();
                break;
        }
    }

    private void TogglePause()
    {
        if (_activeTask == ActiveTask.Clicker)
        {
            var state = _clicker.State;
            if (state == RunState.Running)
            {
                _clicker.Pause();
                _paused = true;
            }
            else if (state == RunState.Paused)
            {
                _clicker.Resume();
                _paused = false;
            }
            UpdateClickerProgressUi();
            RefreshUiState();
        }
        else if (_activeTask == ActiveTask.Playback)
        {
            var state = _player.State;
            if (state == RunState.Running)
            {
                _player.Pause();
                _paused = true;
            }
            else if (state == RunState.Paused)
            {
                _player.Resume();
                _paused = false;
            }
            UpdatePlaybackProgressUi();
            RefreshUiState();
        }
    }

    private void RefreshUiState()
    {
        UpdateControlsState();
        UpdateStatusUi();
        UpdateHud();
    }

    // ===================== Window lifecycle =====================

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_isClosing) return;

        // 任务栏关闭、Alt+F4 等外部关闭途径：与点击标题栏 × 一致，先让用户选择退出还是最小化到托盘
        if (!_exitRequested)
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(ShowCloseChoice));
            return;
        }

        if (_activeTask != ActiveTask.None || _pickingCoordinate)
        {
            EnsureWindowVisibleForDialog();
            string message = _activeTask switch
            {
                ActiveTask.Recording => "当前正在录制，退出将停止录制，且尚未保存的录制内容会丢失。确定要退出吗？",
                ActiveTask.Playback => "当前正在回放录制内容，退出将立即停止回放。确定要退出吗？",
                ActiveTask.Clicker => "当前正在连点，退出将立即停止连点。确定要退出吗？",
                _ => "当前正在拾取坐标，确定要退出吗？"
            };
            bool confirmed = MessageDialog.Show(this, "任务仍在进行", message, "退出", "取消", danger: true, warning: true);
            if (!confirmed)
            {
                _exitRequested = false;
                e.Cancel = true;
                return;
            }
        }

        _isClosing = true;
        _uiTimer.Stop();
        _cursorTimer.Stop();
        _toastTimer.Stop();
        DisposeSearch();
        DisposeRag();
        DisposeTranslate();
        _pickingCoordinate = false;
        try { _clicker.Stop(); } catch { }
        try { _player.Stop(); } catch { }
        try { _hooks.Dispose(); } catch { }
        try { _hud.Close(); } catch { }
        try { _tray?.Dispose(); } catch { }
        _tray = null;
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosing = true;
        DisposeSearch();
        DisposeRag();
        DisposeTranslate();
        try { _hooks.Dispose(); } catch { }
        try { _hud.Close(); } catch { }
        try { _tray?.Dispose(); } catch { }
        _tray = null;
        base.OnClosed(e);
    }

    // ===================== Timers =====================

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        if (_isClosing) return;
        try
        {
            if (_activeTask == ActiveTask.Recording)
            {
                PollRecordingEvents();
                UpdateRecordingLiveSummary();
            }
            else if (_activeTask == ActiveTask.Clicker)
            {
                UpdateClickerProgressUi();
            }
            else if (_activeTask == ActiveTask.Playback)
            {
                UpdatePlaybackProgressUi();
            }
            UpdateHud();
        }
        catch (Exception ex)
        {
            AppLog.Error("UiTimer_Tick", ex);
        }
    }

    private void CursorTimer_Tick(object? sender, EventArgs e)
    {
        if (_isClosing || WindowState == WindowState.Minimized) return;
        if (ClickerPage.Visibility == Visibility.Visible)
            UpdateCursorLive();
    }

    private void UpdateCursorLive()
    {
        if (CursorLiveText == null) return;
        var (x, y) = _simulator.GetCursorPosition();
        CursorLiveText.Text = $"光标 ({x}, {y})";
    }

    // ===================== HUD =====================

    private void UpdateHud()
    {
        if (_isClosing) return;

        if (_pickingCoordinate)
        {
            _hud.ShowStatus("拾取坐标", "移动鼠标并单击目标位置", "Esc 取消", Color.FromRgb(0x3B, 0x5B, 0xFF));
            return;
        }

        if (_activeTask == ActiveTask.None || !_settings.ShowHud)
        {
            _hud.HideHud();
            return;
        }

        var keys = _settings.Hotkeys;
        string clickKey = HotkeyNames.Describe(keys.GetBinding(HotkeyKind.ClickerToggle));
        string recordKey = HotkeyNames.Describe(keys.GetBinding(HotkeyKind.RecordToggle));
        string playKey = HotkeyNames.Describe(keys.GetBinding(HotkeyKind.PlaybackToggle));
        string pauseKey = HotkeyNames.Describe(keys.GetBinding(HotkeyKind.PauseResume));

        if (_activeTask == ActiveTask.Recording)
        {
            double elapsed = _recordingClock.Elapsed.TotalMilliseconds;
            _hud.ShowStatus("录制中", $"{FormatDuration(elapsed)} · {_recordingTotal:N0} 个事件", $"{recordKey} 停止",
                Color.FromRgb(0xEF, 0x44, 0x44));
            return;
        }

        if (_activeTask == ActiveTask.Clicker && _clickerOptions != null)
        {
            var opt = _clickerOptions;
            int clicks = _clicker.ClicksCompleted;
            double elapsed = _clicker.ElapsedMs;
            string detail = opt.LimitMode == ClickerLimitMode.Count
                ? $"已完成 {clicks:N0}/{opt.ClickCount:N0} 次 · {FormatDuration(elapsed)}"
                : $"已完成 {clicks:N0} 次 · {FormatDuration(elapsed)}/{FormatDuration(opt.DurationMs)}";
            if (_paused)
            {
                _hud.ShowStatus("连点已暂停", detail, $"{pauseKey} 继续 · {clickKey} 停止", Color.FromRgb(0xF5, 0x9E, 0x0B));
            }
            else
            {
                _hud.ShowStatus("连点中", detail, $"{clickKey} 停止 · {pauseKey} 暂停", Color.FromRgb(0x34, 0xD3, 0x99));
            }
            return;
        }

        if (_activeTask == ActiveTask.Playback && _macro != null && _playbackOptions != null)
        {
            var opt = _playbackOptions;
            long loop = Math.Max(1, _player.CurrentLoop);
            double elapsed = _player.ElapsedMs;
            double loopPos = Math.Clamp(elapsed - (loop - 1) * _playbackLoopPeriodMs, 0, _playbackLoopPeriodMs);
            string loopText = opt.InfiniteLoop ? $"第 {loop} 轮" : $"第 {loop}/{opt.LoopCount} 轮";
            string detail = $"{loopText} · {FormatDuration(loopPos)}/{FormatDuration(_playbackLoopPeriodMs)} · 事件 {_player.EventsPlayed:N0}";
            if (_paused)
            {
                _hud.ShowStatus("回放已暂停", detail, $"{pauseKey} 继续 · {playKey} 停止", Color.FromRgb(0xF5, 0x9E, 0x0B));
            }
            else
            {
                _hud.ShowStatus("回放中", detail, $"{playKey} 停止 · {pauseKey} 暂停", Color.FromRgb(0x6E, 0x8F, 0xFF));
            }
        }
    }

    // ===================== Status & Controls =====================

    private void UpdateStatusUi()
    {
        // 标题栏全局状态
        switch (_activeTask)
        {
            case ActiveTask.Clicker:
                SetStatus(TitleStatusText, TitleStatusDot, _paused ? "已暂停" : "连点中",
                    _paused ? WarningBrush : SuccessBrush, _paused ? "#B45309" : "#047857");
                break;
            case ActiveTask.Recording:
                SetStatus(TitleStatusText, TitleStatusDot, "录制中", DangerBrush, "#B91C1C");
                break;
            case ActiveTask.Playback:
                SetStatus(TitleStatusText, TitleStatusDot, _paused ? "已暂停" : "回放中",
                    _paused ? WarningBrush : AccentBrush, _paused ? "#B45309" : "#2943E0");
                break;
            default:
                SetStatus(TitleStatusText, TitleStatusDot, "空闲", MutedBrush, "#64748B");
                break;
        }

        // 连点器页面状态
        if (_activeTask == ActiveTask.Clicker)
        {
            if (_paused) SetStatus(ClickerStatusText, ClickerStatusDot, "已暂停", WarningBrush, "#B45309");
            else SetStatus(ClickerStatusText, ClickerStatusDot, "运行中", SuccessBrush, "#047857");
        }
        else if (_activeTask == ActiveTask.None && _clickerCompletedLatch)
        {
            SetStatus(ClickerStatusText, ClickerStatusDot, "已完成", SuccessBrush, "#047857");
        }
        else
        {
            SetStatus(ClickerStatusText, ClickerStatusDot, "空闲", MutedBrush, "#64748B");
        }

        // 录制回放页面状态
        if (_activeTask == ActiveTask.Recording)
        {
            SetStatus(RecorderStatusText, RecorderStatusDot, "录制中", DangerBrush, "#B91C1C");
        }
        else if (_activeTask == ActiveTask.Playback)
        {
            if (_paused) SetStatus(RecorderStatusText, RecorderStatusDot, "已暂停", WarningBrush, "#B45309");
            else SetStatus(RecorderStatusText, RecorderStatusDot, "回放中", AccentBrush, "#2943E0");
        }
        else if (_macro != null && _macro.EventCount > 0)
        {
            SetStatus(RecorderStatusText, RecorderStatusDot, "已就绪", SuccessBrush, "#047857");
        }
        else
        {
            SetStatus(RecorderStatusText, RecorderStatusDot, "待录制", MutedBrush, "#64748B");
        }

        UpdateTray();
    }

    private static void SetStatus(TextBlock textBlock, System.Windows.Shapes.Ellipse dot, string text, Brush dotBrush, string textHex)
    {
        textBlock.Text = text;
        dot.Fill = dotBrush;
        textBlock.Foreground = Freeze(textHex);
    }

    private void UpdateControlsState()
    {
        bool idle = _activeTask == ActiveTask.None && !_pickingCoordinate;

        // 连点器
        ClickerSettingsScroll.IsEnabled = idle;
        StartClickerButton.IsEnabled = idle;
        bool clickerActive = _activeTask == ActiveTask.Clicker;
        PauseClickerButton.IsEnabled = clickerActive;
        StopClickerButton.IsEnabled = clickerActive;
        PauseClickerText.Text = clickerActive && _paused ? "继续" : "暂停";
        PauseClickerIcon.Data = (Geometry)FindResource(clickerActive && _paused ? "IconPlay" : "IconPause");

        // 偏好设置
        SettingsButton.IsEnabled = idle;

        // 录制回放
        bool recording = _activeTask == ActiveTask.Recording;
        bool playback = _activeTask == ActiveTask.Playback;
        bool hasMacro = _macro != null && _macro.EventCount > 0;

        RecordButton.IsEnabled = (idle || recording) && _hooks.IsInstalled;
        RecordButtonText.Text = recording ? "停止录制" : "开始录制";
        RecordButtonIcon.Data = (Geometry)FindResource(recording ? "IconStop" : "IconRecordDot");

        ClearButton.IsEnabled = idle && hasMacro;
        OpenButton.IsEnabled = idle;
        SaveButton.IsEnabled = idle && hasMacro;

        StartPlaybackButton.IsEnabled = idle && hasMacro;
        PausePlaybackButton.IsEnabled = playback;
        StopPlaybackButton.IsEnabled = playback;
        PausePlaybackText.Text = playback && _paused ? "继续" : "暂停";
        PausePlaybackIcon.Data = (Geometry)FindResource(playback && _paused ? "IconPlay" : "IconPause");

        bool playbackSettingsEnabled = !playback;
        SpeedField.IsEnabled = playbackSettingsEnabled;
        InfiniteLoopCheck.IsEnabled = playbackSettingsEnabled;
        LoopsField.IsEnabled = playbackSettingsEnabled && InfiniteLoopCheck.IsChecked != true;
        SpeedChipGrid.IsEnabled = playbackSettingsEnabled;
    }

    // ===================== Toast & dialogs =====================

    private void ShowToast(string message, ToastKind kind = ToastKind.Info)
    {
        if (_isClosing) return;
        ToastText.Text = message;
        ToastDot.Fill = kind switch
        {
            ToastKind.Success => Freeze("#34D399"),
            ToastKind.Warning => Freeze("#FBBF24"),
            _ => Freeze("#818CF8")
        };
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void EnsureWindowVisibleForDialog()
    {
        if (_hiddenToTray)
        {
            _hiddenToTray = false;
            Show();
            WindowState = _preHiddenState == WindowState.Minimized ? WindowState.Normal : _preHiddenState;
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = _preMinimizedState == WindowState.Minimized ? WindowState.Normal : _preMinimizedState;
            _minimizedByUs = false;
        }
        Activate();
        WindowActivation.BringToForeground(this);
        UpdateTray();
    }

    private void MinimizeForTask()
    {
        if (_hiddenToTray) return;
        if (!_settings.MinimizeOnStart) return;
        if (WindowState == WindowState.Minimized) return;
        _preMinimizedState = WindowState;
        _minimizedByUs = true;
        WindowState = WindowState.Minimized;
    }

    private void MinimizeForPicker()
    {
        if (_hiddenToTray) return;
        if (WindowState == WindowState.Minimized) return;
        _preMinimizedState = WindowState;
        _minimizedByUs = true;
        WindowState = WindowState.Minimized;
    }

    private void RestoreAfterTask()
    {
        if (_hiddenToTray) return;
        if (!_minimizedByUs) return;
        _minimizedByUs = false;
        if (WindowState == WindowState.Minimized)
        {
            WindowState = _preMinimizedState == WindowState.Minimized ? WindowState.Normal : _preMinimizedState;
            Activate();
            WindowActivation.BringToForeground(this);
        }
    }

    /// <summary>确保软件目录下的 recordings 文件夹存在；失败时记录日志并返回路径，由保存操作给出错误提示。</summary>
    private string EnsureRecordingsDirectorySafe()
    {
        try
        {
            return AppPaths.EnsureRecordingsDirectory();
        }
        catch (Exception ex)
        {
            AppLog.Error("EnsureRecordingsDirectory", ex);
            return AppPaths.RecordingsDirectory;
        }
    }

    // ===================== Helpers =====================

    internal static string FormatDuration(double ms)
    {
        if (double.IsNaN(ms) || ms < 0) ms = 0;
        var ts = TimeSpan.FromMilliseconds(ms);
        return ms >= 3_600_000
            ? $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 100}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 100}";
    }

    private static Brush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}

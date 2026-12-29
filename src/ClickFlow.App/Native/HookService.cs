using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using ClickFlow.Core.Models;
using ClickFlow.Core.Recording;
using static ClickFlow.App.Native.NativeMethods;

namespace ClickFlow.App.Native;

public enum HotkeyAction
{
    ClickerToggle,
    RecordToggle,
    PlaybackToggle,
    PauseResume
}

/// <summary>
/// 全局低级键鼠钩子：
/// 1) 全局快捷键（仅响应物理按键，吞掉快捷键事件，不进入目标窗口，也不被录制）；
/// 2) 录制鼠标移动、按键、滚轮、键盘输入（忽略 SendInput 注入的事件，避免回放被再次录制）；
/// 3) 坐标拾取（吞掉拾取点击 / Esc，不触发目标窗口）。
/// 钩子回调运行在安装它的 UI 线程消息循环中，回调内只做轻量工作，重活通过 Dispatcher 异步派发。
/// </summary>
public sealed class HookService : IDisposable
{
    // 仅供自动化测试：设置环境变量 CLICKFLOW_TEST_INPUT=1 后，钩子也接受 SendInput 注入的输入，
    // 便于无人值守地验证坐标拾取、录制与全局快捷键。正常使用时不设置该变量。
    private static readonly bool AcceptInjectedInput = Environment.GetEnvironmentVariable("CLICKFLOW_TEST_INPUT") == "1";

    private readonly Dispatcher _dispatcher;
    private readonly LowLevelHookProc _keyboardProc;
    private readonly LowLevelHookProc _mouseProc;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private bool _installed;
    private bool _disposed;

    private readonly Dictionary<int, HotkeyAction> _hotkeyMap = new();
    private readonly HashSet<int> _heldHotkeys = new();
    private bool _hotkeysSuspended;

    private readonly object _recorderSync = new();
    private MacroBuilder? _recorder;
    private volatile bool _recording;
    private double _ignoreInputUntilMs;

    private volatile bool _pickerActive;
    private bool _pickerConsumeUp;
    private bool _swallowEscUp;

    public HookService()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _keyboardProc = KeyboardHookProc;
        _mouseProc = MouseHookProc;
        UpdateHotkeys(new HotkeySettings());
    }

    public event Action<HotkeyAction>? HotkeyPressed;

    /// <summary>坐标拾取完成，参数为物理屏幕像素坐标。</summary>
    public event Action<int, int>? CoordinatePicked;

    public event Action? PickingCanceled;

    public bool IsRecording => _recording;

    public bool IsPicking => _pickerActive;

    public bool IsInstalled => _installed;

    public void Install()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(HookService));
        if (_installed) return;

        IntPtr module = GetModuleHandle(null);
        _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, module, 0);
        if (_keyboardHook == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法安装全局键盘钩子");

        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
        if (_mouseHook == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
            throw new Win32Exception(error, "无法安装全局鼠标钩子");
        }

        _installed = true;
    }

    public void UpdateHotkeys(HotkeySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _hotkeyMap.Clear();
        _hotkeyMap[settings.ClickerToggle] = HotkeyAction.ClickerToggle;
        _hotkeyMap[settings.RecordToggle] = HotkeyAction.RecordToggle;
        _hotkeyMap[settings.PlaybackToggle] = HotkeyAction.PlaybackToggle;
        _hotkeyMap[settings.PauseResume] = HotkeyAction.PauseResume;
        _heldHotkeys.Clear();
    }

    public void SuspendHotkeys(bool suspend)
    {
        _hotkeysSuspended = suspend;
        if (suspend) _heldHotkeys.Clear();
    }

    public void StartRecording(ScreenRect screen, ScreenRect virtualScreen)
    {
        lock (_recorderSync)
        {
            _recorder = new MacroBuilder(screen, virtualScreen);
            _recording = true;
            // 忽略启动瞬间的残余输入（例如点击界面按钮时的按键抬起）
            _ignoreInputUntilMs = _clock.Elapsed.TotalMilliseconds + 180;
        }
    }

    public MacroRecording? StopRecording()
    {
        lock (_recorderSync)
        {
            if (!_recording) return null;
            _recording = false;
            var builder = _recorder;
            _recorder = null;
            return builder?.Complete();
        }
    }

    public List<MacroEvent> GetRecordingEventsFrom(int index, int maxCount, out int totalCount)
    {
        lock (_recorderSync)
        {
            if (_recorder == null)
            {
                totalCount = 0;
                return new List<MacroEvent>();
            }
            return _recorder.CopyEventsFrom(index, maxCount, out totalCount);
        }
    }

    public void BeginCoordinatePick()
    {
        _pickerActive = true;
        _pickerConsumeUp = false;
        _swallowEscUp = false;
    }

    public void CancelCoordinatePick()
    {
        if (!_pickerActive) return;
        _pickerActive = false;
        _pickerConsumeUp = false;
        PickingCanceled?.Invoke();
    }

    private void Post(Action action)
    {
        try
        {
            if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
            _dispatcher.BeginInvoke(action, DispatcherPriority.Input);
        }
        catch (Exception ex)
        {
            AppLog.Error("HookService.Post", ex);
        }
    }

    private IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                bool injected = (info.flags & (LLKHF_INJECTED | LLKHF_LOWER_IL_INJECTED)) != 0;
                if (!injected || AcceptInjectedInput)
                {
                    int msg = unchecked((int)wParam.ToInt64());
                    bool isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                    bool isUp = msg is WM_KEYUP or WM_SYSKEYUP;

                    if (isDown || isUp)
                    {
                        int vk = (int)info.vkCode;

                        // 拾取坐标时 Esc 取消
                        if (_swallowEscUp && vk == VK_ESCAPE)
                        {
                            if (isUp) _swallowEscUp = false;
                            return (IntPtr)1;
                        }

                        if (_pickerActive)
                        {
                            if (vk == VK_ESCAPE)
                            {
                                if (isDown)
                                {
                                    _pickerActive = false;
                                    _pickerConsumeUp = false;
                                    _swallowEscUp = true;
                                    Post(() => PickingCanceled?.Invoke());
                                }
                                return (IntPtr)1;
                            }

                            // 拾取期间吞掉已配置的全局快捷键
                            if (_hotkeyMap.ContainsKey(vk))
                                return (IntPtr)1;

                            return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
                        }

                        // 全局快捷键
                        if (!_hotkeysSuspended && _hotkeyMap.TryGetValue(vk, out var action))
                        {
                            if (isDown)
                            {
                                if (_heldHotkeys.Add(vk))
                                {
                                    var captured = action;
                                    Post(() => HotkeyPressed?.Invoke(captured));
                                }
                            }
                            else
                            {
                                _heldHotkeys.Remove(vk);
                            }
                            return (IntPtr)1;
                        }

                        // 录制键盘事件
                        if (_recording && !_hotkeysSuspended)
                        {
                            double now = _clock.Elapsed.TotalMilliseconds;
                            if (now >= _ignoreInputUntilMs)
                            {
                                bool extended = (info.flags & LLKHF_EXTENDED) != 0;
                                lock (_recorderSync)
                                {
                                    _recorder?.AddKey(vk, (int)(info.scanCode & 0xFF), extended, isDown, now);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("KeyboardHookProc", ex);
            }
        }

        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                bool injected = (info.flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0;
                if (!injected || AcceptInjectedInput)
                {
                    int msg = unchecked((int)wParam.ToInt64());
                    int x = info.pt.X;
                    int y = info.pt.Y;

                    // 拾取时吞掉触发拾取的那次左键抬起
                    if (_pickerConsumeUp && msg == WM_LBUTTONUP)
                    {
                        _pickerConsumeUp = false;
                        return (IntPtr)1;
                    }

                    if (_pickerActive)
                    {
                        if (msg == WM_LBUTTONDOWN)
                        {
                            _pickerActive = false;
                            _pickerConsumeUp = true;
                            int px = x, py = y;
                            Post(() => CoordinatePicked?.Invoke(px, py));
                            return (IntPtr)1;
                        }
                        // 拾取期间其它鼠标事件照常传递
                        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                    }

                    if (_recording && !_hotkeysSuspended)
                    {
                        double now = _clock.Elapsed.TotalMilliseconds;
                        if (now >= _ignoreInputUntilMs)
                        {
                            lock (_recorderSync)
                            {
                                var builder = _recorder;
                                if (builder != null)
                                {
                                    switch (msg)
                                    {
                                        case WM_MOUSEMOVE:
                                            builder.AddMouseMove(x, y, now);
                                            break;
                                        case WM_LBUTTONDOWN:
                                            builder.AddMouseButton(MouseButtonKind.Left, true, x, y, now);
                                            break;
                                        case WM_LBUTTONUP:
                                            builder.AddMouseButton(MouseButtonKind.Left, false, x, y, now);
                                            break;
                                        case WM_RBUTTONDOWN:
                                            builder.AddMouseButton(MouseButtonKind.Right, true, x, y, now);
                                            break;
                                        case WM_RBUTTONUP:
                                            builder.AddMouseButton(MouseButtonKind.Right, false, x, y, now);
                                            break;
                                        case WM_MBUTTONDOWN:
                                            builder.AddMouseButton(MouseButtonKind.Middle, true, x, y, now);
                                            break;
                                        case WM_MBUTTONUP:
                                            builder.AddMouseButton(MouseButtonKind.Middle, false, x, y, now);
                                            break;
                                        case WM_XBUTTONDOWN:
                                        case WM_XBUTTONUP:
                                        {
                                            int xButton = (int)((info.mouseData >> 16) & 0xFFFF);
                                            var kind = xButton == XBUTTON2 ? MouseButtonKind.X2 : MouseButtonKind.X1;
                                            builder.AddMouseButton(kind, msg == WM_XBUTTONDOWN, x, y, now);
                                            break;
                                        }
                                        case WM_MOUSEWHEEL:
                                        {
                                            int delta = unchecked((short)((info.mouseData >> 16) & 0xFFFF));
                                            builder.AddMouseWheel(x, y, delta, false, now);
                                            break;
                                        }
                                        case WM_MOUSEHWHEEL:
                                        {
                                            int delta = unchecked((short)((info.mouseData >> 16) & 0xFFFF));
                                            builder.AddMouseWheel(x, y, delta, true, now);
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("MouseHookProc", ex);
            }
        }

        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _recording = false;
        _pickerActive = false;

        if (_keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        _installed = false;
    }
}

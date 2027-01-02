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
    PauseResume,
    TranslateSelection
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

    private readonly List<(int VirtualKey, HotkeyModifiers Modifiers, HotkeyAction Action)> _hotkeyBindings = new();
    private readonly HashSet<int> _heldModifiers = new();
    private readonly HashSet<int> _swallowedHotkeyKeys = new();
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

    /// <summary>全局鼠标按下（左 / 右 / 中键），参数为物理屏幕像素坐标；用于点击其它窗口时自动收起划词浮窗等。</summary>
    public event Action<int, int>? MouseButtonDown;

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
        _hotkeyBindings.Clear();
        Add(HotkeyKind.ClickerToggle, HotkeyAction.ClickerToggle);
        Add(HotkeyKind.RecordToggle, HotkeyAction.RecordToggle);
        Add(HotkeyKind.PlaybackToggle, HotkeyAction.PlaybackToggle);
        Add(HotkeyKind.PauseResume, HotkeyAction.PauseResume);
        Add(HotkeyKind.TranslateSelection, HotkeyAction.TranslateSelection);
        _swallowedHotkeyKeys.Clear();
        _heldModifiers.Clear();

        void Add(HotkeyKind kind, HotkeyAction action)
        {
            var binding = settings.GetBinding(kind);
            if (HotkeySettings.IsBindableKey(binding.VirtualKey))
                _hotkeyBindings.Add((binding.VirtualKey, binding.Modifiers, action));
        }
    }

    public void SuspendHotkeys(bool suspend)
    {
        _hotkeysSuspended = suspend;
        if (suspend)
        {
            _swallowedHotkeyKeys.Clear();
            _heldModifiers.Clear();
        }
    }

    private bool IsBoundMainKey(int vk)
    {
        foreach (var binding in _hotkeyBindings)
            if (binding.VirtualKey == vk) return true;
        return false;
    }

    private HotkeyModifiers CurrentModifiers()
    {
        var mods = HotkeyModifiers.None;
        if (_heldModifiers.Contains(0xA2) || _heldModifiers.Contains(0xA3)) mods |= HotkeyModifiers.Control;
        if (_heldModifiers.Contains(0xA4) || _heldModifiers.Contains(0xA5)) mods |= HotkeyModifiers.Alt;
        if (_heldModifiers.Contains(0xA0) || _heldModifiers.Contains(0xA1)) mods |= HotkeyModifiers.Shift;
        return mods;
    }

    private bool IsWinKeyDown() => _heldModifiers.Contains(0x5B) || _heldModifiers.Contains(0x5C);

    private bool TryMatchHotkey(int vk, HotkeyModifiers modifiers, out HotkeyAction action)
    {
        foreach (var binding in _hotkeyBindings)
        {
            if (binding.VirtualKey == vk && binding.Modifiers == modifiers)
            {
                action = binding.Action;
                return true;
            }
        }
        action = default;
        return false;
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

                            // 拾取期间吞掉已配置全局快捷键的主键
                            if (IsBoundMainKey(vk))
                                return (IntPtr)1;

                            return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
                        }

                        // 已触发快捷键的按键抬起（以及长按自动重复）一并吞掉，不进入目标窗口
                        if (isUp && _swallowedHotkeyKeys.Remove(vk))
                            return (IntPtr)1;

                        if (HotkeySettings.IsModifierKey(vk))
                        {
                            // 左右修饰键分别跟踪；修饰键本身照常传给目标窗口，只吞掉与之组合的主键
                            if (isDown) _heldModifiers.Add(vk);
                            else _heldModifiers.Remove(vk);
                        }
                        else
                        {
                            if (isDown && _swallowedHotkeyKeys.Contains(vk))
                                return (IntPtr)1; // 长按自动重复

                            // 全局快捷键：主键与当前按住的 Ctrl / Alt / Shift 完全匹配时触发（Win 组合键放行给系统）
                            if (!_hotkeysSuspended && isDown && !IsWinKeyDown()
                                && TryMatchHotkey(vk, CurrentModifiers(), out var action))
                            {
                                _swallowedHotkeyKeys.Add(vk);
                                var captured = action;
                                Post(() => HotkeyPressed?.Invoke(captured));
                                return (IntPtr)1;
                            }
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

                    if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN)
                    {
                        int px = x, py = y;
                        Post(() => MouseButtonDown?.Invoke(px, py));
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

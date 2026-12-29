using System.Runtime.InteropServices;
using ClickFlow.Core.Input;
using ClickFlow.Core.Models;
using static ClickFlow.App.Native.NativeMethods;

namespace ClickFlow.App.Native;

/// <summary>基于 Win32 SendInput 的键鼠注入实现。</summary>
public sealed class SendInputSimulator : IInputSimulator
{
    private readonly int _inputSize = Marshal.SizeOf<INPUT>();

    public SendInputSimulator()
    {
        if (_inputSize != 40 && IntPtr.Size == 8)
            throw new InvalidOperationException($"INPUT 结构体大小异常：{_inputSize}");
    }

    public (int X, int Y) GetCursorPosition()
    {
        return GetCursorPos(out var pt) ? (pt.X, pt.Y) : (0, 0);
    }

    public void MoveTo(int x, int y)
    {
        var screen = ScreenMetrics.GetVirtualScreen();
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    dx = NormalizeAbsolute(x, screen.X, screen.Width),
                    dy = NormalizeAbsolute(y, screen.Y, screen.Height),
                    dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK
                }
            }
        };
        Send(input);
    }

    public void MouseButton(MouseButtonKind button, bool down)
    {
        uint flags;
        uint data = 0;
        switch (button)
        {
            case MouseButtonKind.Left:
                flags = down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP;
                break;
            case MouseButtonKind.Right:
                flags = down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP;
                break;
            case MouseButtonKind.Middle:
                flags = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP;
                break;
            case MouseButtonKind.X1:
                flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP;
                data = XBUTTON1;
                break;
            case MouseButtonKind.X2:
                flags = down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP;
                data = XBUTTON2;
                break;
            default:
                throw new InputSimulationException($"不支持的鼠标按键：{button}");
        }

        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion { mi = new MOUSEINPUT { mouseData = data, dwFlags = flags } }
        };
        Send(input);
    }

    public void MouseWheel(int delta, bool horizontal)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion
            {
                mi = new MOUSEINPUT
                {
                    mouseData = unchecked((uint)delta),
                    dwFlags = horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL
                }
            }
        };
        Send(input);
    }

    public void Key(int virtualKey, int scanCode, bool extended, bool down)
    {
        uint flags = 0;
        ushort vk = 0;
        ushort scan = 0;

        if (scanCode > 0 && scanCode <= 0xFF)
        {
            flags |= KEYEVENTF_SCANCODE;
            scan = (ushort)scanCode;
        }
        else
        {
            vk = (ushort)(virtualKey & 0xFF);
        }

        if (extended) flags |= KEYEVENTF_EXTENDEDKEY;
        if (!down) flags |= KEYEVENTF_KEYUP;

        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } }
        };
        Send(input);
    }

    private void Send(INPUT input)
    {
        var inputs = new[] { input };
        uint sent = SendInput(1, inputs, _inputSize);
        if (sent != 1)
        {
            int error = Marshal.GetLastWin32Error();
            string code = error != 0 ? $"错误码 {error}" : "未返回错误码";
            throw new InputSimulationException(
                $"系统拒绝了输入注入（{code}）。目标窗口可能以管理员身份运行，请尝试以管理员身份启动 ClickFlow。");
        }
    }

    /// <summary>把物理屏幕坐标转换为 0–65535 的绝对坐标（虚拟桌面坐标系）。</summary>
    public static int NormalizeAbsolute(int coordinate, int origin, int size)
    {
        if (size <= 1) return 0;
        double normalized = (coordinate - origin) * 65535.0 / (size - 1);
        if (normalized < 0) normalized = 0;
        if (normalized > 65535) normalized = 65535;
        return (int)Math.Round(normalized);
    }
}

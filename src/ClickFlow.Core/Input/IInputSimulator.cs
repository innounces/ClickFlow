using ClickFlow.Core.Models;

namespace ClickFlow.Core.Input;

/// <summary>输入注入失败（例如目标窗口权限更高、SendInput 被系统拦截）。</summary>
public sealed class InputSimulationException : Exception
{
    public InputSimulationException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>平台输入模拟抽象，便于在测试中替换为虚拟输入设备。</summary>
public interface IInputSimulator
{
    (int X, int Y) GetCursorPosition();
    void MoveTo(int x, int y);
    void MouseButton(MouseButtonKind button, bool down);
    void MouseWheel(int delta, bool horizontal);
    void Key(int virtualKey, int scanCode, bool extended, bool down);
}

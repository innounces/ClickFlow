using ClickFlow.Core.Models;

namespace ClickFlow.Core.Utilities;

public static class MacroValidator
{
    /// <summary>
    /// 检查录制中的鼠标坐标是否都位于当前屏幕（虚拟桌面）范围内。
    /// 显示器布局变化后，越界坐标可能导致误点，因此回放前需要拦截。
    /// </summary>
    public static bool TryFindOutOfScreenEvent(MacroRecording macro, ScreenRect screen, out int eventIndex, out MacroEvent? badEvent)
    {
        eventIndex = -1;
        badEvent = null;
        if (macro.Events == null) return false;

        for (int i = 0; i < macro.Events.Count; i++)
        {
            var ev = macro.Events[i];
            if (!ev.IsMouseEvent) continue;
            if (!screen.Contains(ev.X, ev.Y))
            {
                eventIndex = i;
                badEvent = ev;
                return true;
            }
        }
        return false;
    }

    public static string? ValidateForScreen(MacroRecording macro, ScreenRect screen)
    {
        if (TryFindOutOfScreenEvent(macro, screen, out int index, out var bad))
        {
            return $"第 {index + 1} 个事件位于 ({bad!.X}, {bad.Y})，超出当前屏幕范围（{screen.X}, {screen.Y}）–（{screen.Right - 1}, {screen.Bottom - 1}）。" +
                   "录制时的显示器布局可能与现在不同，已阻止回放以避免误点。";
        }
        return null;
    }
}

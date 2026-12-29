using ClickFlow.Core.Models;

namespace ClickFlow.App.Native;

internal static class ScreenMetrics
{
    /// <summary>物理像素的虚拟桌面范围（多显示器时为所有屏幕的并集）。</summary>
    public static ScreenRect GetVirtualScreen()
    {
        int x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        if (w <= 0 || h <= 0)
        {
            w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
            h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
            x = 0;
            y = 0;
        }
        return new ScreenRect(x, y, Math.Max(w, 1), Math.Max(h, 1));
    }

    /// <summary>主显示器范围（物理像素）。</summary>
    public static ScreenRect GetPrimaryScreen()
    {
        int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
        int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
        return new ScreenRect(0, 0, Math.Max(w, 1), Math.Max(h, 1));
    }
}

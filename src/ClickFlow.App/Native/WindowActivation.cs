using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using static ClickFlow.App.Native.NativeMethods;

namespace ClickFlow.App.Native;

internal static class WindowActivation
{
    /// <summary>
    /// 把窗口可靠地恢复到前台。Windows 的前台锁会阻止后台进程调用 SetForegroundWindow，
    /// 这里通过临时附加前台线程的输入队列来绕过限制，保证任务结束后主窗口一定可见。
    /// </summary>
    public static void BringToForeground(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            IntPtr foreground = GetForegroundWindow();
            uint currentThread = GetCurrentThreadId();
            uint foregroundThread = foreground != IntPtr.Zero ? GetWindowThreadProcessId(foreground, out _) : 0;
            uint targetThread = GetWindowThreadProcessId(hwnd, out _);

            bool attachFg = foregroundThread != 0 && foregroundThread != currentThread &&
                            AttachThreadInput(currentThread, foregroundThread, true);
            bool attachTarget = targetThread != 0 && targetThread != currentThread &&
                                AttachThreadInput(currentThread, targetThread, true);
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                SetFocus(hwnd);
            }
            finally
            {
                if (attachTarget) AttachThreadInput(currentThread, targetThread, false);
                if (attachFg) AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
        catch
        {
            // 激活失败不影响任务状态，窗口仍然保持可见
        }
    }
}

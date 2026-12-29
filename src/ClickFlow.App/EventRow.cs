using System.Windows.Media;
using ClickFlow.Core.Models;
using ClickFlow.Core.Utilities;

namespace ClickFlow.App;

public sealed class EventRow
{
    public string TimeText { get; init; } = string.Empty;
    public string BadgeText { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public Brush BadgeBackground { get; init; } = Brushes.Transparent;
    public Brush BadgeForeground { get; init; } = Brushes.Black;
}

public static class EventRowFactory
{
    private static readonly Brush MoveBg = Freeze("#EEF2FF");
    private static readonly Brush MoveFg = Freeze("#4F46E5");
    private static readonly Brush MouseBg = Freeze("#E0F2FE");
    private static readonly Brush MouseFg = Freeze("#0369A1");
    private static readonly Brush WheelBg = Freeze("#FEF3C7");
    private static readonly Brush WheelFg = Freeze("#B45309");
    private static readonly Brush KeyBg = Freeze("#DCFCE7");
    private static readonly Brush KeyFg = Freeze("#15803D");

    public static EventRow Create(MacroEvent ev)
    {
        string time = FormatEventTime(ev.TimeMs);
        switch (ev.Type)
        {
            case MacroEventType.MouseMove:
                return new EventRow
                {
                    TimeText = time,
                    BadgeText = "移动",
                    BadgeBackground = MoveBg,
                    BadgeForeground = MoveFg,
                    Detail = $"移动到 ({ev.X}, {ev.Y})"
                };

            case MacroEventType.MouseDown:
            case MacroEventType.MouseUp:
                return new EventRow
                {
                    TimeText = time,
                    BadgeText = MouseButtonNames.Display(ev.Button),
                    BadgeBackground = MouseBg,
                    BadgeForeground = MouseFg,
                    Detail = $"{(ev.Type == MacroEventType.MouseDown ? "按下" : "抬起")} ({ev.X}, {ev.Y})"
                };

            case MacroEventType.MouseWheel:
            {
                string direction;
                if (ev.Horizontal)
                    direction = ev.WheelDelta > 0 ? "向右" : "向左";
                else
                    direction = ev.WheelDelta > 0 ? "向上" : "向下";
                return new EventRow
                {
                    TimeText = time,
                    BadgeText = "滚轮",
                    BadgeBackground = WheelBg,
                    BadgeForeground = WheelFg,
                    Detail = $"{direction}滚动 {Math.Abs(ev.WheelDelta)} ({ev.X}, {ev.Y})"
                };
            }

            case MacroEventType.KeyDown:
            case MacroEventType.KeyUp:
                return new EventRow
                {
                    TimeText = time,
                    BadgeText = "按键",
                    BadgeBackground = KeyBg,
                    BadgeForeground = KeyFg,
                    Detail = $"{KeyNames.Describe(ev.VirtualKey, ev.ScanCode, ev.Extended)} {(ev.Type == MacroEventType.KeyDown ? "按下" : "抬起")}"
                };

            default:
                return new EventRow
                {
                    TimeText = time,
                    BadgeText = "事件",
                    BadgeBackground = MoveBg,
                    BadgeForeground = MoveFg,
                    Detail = ev.Type.ToString()
                };
        }
    }

    public static string FormatEventTime(double ms)
    {
        if (double.IsNaN(ms) || ms < 0) ms = 0;
        var ts = TimeSpan.FromMilliseconds(ms);
        return ms >= 3_600_000
            ? $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds:000}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds:000}";
    }

    private static Brush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}

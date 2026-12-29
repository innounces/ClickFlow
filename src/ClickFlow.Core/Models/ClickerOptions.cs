namespace ClickFlow.Core.Models;

public enum MouseButtonKind
{
    Left,
    Right,
    Middle,
    X1,
    X2
}

public enum ClickerPositionMode
{
    Cursor,
    Fixed
}

public enum ClickerLimitMode
{
    Count,
    Duration
}

public enum RunState
{
    Idle,
    Running,
    Paused
}

/// <summary>屏幕（或虚拟桌面）的物理像素矩形。</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public bool Contains(int x, int y) =>
        Width > 0 && Height > 0 && x >= X && x < X + Width && y >= Y && y < Y + Height;
}

public sealed class ClickerOptions
{
    public const double MinIntervalMs = 1;
    public const double MaxIntervalMs = 3_600_000;
    public const int MinClicks = 1;
    public const int MaxClicks = 10_000_000;
    public const double MinDurationMs = 100;
    public const double MaxDurationMs = 86_400_000;

    public MouseButtonKind Button { get; set; } = MouseButtonKind.Left;
    public ClickerPositionMode PositionMode { get; set; } = ClickerPositionMode.Cursor;
    public int X { get; set; }
    public int Y { get; set; }
    public double IntervalMs { get; set; } = 100;
    public ClickerLimitMode LimitMode { get; set; } = ClickerLimitMode.Count;
    public int ClickCount { get; set; } = 50;
    public double DurationMs { get; set; } = 10_000;

    /// <summary>校验参数。传入 screen 时同时校验固定坐标是否位于屏幕内。</summary>
    public List<string> Validate(ScreenRect? screen = null)
    {
        var errors = new List<string>();

        if (!Enum.IsDefined(Button))
            errors.Add("请选择有效的鼠标按键");

        if (!Enum.IsDefined(PositionMode))
            errors.Add("请选择有效的点击位置模式");

        if (!Enum.IsDefined(LimitMode))
            errors.Add("请选择有效的执行方式");

        if (double.IsNaN(IntervalMs) || double.IsInfinity(IntervalMs) || IntervalMs < MinIntervalMs || IntervalMs > MaxIntervalMs)
            errors.Add("点击间隔需在 1–3,600,000 ms 之间");

        if (LimitMode == ClickerLimitMode.Count)
        {
            if (ClickCount < MinClicks || ClickCount > MaxClicks)
                errors.Add("点击次数需在 1–10,000,000 之间");
        }
        else if (LimitMode == ClickerLimitMode.Duration)
        {
            if (double.IsNaN(DurationMs) || double.IsInfinity(DurationMs) || DurationMs < MinDurationMs || DurationMs > MaxDurationMs)
                errors.Add("持续时长需在 0.1 秒–24 小时之间");
        }

        if (PositionMode == ClickerPositionMode.Fixed)
        {
            if (X < -100_000 || X > 100_000 || Y < -100_000 || Y > 100_000)
                errors.Add("固定坐标 X / Y 超出有效范围");
            else if (screen is { } s && !s.Contains(X, Y))
                errors.Add($"固定坐标 ({X}, {Y}) 超出当前屏幕范围（{s.X}, {s.Y}）–（{s.Right - 1}, {s.Bottom - 1}）");
        }

        return errors;
    }
}

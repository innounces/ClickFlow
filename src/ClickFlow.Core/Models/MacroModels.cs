namespace ClickFlow.Core.Models;

public enum MacroEventType
{
    MouseMove,
    MouseDown,
    MouseUp,
    MouseWheel,
    KeyDown,
    KeyUp
}

public sealed class MacroEvent
{
    /// <summary>相对于录制开始（首个事件）的毫秒数。</summary>
    public double TimeMs { get; set; }
    public MacroEventType Type { get; set; }

    // 鼠标事件
    public int X { get; set; }
    public int Y { get; set; }
    public MouseButtonKind Button { get; set; }
    public int WheelDelta { get; set; }
    public bool Horizontal { get; set; }

    // 键盘事件
    public int VirtualKey { get; set; }
    public int ScanCode { get; set; }
    public bool Extended { get; set; }

    public bool IsMouseEvent => Type is MacroEventType.MouseMove or MacroEventType.MouseDown or MacroEventType.MouseUp or MacroEventType.MouseWheel;
}

public sealed class MacroRecording
{
    public string Name { get; set; } = "未命名录制";
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public double DurationMs { get; set; }
    public ScreenRect Screen { get; set; } = new(0, 0, 1920, 1080);
    public ScreenRect VirtualScreen { get; set; } = new(0, 0, 1920, 1080);
    public List<MacroEvent> Events { get; set; } = new();

    public int EventCount => Events.Count;
}

public static class MouseButtonNames
{
    public static string Display(MouseButtonKind button) => button switch
    {
        MouseButtonKind.Left => "左键",
        MouseButtonKind.Right => "右键",
        MouseButtonKind.Middle => "中键",
        MouseButtonKind.X1 => "侧键 4",
        MouseButtonKind.X2 => "侧键 5",
        _ => button.ToString()
    };

    public static string ToJson(MouseButtonKind button) => button switch
    {
        MouseButtonKind.Left => "left",
        MouseButtonKind.Right => "right",
        MouseButtonKind.Middle => "middle",
        MouseButtonKind.X1 => "x1",
        MouseButtonKind.X2 => "x2",
        _ => throw new ArgumentOutOfRangeException(nameof(button))
    };

    public static bool TryParse(string? text, out MouseButtonKind button)
    {
        switch (text)
        {
            case "left": button = MouseButtonKind.Left; return true;
            case "right": button = MouseButtonKind.Right; return true;
            case "middle": button = MouseButtonKind.Middle; return true;
            case "x1": button = MouseButtonKind.X1; return true;
            case "x2": button = MouseButtonKind.X2; return true;
            default: button = MouseButtonKind.Left; return false;
        }
    }
}

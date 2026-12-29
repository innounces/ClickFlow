using ClickFlow.Core.Models;

namespace ClickFlow.Core.Recording;

/// <summary>
/// 录制事件构建器：负责时间归一化、鼠标移动降采样与事件列表线程安全访问。
/// 第一个事件的时间会被归一化为 0，因此回放时不会包含“开始录制后迟迟没有操作”的空闲等待。
/// </summary>
public sealed class MacroBuilder
{
    private readonly object _sync = new();
    private readonly List<MacroEvent> _events = new();
    private readonly ScreenRect _screen;
    private readonly ScreenRect _virtualScreen;

    private double? _originRawMs;
    private double _lastMoveRawMs = double.NegativeInfinity;
    private bool _hasCursor;
    private int _lastCursorX;
    private int _lastCursorY;

    public MacroBuilder(ScreenRect screen, ScreenRect? virtualScreen = null)
    {
        _screen = screen;
        _virtualScreen = virtualScreen ?? screen;
    }

    /// <summary>鼠标移动事件的最小采样间隔（毫秒）。</summary>
    public double MinMoveIntervalMs { get; set; } = 6.0;

    /// <summary>允许的最大事件数，防止超长录制耗尽内存。</summary>
    public int MaxEvents { get; set; } = 1_000_000;

    public bool IsFull { get; private set; }

    public int Count
    {
        get { lock (_sync) return _events.Count; }
    }

    public void AddMouseMove(int x, int y, double rawTimestampMs)
    {
        lock (_sync)
        {
            if (IsFull) return;

            // 位置没有变化：不重复记录
            if (_hasCursor && x == _lastCursorX && y == _lastCursorY)
                return;

            // 采样限流（与上一次被接受的移动比较）
            if (!double.IsNegativeInfinity(_lastMoveRawMs) && rawTimestampMs - _lastMoveRawMs < MinMoveIntervalMs)
                return;

            var ev = new MacroEvent
            {
                Type = MacroEventType.MouseMove,
                TimeMs = Normalize(rawTimestampMs),
                X = x,
                Y = y
            };
            Accept(ev);
            _lastMoveRawMs = rawTimestampMs;
            _lastCursorX = x;
            _lastCursorY = y;
            _hasCursor = true;
        }
    }

    public void AddMouseButton(MouseButtonKind button, bool down, int x, int y, double rawTimestampMs)
    {
        lock (_sync)
        {
            if (IsFull) return;
            var ev = new MacroEvent
            {
                Type = down ? MacroEventType.MouseDown : MacroEventType.MouseUp,
                TimeMs = Normalize(rawTimestampMs),
                X = x,
                Y = y,
                Button = button
            };
            Accept(ev);
            _lastCursorX = x;
            _lastCursorY = y;
            _hasCursor = true;
            _lastMoveRawMs = double.NegativeInfinity;
        }
    }

    public void AddMouseWheel(int x, int y, int delta, bool horizontal, double rawTimestampMs)
    {
        if (delta == 0) return;
        lock (_sync)
        {
            if (IsFull) return;
            var ev = new MacroEvent
            {
                Type = MacroEventType.MouseWheel,
                TimeMs = Normalize(rawTimestampMs),
                X = x,
                Y = y,
                WheelDelta = delta,
                Horizontal = horizontal
            };
            Accept(ev);
            _lastCursorX = x;
            _lastCursorY = y;
            _hasCursor = true;
            _lastMoveRawMs = double.NegativeInfinity;
        }
    }

    public void AddKey(int virtualKey, int scanCode, bool extended, bool down, double rawTimestampMs)
    {
        lock (_sync)
        {
            if (IsFull) return;
            var ev = new MacroEvent
            {
                Type = down ? MacroEventType.KeyDown : MacroEventType.KeyUp,
                TimeMs = Normalize(rawTimestampMs),
                VirtualKey = virtualKey,
                ScanCode = scanCode,
                Extended = extended
            };
            Accept(ev);
        }
    }

    /// <summary>复制从 index 开始的最多 maxCount 个事件，用于界面增量刷新。</summary>
    public List<MacroEvent> CopyEventsFrom(int index, int maxCount, out int totalCount)
    {
        lock (_sync)
        {
            totalCount = _events.Count;
            if (index < 0) index = 0;
            if (index >= _events.Count || maxCount <= 0)
                return new List<MacroEvent>();
            int count = Math.Min(maxCount, _events.Count - index);
            return _events.GetRange(index, count);
        }
    }

    public MacroRecording Complete(string? name = null)
    {
        lock (_sync)
        {
            double duration = _events.Count > 0 ? _events[^1].TimeMs : 0;
            return new MacroRecording
            {
                Name = string.IsNullOrWhiteSpace(name) ? "未命名录制" : name.Trim(),
                CreatedAtUtc = DateTime.UtcNow,
                DurationMs = duration,
                Screen = _screen,
                VirtualScreen = _virtualScreen,
                Events = new List<MacroEvent>(_events)
            };
        }
    }

    private double Normalize(double rawTimestampMs)
    {
        if (_originRawMs is null)
            _originRawMs = rawTimestampMs;

        double t = rawTimestampMs - _originRawMs.Value;
        if (t < 0 || double.IsNaN(t) || double.IsInfinity(t)) t = 0;

        if (_events.Count > 0 && t < _events[^1].TimeMs)
            t = _events[^1].TimeMs;

        return Math.Round(t, 3);
    }

    private void Accept(MacroEvent ev)
    {
        if (_events.Count >= MaxEvents)
        {
            IsFull = true;
            return;
        }

        _events.Add(ev);
    }
}

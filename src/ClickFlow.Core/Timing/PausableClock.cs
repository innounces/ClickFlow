using System.Diagnostics;

namespace ClickFlow.Core.Timing;

/// <summary>
/// 可暂停的单调时钟：暂停期间时间冻结，恢复后从暂停处继续累计。
/// </summary>
public sealed class PausableClock
{
    private readonly object _sync = new();
    private long _accumulatedTicks;
    private long _segmentStartTicks;
    private bool _paused;

    public PausableClock()
    {
        _segmentStartTicks = Stopwatch.GetTimestamp();
    }

    public bool IsPaused
    {
        get { lock (_sync) return _paused; }
    }

    public TimeSpan Elapsed
    {
        get
        {
            lock (_sync)
            {
                long ticks = _accumulatedTicks;
                if (!_paused)
                    ticks += Stopwatch.GetTimestamp() - _segmentStartTicks;
                return TimeSpan.FromSeconds((double)ticks / Stopwatch.Frequency);
            }
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (_paused) return;
            _accumulatedTicks += Stopwatch.GetTimestamp() - _segmentStartTicks;
            _paused = true;
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (!_paused) return;
            _segmentStartTicks = Stopwatch.GetTimestamp();
            _paused = false;
        }
    }
}

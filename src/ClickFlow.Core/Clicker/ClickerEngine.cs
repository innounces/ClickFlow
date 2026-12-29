using ClickFlow.Core.Input;
using ClickFlow.Core.Models;
using ClickFlow.Core.Timing;

namespace ClickFlow.Core.Clicker;

public enum RunStopReason
{
    Completed,
    Stopped,
    Failed
}

public sealed class ClickerSummary
{
    public int Clicks { get; init; }
    public double ElapsedMs { get; init; }
    public RunStopReason Reason { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// 连点引擎。独立后台线程按绝对时间表点击，支持暂停、恢复、随时停止与异常释放。
/// </summary>
public sealed class ClickerEngine
{
    private readonly IInputSimulator _input;
    private readonly object _sync = new();

    private PausableClock? _clock;
    private PauseGate? _gate;
    private CancellationTokenSource? _cts;
    private Thread? _thread;
    private RunState _state = RunState.Idle;
    private int _clicks;

    public ClickerEngine(IInputSimulator input)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
    }

    public RunState State
    {
        get { lock (_sync) return _state; }
    }

    public int ClicksCompleted => Volatile.Read(ref _clicks);

    public double ElapsedMs
    {
        get
        {
            PausableClock? clock;
            lock (_sync) clock = _clock;
            return clock?.Elapsed.TotalMilliseconds ?? 0;
        }
    }

    /// <summary>运行结束（自然完成 / 被停止 / 异常失败）时触发，在线程池线程上调用。</summary>
    public event Action<ClickerSummary>? Finished;

    public void Start(ClickerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = options.Validate();
        if (errors.Count > 0)
            throw new ArgumentException(string.Join("；", errors), nameof(options));

        lock (_sync)
        {
            if (_state != RunState.Idle || (_thread != null && _thread.IsAlive))
                throw new InvalidOperationException("连点器正在运行中");

            var clock = new PausableClock();
            var gate = new PauseGate();
            var cts = new CancellationTokenSource();
            _clock = clock;
            _gate = gate;
            _cts = cts;
            _clicks = 0;
            _state = RunState.Running;
            _thread = new Thread(() => RunLoop(options, clock, gate, cts))
            {
                IsBackground = true,
                Name = "ClickFlow.Clicker",
                Priority = ThreadPriority.AboveNormal
            };
            _thread.Start();
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            if (_state != RunState.Running) return;
            _clock?.Pause();
            _gate?.Pause();
            _state = RunState.Paused;
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            if (_state != RunState.Paused) return;
            _clock?.Resume();
            _gate?.Resume();
            _state = RunState.Running;
        }
    }

    /// <summary>请求停止并等待后台线程退出（通常数毫秒内返回）。</summary>
    public void Stop()
    {
        Thread? thread;
        lock (_sync)
        {
            _cts?.Cancel();
            _gate?.Resume();
            thread = _thread;
        }

        if (thread != null && thread != Thread.CurrentThread)
            thread.Join(2500);
    }

    private void RunLoop(ClickerOptions options, PausableClock clock, PauseGate gate, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        int clicks = 0;
        bool buttonDown = false;
        var reason = RunStopReason.Completed;
        string? error = null;

        try
        {
            (int X, int Y) target = options.PositionMode == ClickerPositionMode.Cursor
                ? _input.GetCursorPosition()
                : (options.X, options.Y);

            while (true)
            {
                if (!gate.WaitWhilePaused(ct))
                {
                    reason = RunStopReason.Stopped;
                    break;
                }

                if (LimitReached(options, clicks, clock))
                    break;

                bool performed = false;
                lock (_sync)
                {
                    if (ct.IsCancellationRequested)
                    {
                        reason = RunStopReason.Stopped;
                        break;
                    }

                    if (_gate != gate || gate.IsPaused)
                        continue;

                    if (LimitReached(options, clicks, clock))
                        break;

                    _input.MoveTo(target.X, target.Y);
                    _input.MouseButton(options.Button, true);
                    buttonDown = true;
                    _input.MouseButton(options.Button, false);
                    buttonDown = false;
                    performed = true;
                }

                if (!performed) continue;

                clicks++;
                Volatile.Write(ref _clicks, clicks);

                double nextMs;
                if (options.LimitMode == ClickerLimitMode.Count)
                {
                    if (clicks >= options.ClickCount) break;
                    nextMs = clicks * options.IntervalMs;
                }
                else
                {
                    // 时长模式：最后一次点击后等到时长结束，而不是等到下一次点击。
                    nextMs = Math.Min(clicks * options.IntervalMs, options.DurationMs);
                }

                if (!PreciseWait.WaitUntil(clock, gate, TimeSpan.FromMilliseconds(nextMs), ct))
                {
                    reason = RunStopReason.Stopped;
                    break;
                }

                if (LimitReached(options, clicks, clock))
                    break;
            }
        }
        catch (Exception ex)
        {
            reason = RunStopReason.Failed;
            error = ex.Message;
            try
            {
                if (buttonDown) _input.MouseButton(options.Button, false);
            }
            catch
            {
                // 释放失败不应覆盖原始异常信息
            }
        }
        finally
        {
            double elapsed = clock.Elapsed.TotalMilliseconds;
            lock (_sync)
            {
                if (ReferenceEquals(_gate, gate))
                {
                    _state = RunState.Idle;
                    _clock = null;
                    _gate = null;
                    _cts = null;
                    _thread = null;
                }
            }

            try { cts.Dispose(); } catch { }
            try { gate.Dispose(); } catch { }

            var summary = new ClickerSummary
            {
                Clicks = clicks,
                ElapsedMs = elapsed,
                Reason = reason,
                ErrorMessage = error
            };
            Finished?.Invoke(summary);
        }
    }

    private static bool LimitReached(ClickerOptions options, int clicks, PausableClock clock)
    {
        if (options.LimitMode == ClickerLimitMode.Count)
            return clicks >= options.ClickCount;

        // 时长模式按计划时刻判断：第 clicks 次点击计划在 clicks * interval 时刻执行，
        // 仅当该时刻早于持续时长才继续点击。时钟在暂停时冻结，所以暂停会顺延结束时间。
        return clicks * options.IntervalMs >= options.DurationMs - 1e-9;
    }
}

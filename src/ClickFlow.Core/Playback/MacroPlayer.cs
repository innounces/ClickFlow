using ClickFlow.Core.Input;
using ClickFlow.Core.Models;
using ClickFlow.Core.Timing;

namespace ClickFlow.Core.Playback;

public sealed class PlaybackOptions
{
    public const double MinSpeed = 0.25;
    public const double MaxSpeed = 4.0;
    public const int MinLoops = 1;
    public const int MaxLoops = 1_000_000;

    /// <summary>回放速度倍率：2.0 表示两倍速。</summary>
    public double Speed { get; set; } = 1.0;

    /// <summary>循环次数；InfiniteLoop 为 true 时忽略。</summary>
    public int LoopCount { get; set; } = 1;

    public bool InfiniteLoop { get; set; }

    public List<string> Validate(MacroRecording? macro = null)
    {
        var errors = new List<string>();
        if (double.IsNaN(Speed) || double.IsInfinity(Speed) || Speed < MinSpeed || Speed > MaxSpeed)
            errors.Add($"回放速度需在 {MinSpeed:0.##}×–{MaxSpeed:0.##}× 之间");

        if (!InfiniteLoop && (LoopCount < MinLoops || LoopCount > MaxLoops))
            errors.Add("循环次数需在 1–1,000,000 之间");

        if (macro != null && (macro.Events == null || macro.Events.Count == 0))
            errors.Add("没有可回放的事件");

        return errors;
    }
}

public enum PlaybackStopReason
{
    Completed,
    Stopped,
    Failed
}

public sealed class PlaybackSummary
{
    public PlaybackStopReason Reason { get; init; }
    public int LoopsCompleted { get; init; }
    public int EventsPlayed { get; init; }
    public double ElapsedMs { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// 宏回放引擎：按绝对时间表注入鼠标/键盘事件，支持变速、循环、暂停、随时停止。
/// 暂停、停止、结束或异常时都会释放仍按下的按键和鼠标键，避免“卡键”。
/// </summary>
public sealed class MacroPlayer
{
    /// <summary>极短宏的最小循环周期，避免单事件宏在循环时瞬间连续触发。</summary>
    public const double MinLoopPeriodMs = 20.0;

    private readonly IInputSimulator _input;
    private readonly object _sync = new();
    private readonly object _injectLock = new();

    private readonly HashSet<MouseButtonKind> _pressedButtons = new();
    private readonly HashSet<KeyIdentity> _pressedKeys = new();

    private PausableClock? _clock;
    private PauseGate? _gate;
    private CancellationTokenSource? _cts;
    private Thread? _thread;
    private RunState _state = RunState.Idle;

    private int _eventsPlayed;
    private long _currentLoop;
    private int _loopsCompleted;

    public MacroPlayer(IInputSimulator input)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
    }

    public RunState State
    {
        get { lock (_sync) return _state; }
    }

    /// <summary>当前正在执行第几轮（从 1 开始）。</summary>
    public long CurrentLoop => Interlocked.Read(ref _currentLoop);

    public int LoopsCompleted => Volatile.Read(ref _loopsCompleted);

    public int EventsPlayed => Volatile.Read(ref _eventsPlayed);

    public double ElapsedMs
    {
        get
        {
            PausableClock? clock;
            lock (_sync) clock = _clock;
            return clock?.Elapsed.TotalMilliseconds ?? 0;
        }
    }

    public event Action<PlaybackSummary>? Finished;

    public void Start(MacroRecording macro, PlaybackOptions options)
    {
        ArgumentNullException.ThrowIfNull(macro);
        ArgumentNullException.ThrowIfNull(options);
        if (macro.Events == null || macro.Events.Count == 0)
            throw new ArgumentException("没有可回放的事件", nameof(macro));

        var errors = options.Validate(macro);
        if (errors.Count > 0)
            throw new ArgumentException(string.Join("；", errors), nameof(options));

        lock (_sync)
        {
            if (_state != RunState.Idle || (_thread != null && _thread.IsAlive))
                throw new InvalidOperationException("回放引擎正在运行中");

            var clock = new PausableClock();
            var gate = new PauseGate();
            var cts = new CancellationTokenSource();
            _clock = clock;
            _gate = gate;
            _cts = cts;
            _eventsPlayed = 0;
            _loopsCompleted = 0;
            _currentLoop = 0;
            _state = RunState.Running;
            _pressedButtons.Clear();
            _pressedKeys.Clear();

            _thread = new Thread(() => RunLoop(macro, options, clock, gate, cts))
            {
                IsBackground = true,
                Name = "ClickFlow.Player",
                Priority = ThreadPriority.AboveNormal
            };
            _thread.Start();
        }
    }

    public void Pause()
    {
        lock (_injectLock)
        {
            lock (_sync)
            {
                if (_state != RunState.Running) return;
                _clock?.Pause();
                _gate?.Pause();
                _state = RunState.Paused;
                // 暂停期间不保持按键/鼠标键按下状态
                ReleaseAllPressedLocked(suppressErrors: true);
            }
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

    /// <summary>请求停止并等待后台线程退出。</summary>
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

    private void RunLoop(MacroRecording macro, PlaybackOptions options, PausableClock clock, PauseGate gate, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var events = macro.Events;
        double speed = options.Speed;
        double loopPeriodMs = Math.Max(macro.DurationMs, MinLoopPeriodMs) / speed;
        long loopIndex = 0;
        var reason = PlaybackStopReason.Completed;
        string? error = null;

        try
        {
            while (true)
            {
                if (ct.IsCancellationRequested)
                {
                    reason = PlaybackStopReason.Stopped;
                    break;
                }

                if (!options.InfiniteLoop && loopIndex >= options.LoopCount)
                    break;

                Interlocked.Exchange(ref _currentLoop, loopIndex + 1);
                double loopStartMs = loopPeriodMs * loopIndex;
                bool aborted = false;
                int i = 0;

                while (i < events.Count)
                {
                    if (ct.IsCancellationRequested)
                    {
                        aborted = true;
                        reason = PlaybackStopReason.Stopped;
                        break;
                    }

                    if (!gate.WaitWhilePaused(ct))
                    {
                        aborted = true;
                        reason = PlaybackStopReason.Stopped;
                        break;
                    }

                    var ev = events[i];
                    double targetMs = loopStartMs + ev.TimeMs / speed;
                    if (!PreciseWait.WaitUntil(clock, gate, TimeSpan.FromMilliseconds(targetMs), ct))
                    {
                        aborted = true;
                        reason = PlaybackStopReason.Stopped;
                        break;
                    }

                    bool injected = false;
                    lock (_injectLock)
                    {
                        lock (_sync)
                        {
                            if (ReferenceEquals(_gate, gate) && !gate.IsPaused && !ct.IsCancellationRequested)
                            {
                                InjectEventLocked(ev);
                                injected = true;
                            }
                        }
                    }

                    if (injected)
                    {
                        i++;
                        continue;
                    }

                    if (ct.IsCancellationRequested)
                    {
                        aborted = true;
                        reason = PlaybackStopReason.Stopped;
                        break;
                    }
                    // 恰好在目标时刻进入暂停：等待恢复后重试同一个事件（活跃时间已到，会立即注入）。
                }

                if (aborted) break;

                // 一轮结束：释放录制结束时仍处于按下状态的键鼠。
                lock (_injectLock)
                {
                    lock (_sync)
                    {
                        if (ReferenceEquals(_gate, gate) && !gate.IsPaused && !ct.IsCancellationRequested)
                            ReleaseAllPressedLocked(suppressErrors: false);
                    }
                }

                if (ct.IsCancellationRequested)
                {
                    reason = PlaybackStopReason.Stopped;
                    break;
                }

                Volatile.Write(ref _loopsCompleted, (int)Math.Min(loopIndex + 1, int.MaxValue));

                bool isLastLoop = !options.InfiniteLoop && loopIndex + 1 >= options.LoopCount;
                if (isLastLoop) break;

                // 以绝对时间等待下一轮起点，保持循环节奏稳定。
                double nextLoopMs = loopPeriodMs * (loopIndex + 1);
                if (!PreciseWait.WaitUntil(clock, gate, TimeSpan.FromMilliseconds(nextLoopMs), ct))
                {
                    reason = PlaybackStopReason.Stopped;
                    break;
                }

                loopIndex++;
            }
        }
        catch (Exception ex)
        {
            reason = PlaybackStopReason.Failed;
            error = ex.Message;
        }
        finally
        {
            double elapsed = clock.Elapsed.TotalMilliseconds;
            int played = Volatile.Read(ref _eventsPlayed);
            int completed = Volatile.Read(ref _loopsCompleted);

            lock (_injectLock)
            {
                lock (_sync)
                {
                    ReleaseAllPressedLocked(suppressErrors: true);
                    if (ReferenceEquals(_gate, gate))
                    {
                        _state = RunState.Idle;
                        _clock = null;
                        _gate = null;
                        _cts = null;
                        _thread = null;
                    }
                }
            }

            try { cts.Dispose(); } catch { }
            try { gate.Dispose(); } catch { }

            Finished?.Invoke(new PlaybackSummary
            {
                Reason = reason,
                LoopsCompleted = completed,
                EventsPlayed = played,
                ElapsedMs = elapsed,
                ErrorMessage = error
            });
        }
    }

    private void InjectEventLocked(MacroEvent ev)
    {
        switch (ev.Type)
        {
            case MacroEventType.MouseMove:
                _input.MoveTo(ev.X, ev.Y);
                break;

            case MacroEventType.MouseDown:
                _input.MoveTo(ev.X, ev.Y);
                _input.MouseButton(ev.Button, true);
                _pressedButtons.Add(ev.Button);
                break;

            case MacroEventType.MouseUp:
                _input.MoveTo(ev.X, ev.Y);
                _input.MouseButton(ev.Button, false);
                _pressedButtons.Remove(ev.Button);
                break;

            case MacroEventType.MouseWheel:
                _input.MoveTo(ev.X, ev.Y);
                _input.MouseWheel(ev.WheelDelta, ev.Horizontal);
                break;

            case MacroEventType.KeyDown:
                _input.Key(ev.VirtualKey, ev.ScanCode, ev.Extended, true);
                _pressedKeys.Add(new KeyIdentity(ev.VirtualKey, ev.ScanCode, ev.Extended));
                break;

            case MacroEventType.KeyUp:
                _input.Key(ev.VirtualKey, ev.ScanCode, ev.Extended, false);
                _pressedKeys.Remove(new KeyIdentity(ev.VirtualKey, ev.ScanCode, ev.Extended));
                break;

            default:
                throw new InputSimulationException($"不支持的录制事件类型：{ev.Type}");
        }

        Interlocked.Increment(ref _eventsPlayed);
    }

    private void ReleaseAllPressedLocked(bool suppressErrors)
    {
        foreach (var button in _pressedButtons.ToArray())
        {
            try
            {
                _input.MouseButton(button, false);
            }
            catch
            {
                if (!suppressErrors) throw;
            }
        }
        _pressedButtons.Clear();

        foreach (var key in _pressedKeys.ToArray())
        {
            try
            {
                _input.Key(key.VirtualKey, key.ScanCode, key.Extended, false);
            }
            catch
            {
                if (!suppressErrors) throw;
            }
        }
        _pressedKeys.Clear();
    }

    private readonly record struct KeyIdentity(int VirtualKey, int ScanCode, bool Extended);
}

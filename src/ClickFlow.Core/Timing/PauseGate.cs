namespace ClickFlow.Core.Timing;

/// <summary>
/// 暂停闸门。暂停时阻塞等待，恢复或取消时立刻唤醒等待线程。
/// </summary>
public sealed class PauseGate : IDisposable
{
    private readonly ManualResetEventSlim _resumeEvent = new(true);
    private readonly AutoResetEvent _changedEvent = new(false);
    private volatile bool _isPaused;
    private bool _disposed;

    public bool IsPaused => _isPaused;

    /// <summary>暂停或恢复时都会触发，用于唤醒正在计时的线程。</summary>
    public WaitHandle ChangedHandle => _changedEvent;

    public void Pause()
    {
        if (_isPaused) return;
        _isPaused = true;
        _resumeEvent.Reset();
        _changedEvent.Set();
    }

    public void Resume()
    {
        if (!_isPaused) return;
        _isPaused = false;
        _resumeEvent.Set();
        _changedEvent.Set();
    }

    /// <summary>如果处于暂停状态则阻塞，直到恢复或取消。返回 false 表示已取消。</summary>
    public bool WaitWhilePaused(CancellationToken ct)
    {
        while (_isPaused)
        {
            if (ct.IsCancellationRequested) return false;
            int index = WaitHandle.WaitAny(new[] { ct.WaitHandle, _resumeEvent.WaitHandle }, 50);
            if (index == 0) return false;
        }
        return !ct.IsCancellationRequested;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _resumeEvent.Dispose();
        _changedEvent.Dispose();
    }
}

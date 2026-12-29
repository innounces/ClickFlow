using System.Diagnostics;

namespace ClickFlow.Core.Timing;

/// <summary>
/// 高精度、可中断、可暂停的等待器。
/// 远距离等待时分段休眠以便及时响应取消/暂停；最后约 2ms 使用自旋，
/// 配合 timeBeginPeriod(1) 可把定时误差控制在毫秒级，且不会累积漂移
/// （调用方始终以绝对目标时刻计算等待）。
/// </summary>
public static class PreciseWait
{
    /// <summary>
    /// 等待直到 clock 的活跃时间达到 target。
    /// 返回 false 表示被取消；暂停期间不消耗活跃时间。
    /// 若在目标时刻恰逢暂停，会阻塞到恢复后再返回 true，调用方应再次检查暂停状态。
    /// </summary>
    public static bool WaitUntil(PausableClock clock, PauseGate gate, TimeSpan target, CancellationToken ct)
    {
        int spinCounter = 0;
        while (true)
        {
            if (ct.IsCancellationRequested) return false;
            if (!gate.WaitWhilePaused(ct)) return false;

            TimeSpan remaining = target - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                if (gate.IsPaused) continue;
                return !ct.IsCancellationRequested;
            }

            double remainingMs = remaining.TotalMilliseconds;
            if (remainingMs > 8)
            {
                // 分段等待，最长 20ms 唤醒一次，保证取消/暂停响应速度。
                int waitMs = (int)Math.Min(remainingMs - 4, 20);
                if (waitMs < 1) waitMs = 1;
                int index = WaitHandle.WaitAny(new[] { ct.WaitHandle, gate.ChangedHandle }, waitMs);
                if (index == 0) return false;
            }
            else if (remainingMs > 2)
            {
                int index = WaitHandle.WaitAny(new[] { ct.WaitHandle, gate.ChangedHandle }, 1);
                if (index == 0) return false;
            }
            else
            {
                Thread.SpinWait(60);
                if ((++spinCounter & 0x3F) == 0)
                {
                    Thread.Yield();
                    if (gate.IsPaused) continue;
                }
            }
        }
    }

    /// <summary>不依赖时钟的简单高精度等待（用于测试或辅助场景）。</summary>
    public static void SpinUntil(Stopwatch sw, TimeSpan target, CancellationToken ct)
    {
        while (sw.Elapsed < target)
        {
            if (ct.IsCancellationRequested) return;
            if (target - sw.Elapsed > TimeSpan.FromMilliseconds(2))
                Thread.Sleep(1);
            else
                Thread.SpinWait(60);
        }
    }
}

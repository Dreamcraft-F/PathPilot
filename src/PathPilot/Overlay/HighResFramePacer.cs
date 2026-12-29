using System.Diagnostics;
using PathPilot.Platform;

namespace PathPilot.Overlay;

/// <summary>
/// Windows 10/11 原生高精度硬件可等待定时器（CREATE_WAITABLE_TIMER_HIGH_RESOLUTION）驱动的零分配帧节拍器：
/// - 亚毫秒级精度（~0.3ms 抖动），无需全局 timeBeginPeriod(1) 即可稳定输出 80fps（交互态）与 30fps（休眠态）；
/// - 通过零分配 Win32 PostMessage(WM_APP_FRAME_TICK) 唤醒 UI 线程，并做单帧在途合并（绝不堆积延迟）；
/// - 完全不依赖 WPF CompositionTarget.Rendering（彻底解决无 WPF 窗口时跌落到 28.5fps 顿挫的问题）。
/// </summary>
internal sealed class HighResFramePacer : IDisposable
{
    private readonly IntPtr _targetHwnd;
    private readonly IntPtr _timerHandle;
    private readonly IntPtr _wakeEvent;
    private readonly Thread _thread;

    private volatile bool _running = true;
    private volatile bool _highFreq = true;
    private volatile bool _paused;
    private int _frameQueued;
    private long _frameQueuedTickMs;
    private const long StaleFrameTimeoutMs = 450;

    private readonly double _activeIntervalMs;
    private readonly double _dormantIntervalMs;
    private const uint WaitInfinite = 0xFFFFFFFF;

    public HighResFramePacer(IntPtr targetHwnd, double activeFps = 80.0, double dormantFps = 30.0, bool startPaused = false)
    {
        _targetHwnd = targetHwnd;
        _paused = startPaused;
        _activeIntervalMs = 1000.0 / Math.Clamp(activeFps, 15.0, 120.0);
        _dormantIntervalMs = 1000.0 / Math.Clamp(dormantFps, 10.0, 60.0);
        _timerHandle = NativeMethods.CreateWaitableTimerEx(
            IntPtr.Zero,
            null,
            NativeMethods.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
            NativeMethods.TIMER_ALL_ACCESS);

        if (_timerHandle == IntPtr.Zero)
        {
            _timerHandle = NativeMethods.CreateWaitableTimerEx(
                IntPtr.Zero,
                null,
                0,
                NativeMethods.TIMER_ALL_ACCESS);
        }

        _wakeEvent = NativeMethods.CreateEvent(IntPtr.Zero, bManualReset: false, bInitialState: false, lpName: null);

        _thread = new Thread(Loop)
        {
            Name = "PathPilot.FramePacer",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal
        };
        _thread.Start();
    }

    public void SetHighFreq(bool highFreq)
    {
        if (_highFreq == highFreq) return;
        _highFreq = highFreq;
        if (highFreq && _wakeEvent != IntPtr.Zero)
        {
            NativeMethods.SetEvent(_wakeEvent);
        }
    }

    public void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        if (!paused && _wakeEvent != IntPtr.Zero)
        {
            NativeMethods.SetEvent(_wakeEvent);
        }
    }

    public void WakeNow()
    {
        _paused = false;
        _highFreq = true;
        Interlocked.Exchange(ref _frameQueued, 0);
        if (_wakeEvent != IntPtr.Zero)
        {
            NativeMethods.SetEvent(_wakeEvent);
        }
    }

    /// <summary>
    /// UI 线程收到 WM_APP_FRAME_TICK 后调用，释放单帧在途锁以便节拍器投递下一帧。
    /// </summary>
    public void AcknowledgeFrame()
    {
        Interlocked.Exchange(ref _frameQueued, 0);
    }

    private void Loop()
    {
        var handles = new[] { _timerHandle, _wakeEvent };
        var wakeHandles = new[] { _wakeEvent };
        var sw = Stopwatch.StartNew();
        var nextDeadlineMs = sw.Elapsed.TotalMilliseconds;

        while (_running)
        {
            if (_paused)
            {
                if (_wakeEvent != IntPtr.Zero)
                {
                    NativeMethods.WaitForMultipleObjects(1, wakeHandles, false, WaitInfinite);
                }
                else
                {
                    Thread.Sleep(100);
                }
                if (!_running) break;
                nextDeadlineMs = sw.Elapsed.TotalMilliseconds;
                continue;
            }

            var intervalMs = _highFreq ? _activeIntervalMs : _dormantIntervalMs;
            var nowMs = sw.Elapsed.TotalMilliseconds;
            if (nextDeadlineMs < nowMs - intervalMs * 2)
            {
                nextDeadlineMs = nowMs;
            }
            nextDeadlineMs += intervalMs;

            var waitMs = nextDeadlineMs - nowMs;
            if (waitMs > 0.3 && _timerHandle != IntPtr.Zero)
            {
                var due100Ns = -(long)(waitMs * 10000.0);
                NativeMethods.SetWaitableTimer(_timerHandle, ref due100Ns, 0, IntPtr.Zero, IntPtr.Zero, false);
                var waitResult = NativeMethods.WaitForMultipleObjects(2, handles, false, 1000);
                if (!_running) break;

                // 若由 WakeNow / 切高频事件提前打断休眠等待，立刻重置截止线并投递首帧
                if (waitResult == 1)
                {
                    nextDeadlineMs = sw.Elapsed.TotalMilliseconds;
                }
            }
            else if (_timerHandle == IntPtr.Zero)
            {
                Thread.Sleep(_highFreq ? 12 : 33);
                if (!_running) break;
            }

            // 若极端场景（锁屏安全桌面/待机切换）导致某次 WM_APP_FRAME_TICK 丢失，450ms 后自动解除在途锁自愈，绝不永久停摆
            var nowTickMs = Environment.TickCount64;
            if (Volatile.Read(ref _frameQueued) == 1 &&
                nowTickMs - Volatile.Read(ref _frameQueuedTickMs) >= StaleFrameTimeoutMs)
            {
                Interlocked.Exchange(ref _frameQueued, 0);
            }

            if (Interlocked.CompareExchange(ref _frameQueued, 1, 0) == 0)
            {
                Volatile.Write(ref _frameQueuedTickMs, nowTickMs);
                if (!NativeMethods.PostMessage(_targetHwnd, NativeMethods.WM_APP_FRAME_TICK, IntPtr.Zero, IntPtr.Zero))
                {
                    Interlocked.Exchange(ref _frameQueued, 0);
                }
            }
        }
    }

    public void Dispose()
    {
        if (!_running) return;
        _running = false;
        if (_wakeEvent != IntPtr.Zero)
        {
            NativeMethods.SetEvent(_wakeEvent);
        }
        try { _thread.Join(300); } catch { }

        if (_timerHandle != IntPtr.Zero) NativeMethods.CloseHandle(_timerHandle);
        if (_wakeEvent != IntPtr.Zero) NativeMethods.CloseHandle(_wakeEvent);
    }
}

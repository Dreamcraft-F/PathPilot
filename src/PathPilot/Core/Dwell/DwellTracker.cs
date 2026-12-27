using PathPilot.Core.Models;

namespace PathPilot.Core.Dwell;

/// <summary>
/// 停留防抖结算器（彻底解决一路双击“路过目录刷屏”问题，并结算真实停留时长）：
/// - 用户切入某目录后，先挂起等待 MinDwellMs（默认 1.5 秒）；
/// - 若在 1.5 秒内继续双击进入子目录，旧目录挂起被取消，不污染历史；
/// - 停留达到阈值后触发 PathConfirmed 入库，离开该目录时再通过 DwellFlushed 结算额外真实停留时长。
/// </summary>
public sealed class DwellTracker : IDisposable
{
    private readonly object _sync = new();
    private readonly int _minDwellMs;
    private readonly TimeSpan _reconfirmCooldown;

    private CancellationTokenSource? _pendingCts;
    private string? _pendingNorm;
    private string? _pendingDisplay;
    private long _pendingHwnd;
    private DateTimeOffset _pendingStartUtc;

    private string? _confirmedNorm;
    private string? _confirmedDisplay;
    private DateTimeOffset _confirmedAtUtc;
    private readonly Dictionary<string, DateTimeOffset> _lastConfirmedUtc = new(StringComparer.Ordinal);

    public event Action<string, long, long>? PathConfirmed; // (displayPath, initialDwellMs, windowHwnd)
    public event Action<string, long>? DwellFlushed;        // (displayPath, extraDwellMs)

    public DwellTracker(int minDwellMs = 1500, int reconfirmCooldownMs = 5000)
    {
        _minDwellMs = Math.Max(0, minDwellMs);
        _reconfirmCooldown = TimeSpan.FromMilliseconds(Math.Max(0, reconfirmCooldownMs));
    }

    /// <summary>
    /// 观察到资源管理器当前位于 rawPath（传 null 表示离开了资源管理器窗口）。
    /// </summary>
    public void Observe(string? rawPath, long windowHwnd = 0)
    {
        var now = DateTimeOffset.UtcNow;
        var norm = string.IsNullOrWhiteSpace(rawPath) ? null : PathRecord.Normalize(rawPath);
        var display = string.IsNullOrWhiteSpace(rawPath) ? null : PathRecord.CleanDisplay(rawPath);

        string? flushPath = null;
        long flushExtraMs = 0;
        CancellationToken token = CancellationToken.None;
        bool scheduleNew = false;

        lock (_sync)
        {
            // 如果与当前已确认或正挂起的路径完全一致，忽略重复通知
            if (norm != null && (norm == _pendingNorm || (norm == _confirmedNorm && _pendingNorm == null)))
            {
                return;
            }

            // 取消上一个尚未达标的“路过”挂起
            CancelPendingLocked();

            // 结算上一个已确认路径的真实停留时长
            if (_confirmedNorm != null && _confirmedDisplay != null)
            {
                var elapsed = (long)(now - _confirmedAtUtc).TotalMilliseconds;
                if (elapsed > 200)
                {
                    flushPath = _confirmedDisplay;
                    flushExtraMs = Math.Min(elapsed, 3_600_000L); // 单次上限 1 小时防挂机溢出
                }
                _confirmedNorm = null;
                _confirmedDisplay = null;
            }

            if (norm != null && display != null)
            {
                _pendingNorm = norm;
                _pendingDisplay = display;
                _pendingHwnd = windowHwnd;
                _pendingStartUtc = now;
                _pendingCts = new CancellationTokenSource();
                token = _pendingCts.Token;
                scheduleNew = true;
            }
        }

        if (flushPath != null && flushExtraMs > 0)
        {
            DwellFlushed?.Invoke(flushPath, flushExtraMs);
        }

        if (scheduleNew)
        {
            if (_minDwellMs == 0)
            {
                ConfirmPending(token);
            }
            else
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(_minDwellMs, token).ConfigureAwait(false);
                        ConfirmPending(token);
                    }
                    catch (OperationCanceledException)
                    {
                        // 路过目录已被新导航取代，静默丢弃
                    }
                });
            }
        }
    }

    private void ConfirmPending(CancellationToken expectedToken)
    {
        string? confirmDisplay = null;
        long initialDwell = 0;
        long hwnd = 0;

        lock (_sync)
        {
            if (expectedToken.IsCancellationRequested || _pendingNorm == null || _pendingDisplay == null)
                return;

            var now = DateTimeOffset.UtcNow;
            var norm = _pendingNorm;
            var display = _pendingDisplay;
            hwnd = _pendingHwnd;
            initialDwell = Math.Max(_minDwellMs, (long)(now - _pendingStartUtc).TotalMilliseconds);

            _pendingNorm = null;
            _pendingDisplay = null;
            _pendingCts?.Dispose();
            _pendingCts = null;

            _confirmedNorm = norm;
            _confirmedDisplay = display;
            _confirmedAtUtc = now;

            // 短时间窗口内（5秒）避免反复来回切同一个目录触发重复计数
            if (_lastConfirmedUtc.TryGetValue(norm, out var last) && now - last < _reconfirmCooldown)
                return;

            _lastConfirmedUtc[norm] = now;
            confirmDisplay = display;
        }

        if (confirmDisplay != null)
        {
            PathConfirmed?.Invoke(confirmDisplay, initialDwell, hwnd);
        }
    }

    /// <summary>
    /// 精准清除与被删除路径匹配的挂起/冷却状态，而不干扰用户当前停留在其他无关目录上的停留计时。
    /// 若删除的正是资源管理器当前已确认目录，保留 _confirmedNorm 占位防止点击窗口内文件 1.5s 后立刻重新入库，
    /// 直到用户主动切离再重新进入。
    /// </summary>
    public void InvalidatePath(string rawPrefix, bool prefixMatch)
    {
        var norm = PathRecord.Normalize(rawPrefix);
        if (string.IsNullOrEmpty(norm)) return;
        var withSlash = norm.EndsWith('\\') ? norm : norm + "\\";

        bool Matches(string? candidate) =>
            candidate != null &&
            (candidate == norm || (prefixMatch && candidate.StartsWith(withSlash, StringComparison.Ordinal)));

        lock (_sync)
        {
            if (Matches(_pendingNorm))
            {
                CancelPendingLocked();
            }

            if (Matches(_confirmedNorm))
            {
                // 保持 _confirmedNorm 占位避免同一窗口内触发 FOCUS 事件后 1.5s 立刻诈尸，但清空 _confirmedDisplay 阻止结算停留
                _confirmedDisplay = null;
            }

            var toRemove = _lastConfirmedUtc.Keys.Where(k => Matches(k)).ToList();
            foreach (var k in toRemove) _lastConfirmedUtc.Remove(k);
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            CancelPendingLocked();
            _confirmedNorm = null;
            _confirmedDisplay = null;
            _lastConfirmedUtc.Clear();
        }
    }

    private void CancelPendingLocked()
    {
        if (_pendingCts != null)
        {
            try { _pendingCts.Cancel(); } catch { }
            _pendingCts.Dispose();
            _pendingCts = null;
        }
        _pendingNorm = null;
        _pendingDisplay = null;
    }

    public void Dispose()
    {
        Observe(null);
        Reset();
    }
}

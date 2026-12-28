using System.Windows.Threading;

namespace PathPilot.Platform;

/// <summary>
/// 纯事件驱动的 Windows 11 资源管理器监控器（零轮询、0% 空闲 CPU）：
/// - 在 UI 线程安装 SetWinEventHook（监听前台切换与对象名称/焦点变化）；
/// - 严格只认 CabinetWClass 窗口类名，彻底屏蔽桌面与任务栏误触发；
/// - 120ms 防抖后交由 ShellInterop 专用 STA 线程精准读取 Win11 当前激活标签页路径。
/// </summary>
public sealed class ExplorerMonitor : IDisposable
{
    private readonly ShellInterop _shell;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounceTimer;
    private readonly DispatcherTimer _liveRefreshTimer;
    private readonly NativeMethods.WinEventDelegate _winEventDelegate;
    private readonly HashSet<IntPtr> _knownExplorerHwnds = new();

    private IntPtr _hookForeground = IntPtr.Zero;
    private IntPtr _hookNameChange = IntPtr.Zero;
    private IntPtr _hookFocus = IntPtr.Zero;
    private IntPtr _hookCreate = IntPtr.Zero;
    private IntPtr _hookDestroy = IntPtr.Zero;
    private IntPtr _pendingExplorerHwnd = IntPtr.Zero;
    private bool _isRunning;
    private bool _isPaused;

    /// <summary>
    /// 资源管理器位置发生变化（path 为 null 表示离开了资源管理器窗口）。
    /// </summary>
    public event Action<string?, IntPtr>? ExplorerLocationChanged;

    /// <summary>
    /// 在场资源管理器窗口集合可能发生变化（新开/关闭/导航切换），供模块 B 事件驱动刷新（零空轮询）。
    /// </summary>
    public event Action? LiveWindowsChanged;

    public ExplorerMonitor(ShellInterop shell, Dispatcher dispatcher)
    {
        _shell = shell;
        _dispatcher = dispatcher;
        _winEventDelegate = OnWinEvent;

        _debounceTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _debounceTimer.Tick += OnDebounceTick;

        _liveRefreshTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(220)
        };
        _liveRefreshTimer.Tick += OnLiveRefreshTick;
    }

    public void RegisterKnownExplorerHwnds(IEnumerable<IntPtr> hwnds)
    {
        foreach (var h in hwnds)
        {
            if (h != IntPtr.Zero) _knownExplorerHwnds.Add(h);
        }
    }

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            _isPaused = value;
            if (_isPaused)
            {
                _debounceTimer.Stop();
                ExplorerLocationChanged?.Invoke(null, IntPtr.Zero);
            }
            else if (_isRunning)
            {
                CheckCurrentForeground();
            }
        }
    }

    public void Start()
    {
        if (_isRunning) return;
        _isRunning = true;

        var flags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;
        _hookForeground = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _winEventDelegate, 0, 0, flags);

        _hookNameChange = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_NAMECHANGE,
            NativeMethods.EVENT_OBJECT_NAMECHANGE,
            IntPtr.Zero, _winEventDelegate, 0, 0, flags);

        _hookFocus = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_FOCUS,
            NativeMethods.EVENT_OBJECT_FOCUS,
            IntPtr.Zero, _winEventDelegate, 0, 0, flags);

        _hookCreate = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_CREATE,
            NativeMethods.EVENT_OBJECT_CREATE,
            IntPtr.Zero, _winEventDelegate, 0, 0, flags);

        _hookDestroy = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_DESTROY,
            NativeMethods.EVENT_OBJECT_DESTROY,
            IntPtr.Zero, _winEventDelegate, 0, 0, flags);

        CheckCurrentForeground();
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (hwnd == IntPtr.Zero) return;

        // 顶层窗口创建/销毁：严格过滤仅 CabinetWClass（或已知资源管理器句柄），零干扰其他应用弹窗
        if (eventType == NativeMethods.EVENT_OBJECT_CREATE)
        {
            if (idObject == NativeMethods.OBJID_WINDOW && idChild == 0 &&
                NativeMethods.GetWindowClassName(hwnd) == "CabinetWClass")
            {
                _knownExplorerHwnds.Add(hwnd);
                ScheduleLiveRefresh();
            }
            return;
        }

        if (eventType == NativeMethods.EVENT_OBJECT_DESTROY)
        {
            if (idObject == NativeMethods.OBJID_WINDOW && idChild == 0 &&
                _knownExplorerHwnds.Remove(hwnd))
            {
                ScheduleLiveRefresh();
            }
            return;
        }

        if (_isPaused) return;

        if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND)
        {
            var cls = NativeMethods.GetWindowClassName(hwnd);
            if (cls == "CabinetWClass")
            {
                _knownExplorerHwnds.Add(hwnd);
                ScheduleResolve(hwnd);
                ScheduleLiveRefresh();
            }
            else
            {
                _debounceTimer.Stop();
                _pendingExplorerHwnd = IntPtr.Zero;
                ExplorerLocationChanged?.Invoke(null, IntPtr.Zero);
            }
            return;
        }

        // NAMECHANGE / FOCUS：仅当事件属于当前前台 CabinetWClass 资源管理器时才触发解析
        var fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero) return;

        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        if (root != fg) return;

        if (NativeMethods.GetWindowClassName(fg) == "CabinetWClass")
        {
            _knownExplorerHwnds.Add(fg);
            ScheduleResolve(fg);
            if (eventType == NativeMethods.EVENT_OBJECT_NAMECHANGE)
            {
                ScheduleLiveRefresh();
            }
        }
    }

    private void ScheduleLiveRefresh()
    {
        _liveRefreshTimer.Stop();
        _liveRefreshTimer.Start();
    }

    private void OnLiveRefreshTick(object? sender, EventArgs e)
    {
        _liveRefreshTimer.Stop();
        LiveWindowsChanged?.Invoke();
    }

    private void CheckCurrentForeground()
    {
        if (_isPaused) return;
        var fg = NativeMethods.GetForegroundWindow();
        if (fg != IntPtr.Zero && NativeMethods.GetWindowClassName(fg) == "CabinetWClass")
        {
            ScheduleResolve(fg);
        }
    }

    private void ScheduleResolve(IntPtr explorerHwnd)
    {
        _pendingExplorerHwnd = explorerHwnd;
        _debounceTimer.Stop();
        _debounceTimer.Start();
    }

    private async void OnDebounceTick(object? sender, EventArgs e)
    {
        _debounceTimer.Stop();
        if (_isPaused || _pendingExplorerHwnd == IntPtr.Zero) return;

        var targetHwnd = _pendingExplorerHwnd;
        // 二次确认仍为前台资源管理器
        if (NativeMethods.GetForegroundWindow() != targetHwnd) return;

        var path = await _shell.GetActiveExplorerTabPathAsync(targetHwnd);
        if (_isPaused) return;

        // 即便切到「此电脑 / 主页 / 回收站」（path 为 null），也要通知 DwellTracker 结算旧目录并取消挂起防抖
        ExplorerLocationChanged?.Invoke(string.IsNullOrWhiteSpace(path) ? null : path, targetHwnd);
    }

    public void Dispose()
    {
        _isRunning = false;
        _debounceTimer.Stop();
        _liveRefreshTimer.Stop();
        if (_hookForeground != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_hookForeground); _hookForeground = IntPtr.Zero; }
        if (_hookNameChange != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_hookNameChange); _hookNameChange = IntPtr.Zero; }
        if (_hookFocus != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_hookFocus); _hookFocus = IntPtr.Zero; }
        if (_hookCreate != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_hookCreate); _hookCreate = IntPtr.Zero; }
        if (_hookDestroy != IntPtr.Zero) { NativeMethods.UnhookWinEvent(_hookDestroy); _hookDestroy = IntPtr.Zero; }
    }
}

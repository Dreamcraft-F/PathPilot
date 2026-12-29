using System.Windows.Threading;

namespace PathPilot.Platform;

/// <summary>
/// 纯事件驱动的 Windows 11 资源管理器监控器（零轮询、零 WinEvent 风暴、0% 空闲 CPU）：
/// - 仅挂接 FOREGROUND / FOCUS / NAMECHANGE（NAMECHANGE 严格过滤 OBJID_WINDOW 窗口级事件，绝不订阅全局 CREATE/DESTROY 避免 Chrome/IDE DOM 风暴）；
/// - 顶层资源管理器创建/销毁由 CelestialOrbWindow 通过 RegisterShellHookWindow(HSHELL_WINDOWCREATED/DESTROYED) 接收；
/// - 严格只认 CabinetWClass 窗口类名，彻底屏蔽桌面与任务栏误触发。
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
    private IntPtr _pendingExplorerHwnd = IntPtr.Zero;
    private bool _isRunning;
    private bool _isPaused;
    private bool _liveTrackingEnabled = true;

    public event Action<string?, IntPtr>? ExplorerLocationChanged;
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

    public bool LiveTrackingEnabled
    {
        get => _liveTrackingEnabled;
        set
        {
            _liveTrackingEnabled = value;
            if (!value) _liveRefreshTimer.Stop();
        }
    }

    public void ReplaceKnownExplorerHwnds(IEnumerable<IntPtr> hwnds)
    {
        _knownExplorerHwnds.Clear();
        foreach (var h in hwnds)
        {
            if (h != IntPtr.Zero) _knownExplorerHwnds.Add(h);
        }
    }

    /// <summary>
    /// 由 RegisterShellHookWindow 收到的顶层窗口创建/销毁事件驱动（零子控件/UIA 风暴）。
    /// </summary>
    public void NotifyTopLevelWindowShellEvent(IntPtr hwnd, bool isCreated)
    {
        if (!_liveTrackingEnabled || hwnd == IntPtr.Zero) return;
        if (isCreated)
        {
            if (NativeMethods.GetWindowClassName(hwnd) == "CabinetWClass")
            {
                _knownExplorerHwnds.Add(hwnd);
                ScheduleLiveRefresh();
            }
        }
        else if (_knownExplorerHwnds.Remove(hwnd))
        {
            ScheduleLiveRefresh();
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

        if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND)
        {
            var cls = NativeMethods.GetWindowClassName(hwnd);
            if (cls == "CabinetWClass")
            {
                _knownExplorerHwnds.Add(hwnd);
                if (!_isPaused) ScheduleResolve(hwnd);
                if (_liveTrackingEnabled) ScheduleLiveRefresh();
            }
            else if (!_isPaused)
            {
                _debounceTimer.Stop();
                _pendingExplorerHwnd = IntPtr.Zero;
                ExplorerLocationChanged?.Invoke(null, IntPtr.Zero);
            }
            return;
        }

        // NAMECHANGE 严格过滤顶层窗口自身标题变化（导航/切标签），彻底杜绝列表项/状态栏微变动触发刷新风暴
        if (eventType == NativeMethods.EVENT_OBJECT_NAMECHANGE &&
            (idObject != NativeMethods.OBJID_WINDOW || idChild != 0))
        {
            return;
        }

        var fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero) return;

        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        if (root != fg) return;

        if (NativeMethods.GetWindowClassName(fg) == "CabinetWClass")
        {
            _knownExplorerHwnds.Add(fg);
            if (!_isPaused) ScheduleResolve(fg);
            if (eventType == NativeMethods.EVENT_OBJECT_NAMECHANGE && _liveTrackingEnabled)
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
        if (_liveTrackingEnabled) LiveWindowsChanged?.Invoke();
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
        if (NativeMethods.GetForegroundWindow() != targetHwnd) return;

        var path = await _shell.GetActiveExplorerTabPathAsync(targetHwnd);
        if (_isPaused) return;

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
    }
}

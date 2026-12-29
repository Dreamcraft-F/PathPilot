using PathPilot.Core.LiveExplorer;

namespace PathPilot.Platform;

/// <summary>
/// 模块 B「在场资源管理器」协调服务（极简纯粹、无冗余历史快照）：
/// - 维护当前可见在场资源管理器稳定排序列表（含真实目录与仅 B 侧可见的「主文件夹/此电脑」窗口）；
/// - 后台异步加载只读目录快照（零阻塞 UI/渲染线程）；
/// - 提供激活切窗、单窗秒关、左右 50/50 并排与一键全部关闭能力。
/// </summary>
public sealed class LiveExplorerService
{
    private readonly ShellInterop _shell;
    private readonly DirectorySnapshotReader _snapshotReader;
    private readonly object _orderLock = new();
    private readonly List<IntPtr> _stableOrder = new();

    private IReadOnlyList<LiveExplorerWindow> _currentWindows = Array.Empty<LiveExplorerWindow>();
    private int _refreshRunning;
    private int _refreshPending;

    public IReadOnlyList<LiveExplorerWindow> CurrentWindows => _currentWindows;

    public event Action<IReadOnlyList<LiveExplorerWindow>>? LiveStateUpdated;

    public LiveExplorerService(ShellInterop shell, DirectorySnapshotReader snapshotReader)
    {
        _shell = shell;
        _snapshotReader = snapshotReader;
    }

    public async Task<IReadOnlyList<LiveExplorerWindow>> RefreshAsync(bool includeDirectorySnapshots)
    {
        if (Interlocked.Exchange(ref _refreshRunning, 1) == 1)
        {
            Interlocked.Exchange(ref _refreshPending, 1);
            return _currentWindows;
        }

        try
        {
            var rawList = await _shell.GetLiveExplorerWindowsAsync();
            var byHwnd = new Dictionary<IntPtr, (string PathOrTitle, bool IsVirtual)>(rawList.Count);
            foreach (var item in rawList)
            {
                if (!byHwnd.ContainsKey(item.Hwnd))
                {
                    byHwnd[item.Hwnd] = (item.PathOrTitle, item.IsVirtual);
                }
            }

            List<IntPtr> orderedHwnds;
            lock (_orderLock)
            {
                _stableOrder.RemoveAll(h => !byHwnd.ContainsKey(h));
                foreach (var item in rawList)
                {
                    if (!_stableOrder.Contains(item.Hwnd))
                    {
                        _stableOrder.Add(item.Hwnd);
                    }
                }
                orderedHwnds = new List<IntPtr>(_stableOrder);
            }

            var windows = new List<LiveExplorerWindow>(orderedHwnds.Count);
            foreach (var hwnd in orderedHwnds)
            {
                if (byHwnd.TryGetValue(hwnd, out var info))
                {
                    windows.Add(info.IsVirtual
                        ? LiveExplorerWindow.CreateVirtual(hwnd, info.PathOrTitle)
                        : LiveExplorerWindow.Create(hwnd, info.PathOrTitle));
                }
            }

            if (includeDirectorySnapshots && windows.Count > 0)
            {
                await Task.Run(() =>
                {
                    foreach (var win in windows)
                    {
                        if (win.IsVirtualShell) continue;
                        var snap = _snapshotReader.ReadSnapshot(win.DisplayPath);
                        win.Entries = snap.Entries;
                        win.MoreCount = snap.MoreCount;
                        win.IsSnapshotLoaded = true;
                    }
                });
            }

            _currentWindows = windows;
            LiveStateUpdated?.Invoke(windows);
            return windows;
        }
        finally
        {
            Interlocked.Exchange(ref _refreshRunning, 0);
            if (Interlocked.Exchange(ref _refreshPending, 0) == 1)
            {
                _ = RefreshAsync(includeDirectorySnapshots);
            }
        }
    }

    public bool ActivateWindow(IntPtr hwnd) => ShellInterop.ActivateExplorerWindow(hwnd);

    public bool CloseWindow(IntPtr hwnd) => ShellInterop.CloseExplorerWindow(hwnd);

    public bool TileSideBySide(IntPtr leftHwnd, IntPtr rightHwnd)
    {
        return ShellInterop.TileExplorerWindowsSideBySide(leftHwnd, rightHwnd);
    }

    public int ClearAllWindows()
    {
        var snapshot = _currentWindows;
        if (snapshot.Count == 0) return 0;

        var closed = 0;
        foreach (var w in snapshot)
        {
            if (ShellInterop.CloseExplorerWindow(w.Hwnd)) closed++;
        }
        return closed;
    }
}

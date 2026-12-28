using System.Diagnostics;
using System.IO;
using PathPilot.Core.LiveExplorer;
using PathPilot.Storage;

namespace PathPilot.Platform;

/// <summary>
/// 模块 B「在场资源管理器与现场守护」协调服务：
/// - 维护当前在场资源管理器稳定排序列表（按首次出现顺序保序，切换窗口不乱跳星点位置）；
/// - 后台异步加载只读目录快照（零阻塞 UI/渲染线程）；
/// - 提供激活、单窗关闭、左右 50/50 并排、全部关闭留存现场与一键还原现场能力。
/// </summary>
public sealed class LiveExplorerService
{
    private readonly ShellInterop _shell;
    private readonly DirectorySnapshotReader _snapshotReader;
    private readonly SessionSnapshotStore _sessionStore;
    private readonly object _orderLock = new();
    private readonly List<IntPtr> _stableOrder = new();

    private IReadOnlyList<LiveExplorerWindow> _currentWindows = Array.Empty<LiveExplorerWindow>();
    private int _refreshRunning;
    private int _refreshPending;

    public IReadOnlyList<LiveExplorerWindow> CurrentWindows => _currentWindows;
    public bool HasSavedSession => _sessionStore.HasSnapshot();

    public event Action<IReadOnlyList<LiveExplorerWindow>, bool>? LiveStateUpdated;

    public LiveExplorerService(
        ShellInterop shell,
        DirectorySnapshotReader snapshotReader,
        SessionSnapshotStore sessionStore)
    {
        _shell = shell;
        _snapshotReader = snapshotReader;
        _sessionStore = sessionStore;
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
            var byHwnd = new Dictionary<IntPtr, string>(rawList.Count);
            foreach (var (hwnd, path) in rawList)
            {
                if (!byHwnd.ContainsKey(hwnd))
                {
                    byHwnd[hwnd] = path;
                }
            }

            List<IntPtr> orderedHwnds;
            lock (_orderLock)
            {
                _stableOrder.RemoveAll(h => !byHwnd.ContainsKey(h));
                foreach (var (hwnd, _) in rawList)
                {
                    if (!_stableOrder.Contains(hwnd))
                    {
                        _stableOrder.Add(hwnd);
                    }
                }
                orderedHwnds = new List<IntPtr>(_stableOrder);
            }

            var windows = new List<LiveExplorerWindow>(orderedHwnds.Count);
            foreach (var hwnd in orderedHwnds)
            {
                if (byHwnd.TryGetValue(hwnd, out var path))
                {
                    windows.Add(LiveExplorerWindow.Create(hwnd, path));
                }
            }

            if (includeDirectorySnapshots && windows.Count > 0)
            {
                await Task.Run(() =>
                {
                    foreach (var win in windows)
                    {
                        var snap = _snapshotReader.ReadSnapshot(win.DisplayPath);
                        win.Entries = snap.Entries;
                        win.MoreCount = snap.MoreCount;
                        win.IsSnapshotLoaded = true;
                    }
                });
            }

            _currentWindows = windows;
            LiveStateUpdated?.Invoke(windows, HasSavedSession);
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

    public bool CloseWindow(IntPtr hwnd)
    {
        var list = _currentWindows;
        // 关闭最后一个在场窗口且当前无已保存现场时，贴心保留单槽快照以防误关
        if (list.Count == 1 && list[0].Hwnd == hwnd && !HasSavedSession)
        {
            _sessionStore.Save(new[] { list[0].DisplayPath });
        }
        return ShellInterop.CloseExplorerWindow(hwnd);
    }

    public bool TileSideBySide(IntPtr leftHwnd, IntPtr rightHwnd)
    {
        return ShellInterop.TileExplorerWindowsSideBySide(leftHwnd, rightHwnd);
    }

    public int ClearAllWindows()
    {
        var snapshot = _currentWindows;
        if (snapshot.Count == 0) return 0;

        _sessionStore.Save(snapshot.Select(w => w.DisplayPath));
        var closed = 0;
        foreach (var w in snapshot)
        {
            if (ShellInterop.CloseExplorerWindow(w.Hwnd)) closed++;
        }
        return closed;
    }

    /// <summary>
    /// 关机/注销时静默留存在场资源管理器路径到固定单槽快照（&lt; 2 KB）。
    /// </summary>
    public void SaveCurrentSessionSnapshot()
    {
        var snapshot = _currentWindows;
        if (snapshot.Count > 0)
        {
            _sessionStore.Save(snapshot.Select(w => w.DisplayPath));
        }
    }

    public async Task<int> RestoreLastSessionAsync()
    {
        var saved = _sessionStore.Load();
        if (saved == null || saved.Paths.Count == 0) return 0;

        var validPaths = saved.Paths.Where(Directory.Exists).ToList();
        _sessionStore.Clear();

        var opened = 0;
        foreach (var path in validPaths)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{path}\"",
                    UseShellExecute = true
                });
                opened++;
                if (opened < validPaths.Count)
                {
                    await Task.Delay(90);
                }
            }
            catch
            {
                // skip individual failed path
            }
        }

        // 稍候待新建窗口注册进 IShellWindows 后同步刷新
        await Task.Delay(450);
        await RefreshAsync(includeDirectorySnapshots: true);
        return opened;
    }
}

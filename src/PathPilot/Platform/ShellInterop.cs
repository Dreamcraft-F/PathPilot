using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using PathPilot.Core.Models;

namespace PathPilot.Platform;

/// <summary>
/// 专用 STA 线程上的 Shell COM 互操作工具：
/// - 彻底解决子线程未初始化 COM STA 套间导致的静默失败（v1 踩坑 #6）；
/// - 精准支持 Windows 11 多标签资源管理器：通过 FindWindowEx(..., "ShellTabWindowClass")
///   与 IServiceProvider -> IShellBrowser.GetWindow 匹配当前真正激活的标签页（v1 踩坑 #4）。
/// </summary>
public sealed class ShellInterop : IDisposable
{
    private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");

    [ComImport]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
    }

    [ComImport]
    [Guid("000214E2-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        [PreserveSig]
        int GetWindow(out IntPtr phwnd);
    }

    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _staThread;
    private dynamic? _shellApp;
    private bool _disposed;

    public ShellInterop()
    {
        _staThread = new Thread(RunLoop)
        {
            IsBackground = true,
            Name = "PathPilot.ShellCOM.STA"
        };
        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();
    }

    private void RunLoop()
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType != null)
            {
                _shellApp = Activator.CreateInstance(shellType);
            }
        }
        catch
        {
            _shellApp = null;
        }

        foreach (var work in _queue.GetConsumingEnumerable())
        {
            try
            {
                work();
            }
            catch
            {
                // 隔离单次 COM 异常，保持 STA 工作线程长期稳定
            }
        }

        if (_shellApp != null)
        {
            try { Marshal.ReleaseComObject(_shellApp); } catch { }
            _shellApp = null;
        }
    }

    public Task<T> RunOnStaAsync<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_disposed)
        {
            tcs.TrySetResult(default!);
            return tcs.Task;
        }

        try
        {
            _queue.Add(() =>
            {
                try { tcs.TrySetResult(func()); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });
        }
        catch
        {
            tcs.TrySetResult(default!);
        }

        return tcs.Task;
    }

    /// <summary>
    /// 获取指定 CabinetWClass 资源管理器窗口中「当前激活标签页」的真实本地路径。
    /// </summary>
    public Task<string?> GetActiveExplorerTabPathAsync(IntPtr explorerHwnd)
    {
        return RunOnStaAsync(() => GetActiveExplorerTabPathInternal(explorerHwnd));
    }

    /// <summary>
    /// 扫描当前所有已打开的资源管理器窗口/标签页路径（首次启动空库时无感初始化）。
    /// </summary>
    public Task<List<string>> GetAllOpenExplorerPathsAsync()
    {
        return RunOnStaAsync(() =>
        {
            var paths = new List<string>();
            if (_shellApp == null) return paths;
            object? windowsObj = null;
            try
            {
                windowsObj = _shellApp.Windows();
                if (windowsObj == null) return paths;
                dynamic windows = windowsObj;
                int count = windows.Count;
                for (var i = 0; i < count; i++)
                {
                    object? item = null;
                    try
                    {
                        item = windows.Item(i);
                        if (item == null) continue;
                        var p = ExtractLocalPath(item);
                        if (!string.IsNullOrEmpty(p)) paths.Add(p);
                    }
                    catch { }
                    finally
                    {
                        if (item != null && Marshal.IsComObject(item))
                        {
                            try { Marshal.ReleaseComObject(item); } catch { }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (windowsObj != null && Marshal.IsComObject(windowsObj))
                {
                    try { Marshal.ReleaseComObject(windowsObj); } catch { }
                }
            }
            return paths;
        });
    }

    /// <summary>
    /// 枚举当前所有在场且可见/最小化的文件资源管理器窗口（按顶层 CabinetWClass 去重，严格过滤 Win11 隐藏预加载宿主）：
    /// - 激活标签位于真实目录时返回真实路径（IsVirtual = false）；
    /// - 激活标签停留在「主文件夹 / 此电脑」等虚拟壳页面时，仅返回窗口标题供模块 B 感知关闭（IsVirtual = true，绝不进入模块 A 光波）。
    /// </summary>
    public Task<List<(IntPtr Hwnd, string PathOrTitle, bool IsVirtual)>> GetLiveExplorerWindowsAsync()
    {
        return RunOnStaAsync(() =>
        {
            var result = new List<(IntPtr Hwnd, string PathOrTitle, bool IsVirtual)>();

            // 1. 先按 Win32 EnumWindows 精确收集当前所有「可见或已最小化」的顶层 CabinetWClass 窗口，彻底排除隐藏缓存宿主
            var visibleHwnds = new List<IntPtr>();
            var visibleSet = new HashSet<IntPtr>();
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (hwnd != IntPtr.Zero &&
                    NativeMethods.IsWindowVisible(hwnd) &&
                    NativeMethods.GetWindowClassName(hwnd) == "CabinetWClass" &&
                    !IsWindowCloaked(hwnd) &&
                    visibleSet.Add(hwnd))
                {
                    visibleHwnds.Add(hwnd);
                }
                return true;
            }, IntPtr.Zero);

            if (visibleHwnds.Count == 0) return result;

            // 2. 通过 IShellWindows 匹配各窗口的当前激活标签页路径（Win11 多标签精准匹配）
            var activePathByHwnd = new Dictionary<IntPtr, string?>();
            var fallbackPathByHwnd = new Dictionary<IntPtr, string>();
            var activeTabByHwnd = new Dictionary<IntPtr, IntPtr>();

            foreach (var hwnd in visibleHwnds)
            {
                activeTabByHwnd[hwnd] = NativeMethods.FindWindowEx(hwnd, IntPtr.Zero, "ShellTabWindowClass", null);
            }

            if (_shellApp != null)
            {
                object? windowsObj = null;
                try
                {
                    windowsObj = _shellApp.Windows();
                    if (windowsObj != null)
                    {
                        dynamic windows = windowsObj;
                        int count = windows.Count;
                        for (var i = 0; i < count; i++)
                        {
                            object? item = null;
                            try
                            {
                                item = windows.Item(i);
                                if (item == null) continue;

                                var hwnd = ToHwnd((object?)((dynamic)item).HWND);
                                if (!visibleSet.Contains(hwnd)) continue;

                                var activeTabHwnd = activeTabByHwnd[hwnd];
                                var localPath = ExtractLocalPath(item);
                                if (activeTabHwnd != IntPtr.Zero)
                                {
                                    if (TryGetTabWindowHandle(item, out var itemTabHwnd) && itemTabHwnd == activeTabHwnd)
                                    {
                                        activePathByHwnd[hwnd] = localPath;
                                    }
                                    else if (!string.IsNullOrEmpty(localPath) && !fallbackPathByHwnd.ContainsKey(hwnd))
                                    {
                                        fallbackPathByHwnd[hwnd] = localPath;
                                    }
                                }
                                else if (!string.IsNullOrEmpty(localPath) && !activePathByHwnd.ContainsKey(hwnd))
                                {
                                    activePathByHwnd[hwnd] = localPath;
                                }
                            }
                            catch { }
                            finally
                            {
                                if (item != null && Marshal.IsComObject(item))
                                {
                                    try { Marshal.ReleaseComObject(item); } catch { }
                                }
                            }
                        }
                    }
                }
                catch { }
                finally
                {
                    if (windowsObj != null && Marshal.IsComObject(windowsObj))
                    {
                        try { Marshal.ReleaseComObject(windowsObj); } catch { }
                    }
                }
            }

            foreach (var hwnd in visibleHwnds)
            {
                if (activePathByHwnd.TryGetValue(hwnd, out var activePath))
                {
                    if (!string.IsNullOrEmpty(activePath))
                    {
                        result.Add((hwnd, activePath, false));
                    }
                    else
                    {
                        // 当前激活标签明确是「主文件夹 / 此电脑 / 图库」等虚拟视图：仅在 B 侧展示窗口标题
                        var title = NativeMethods.GetWindowTitle(hwnd);
                        result.Add((hwnd, title, true));
                    }
                }
                else if (fallbackPathByHwnd.TryGetValue(hwnd, out var fbPath) && !string.IsNullOrEmpty(fbPath))
                {
                    result.Add((hwnd, fbPath, false));
                }
                else
                {
                    var title = NativeMethods.GetWindowTitle(hwnd);
                    result.Add((hwnd, title, true));
                }
            }

            return result;
        });
    }

    public static bool ActivateExplorerWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;
        if (NativeMethods.IsIconic(hwnd))
        {
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
        }

        // 从 WS_EX_NOACTIVATE 悬浮层激活目标资源管理器时，临时挂载前台线程输入队列绕过系统闪烁锁（跳过无响应窗口防卡死）
        var fg = NativeMethods.GetForegroundWindow();
        var curTid = NativeMethods.GetCurrentThreadId();
        var fgTid = (fg != IntPtr.Zero && !NativeMethods.IsHungAppWindow(fg))
            ? NativeMethods.GetWindowThreadProcessId(fg, out _)
            : 0u;
        var tgtTid = !NativeMethods.IsHungAppWindow(hwnd)
            ? NativeMethods.GetWindowThreadProcessId(hwnd, out _)
            : 0u;

        var attachedFg = false;
        var attachedTgt = false;
        try
        {
            if (fgTid != 0 && fgTid != curTid)
                attachedFg = NativeMethods.AttachThreadInput(curTid, fgTid, true);
            if (tgtTid != 0 && tgtTid != curTid && tgtTid != fgTid)
                attachedTgt = NativeMethods.AttachThreadInput(curTid, tgtTid, true);

            NativeMethods.BringWindowToTop(hwnd);
            return NativeMethods.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attachedTgt) NativeMethods.AttachThreadInput(curTid, tgtTid, false);
            if (attachedFg) NativeMethods.AttachThreadInput(curTid, fgTid, false);
        }
    }

    public static bool CloseExplorerWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;
        return NativeMethods.PostMessage(hwnd, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    public static void OpenThisPc()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "shell:MyComputerFolder",
                UseShellExecute = true
            });
        }
        catch { }
    }

    /// <summary>
    /// 在 Windows 资源管理器中打开所在文件夹并精准高亮选中目标文件（若目标为文件夹则直接打开）。
    /// </summary>
    public static bool RevealInExplorer(string fullPath, bool isDirectory)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        try
        {
            var args = isDirectory
                ? $"\"{fullPath}\""
                : $"/select,\"{fullPath}\"";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = args,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 使用系统默认外部关联程序直接打开本地文件（如 Typora / 图片查看器 / PDF 阅读器）。
    /// </summary>
    public static bool OpenWithDefaultApp(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = fullPath,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 将两个资源管理器窗口在当前显示器工作区内严丝合缝左右 50% / 50% 并排，
    /// 通过 HWND_TOPMOST -> HWND_NOTOPMOST 无锁 Z 序提升确保双窗 100% 同时浮至最前不被浏览器/IDE 盖住。
    /// </summary>
    public static bool TileExplorerWindowsSideBySide(IntPtr leftHwnd, IntPtr rightHwnd)
    {
        if (leftHwnd == IntPtr.Zero || rightHwnd == IntPtr.Zero || leftHwnd == rightHwnd) return false;
        if (!NativeMethods.IsWindow(leftHwnd) || !NativeMethods.IsWindow(rightHwnd)) return false;

        // 优先取光标所在显示器工作区，杜绝最小化窗口坐标 (-32000,-32000) 选错屏
        IntPtr monitor = IntPtr.Zero;
        if (NativeMethods.GetCursorPos(out var curPt))
        {
            monitor = NativeMethods.MonitorFromPoint(curPt, NativeMethods.MONITOR_DEFAULTTONEAREST);
        }
        if (monitor == IntPtr.Zero)
        {
            monitor = NativeMethods.MonitorFromWindow(leftHwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        }

        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref mi))
        {
            return false;
        }

        var work = mi.rcWork;
        var workW = work.Right - work.Left;
        var workH = work.Bottom - work.Top;
        if (workW <= 100 || workH <= 100) return false;

        if (NativeMethods.IsIconic(leftHwnd) || NativeMethods.IsZoomed(leftHwnd))
            NativeMethods.ShowWindow(leftHwnd, NativeMethods.SW_RESTORE);
        if (NativeMethods.IsIconic(rightHwnd) || NativeMethods.IsZoomed(rightHwnd))
            NativeMethods.ShowWindow(rightHwnd, NativeMethods.SW_RESTORE);

        var halfW = workW / 2;
        var leftRect = new NativeMethods.RECT
        {
            Left = work.Left,
            Top = work.Top,
            Right = work.Left + halfW,
            Bottom = work.Bottom
        };
        var rightRect = new NativeMethods.RECT
        {
            Left = work.Left + halfW,
            Top = work.Top,
            Right = work.Right,
            Bottom = work.Bottom
        };

        // 先摆右窗再摆左窗，每窗均走 HWND_TOPMOST -> HWND_NOTOPMOST 穿透系统前台闪烁锁，确保两窗并肩置顶
        PositionAndRaiseCompensated(rightHwnd, rightRect);
        PositionAndRaiseCompensated(leftHwnd, leftRect);

        ActivateExplorerWindow(leftHwnd);
        return true;
    }

    private static void PositionAndRaiseCompensated(IntPtr hwnd, NativeMethods.RECT targetVisible)
    {
        int padLeft = 0, padTop = 0, padRight = 0, padBottom = 0;
        if (NativeMethods.GetWindowRect(hwnd, out var winRect) &&
            winRect.Left > -10000 &&
            NativeMethods.DwmGetWindowAttribute(
                hwnd,
                NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
                out NativeMethods.RECT extRect,
                Marshal.SizeOf<NativeMethods.RECT>()) == 0 &&
            extRect.Right > extRect.Left)
        {
            // Win11 隐形阴影缩放边距通常约 7px（左/右/底），向外微扩补偿后两窗边缘严丝合缝贴齐
            padLeft = Math.Clamp(extRect.Left - winRect.Left, 0, 24);
            padTop = Math.Clamp(extRect.Top - winRect.Top, 0, 24);
            padRight = Math.Clamp(winRect.Right - extRect.Right, 0, 24);
            padBottom = Math.Clamp(winRect.Bottom - extRect.Bottom, 0, 24);
        }

        var x = targetVisible.Left - padLeft;
        var y = targetVisible.Top - padTop;
        var w = Math.Max(200, (targetVisible.Right - targetVisible.Left) + padLeft + padRight);
        var h = Math.Max(200, (targetVisible.Bottom - targetVisible.Top) + padTop + padBottom);

        // 先用 SWP_NOACTIVATE 走 HWND_TOPMOST -> HWND_NOTOPMOST 无锁提升两窗至所有普通窗口最前，避免触发前台闪烁锁
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            x, y, w, h,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_NOTOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    /// <summary>
    /// 查找是否已有「当前激活标签页」正好位于目标路径的资源管理器窗口，有则恢复并激活到前台，返回 true。
    /// 若目标路径仅隐藏在某个非激活后台标签页中，返回 false 交由 explorer.exe 清晰打开，避免激活错误标签页误导用户。
    /// </summary>
    public Task<bool> TryActivateExistingExplorerAsync(string targetPath)
    {
        var targetNorm = PathRecord.Normalize(targetPath);
        return RunOnStaAsync(() =>
        {
            if (_shellApp is null || string.IsNullOrEmpty(targetNorm)) return false;
            dynamic shell = _shellApp;
            object? windowsObj = null;
            try
            {
                windowsObj = shell.Windows();
                if (windowsObj == null) return false;
                dynamic windows = windowsObj;
                int count = windows.Count;
                for (var i = 0; i < count; i++)
                {
                    object? item = null;
                    try
                    {
                        item = windows.Item(i);
                        if (item == null) continue;
                        var p = ExtractLocalPath(item);
                        if (string.IsNullOrEmpty(p)) continue;

                        if (PathRecord.Normalize(p) == targetNorm)
                        {
                            var hwnd = ToHwnd((object?)((dynamic)item).HWND);
                            if (hwnd != IntPtr.Zero)
                            {
                                var activeTabHwnd = NativeMethods.FindWindowEx(hwnd, IntPtr.Zero, "ShellTabWindowClass", null);
                                if (activeTabHwnd != IntPtr.Zero &&
                                    TryGetTabWindowHandle(item, out var itemTabHwnd) &&
                                    itemTabHwnd != activeTabHwnd)
                                {
                                    // 该路径处于非激活后台标签页，跳过以免激活后展现的却是别的目录
                                    continue;
                                }

                                ActivateExplorerWindow(hwnd);
                                return true;
                            }
                        }
                    }
                    catch { }
                    finally
                    {
                        if (item != null && Marshal.IsComObject(item))
                        {
                            try { Marshal.ReleaseComObject(item); } catch { }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (windowsObj != null && Marshal.IsComObject(windowsObj))
                {
                    try { Marshal.ReleaseComObject(windowsObj); } catch { }
                }
            }
            return false;
        });
    }

    private string? GetActiveExplorerTabPathInternal(IntPtr explorerHwnd)
    {
        if (_shellApp is null || explorerHwnd == IntPtr.Zero) return null;
        dynamic shell = _shellApp;

        // Windows 11 多标签资源管理器：第一个 ShellTabWindowClass 子窗口即当前激活标签页
        var activeTabHwnd = NativeMethods.FindWindowEx(explorerHwnd, IntPtr.Zero, "ShellTabWindowClass", null);
        string? fallbackMatch = null;
        object? windowsObj = null;

        try
        {
            windowsObj = shell.Windows();
            if (windowsObj == null) return null;
            dynamic windows = windowsObj;
            int count = windows.Count;
            for (var i = 0; i < count; i++)
            {
                object? item = null;
                try
                {
                    item = windows.Item(i);
                    if (item == null) continue;

                    var winHwnd = ToHwnd((object?)((dynamic)item).HWND);
                    if (winHwnd != explorerHwnd) continue;

                    // Win11 多标签精准匹配：先比对激活标签页句柄，再提取路径。
                    // 若当前激活标签页是「主页 / 此电脑 / 回收站」，立刻返回 null，绝不误报后台标签页！
                    if (activeTabHwnd != IntPtr.Zero)
                    {
                        if (TryGetTabWindowHandle(item, out var itemTabHwnd) && itemTabHwnd == activeTabHwnd)
                        {
                            return ExtractLocalPath(item);
                        }
                    }

                    var localPath = ExtractLocalPath(item);
                    if (string.IsNullOrEmpty(localPath)) continue;

                    // 无多标签（Win10 或单标签）时直接命中
                    if (activeTabHwnd == IntPtr.Zero)
                    {
                        return localPath;
                    }

                    fallbackMatch ??= localPath;
                }
                catch { }
                finally
                {
                    if (item != null && Marshal.IsComObject(item))
                    {
                        try { Marshal.ReleaseComObject(item); } catch { }
                    }
                }
            }
        }
        catch { }
        finally
        {
            if (windowsObj != null && Marshal.IsComObject(windowsObj))
            {
                try { Marshal.ReleaseComObject(windowsObj); } catch { }
            }
        }

        return fallbackMatch;
    }

    private static bool TryGetTabWindowHandle(object shellWindow, out IntPtr tabHwnd)
    {
        tabHwnd = IntPtr.Zero;
        if (shellWindow is not IServiceProvider sp) return false;

        var sid = SID_STopLevelBrowser;
        var iid = IID_IShellBrowser;
        var hr = sp.QueryService(ref sid, ref iid, out var browserPtr);
        if (hr != 0 || browserPtr == IntPtr.Zero) return false;

        IShellBrowser? browser = null;
        try
        {
            browser = (IShellBrowser)Marshal.GetObjectForIUnknown(browserPtr);
            return browser.GetWindow(out tabHwnd) == 0 && tabHwnd != IntPtr.Zero;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (browser != null && Marshal.IsComObject(browser) && !ReferenceEquals(browser, shellWindow))
            {
                try { Marshal.ReleaseComObject(browser); } catch { }
            }
            Marshal.Release(browserPtr);
        }
    }

    private static IntPtr ToHwnd(object? raw)
    {
        if (raw is int i32) return new IntPtr(unchecked((uint)i32));
        if (raw is long i64) return new IntPtr(i64);
        if (raw is IntPtr ptr) return ptr;
        return raw != null ? new IntPtr(Convert.ToInt64(raw)) : IntPtr.Zero;
    }

    private static bool IsWindowCloaked(IntPtr hwnd)
    {
        return NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 &&
               cloaked != 0;
    }

    private static string? ExtractLocalPath(object shellWindow)
    {
        string? url = ((dynamic)shellWindow).LocationURL as string;
        if (string.IsNullOrWhiteSpace(url)) return null;

        if (url.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return new Uri(url).LocalPath;
            }
            catch
            {
                return Uri.UnescapeDataString(url[8..]).Replace('/', '\\');
            }
        }

        // 网络共享路径 (file://server/share)
        if (url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            try { return new Uri(url).LocalPath; } catch { }
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.CompleteAdding();
        try { _staThread.Join(1000); } catch { }
        _queue.Dispose();
    }
}

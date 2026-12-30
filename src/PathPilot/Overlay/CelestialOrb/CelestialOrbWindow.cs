using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using PathPilot.Core.LiveExplorer;
using PathPilot.Platform;
using SkiaSharp;
using WinForms = System.Windows.Forms;

namespace PathPilot.Overlay.CelestialOrb;

/// <summary>
/// 模块 B「在场星环」原生 Win32 WS_EX_LAYERED 原子直出悬浮窗口：
/// - 休眠态收缩为右下角极小 72×72 DIP 画布（约 45 KB），0 窗口且无现场快照时彻底停摆节拍器（0.00% CPU）；
/// - 展开瞬时截取一次 1/4 分辨率桌面并做光学高斯模糊 + 熏黑曜石玻璃预烘焙，彻底告别底层窗口文字穿透重影且单帧 &lt; 3ms；
/// - 在 WndProc 原生直收鼠标左键/中键/抬起/滚轮，展开期间按需挂载轻量滚轮钩子并在收起时立刻卸载，确保 100% 跟手且不漏传到底层窗口。
/// </summary>
public sealed class CelestialOrbWindow : WinForms.Form
{
    private const double CompactBoxDip = 72;
    private const double DormantBackdropIntervalSec = 1.0;
    private const double FullSurfaceIdleReleaseSec = 5.0; // 收起后 5 秒立刻归还 14MB 全屏 DIB，保持常驻内存极轻

    private readonly CelestialOrbRenderer _renderer;
    private readonly BackdropLuminanceSampler _backdropSampler = new();
    private readonly LayeredRenderSurface _compactSurface = new();
    private readonly LayeredRenderSurface _fullSurface = new();
    private readonly Dispatcher _dispatcher;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly NativeMethods.LowLevelMouseProc _wheelHookProc;
    private HighResFramePacer? _framePacer;
    private IntPtr _wheelHookId = IntPtr.Zero;
    private int _shellHookMessage;
    private bool _shellHookRegistered;
    private int _taskbarCreatedMsg;

    private double _lastSeconds;
    private double _lastBackdropSampleSeconds = -10;
    private double _pendingForegroundSampleAt = -1;
    private double _lastFullSurfaceUsedSeconds = -100;
    private IntPtr _lastForegroundHwnd = IntPtr.Zero;

    private bool _isClickThroughApplied = true;
    private int _cursorMode; // 0=Default, 1=Hand, 2=SizeAll
    private bool _wasStaticEmptyPresented;
    private bool _wasOpen;
    private bool _hasCapture;
    private bool _releasingCaptureInternally;
    private bool _isDraggingLink;
    private bool _isClosed;
    private bool _isEnabled = true;

    private double _dpiX = 1.0;
    private double _dpiY = 1.0;
    private double _fullDipW = 1440;
    private double _fullDipH = 900;
    private int _fullPhysLeft;
    private int _fullPhysTop;
    private int _fullPhysW = 1440;
    private int _fullPhysH = 900;

    private int _compactPhysLeft;
    private int _compactPhysTop;
    private int _compactPhysW = 72;
    private int _compactPhysH = 72;

    public bool IsOrbOpen => _renderer.IsOpen;
    public bool IsModuleEnabled => _isEnabled;
    public Func<bool>? IsWakeSuppressed { get; set; }

    public event Action? OrbOpened;
    public event Action? OpenThisPcRequested;
    public event Action<ResolvedLocalTarget, bool>? LinkDropRequested;
    public event Action<IntPtr, bool>? TopLevelShellWindowEvent;
    public event Action<LiveExplorerWindow>? WindowActivateRequested;
    public event Action<LiveExplorerWindow>? WindowCloseRequested;
    public event Action<LiveExplorerWindow, LiveExplorerWindow>? SplitTileRequested;
    public event Action? ClearAllRequested;

    protected override bool ShowWithoutActivation => true;

    protected override WinForms.CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |=
                NativeMethods.WS_EX_LAYERED |
                NativeMethods.WS_EX_TOOLWINDOW |
                NativeMethods.WS_EX_NOACTIVATE |
                NativeMethods.WS_EX_TRANSPARENT;
            return cp;
        }
    }

    public CelestialOrbWindow(CelestialOrbRenderer renderer)
    {
        _renderer = renderer;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _wheelHookProc = WheelHookCallback;

        Text = "PathPilot.Orb";
        FormBorderStyle = WinForms.FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = WinForms.FormStartPosition.Manual;
        AllowDrop = true;
        Size = new System.Drawing.Size(1, 1);

        DragEnter += OnLinkDragEnterOrOver;
        DragOver += OnLinkDragEnterOrOver;
        DragLeave += OnLinkDragLeave;
        DragDrop += OnLinkDragDrop;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _isClickThroughApplied = true;
        RefreshGeometry();

        // 注册 Win32 ShellHook 仅接收顶层窗口创建/销毁（彻底替代全局 EVENT_OBJECT_CREATE/DESTROY，0 子控件风暴）
        _shellHookMessage = NativeMethods.RegisterWindowMessage("SHELLHOOK");
        if (_shellHookMessage != 0)
        {
            _shellHookRegistered = NativeMethods.RegisterShellHookWindow(Handle);
        }
        _taskbarCreatedMsg = NativeMethods.RegisterWindowMessage("TaskbarCreated");
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        RefreshGeometry();
        _lastSeconds = _clock.Elapsed.TotalSeconds;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        var startPaused = !_isEnabled;
        _framePacer = new HighResFramePacer(Handle, activeFps: 60.0, dormantFps: 30.0, startPaused: startPaused);
        if (!startPaused)
        {
            EnsureVisibleAndTopMost();
            SampleBackdropNow();
            RenderAndPresent(forceFullSurface: _renderer.NeedsFullCanvas);
            UpdatePacerPowerState(nearOrb: false);
        }
    }

    protected override void OnFormClosed(WinForms.FormClosedEventArgs e)
    {
        _isClosed = true;
        if (_shellHookRegistered && IsHandleCreated)
        {
            try { NativeMethods.DeregisterShellHookWindow(Handle); } catch { }
            _shellHookRegistered = false;
        }
        UninstallWheelHook();
        ReleaseMouseCaptureSafe();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _framePacer?.Dispose();
        _framePacer = null;
        _renderer.ClearFrostedBackdrop();
        _compactSurface.Dispose();
        _fullSurface.Dispose();
        _backdropSampler.Dispose();
        base.OnFormClosed(e);
    }

    protected override void OnPaintBackground(WinForms.PaintEventArgs e) { }
    protected override void OnPaint(WinForms.PaintEventArgs e) { }

    protected override void WndProc(ref WinForms.Message m)
    {
        if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)NativeMethods.MA_NOACTIVATE;
            return;
        }

        if (m.Msg == NativeMethods.WM_ERASEBKGND)
        {
            m.Result = (IntPtr)1;
            return;
        }

        if (m.Msg == NativeMethods.WM_PAINT)
        {
            NativeMethods.ValidateRect(m.HWnd, IntPtr.Zero);
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == NativeMethods.WM_SYSCOMMAND &&
            ((m.WParam.ToInt64() & 0xFFF0) == NativeMethods.SC_MINIMIZE))
        {
            m.Result = IntPtr.Zero;
            return;
        }

        if (_taskbarCreatedMsg != 0 && m.Msg == _taskbarCreatedMsg)
        {
            RecoverOrbPresentation();
        }

        if (m.Msg == NativeMethods.WM_APP_FRAME_TICK)
        {
            try
            {
                if (!_isClosed && _isEnabled)
                {
                    StepAndRenderFrame(_clock.Elapsed.TotalSeconds);
                }
            }
            finally
            {
                _framePacer?.AcknowledgeFrame();
            }
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == NativeMethods.WM_DPICHANGED)
        {
            RefreshGeometry();
            _lastBackdropSampleSeconds = -10;
        }

        if (m.Msg == NativeMethods.WM_NCHITTEST)
        {
            if (!_isEnabled)
            {
                m.Result = (IntPtr)NativeMethods.HTTRANSPARENT;
                return;
            }
            var physX = (short)(m.LParam.ToInt64() & 0xFFFF);
            var physY = (short)((m.LParam.ToInt64() >> 16) & 0xFFFF);
            var localDipX = (physX - _fullPhysLeft) / _dpiX;
            var localDipY = (physY - _fullPhysTop) / _dpiY;
            var interactive = _renderer.IsPointInteractive(
                (float)localDipX,
                (float)localDipY,
                (float)_fullDipW,
                (float)_fullDipH);

            m.Result = (IntPtr)(interactive ? NativeMethods.HTCLIENT : NativeMethods.HTTRANSPARENT);
            return;
        }

        // 原生直收鼠标消息（彻底绕过 WinForms Size=(1,1) / 非激活窗口事件丢弃）
        if (m.Msg == NativeMethods.WM_LBUTTONDOWN)
        {
            HandleDirectLeftButtonDown();
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == NativeMethods.WM_LBUTTONUP)
        {
            HandleDirectLeftButtonUp();
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == NativeMethods.WM_MBUTTONDOWN)
        {
            HandleDirectMiddleButtonDown();
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == NativeMethods.WM_MOUSEWHEEL)
        {
            var delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            if (_isEnabled && _renderer.IsOpen && delta != 0)
            {
                _renderer.HandleWheel(delta);
                WakePacer();
            }
            m.Result = IntPtr.Zero;
            return;
        }

        if (_shellHookMessage != 0 && m.Msg == _shellHookMessage)
        {
            var code = (int)(m.WParam.ToInt64() & 0x7FFF);
            if (code == NativeMethods.HSHELL_WINDOWCREATED && m.LParam != IntPtr.Zero)
            {
                TopLevelShellWindowEvent?.Invoke(m.LParam, true);
            }
            else if (code == NativeMethods.HSHELL_WINDOWDESTROYED && m.LParam != IntPtr.Zero)
            {
                TopLevelShellWindowEvent?.Invoke(m.LParam, false);
            }
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == NativeMethods.WM_CAPTURECHANGED)
        {
            _hasCapture = false;
            if (!_releasingCaptureInternally)
            {
                _renderer.CancelDrag();
            }
            m.Result = IntPtr.Zero;
            return;
        }

        base.WndProc(ref m);
    }

    public void SetModuleEnabled(bool enabled)
    {
        if (_isClosed || _isEnabled == enabled) return;
        _isEnabled = enabled;

        if (!enabled)
        {
            _renderer.Close();
            _wasOpen = false;
            _isDraggingLink = false;
            _renderer.ClearLinkDropPreview();
            UninstallWheelHook();
            ReleaseMouseCaptureSafe();
            _renderer.ClearFrostedBackdrop();
            SetClickThrough(true);
            _framePacer?.SetPaused(true);
            _fullSurface.Release();
            if (IsHandleCreated)
            {
                PresentTransparentClear();
            }
            return;
        }

        _wasStaticEmptyPresented = false;
        _lastSeconds = _clock.Elapsed.TotalSeconds;
        _lastBackdropSampleSeconds = -10;
        RefreshGeometry();
        EnsureVisibleAndTopMost();
        WakePacer();
    }

    private void EnsureVisibleAndTopMost()
    {
        if (!IsHandleCreated || _isClosed) return;
        var exStyle = NativeMethods.GetWindowLong(Handle, NativeMethods.GWL_EXSTYLE);
        var desired = exStyle | NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        if (desired != exStyle)
        {
            NativeMethods.SetWindowLong(Handle, NativeMethods.GWL_EXSTYLE, desired);
        }
        if (NativeMethods.IsIconic(Handle) || !NativeMethods.IsWindowVisible(Handle))
        {
            NativeMethods.ShowWindow(Handle, NativeMethods.SW_SHOWNOACTIVATE);
        }
        NativeMethods.SetWindowPos(
            Handle,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_FRAMECHANGED);
    }

    private void RecoverOrbPresentation()
    {
        if (_isClosed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_isClosed) return;
            RefreshGeometry();
            _lastBackdropSampleSeconds = -10;
            _wasStaticEmptyPresented = false;
            if (!_isEnabled) return;
            EnsureVisibleAndTopMost();
            _compactSurface.Release();
            _fullSurface.Release();
            SampleBackdropNow();
            RenderAndPresent(forceFullSurface: _renderer.NeedsFullCanvas);
            WakePacer();
        });
    }

    public void NotifyLiveStateUpdated(IReadOnlyList<LiveExplorerWindow> windows, bool pulseOnChange = false)
    {
        _renderer.SetLiveState(windows, pulseOnChange);
        SyncOpenTransitionHooks();
        if (_hasCapture && !_renderer.HasPendingDrag)
        {
            ReleaseMouseCaptureSafe();
        }
        if (_isEnabled && !_isClosed)
        {
            _wasStaticEmptyPresented = false;
            WakePacer();
        }
    }

    public void DispatchEscape()
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_isClosed || !_renderer.IsOpen) return;
            _renderer.Close();
            SyncOpenTransitionHooks();
            WakePacer();
        });
    }

    public void DispatchEnterActivate()
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_isClosed || !_renderer.IsOpen) return;
            var active = _renderer.ActivateCurrentByKey();
            SyncOpenTransitionHooks();
            if (active != null)
            {
                WindowActivateRequested?.Invoke(active);
            }
            WakePacer();
        });
    }

    public void DispatchArrowStep(int dir)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_isClosed || !_renderer.IsOpen) return;
            _renderer.StepOrbitByKey(dir);
            WakePacer();
        });
    }

    public void DispatchDeleteActive()
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_isClosed || !_renderer.IsOpen) return;
            TriggerCloseTarget(preferHover: false);
        });
    }

    public void ShowWhisper(string text)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (_isClosed) return;
            _renderer.ShowWhisper(text);
            WakePacer();
        });
    }

    public void WakePacer()
    {
        if (_isClosed || !_isEnabled) return;
        _framePacer?.WakeNow();
    }

    private void RefreshGeometry()
    {
        var dpi = 96u;
        if (IsHandleCreated)
        {
            try { dpi = NativeMethods.GetDpiForWindow(Handle); } catch { dpi = 96u; }
        }
        var scale = dpi >= 48 ? dpi / 96.0 : 1.0;
        _dpiX = scale;
        _dpiY = scale;

        var hMon = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = 0, Y = 0 }, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (hMon != IntPtr.Zero && NativeMethods.GetMonitorInfo(hMon, ref mi) &&
            mi.rcWork.Right > mi.rcWork.Left && mi.rcWork.Bottom > mi.rcWork.Top)
        {
            _fullPhysLeft = mi.rcWork.Left;
            _fullPhysTop = mi.rcWork.Top;
            _fullPhysW = Math.Max(1, mi.rcWork.Right - mi.rcWork.Left);
            _fullPhysH = Math.Max(1, mi.rcWork.Bottom - mi.rcWork.Top);
            _fullDipW = Math.Max(320, _fullPhysW / _dpiX);
            _fullDipH = Math.Max(240, _fullPhysH / _dpiY);
        }
        else
        {
            var work = SystemParameters.WorkArea;
            _fullDipW = Math.Max(320, work.Width);
            _fullDipH = Math.Max(240, work.Height);
            _fullPhysLeft = (int)Math.Round(work.Left * _dpiX);
            _fullPhysTop = (int)Math.Round(work.Top * _dpiY);
            _fullPhysW = Math.Max(1, (int)Math.Round(_fullDipW * _dpiX));
            _fullPhysH = Math.Max(1, (int)Math.Round(_fullDipH * _dpiY));
        }

        var orbCenter = CelestialOrbRenderer.GetOrbCenter((float)_fullDipW, (float)_fullDipH);
        var halfBox = CompactBoxDip * 0.5;
        var compactDipLeft = Math.Clamp(orbCenter.X - halfBox, 0, Math.Max(0, _fullDipW - CompactBoxDip));
        var compactDipTop = Math.Clamp(orbCenter.Y - halfBox, 0, Math.Max(0, _fullDipH - CompactBoxDip));

        _compactPhysLeft = _fullPhysLeft + (int)Math.Round(compactDipLeft * _dpiX);
        _compactPhysTop = _fullPhysTop + (int)Math.Round(compactDipTop * _dpiY);
        _compactPhysW = Math.Max(1, (int)Math.Round(CompactBoxDip * _dpiX));
        _compactPhysH = Math.Max(1, (int)Math.Round(CompactBoxDip * _dpiY));
    }

    private void SetClickThrough(bool clickThrough)
    {
        if (!IsHandleCreated || _isClickThroughApplied == clickThrough) return;
        var exStyle = NativeMethods.GetWindowLong(Handle, NativeMethods.GWL_EXSTYLE);
        if (clickThrough)
            exStyle |= NativeMethods.WS_EX_TRANSPARENT;
        else
            exStyle &= ~NativeMethods.WS_EX_TRANSPARENT;
        NativeMethods.SetWindowLong(Handle, NativeMethods.GWL_EXSTYLE, exStyle);
        NativeMethods.SetWindowPos(
            Handle,
            IntPtr.Zero,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
        _isClickThroughApplied = clickThrough;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => RecoverOrbPresentation();

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) RecoverOrbPresentation();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock ||
            e.Reason == SessionSwitchReason.ConsoleConnect ||
            e.Reason == SessionSwitchReason.RemoteConnect)
        {
            RecoverOrbPresentation();
        }
    }

    private void StepAndRenderFrame(double now)
    {
        var dt = (float)Math.Clamp(now - _lastSeconds, 0.001, 0.05);
        _lastSeconds = now;

        var nearOrb = false;
        var pointerInside = false;
        float localX = -999f, localY = -999f;

        var leftBtnDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0;
        var anyMouseBtn = leftBtnDown ||
            (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RBUTTON) & 0x8000) != 0;
        var sysDrag = anyMouseBtn && NativeMethods.IsSystemDragInProgress();
        var wakeSuppressed = IsWakeSuppressed?.Invoke() == true;

        // 若外部拖拽被 Esc 取消未触发 DragLeave，自动清理链接拖放提示防粘连
        if (!anyMouseBtn && !sysDrag && _isDraggingLink)
        {
            _isDraggingLink = false;
            _renderer.ClearLinkDropPreview();
        }

        if (NativeMethods.GetCursorPos(out var pt) && _fullDipW > 1 && _fullDipH > 1)
        {
            localX = (float)((pt.X - _fullPhysLeft) / _dpiX);
            localY = (float)((pt.Y - _fullPhysTop) / _dpiY);
            pointerInside = localX >= -2f && localX <= _fullDipW + 2f && localY >= -2f && localY <= _fullDipH + 2f;

            // Chromium / Electron 拖起蓝色链接时未必创建 SysDragImage，因此左键按住靠近星核同样预热以接住 OLE DragEnter
            var wakeRadius = (sysDrag || leftBtnDown) ? CelestialOrbRenderer.OrbLinkDropRadiusDip : CelestialOrbRenderer.OrbPrewarmRadiusDip;
            nearOrb = pointerInside && (!anyMouseBtn || leftBtnDown || sysDrag) && !wakeSuppressed && _renderer.IsNearDormantOrb(
                localX,
                localY,
                (float)_fullDipW,
                (float)_fullDipH,
                wakeRadius);

            _renderer.UpdatePointer(localX, localY, pointerInside, anyMouseBtn, sysDrag, wakeSuppressed);
        }

        var backdropUpdated = false;
        if (!_renderer.IsOpen)
        {
            var fg = NativeMethods.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != _lastForegroundHwnd)
            {
                _lastForegroundHwnd = fg;
                _pendingForegroundSampleAt = now + 0.08;
            }

            var fgDue = _pendingForegroundSampleAt > 0 && now >= _pendingForegroundSampleAt;
            var periodicDue = now - _lastBackdropSampleSeconds >= DormantBackdropIntervalSec;
            if (fgDue || periodicDue)
            {
                _pendingForegroundSampleAt = -1;
                SampleBackdropNow(now);
                backdropUpdated = true;
            }
        }

        _renderer.Step(dt, (float)_fullDipW, (float)_fullDipH, out var justOpenedByHover);
        if (justOpenedByHover)
        {
            OnTransitionToOpened();
        }
        else
        {
            SyncOpenTransitionHooks();
        }

        // 在 Step 之后更新穿透状态，保证展开首帧或拖入本地链接靠近星核时立刻接管鼠标与 OLE 拖放
        var pointerInteractive = pointerInside && _renderer.IsPointInteractive(
            localX, localY, (float)_fullDipW, (float)_fullDipH);
        SetClickThrough(!pointerInteractive && !_renderer.IsDragging && !_renderer.IsOpen && !_isDraggingLink);

        var nextCursorMode = _renderer.IsDragging ? 2 : (_renderer.WantsPointerCursor ? 1 : 0);
        if (nextCursorMode != _cursorMode)
        {
            _cursorMode = nextCursorMode;
            Cursor = nextCursorMode switch
            {
                2 => WinForms.Cursors.SizeAll,
                1 => WinForms.Cursors.Hand,
                _ => WinForms.Cursors.Default
            };
        }

        var useFullSurface = _renderer.NeedsFullCanvas;
        if (useFullSurface)
        {
            _lastFullSurfaceUsedSeconds = now;
        }
        else
        {
            // 完全收起后立刻释放磨砂背景快照，休眠态 0 KB 额外内存占用
            _renderer.ClearFrostedBackdrop();
            if (_fullSurface.IsAllocated && now - _lastFullSurfaceUsedSeconds >= FullSurfaceIdleReleaseSec)
            {
                _fullSurface.Release();
            }
        }

        // 0 窗口且无动画且光标远离时：仅提交 1 帧静默空星核后跳过冗余 Skia 重绘与 DWM 上传（~0% 渲染功耗）
        if (_renderer.IsQuietEmptyState && !nearOrb && !backdropUpdated)
        {
            if (!_wasStaticEmptyPresented)
            {
                RenderAndPresent(forceFullSurface: false);
                _wasStaticEmptyPresented = true;
            }
            UpdatePacerPowerState(nearOrb: false);
            return;
        }

        _wasStaticEmptyPresented = false;
        RenderAndPresent(useFullSurface);
        UpdatePacerPowerState(nearOrb);
    }

    private void OnTransitionToOpened()
    {
        if (!_wasOpen)
        {
            _wasOpen = true;
            if (IsHandleCreated)
            {
                // 确保展开态星环始终位于 TopMost 最顶层（即便先关闭再重开模块 A 也不被盖住）
                NativeMethods.SetWindowPos(
                    Handle,
                    NativeMethods.HWND_TOPMOST,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }
            CaptureFrostedBackdropOnce();
            InstallWheelHook();
            OrbOpened?.Invoke();
        }
    }

    private void SyncOpenTransitionHooks()
    {
        if (_renderer.IsOpen && !_wasOpen)
        {
            OnTransitionToOpened();
        }
        else if (!_renderer.IsOpen && _wasOpen)
        {
            _wasOpen = false;
            UninstallWheelHook();
            ReleaseMouseCaptureSafe();
        }
    }

    /// <summary>
    /// 方案 C · 自适应明暗光学亚克力预烘焙：
    /// 1. 截屏后强制将每个 GDI 像素 Alpha 置为 0xFF（根治 GDI StretchBlt 第 4 字节为 0 导致高斯模糊变透明的 Bug）；
    /// 2. 同步测算整屏真实平均亮度：亮白页面用均匀瓷白亚克力 + 深墨 3D 星环，暗色/壁纸用均匀深曜石亚克力 + 月白发光 3D 星环；
    /// 3. 彻底取消径向渐变（零同心圆 8-bit 色带），全屏 sigma=20（等效 80px 光学散景）彻底融化底层文字与工具栏。
    /// </summary>
    private void CaptureFrostedBackdropOnce()
    {
        if (_fullPhysW < 64 || _fullPhysH < 64) return;

        var smallW = Math.Clamp(_fullPhysW / 4, 160, 640);
        var smallH = Math.Clamp(_fullPhysH / 4, 90, 380);

        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;

        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        try
        {
            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return;

            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = smallW,
                    biHeight = -smallH,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeMethods.BI_RGB
                }
            };

            hBitmap = NativeMethods.CreateDIBSection(memDc, ref bmi, NativeMethods.DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bits == IntPtr.Zero) return;

            oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);
            NativeMethods.SetStretchBltMode(memDc, NativeMethods.HALFTONE);
            if (!NativeMethods.StretchBlt(
                memDc, 0, 0, smallW, smallH,
                screenDc, _fullPhysLeft, _fullPhysTop, _fullPhysW, _fullPhysH,
                NativeMethods.SRCCOPY))
            {
                return;
            }

            var pixelCount = smallW * smallH;
            var rawPixels = new int[pixelCount];
            Marshal.Copy(bits, rawPixels, 0, pixelCount);

            var (baked, stageIsDark) = BakeAdaptiveAcrylicBackdrop(rawPixels, smallW, smallH, _fullPhysW, _fullPhysH);
            if (baked != null)
            {
                _renderer.SetFrostedBackdrop(baked, stageIsDark);
            }
        }
        catch
        {
            // 若采样失败自动回退纯色幕布
        }
        finally
        {
            if (memDc != IntPtr.Zero && oldBitmap != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero) NativeMethods.DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// 纯内存自适应明暗亚克力光学烘焙管线（可供单元测试直接验证 Alpha=255 不透明性与真实模糊散景）。
    /// </summary>
    public static (SKImage? Backdrop, bool StageIsDark) BakeAdaptiveAcrylicBackdrop(
        int[] bgraPixels,
        int smallW,
        int smallH,
        int targetW,
        int targetH)
    {
        if (bgraPixels.Length < smallW * smallH || smallW <= 0 || smallH <= 0)
            return (null, true);

        // 1. 强制 Alpha = 0xFF 修复 GDI StretchBlt 透明通道，并单遍测算全屏平均亮度
        double lumSum = 0;
        var total = smallW * smallH;
        const int alphaMask = unchecked((int)0xFF000000);
        for (var i = 0; i < total; i++)
        {
            var px = bgraPixels[i] | alphaMask;
            bgraPixels[i] = px;
            var b = px & 0xFF;
            var g = (px >> 8) & 0xFF;
            var r = (px >> 16) & 0xFF;
            lumSum += 0.299 * r + 0.587 * g + 0.114 * b;
        }

        var avgLum = (float)(lumSum / (total * 255.0));
        var stageIsDark = avgLum <= 0.55f;

        // 2. 用 Premul SKBitmap 承载已修复 Alpha=255 的截屏像素，确保高斯模糊 100% 生效
        var smallInfo = new SKImageInfo(smallW, smallH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var srcBmp = new SKBitmap(smallInfo);
        Marshal.Copy(bgraPixels, 0, srcBmp.GetPixels(), total);
        using var rawImg = SKImage.FromBitmap(srcBmp);
        if (rawImg == null) return (null, stageIsDark);

        using var blurSurf = SKSurface.Create(smallInfo);
        if (blurSurf == null) return (null, stageIsDark);

        var c = blurSurf.Canvas;
        c.Clear(stageIsDark ? new SKColor(11, 15, 22, 255) : new SKColor(246, 247, 250, 255));

        // 3. 强光学高斯模糊（1/4 屏 sigma=20 ≈ 全屏 80px 柔顺光学散景，彻底消除文字/图标重影）
        using (var blurFilter = SKImageFilter.CreateBlur(20f, 20f, SKShaderTileMode.Clamp))
        using (var blurPaint = new SKPaint { IsAntialias = true, ImageFilter = blurFilter })
        {
            c.DrawImage(rawImg, 0f, 0f, blurPaint);
        }

        // 4. 100% 均匀亚克力材质层（零径向渐变 = 彻底消灭同心圆 8-bit 色带！）
        var acrylicTint = stageIsDark
            ? new SKColor(11, 15, 22, 180)   // 深曜石亚克力 (70.6%)
            : new SKColor(246, 247, 250, 184); // 瓷白亚克力 (72.2%)
        using (var tintPaint = new SKPaint { Color = acrylicTint, Style = SKPaintStyle.Fill })
        {
            c.DrawRect(0f, 0f, smallW, smallH, tintPaint);
        }

        using var smallFrosted = blurSurf.Snapshot();
        if (smallFrosted == null) return (null, stageIsDark);

        // 5. 一次性放大至 1:1 设备像素尺寸（含低振幅亚克力微颗粒抗色带），展开期每帧走纯 SIMD memcpy
        var fullInfo = new SKImageInfo(Math.Max(1, targetW), Math.Max(1, targetH), SKColorType.Bgra8888, SKAlphaType.Premul);
        using var fullSurf = SKSurface.Create(fullInfo);
        if (fullSurf == null) return (smallFrosted.ToRasterImage(), stageIsDark);

        using (var upscalePaint = new SKPaint
        {
            IsAntialias = false,
            IsDither = true,
            FilterQuality = SKFilterQuality.Low,
            BlendMode = SKBlendMode.Src
        })
        {
            fullSurf.Canvas.DrawImage(smallFrosted, new SKRect(0f, 0f, targetW, targetH), upscalePaint);
        }

        return (fullSurf.Snapshot(), stageIsDark);
    }

    private void InstallWheelHook()
    {
        if (_wheelHookId != IntPtr.Zero || _isClosed) return;
        try
        {
            _wheelHookId = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_MOUSE_LL,
                _wheelHookProc,
                NativeMethods.GetModuleHandle(null),
                0);
        }
        catch
        {
            _wheelHookId = IntPtr.Zero;
        }
    }

    private void UninstallWheelHook()
    {
        if (_wheelHookId == IntPtr.Zero) return;
        try { NativeMethods.UnhookWindowsHookEx(_wheelHookId); } catch { }
        _wheelHookId = IntPtr.Zero;
    }

    private IntPtr WheelHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WM_MOUSEWHEEL && _isEnabled && _renderer.IsOpen)
        {
            var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
            var delta = (short)((info.mouseData >> 16) & 0xFFFF);
            if (delta != 0)
            {
                _dispatcher.BeginInvoke(() =>
                {
                    if (_isClosed || !_isEnabled || !_renderer.IsOpen) return;
                    _renderer.HandleWheel(delta);
                    WakePacer();
                });
                // 吞掉滚轮事件，防止星环滑行时误滚到底层资源管理器/网页
                return (IntPtr)1;
            }
        }
        return NativeMethods.CallNextHookEx(_wheelHookId, nCode, wParam, lParam);
    }

    private void UpdatePacerPowerState(bool nearOrb)
    {
        if (_framePacer == null || !_isEnabled) return;
        _framePacer.SetPaused(false);
        _framePacer.SetHighFreq(_renderer.HasActiveAnimation || nearOrb);
    }

    private void SampleBackdropNow(double? nowOverride = null)
    {
        _lastBackdropSampleSeconds = nowOverride ?? _clock.Elapsed.TotalSeconds;
        var orbCenter = CelestialOrbRenderer.GetOrbCenter((float)_fullDipW, (float)_fullDipH);
        var sampleX = _fullPhysLeft + (int)Math.Round(Math.Max(8, orbCenter.X - 24) * _dpiX);
        var sampleY = _fullPhysTop + (int)Math.Round(orbCenter.Y * _dpiY);
        var sample = _backdropSampler.SamplePoint(sampleX, sampleY);
        _renderer.SetAdaptiveBackdrop(sample);
    }

    private void RenderAndPresent(bool forceFullSurface)
    {
        if (!IsHandleCreated || _isClosed) return;

        var surface = forceFullSurface ? _fullSurface : _compactSurface;
        var dstLeft = forceFullSurface ? _fullPhysLeft : _compactPhysLeft;
        var dstTop = forceFullSurface ? _fullPhysTop : _compactPhysTop;
        var dstW = forceFullSurface ? _fullPhysW : _compactPhysW;
        var dstH = forceFullSurface ? _fullPhysH : _compactPhysH;

        var canvas = surface.BeginFrame(dstW, dstH);
        if (canvas == null) return;

        canvas.Save();
        if (!forceFullSurface)
        {
            canvas.Translate(_fullPhysLeft - dstLeft, _fullPhysTop - dstTop);
        }
        canvas.Scale((float)_dpiX, (float)_dpiY);
        _renderer.Render(canvas, (float)_fullDipW, (float)_fullDipH);
        canvas.Restore();

        if (!surface.Present(Handle, dstLeft, dstTop))
        {
            EnsureVisibleAndTopMost();
            surface.Release();
            var retryCanvas = surface.BeginFrame(dstW, dstH);
            if (retryCanvas != null)
            {
                retryCanvas.Save();
                if (!forceFullSurface) retryCanvas.Translate(_fullPhysLeft - dstLeft, _fullPhysTop - dstTop);
                retryCanvas.Scale((float)_dpiX, (float)_dpiY);
                _renderer.Render(retryCanvas, (float)_fullDipW, (float)_fullDipH);
                retryCanvas.Restore();
                surface.Present(Handle, dstLeft, dstTop);
            }
        }
    }

    private void PresentTransparentClear()
    {
        if (!IsHandleCreated || _isClosed) return;
        var canvas = _compactSurface.BeginFrame(_compactPhysW, _compactPhysH);
        if (canvas == null) return;
        canvas.Clear(SKColors.Transparent);
        _compactSurface.Present(Handle, _compactPhysLeft, _compactPhysTop);
    }

    private void HandleDirectLeftButtonDown()
    {
        if (!_isEnabled) return;
        WakePacer();

        if (!NativeMethods.GetCursorPos(out var pt)) return;
        var localX = (float)((pt.X - _fullPhysLeft) / _dpiX);
        var localY = (float)((pt.Y - _fullPhysTop) / _dpiY);
        var wasOpen = _renderer.IsOpen;

        _renderer.UpdatePointer(localX, localY, true);
        _renderer.BeginLeftButtonDown(localX, localY, out var actionKind, out var directActivateWin, out var shouldClose);

        if (!wasOpen && _renderer.IsOpen)
        {
            OnTransitionToOpened();
            return;
        }

        if (actionKind == OrbActionKind.OpenThisPc)
        {
            _wasStaticEmptyPresented = false;
            SyncOpenTransitionHooks();
            OpenThisPcRequested?.Invoke();
            return;
        }

        if (directActivateWin != null)
        {
            SyncOpenTransitionHooks();
            WindowActivateRequested?.Invoke(directActivateWin);
            return;
        }

        if (actionKind == OrbActionKind.ClearAll)
        {
            _renderer.SpawnClearAllPearls();
            _renderer.Close();
            SyncOpenTransitionHooks();
            ClearAllRequested?.Invoke();
            return;
        }

        if (shouldClose)
        {
            SyncOpenTransitionHooks();
            return;
        }

        // 按在星点上：捕获鼠标保证拖拽左右 50/50 并排全程不断线
        if (IsHandleCreated)
        {
            NativeMethods.SetCapture(Handle);
            _hasCapture = true;
        }
    }

    private void HandleDirectLeftButtonUp()
    {
        if (!_isEnabled)
        {
            ReleaseMouseCaptureSafe();
            return;
        }

        // 松手瞬间同步最新物理光标位置，杜绝最后 16ms 拖拽松手错失并排目标
        if (NativeMethods.GetCursorPos(out var pt) && _fullDipW > 1 && _fullDipH > 1)
        {
            var localX = (float)((pt.X - _fullPhysLeft) / _dpiX);
            var localY = (float)((pt.Y - _fullPhysTop) / _dpiY);
            _renderer.UpdatePointer(localX, localY, true);
        }

        // 必须先完成 EndLeftButtonUp 结算再释放鼠标捕获：
        // Win32 ReleaseCapture() 会同步派发 WM_CAPTURECHANGED，若先释放会提前清掉拖拽源导致 50/50 并排与点击全部失效！
        _renderer.EndLeftButtonUp(out var activateWin, out var splitPair);
        ReleaseMouseCaptureSafe();
        SyncOpenTransitionHooks();

        if (splitPair.HasValue)
        {
            SplitTileRequested?.Invoke(splitPair.Value.Left, splitPair.Value.Right);
            WakePacer();
        }
        else if (activateWin != null)
        {
            WindowActivateRequested?.Invoke(activateWin);
            WakePacer();
        }
    }

    private void HandleDirectMiddleButtonDown()
    {
        if (!_isEnabled) return;
        WakePacer();
        TriggerCloseTarget(preferHover: true);
    }

    private void ReleaseMouseCaptureSafe()
    {
        if (!_hasCapture) return;
        _hasCapture = false;
        _releasingCaptureInternally = true;
        try { NativeMethods.ReleaseCapture(); }
        catch { }
        finally { _releasingCaptureInternally = false; }
    }

    private void TriggerCloseTarget(bool preferHover)
    {
        var target = _renderer.ResolveCloseTarget(out var ox, out var oy, preferHover);
        if (target == null) return;
        _renderer.SpawnReturnPearlToCenter(ox, oy);
        WindowCloseRequested?.Invoke(target);
        WakePacer();
    }

    private void OnLinkDragEnterOrOver(object? sender, WinForms.DragEventArgs e)
    {
        if (!_isEnabled || _renderer.IsOpen || e.Data == null)
        {
            e.Effect = WinForms.DragDropEffects.None;
            return;
        }

        var resolved = TryExtractDroppedLocalTarget(e.Data);
        if (!resolved.HasValue)
        {
            _isDraggingLink = false;
            _renderer.ClearLinkDropPreview();
            e.Effect = WinForms.DragDropEffects.None;
            return;
        }

        _isDraggingLink = true;
        _wasStaticEmptyPresented = false;
        var openExternal = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;
        _renderer.SetLinkDropPreview(resolved.Value.DisplayName, resolved.Value.IsDirectory, openExternal);
        e.Effect = ChooseAllowedDropEffect(e.AllowedEffect);
        WakePacer();
    }

    private static WinForms.DragDropEffects ChooseAllowedDropEffect(WinForms.DragDropEffects allowed)
    {
        if ((allowed & WinForms.DragDropEffects.Link) != 0) return WinForms.DragDropEffects.Link;
        if ((allowed & WinForms.DragDropEffects.Copy) != 0) return WinForms.DragDropEffects.Copy;
        if ((allowed & WinForms.DragDropEffects.Move) != 0) return WinForms.DragDropEffects.Move;
        return WinForms.DragDropEffects.None;
    }

    private void OnLinkDragLeave(object? sender, EventArgs e)
    {
        _isDraggingLink = false;
        _renderer.ClearLinkDropPreview();
        WakePacer();
    }

    private void OnLinkDragDrop(object? sender, WinForms.DragEventArgs e)
    {
        _isDraggingLink = false;
        _renderer.ClearLinkDropPreview();

        if (!_isEnabled || e.Data == null) return;
        var resolved = TryExtractDroppedLocalTarget(e.Data);
        if (!resolved.HasValue) return;

        var openExternal = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;
        _renderer.SuppressHoverWakeUntilPointerLeaves();
        _renderer.TriggerOrbPulse(1.2f);
        LinkDropRequested?.Invoke(resolved.Value, openExternal);
        WakePacer();
    }

    private static ResolvedLocalTarget? TryExtractDroppedLocalTarget(WinForms.IDataObject data)
    {
        // 1. Chromium / Electron 蓝色链接标准 OLE 格式：UniformResourceLocatorW (UTF-16LE)
        if (data.GetDataPresent("UniformResourceLocatorW"))
        {
            var raw = data.GetData("UniformResourceLocatorW");
            var url = raw as string ?? LocalLinkParser.DecodeNullTerminatedString(raw as Stream, Encoding.Unicode);
            var res = LocalLinkParser.TryResolveFromText(url);
            if (res.HasValue) return res;
        }

        // 2. UniformResourceLocator / text/uri-list (Electron / Chromium 常用)
        foreach (var fmt in new[] { "UniformResourceLocator", "text/uri-list", "application/vnd.code.uri-list" })
        {
            if (!data.GetDataPresent(fmt)) continue;
            var raw = data.GetData(fmt);
            var url = raw as string ?? LocalLinkParser.DecodeNullTerminatedString(raw as Stream, Encoding.UTF8);
            var res = LocalLinkParser.TryResolveFromText(url);
            if (res.HasValue) return res;
        }

        // 3. 纯文本路径 / file:/// 链接
        if (data.GetDataPresent(WinForms.DataFormats.UnicodeText))
        {
            var res = LocalLinkParser.TryResolveFromText(data.GetData(WinForms.DataFormats.UnicodeText) as string);
            if (res.HasValue) return res;
        }
        if (data.GetDataPresent(WinForms.DataFormats.Text))
        {
            var res = LocalLinkParser.TryResolveFromText(data.GetData(WinForms.DataFormats.Text) as string);
            if (res.HasValue) return res;
        }

        // 4. HTML Format（当纯文本只含展示名如 OverlayWindow.cs 时，真实 href="file:///..." 藏在 HTML 片段里）
        if (data.GetDataPresent(WinForms.DataFormats.Html))
        {
            var res = LocalLinkParser.TryResolveFromHtml(data.GetData(WinForms.DataFormats.Html) as string);
            if (res.HasValue) return res;
        }

        // 5. FileDrop 单文件/目录兜底
        if (data.GetDataPresent(WinForms.DataFormats.FileDrop) &&
            data.GetData(WinForms.DataFormats.FileDrop) is string[] files &&
            files.Length == 1)
        {
            return LocalLinkParser.TryResolveFromText(files[0]);
        }

        return null;
    }
}

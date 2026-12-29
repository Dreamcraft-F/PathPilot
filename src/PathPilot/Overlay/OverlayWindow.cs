using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using PathPilot.Core.Commands;
using PathPilot.Core.Deletion;
using PathPilot.Core.Models;
using PathPilot.Platform;
using PathPilot.Storage;
using WinForms = System.Windows.Forms;

namespace PathPilot.Overlay;

/// <summary>
/// 原生 Win32 WS_EX_LAYERED 原子直出悬浮窗口：
/// - 构造即带 WS_EX_LAYERED，直接由 UpdateLayeredWindow 原子提交 Skia DIB 给 DWM（零 WPF 软件合成拷贝、零闪烁）；
/// - 休眠态自动收缩为 72 DIP 边缘窄条 + 解绑 239Hz VSync 降至 20fps 低功耗呼吸；
/// - 贴边/拖放/交互期瞬间原子扩至 720 DIP 全幅并切回 60fps；
/// - 原生承接鼠标点击/滚轮/选择性穿透与 OLE 文件拖放（AllowDrop）。
/// </summary>
public sealed class OverlayWindow : WinForms.Form
{
    private const double RightDockBandWidth = 720;
    private const double BottomDockBandHeight = 340;
    private const double CompactBandDip = 72;
    private const double EdgePrewarmBandDip = 48;
    private const double DormantBackdropIntervalSec = 1.0; // 静止兜底采样 1s（切窗时即时采样）
    private const double FullSurfaceIdleReleaseSec = 30.0; // 全幅 DIB 闲置 30s 自动释放，进一步降低常驻内存

    private readonly IOverlayRenderer _renderer;
    private readonly BackdropLuminanceSampler _backdropSampler = new();
    private readonly LayeredRenderSurface _compactSurface = new();
    private readonly LayeredRenderSurface _fullSurface = new();
    private readonly Dispatcher _dispatcher;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private HighResFramePacer? _framePacer;

    private double _lastSeconds;
    private double _lastBackdropSampleSeconds = -10;
    private double _pendingForegroundSampleAt = -1;
    private double _lastFullSurfaceUsedSeconds = -100;
    private IntPtr _lastForegroundHwnd = IntPtr.Zero;

    private bool _isDraggingFile;
    private bool _wasExpanded;
    private bool _lastPointerCursor;
    private bool _isClickThroughApplied = true;
    private bool _isClosed;
    private bool _isEnabled = true;
    private int _taskbarCreatedMsg;

    // 全幅与紧凑态双几何（单一物理像素真源，保证收缩/展开边缘 0px 子像素对齐）
    private double _dpiX = 1.0;
    private double _dpiY = 1.0;
    private double _fullDipW = RightDockBandWidth;
    private double _fullDipH = 900;
    private int _fullPhysLeft;
    private int _fullPhysTop;
    private int _fullPhysW = 720;
    private int _fullPhysH = 900;
    private int _compactPhysLeft;
    private int _compactPhysTop;
    private int _compactPhysW = 72;
    private int _compactPhysH = 900;

    public bool AutoAdaptiveTheme { get; set; } = true;
    public FileDropAction DefaultDropAction { get; set; } = FileDropAction.Move;
    public Func<bool>? IsSuppressed { get; set; }
    public bool IsWaveExpanded => _isEnabled && _renderer.IsExpanded;

    public event Action<string>? PathJumpRequested;
    public event Action<string, WaveShellCommand>? ShellCommandRequested;
    public event Action<WaveBuiltInAction>? BuiltInActionRequested;
    public event Action<WaveNode>? FavoriteToggleRequested;
    public event Action<string>? PathCopyRequested;
    public event Action<DeleteResolution>? PathDeleteRequested;
    public event Action<string[], string, FileDropAction>? FilesDroppedOnPath;
    public event Action<string>? SearchQueryChanged;
    public event Action? WaveExpanded;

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

    public OverlayWindow(IOverlayRenderer renderer)
    {
        _renderer = renderer;
        _dispatcher = Dispatcher.CurrentDispatcher;

        Text = "PathPilot";
        FormBorderStyle = WinForms.FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = WinForms.FormStartPosition.Manual;
        AllowDrop = true;
        Size = new System.Drawing.Size(1, 1);

        DragEnter += OnDragEnterOrOver;
        DragOver += OnDragEnterOrOver;
        DragLeave += (_, _) => _isDraggingFile = false;
        DragDrop += OnFilesDrop;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _isClickThroughApplied = true;
        _taskbarCreatedMsg = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        RefreshGeometry();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        RefreshGeometry();
        _lastSeconds = _clock.Elapsed.TotalSeconds;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        // 立刻采样背景并提交首帧（含启动欢迎涟漪），由高精度硬件节拍器驱动 80fps 交互 / 30fps 休眠
        _framePacer = new HighResFramePacer(Handle, activeFps: 80.0, dormantFps: 30.0, startPaused: !_isEnabled);
        if (_isEnabled)
        {
            EnsureVisibleAndTopMost();
            SampleBackdropNow();
            RenderAndPresent(forceFullSurface: _renderer.NeedsFullCanvas);
        }
    }

    protected override void OnFormClosed(WinForms.FormClosedEventArgs e)
    {
        _isClosed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _framePacer?.Dispose();
        _framePacer = null;
        _compactSurface.Dispose();
        _fullSurface.Dispose();
        _backdropSampler.Dispose();
        base.OnFormClosed(e);
    }

    protected override void OnPaintBackground(WinForms.PaintEventArgs e)
    {
        // WS_EX_LAYERED 由 UpdateLayeredWindow 独占绘制，禁止 GDI 背景擦除
    }

    protected override void OnPaint(WinForms.PaintEventArgs e)
    {
        // WS_EX_LAYERED 由 UpdateLayeredWindow 独占绘制
    }

    protected override void WndProc(ref WinForms.Message m)
    {
        // 绝不因点击而激活并抢夺底层窗口（IDE / 对话框）焦点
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
            // 禁止 Win+D / Shell 最小化命令藏匿悬浮光波
            m.Result = IntPtr.Zero;
            return;
        }

        if (_taskbarCreatedMsg != 0 && m.Msg == _taskbarCreatedMsg)
        {
            RecoverOverlayPresentation();
        }

        // 高精度硬件节拍器帧回调（渲染完毕后再释放单帧在途锁，绝不堆积帧消息拖慢输入）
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

        // 显示器缩放倍率热切换时同步重算物理像素几何
        if (m.Msg == NativeMethods.WM_DPICHANGED)
        {
            RefreshGeometry();
            _lastBackdropSampleSeconds = -10;
        }

        // 选择性鼠标穿透：仅边缘热区与展开后的光波/支脉区域接管鼠标，其余全部返回 HTTRANSPARENT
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

        // 原生 WndProc 直收鼠标左/中/右/滚轮，彻底绕过 WinForms Size=(1,1) 与非激活窗口事件丢失
        if (m.Msg == NativeMethods.WM_LBUTTONDOWN && _isEnabled)
        {
            UpdatePointerFromGlobalCursor(draggingFile: false);
            var target = _renderer.HandleLeftClick();
            if (!string.IsNullOrEmpty(target))
            {
                SetHighFreqMode(true);
                PathJumpRequested?.Invoke(target);
            }
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == NativeMethods.WM_MBUTTONDOWN && _isEnabled)
        {
            UpdatePointerFromGlobalCursor(draggingFile: false);
            TriggerCopyCurrentTarget();
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == NativeMethods.WM_RBUTTONUP && _isEnabled)
        {
            UpdatePointerFromGlobalCursor(draggingFile: false);
            var node = _renderer.HandleRightClick();
            if (node != null)
            {
                SetHighFreqMode(true);
                FavoriteToggleRequested?.Invoke(node);
            }
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == NativeMethods.WM_MOUSEWHEEL && _isEnabled)
        {
            var delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            if (delta != 0)
            {
                _renderer.HandleWheel(delta);
                SetHighFreqMode(true);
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
            _isDraggingFile = false;
            _renderer.ClearSearch();
            _renderer.CancelSelectAll();
            _renderer.UpdatePointer(-999f, -999f, false, false, false);
            SetClickThrough(true);
            _framePacer?.SetPaused(true);
            _fullSurface.Release();
            if (IsHandleCreated)
            {
                var canvas = _compactSurface.BeginFrame(_compactPhysW, _compactPhysH);
                if (canvas != null)
                {
                    canvas.Clear(SkiaSharp.SKColors.Transparent);
                    _compactSurface.Present(Handle, _compactPhysLeft, _compactPhysTop);
                }
            }
            return;
        }

        _lastSeconds = _clock.Elapsed.TotalSeconds;
        _lastBackdropSampleSeconds = -10;
        RefreshGeometry();
        EnsureVisibleAndTopMost();
        _framePacer?.SetPaused(false);
        _framePacer?.WakeNow();
    }

    /// <summary>
    /// 当光标从光波无缝滑入右下角星环时，立刻平滑收起光波让出舞台。
    /// </summary>
    public void ForceCollapseForOrbHandoff()
    {
        if (_isClosed || !_isEnabled) return;
        _renderer.UpdatePointer(-999f, -999f, false, false, false);
        SetClickThrough(true);
        _framePacer?.WakeNow();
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

    private void RecoverOverlayPresentation()
    {
        if (_isClosed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_isClosed) return;
            RefreshGeometry();
            _lastBackdropSampleSeconds = -10;
            if (!_isEnabled) return;
            EnsureVisibleAndTopMost();
            _compactSurface.Release();
            _fullSurface.Release();
            SampleBackdropNow();
            RenderAndPresent(forceFullSurface: _renderer.NeedsFullCanvas || _isDraggingFile);
            _framePacer?.WakeNow();
        });
    }

    public void ApplyDockGeometry()
    {
        RefreshGeometry();
        _lastBackdropSampleSeconds = -10;
        _pendingForegroundSampleAt = -1;

        if (!_isEnabled) return;
        if (IsHandleCreated && !_isClosed)
        {
            SetHighFreqMode(true);
            RenderAndPresent(forceFullSurface: _renderer.NeedsFullCanvas || _isDraggingFile);
        }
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

        // 直接从 Win32 主显示器物理工作区获取精准坐标，彻底规避缩放倍率热切换时 WPF 缓存工作区滞后
        double workLeftDip, workTopDip, workWidthDip, workHeightDip;
        var hMon = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = 0, Y = 0 }, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        var mi = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (hMon != IntPtr.Zero && NativeMethods.GetMonitorInfo(hMon, ref mi) &&
            mi.rcWork.Right > mi.rcWork.Left && mi.rcWork.Bottom > mi.rcWork.Top)
        {
            workLeftDip = mi.rcWork.Left / _dpiX;
            workTopDip = mi.rcWork.Top / _dpiY;
            workWidthDip = (mi.rcWork.Right - mi.rcWork.Left) / _dpiX;
            workHeightDip = (mi.rcWork.Bottom - mi.rcWork.Top) / _dpiY;
        }
        else
        {
            var work = SystemParameters.WorkArea;
            workLeftDip = work.Left;
            workTopDip = work.Top;
            workWidthDip = work.Width;
            workHeightDip = work.Height;
        }

        double fullDipLeft, fullDipTop;
        if (_renderer.Dock == DockEdge.Right)
        {
            _fullDipW = Math.Min(RightDockBandWidth, workWidthDip * 0.55);
            _fullDipH = workHeightDip;
            fullDipLeft = workLeftDip + workWidthDip - _fullDipW;
            fullDipTop = workTopDip;
        }
        else if (_renderer.Dock == DockEdge.Left)
        {
            _fullDipW = Math.Min(RightDockBandWidth, workWidthDip * 0.55);
            _fullDipH = workHeightDip;
            fullDipLeft = workLeftDip;
            fullDipTop = workTopDip;
        }
        else
        {
            _fullDipW = workWidthDip;
            _fullDipH = Math.Min(BottomDockBandHeight, workHeightDip * 0.45);
            fullDipLeft = workLeftDip;
            fullDipTop = workTopDip + workHeightDip - _fullDipH;
        }

        _fullPhysLeft = (int)Math.Round(fullDipLeft * _dpiX);
        _fullPhysTop = (int)Math.Round(fullDipTop * _dpiY);
        _fullPhysW = Math.Max(1, (int)Math.Round(_fullDipW * _dpiX));
        _fullPhysH = Math.Max(1, (int)Math.Round(_fullDipH * _dpiY));

        if (_renderer.Dock == DockEdge.Right)
        {
            _compactPhysW = Math.Min(_fullPhysW, Math.Max(1, (int)Math.Round(CompactBandDip * _dpiX)));
            _compactPhysH = _fullPhysH;
            _compactPhysLeft = _fullPhysLeft + (_fullPhysW - _compactPhysW);
            _compactPhysTop = _fullPhysTop;
        }
        else if (_renderer.Dock == DockEdge.Left)
        {
            _compactPhysW = Math.Min(_fullPhysW, Math.Max(1, (int)Math.Round(CompactBandDip * _dpiX)));
            _compactPhysH = _fullPhysH;
            _compactPhysLeft = _fullPhysLeft;
            _compactPhysTop = _fullPhysTop;
        }
        else
        {
            _compactPhysW = _fullPhysW;
            _compactPhysH = Math.Min(_fullPhysH, Math.Max(1, (int)Math.Round(CompactBandDip * _dpiY)));
            _compactPhysLeft = _fullPhysLeft;
            _compactPhysTop = _fullPhysTop + (_fullPhysH - _compactPhysH);
        }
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

    private void SetHighFreqMode(bool highFreq)
    {
        if (_isClosed) return;
        _framePacer?.SetHighFreq(highFreq);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => RecoverOverlayPresentation();

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) RecoverOverlayPresentation();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock ||
            e.Reason == SessionSwitchReason.ConsoleConnect ||
            e.Reason == SessionSwitchReason.RemoteConnect)
        {
            RecoverOverlayPresentation();
        }
    }

    private void StepAndRenderFrame(double now)
    {
        var dt = (float)Math.Clamp(now - _lastSeconds, 0.001, 0.05);
        _lastSeconds = now;

        // 实时感知光标位置与系统拖放状态（物理坐标直接映射至全幅 DIP 空间，与当前是否收缩无关）
        var leftButtonDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0;
        var sysDragActive = leftButtonDown && NativeMethods.IsSystemDragInProgress();
        var effectiveDragging = _isDraggingFile || sysDragActive;
        if (effectiveDragging)
        {
            var effectiveAction = ResolveEffectiveDropAction();
            _renderer.SetDragDropVerb(effectiveAction == FileDropAction.Copy ? "复制" : "移动");
        }

        var suppressed = IsSuppressed?.Invoke() == true;
        var pointerInteractive = false;
        var cursorNearEdge = false;

        if (suppressed)
        {
            _renderer.UpdatePointer(-999f, -999f, false, false, false);
        }
        else if (NativeMethods.GetCursorPos(out var pt) && _fullDipW > 1 && _fullDipH > 1)
        {
            var localX = (pt.X - _fullPhysLeft) / _dpiX;
            var localY = (pt.Y - _fullPhysTop) / _dpiY;
            var inside = localX >= -2 && localX <= _fullDipW + 2 && localY >= -2 && localY <= _fullDipH + 2;

            cursorNearEdge = IsCursorNearDockedEdge(localX, localY);
            _renderer.UpdatePointer((float)localX, (float)localY, inside, effectiveDragging, leftButtonDown);
            pointerInteractive = inside && _renderer.IsPointInteractive(
                (float)localX, (float)localY, (float)_fullDipW, (float)_fullDipH);
        }

        // 拖动真实文件进入边缘感应区或展开区时，立刻关闭穿透让 OLE 接管 DragOver/Drop；模块 B 展开期间始终穿透退让
        SetClickThrough(suppressed || (!pointerInteractive && !_isDraggingFile));

        // 背景折射采样：前台切换窗口时 80ms 内即时单次 BitBlt 采样；静止停留时每 1s 兜底一次
        if (AutoAdaptiveTheme && !_renderer.IsExpanded && _fullPhysW > 1 && _fullPhysH > 1)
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
            }
        }

        _renderer.Step(dt, (float)_fullDipW, (float)_fullDipH);

        if (_renderer.IsExpanded && !_wasExpanded)
        {
            _wasExpanded = true;
            WaveExpanded?.Invoke();
        }
        else if (!_renderer.IsExpanded && _wasExpanded)
        {
            _wasExpanded = false;
        }

        var wantsHand = _renderer.WantsPointerCursor;
        if (wantsHand != _lastPointerCursor)
        {
            _lastPointerCursor = wantsHand;
            Cursor = wantsHand ? WinForms.Cursors.Hand : WinForms.Cursors.Default;
        }

        var useFullSurface = _renderer.NeedsFullCanvas || _isDraggingFile || (effectiveDragging && cursorNearEdge);
        if (useFullSurface)
        {
            _lastFullSurfaceUsedSeconds = now;
        }
        else if (_fullSurface.IsAllocated && now - _lastFullSurfaceUsedSeconds >= FullSurfaceIdleReleaseSec)
        {
            _fullSurface.Release();
        }

        RenderAndPresent(useFullSurface);

        // 动态双频切换：交互/展开/动画/贴边预热期保持 60fps；完全静息后立即退回 20fps 低功耗休眠并解绑 239Hz VSync
        var needsHighFreq =
            useFullSurface ||
            _renderer.IsExpanded ||
            _renderer.IsCursorInWaveArea ||
            _renderer.HasActiveAnimation ||
            cursorNearEdge;
        SetHighFreqMode(needsHighFreq);
    }

    private bool IsCursorNearDockedEdge(double localX, double localY)
    {
        return _renderer.Dock switch
        {
            DockEdge.Right => localX >= _fullDipW - EdgePrewarmBandDip && localX <= _fullDipW + 4 &&
                              localY >= 0 && localY <= _fullDipH,
            DockEdge.Left => localX >= -4 && localX <= EdgePrewarmBandDip &&
                             localY >= 0 && localY <= _fullDipH,
            _ => localY >= _fullDipH - EdgePrewarmBandDip && localY <= _fullDipH + 4 &&
                 localX >= 0 && localX <= _fullDipW
        };
    }

    private void SampleBackdropNow(double? nowOverride = null)
    {
        _lastBackdropSampleSeconds = nowOverride ?? _clock.Elapsed.TotalSeconds;
        if (_fullPhysW <= 1 || _fullPhysH <= 1) return;

        var sample = _backdropSampler.SampleEdgeSegments(
            _renderer.Dock,
            _fullPhysLeft,
            _fullPhysTop,
            _fullPhysW,
            _fullPhysH);

        _renderer.SetAdaptiveBackdrop(sample.SegmentLine0, sample.SegmentLine1, sample.SegmentGlow);

        // 文字明暗带迟滞阈值防闪烁
        if (sample.AverageLuminance < 0.52f && !_renderer.IsDarkTheme)
            _renderer.IsDarkTheme = true;
        else if (sample.AverageLuminance > 0.62f && _renderer.IsDarkTheme)
            _renderer.IsDarkTheme = false;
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
            // 按精确物理像素偏移平移，使休眠 72 DIP 窄条与全幅 720 DIP 边缘 0px 子像素对齐
            canvas.Translate(_fullPhysLeft - dstLeft, _fullPhysTop - dstTop);
        }
        canvas.Scale((float)_dpiX, (float)_dpiY);
        _renderer.Render(canvas, (float)_fullDipW, (float)_fullDipH);
        canvas.Restore();

        if (!surface.Present(Handle, dstLeft, dstTop))
        {
            // 待机唤醒/驱动切换导致 UpdateLayeredWindow 偶发失败时自动重建表面并重拉 TopMost 重试一次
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

    private FileDropAction ResolveEffectiveDropAction()
    {
        var ctrl = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;
        var shift = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;
        if (ctrl && !shift) return FileDropAction.Copy;
        if (shift && !ctrl) return FileDropAction.Move;
        return DefaultDropAction;
    }

    private void UpdatePointerFromGlobalCursor(bool draggingFile)
    {
        if (NativeMethods.GetCursorPos(out var pt) && _fullDipW > 1 && _fullDipH > 1)
        {
            var localX = (pt.X - _fullPhysLeft) / _dpiX;
            var localY = (pt.Y - _fullPhysTop) / _dpiY;
            _renderer.UpdatePointer((float)localX, (float)localY, true, draggingFile, true);
        }
    }

    private void OnDragEnterOrOver(object? sender, WinForms.DragEventArgs e)
    {
        if (e.Data != null && e.Data.GetDataPresent(WinForms.DataFormats.FileDrop))
        {
            _isDraggingFile = true;
            SetHighFreqMode(true);
            var action = ResolveEffectiveDropAction();
            _renderer.SetDragDropVerb(action == FileDropAction.Copy ? "复制" : "移动");
            UpdatePointerFromGlobalCursor(draggingFile: true);
            if (_renderer.IsHoveringMissingNode)
            {
                e.Effect = WinForms.DragDropEffects.None;
            }
            else
            {
                e.Effect = action == FileDropAction.Copy
                    ? WinForms.DragDropEffects.Copy
                    : WinForms.DragDropEffects.Move;
            }
        }
        else
        {
            e.Effect = WinForms.DragDropEffects.None;
        }
    }

    private void OnFilesDrop(object? sender, WinForms.DragEventArgs e)
    {
        _isDraggingFile = false;
        if (e.Data != null &&
            e.Data.GetDataPresent(WinForms.DataFormats.FileDrop) &&
            e.Data.GetData(WinForms.DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            UpdatePointerFromGlobalCursor(draggingFile: true);
            var action = ResolveEffectiveDropAction();
            var dest = _renderer.HandleFileDrop(files);
            if (!string.IsNullOrEmpty(dest))
            {
                SetHighFreqMode(true);
                FilesDroppedOnPath?.Invoke(files, dest, action);
            }
        }
    }

    public void DispatchCopyHovered()
    {
        _dispatcher.BeginInvoke(TriggerCopyCurrentTarget);
    }

    public void DispatchSelectAll()
    {
        _dispatcher.BeginInvoke(() =>
        {
            _renderer.ToggleSelectAllForClear();
            SetHighFreqMode(true);
        });
    }

    public void DispatchDeleteHovered()
    {
        _dispatcher.BeginInvoke(() =>
        {
            SetHighFreqMode(true);
            if (_renderer.IsSelectAllActive)
            {
                _renderer.CancelSelectAll();
                BuiltInActionRequested?.Invoke(WaveBuiltInAction.ClearHistory);
                return;
            }

            var res = _renderer.ResolveDeleteTarget();
            if (res.Kind != DeleteTargetKind.None)
            {
                PathDeleteRequested?.Invoke(res);
            }
        });
    }

    private void TriggerCopyCurrentTarget()
    {
        var path = _renderer.ResolveCopyTarget();
        if (!string.IsNullOrWhiteSpace(path))
        {
            _renderer.TriggerRipple(0.5f, 0.75f);
            SetHighFreqMode(true);
            PathCopyRequested?.Invoke(path);
        }
    }

    public void DispatchSearchChar(char ch)
    {
        _dispatcher.BeginInvoke(() =>
        {
            _renderer.AppendSearchChar(ch);
            SetHighFreqMode(true);
            SearchQueryChanged?.Invoke(_renderer.SearchQuery);
        });
    }

    public void DispatchSearchBackspace()
    {
        _dispatcher.BeginInvoke(() =>
        {
            _renderer.BackspaceSearch();
            SetHighFreqMode(true);
            SearchQueryChanged?.Invoke(_renderer.SearchQuery);
        });
    }

    public void DispatchSearchClear()
    {
        _dispatcher.BeginInvoke(() =>
        {
            _renderer.ClearSearch();
            SetHighFreqMode(true);
            SearchQueryChanged?.Invoke(string.Empty);
        });
    }

    public void DispatchSearchConfirm()
    {
        _dispatcher.BeginInvoke(() =>
        {
            SetHighFreqMode(true);
            var confirmed = _renderer.ConfirmSelectionWithCommand();
            SearchQueryChanged?.Invoke(string.Empty);
            if (confirmed == null) return;

            if (confirmed.BuiltInAction != WaveBuiltInAction.None)
            {
                BuiltInActionRequested?.Invoke(confirmed.BuiltInAction);
            }
            else if (confirmed.ShellCommand != null && !string.IsNullOrEmpty(confirmed.Path))
            {
                ShellCommandRequested?.Invoke(confirmed.Path, confirmed.ShellCommand);
            }
            else if (!string.IsNullOrEmpty(confirmed.Path))
            {
                PathJumpRequested?.Invoke(confirmed.Path);
            }
        });
    }
}

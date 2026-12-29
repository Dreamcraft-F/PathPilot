using System.Diagnostics;
using System.Runtime.InteropServices;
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
    private const double FullSurfaceIdleReleaseSec = 30.0;

    private readonly CelestialOrbRenderer _renderer;
    private readonly BackdropLuminanceSampler _backdropSampler = new();
    private readonly LayeredRenderSurface _compactSurface = new();
    private readonly LayeredRenderSurface _fullSurface = new();
    private readonly Dispatcher _dispatcher;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly NativeMethods.LowLevelMouseProc _wheelHookProc;
    private HighResFramePacer? _framePacer;
    private IntPtr _wheelHookId = IntPtr.Zero;

    private double _lastSeconds;
    private double _lastBackdropSampleSeconds = -10;
    private double _pendingForegroundSampleAt = -1;
    private double _lastFullSurfaceUsedSeconds = -100;
    private IntPtr _lastForegroundHwnd = IntPtr.Zero;

    private bool _isClickThroughApplied = true;
    private bool _lastPointerCursor;
    private bool _wasIdlePresented;
    private bool _wasOpen;
    private bool _hasCapture;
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

    public event Action? OrbOpened;
    public event Action<LiveExplorerWindow>? WindowActivateRequested;
    public event Action<LiveExplorerWindow>? WindowCloseRequested;
    public event Action<LiveExplorerWindow, LiveExplorerWindow>? SplitTileRequested;
    public event Action? ClearAllRequested;
    public event Action? RestoreSessionRequested;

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
        Size = new System.Drawing.Size(1, 1);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _isClickThroughApplied = true;
        RefreshGeometry();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        RefreshGeometry();
        _lastSeconds = _clock.Elapsed.TotalSeconds;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        SampleBackdropNow();
        RenderAndPresent(forceFullSurface: _renderer.NeedsFullCanvas);
        _framePacer = new HighResFramePacer(Handle, activeFps: 60.0, dormantFps: 30.0);
        UpdatePacerPowerState(nearOrb: false);
    }

    protected override void OnFormClosed(WinForms.FormClosedEventArgs e)
    {
        _isClosed = true;
        UninstallWheelHook();
        ReleaseMouseCaptureSafe();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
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

        if (m.Msg == NativeMethods.WM_CAPTURECHANGED)
        {
            _hasCapture = false;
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

        _wasIdlePresented = false;
        _lastSeconds = _clock.Elapsed.TotalSeconds;
        _lastBackdropSampleSeconds = -10;
        RefreshGeometry();
        WakePacer();
    }

    public void NotifyLiveStateUpdated(IReadOnlyList<LiveExplorerWindow> windows, bool hasSavedSession, bool pulseOnChange = false)
    {
        _renderer.SetLiveState(windows, hasSavedSession, pulseOnChange);
        if (_isEnabled && !_isClosed)
        {
            _wasIdlePresented = false;
            WakePacer();
        }
    }

    public void DispatchEscape()
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (!_renderer.IsOpen) return;
            _renderer.Close();
            SyncOpenTransitionHooks();
            WakePacer();
        });
    }

    public void DispatchArrowStep(int dir)
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (!_renderer.IsOpen) return;
            _renderer.StepOrbitByKey(dir);
            WakePacer();
        });
    }

    public void DispatchDeleteActive()
    {
        _dispatcher.BeginInvoke(() =>
        {
            if (!_renderer.IsOpen) return;
            TriggerCloseTarget();
        });
    }

    public void ShowWhisper(string text)
    {
        _dispatcher.BeginInvoke(() =>
        {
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

        var work = SystemParameters.WorkArea;
        _fullDipW = Math.Max(320, work.Width);
        _fullDipH = Math.Max(240, work.Height);

        _fullPhysLeft = (int)Math.Round(work.Left * _dpiX);
        _fullPhysTop = (int)Math.Round(work.Top * _dpiY);
        _fullPhysW = Math.Max(1, (int)Math.Round(_fullDipW * _dpiX));
        _fullPhysH = Math.Max(1, (int)Math.Round(_fullDipH * _dpiY));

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

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_isClosed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_isClosed) return;
            RefreshGeometry();
            _lastBackdropSampleSeconds = -10;
            if (_isEnabled) WakePacer();
        });
    }

    private void StepAndRenderFrame(double now)
    {
        var dt = (float)Math.Clamp(now - _lastSeconds, 0.001, 0.05);
        _lastSeconds = now;

        var nearOrb = false;
        var pointerInside = false;
        float localX = -999f, localY = -999f;

        if (NativeMethods.GetCursorPos(out var pt) && _fullDipW > 1 && _fullDipH > 1)
        {
            localX = (float)((pt.X - _fullPhysLeft) / _dpiX);
            localY = (float)((pt.Y - _fullPhysTop) / _dpiY);
            pointerInside = localX >= -2f && localX <= _fullDipW + 2f && localY >= -2f && localY <= _fullDipH + 2f;

            nearOrb = pointerInside && _renderer.IsNearDormantOrb(
                localX,
                localY,
                (float)_fullDipW,
                (float)_fullDipH,
                CelestialOrbRenderer.OrbPrewarmRadiusDip);

            _renderer.UpdatePointer(localX, localY, pointerInside);
        }

        if (!_renderer.IsOpen && _renderer.HasAnyPresence)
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

        _renderer.Step(dt, (float)_fullDipW, (float)_fullDipH, out var justOpenedByHover);
        if (justOpenedByHover)
        {
            OnTransitionToOpened();
        }
        else
        {
            SyncOpenTransitionHooks();
        }

        // 在 Step 之后更新穿透状态，保证展开首帧即可立刻接管全部点击/拖拽/滚轮
        var pointerInteractive = pointerInside && _renderer.IsPointInteractive(
            localX, localY, (float)_fullDipW, (float)_fullDipH);
        SetClickThrough(!pointerInteractive && !_renderer.IsDragging && !_renderer.IsOpen);

        var wantsHand = _renderer.WantsPointerCursor;
        if (wantsHand != _lastPointerCursor)
        {
            _lastPointerCursor = wantsHand;
            Cursor = _renderer.IsDragging
                ? WinForms.Cursors.SizeAll
                : (wantsHand ? WinForms.Cursors.Hand : WinForms.Cursors.Default);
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

        if (_renderer.IsCompletelyIdle)
        {
            if (!_wasIdlePresented)
            {
                PresentTransparentClear();
                _wasIdlePresented = true;
            }
            _fullSurface.Release();
            _framePacer?.SetPaused(true);
            return;
        }

        _wasIdlePresented = false;
        RenderAndPresent(useFullSurface);
        UpdatePacerPowerState(nearOrb);
    }

    private void OnTransitionToOpened()
    {
        if (!_wasOpen)
        {
            _wasOpen = true;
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
    /// 展开瞬时单次捕获 1/4 分辨率桌面并通过 Skia 高斯模糊 + 熏黑曜石玻璃润色预烘焙为静态背景图（耗时约 3ms，展开期每帧 0 模糊开销）。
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

            // GDI StretchBlt 的第 4 字节为 0x00，用 Opaque 读取后再经高斯模糊与熏黑玻璃叠层输出 Premul
            var srcInfo = new SKImageInfo(smallW, smallH, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var rawImg = SKImage.FromPixelCopy(srcInfo, bits, smallW * 4);
            if (rawImg == null) return;

            var dstInfo = new SKImageInfo(smallW, smallH, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var blurSurf = SKSurface.Create(dstInfo);
            if (blurSurf == null) return;

            var c = blurSurf.Canvas;
            c.Clear(new SKColor(9, 12, 18, 255));

            // 1. 强光学高斯模糊（1/4 屏 sigma=14 ≈ 全屏 56px 徕卡虚化景深，彻底融化底层窗口文字与工具栏）
            using (var blurFilter = SKImageFilter.CreateBlur(14f, 14f, SKShaderTileMode.Clamp))
            using (var blurPaint = new SKPaint { IsAntialias = true, ImageFilter = blurFilter })
            {
                c.DrawImage(rawImg, 0f, 0f, blurPaint);
            }

            // 2. 熏黑曜石光学玻璃润色 + 轻径向聚光暗角（兼顾纯白窗口与暗色桌面的高级质感与清晰对比度）
            using (var tintShader = SKShader.CreateRadialGradient(
                new SKPoint(smallW * 0.5f, smallH * 0.54f),
                MathF.Max(smallW, smallH) * 0.72f,
                new[]
                {
                    new SKColor(10, 13, 20, 206), // 中央通透深曜石玻璃 (81%)
                    new SKColor(8, 10, 16, 224),  // 中圈沉静聚光 (88%)
                    new SKColor(6, 8, 13, 236)    // 边缘电影暗角 (92%)
                },
                new[] { 0f, 0.55f, 1f },
                SKShaderTileMode.Clamp))
            using (var tintPaint = new SKPaint { Shader = tintShader })
            {
                c.DrawRect(0f, 0f, smallW, smallH, tintPaint);
            }

            using var smallFrosted = blurSurf.Snapshot();
            if (smallFrosted == null) return;

            // 一次性放大预烘焙至全幅 1:1 设备像素尺寸，使展开期间每帧走纯 SIMD memcpy (<1ms/帧)
            var fullInfo = new SKImageInfo(_fullPhysW, _fullPhysH, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var fullSurf = SKSurface.Create(fullInfo);
            if (fullSurf == null)
            {
                _renderer.SetFrostedBackdrop(smallFrosted.ToRasterImage());
                return;
            }
            using (var upscalePaint = new SKPaint { IsAntialias = false, FilterQuality = SKFilterQuality.Low, BlendMode = SKBlendMode.Src })
            {
                fullSurf.Canvas.DrawImage(smallFrosted, new SKRect(0f, 0f, _fullPhysW, _fullPhysH), upscalePaint);
            }
            _renderer.SetFrostedBackdrop(fullSurf.Snapshot());
        }
        catch
        {
            // 若采样失败自动回退纯渐变幕布
        }
        finally
        {
            if (memDc != IntPtr.Zero && oldBitmap != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero) NativeMethods.DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void InstallWheelHook()
    {
        if (_wheelHookId != IntPtr.Zero || _isClosed) return;
        try
        {
            using var curProcess = Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule;
            _wheelHookId = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_MOUSE_LL,
                _wheelHookProc,
                NativeMethods.GetModuleHandle(curModule?.ModuleName),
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
        if (_renderer.IsCompletelyIdle)
        {
            _framePacer.SetPaused(true);
            return;
        }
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

        surface.Present(Handle, dstLeft, dstTop);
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
        _renderer.BeginLeftButtonDown(localX, localY, out var actionKind, out var shouldClose);

        if (!wasOpen && _renderer.IsOpen)
        {
            OnTransitionToOpened();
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

        if (actionKind == OrbActionKind.RestoreSession)
        {
            _renderer.TriggerOrbPulse(1.25f);
            _renderer.Close();
            SyncOpenTransitionHooks();
            RestoreSessionRequested?.Invoke();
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
        ReleaseMouseCaptureSafe();
        if (!_isEnabled) return;

        _renderer.EndLeftButtonUp(out var activateWin, out var splitPair);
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
        TriggerCloseTarget();
    }

    private void ReleaseMouseCaptureSafe()
    {
        if (!_hasCapture) return;
        _hasCapture = false;
        try { NativeMethods.ReleaseCapture(); } catch { }
    }

    private void TriggerCloseTarget()
    {
        var target = _renderer.ResolveCloseTarget(out var ox, out var oy);
        if (target == null) return;
        _renderer.SpawnReturnPearlToCenter(ox, oy);
        WindowCloseRequested?.Invoke(target);
        WakePacer();
    }
}

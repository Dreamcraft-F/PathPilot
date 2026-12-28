using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using PathPilot.Core.LiveExplorer;
using PathPilot.Platform;
using WinForms = System.Windows.Forms;

namespace PathPilot.Overlay.CelestialOrb;

/// <summary>
/// 模块 B「在场星环」原生 Win32 WS_EX_LAYERED 原子直出悬浮窗口：
/// - 休眠态收缩为右下角极小 72×72 DIP 画布（约 45 KB），0 窗口且无现场快照时彻底停摆节拍器（0.00% CPU）；
/// - 轻触星核瞬间原子切换至全工作区 80fps 展开 3D 土星环，全幅 DIB 闲置 30 秒自动释放；
/// - 无全局热键、绝不抢夺焦点（WS_EX_NOACTIVATE），展开态支持中键秒关、滚轮滑切与拖拽左右 50/50 并排。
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
    private HighResFramePacer? _framePacer;

    private double _lastSeconds;
    private double _lastBackdropSampleSeconds = -10;
    private double _pendingForegroundSampleAt = -1;
    private double _lastFullSurfaceUsedSeconds = -100;
    private IntPtr _lastForegroundHwnd = IntPtr.Zero;

    private bool _isClickThroughApplied = true;
    private bool _lastPointerCursor;
    private bool _wasIdlePresented;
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

        Text = "PathPilot.Orb";
        FormBorderStyle = WinForms.FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = WinForms.FormStartPosition.Manual;
        Size = new System.Drawing.Size(1, 1);

        MouseDown += OnOrbMouseDown;
        MouseUp += OnOrbMouseUp;
        MouseWheel += OnOrbMouseWheel;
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
        _framePacer = new HighResFramePacer(Handle);
        UpdatePacerPowerState(nearOrb: false);
    }

    protected override void OnFormClosed(WinForms.FormClosedEventArgs e)
    {
        _isClosed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _framePacer?.Dispose();
        _framePacer = null;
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
            _framePacer?.AcknowledgeFrame();
            if (!_isClosed && _isEnabled)
            {
                StepAndRenderFrame(_clock.Elapsed.TotalSeconds);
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

        base.WndProc(ref m);
    }

    public void SetModuleEnabled(bool enabled)
    {
        if (_isClosed || _isEnabled == enabled) return;
        _isEnabled = enabled;

        if (!enabled)
        {
            _renderer.Close();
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
        var pointerInteractive = false;

        if (NativeMethods.GetCursorPos(out var pt) && _fullDipW > 1 && _fullDipH > 1)
        {
            var localX = (pt.X - _fullPhysLeft) / _dpiX;
            var localY = (pt.Y - _fullPhysTop) / _dpiY;
            var inside = localX >= -2 && localX <= _fullDipW + 2 && localY >= -2 && localY <= _fullDipH + 2;

            nearOrb = inside && _renderer.IsNearDormantOrb(
                (float)localX,
                (float)localY,
                (float)_fullDipW,
                (float)_fullDipH,
                CelestialOrbRenderer.OrbPrewarmRadiusDip);

            _renderer.UpdatePointer((float)localX, (float)localY, inside);
            pointerInteractive = inside && _renderer.IsPointInteractive(
                (float)localX, (float)localY, (float)_fullDipW, (float)_fullDipH);
        }

        SetClickThrough(!pointerInteractive && !_renderer.IsDragging);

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
            OrbOpened?.Invoke();
        }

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
        else if (_fullSurface.IsAllocated && now - _lastFullSurfaceUsedSeconds >= FullSurfaceIdleReleaseSec)
        {
            _fullSurface.Release();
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
        // 采样星核左侧略偏移像素，避开自身叠加干扰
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
        canvas.Clear(SkiaSharp.SKColors.Transparent);
        _compactSurface.Present(Handle, _compactPhysLeft, _compactPhysTop);
    }

    private void OnOrbMouseDown(object? sender, WinForms.MouseEventArgs e)
    {
        if (!_isEnabled) return;
        WakePacer();

        if (e.Button == WinForms.MouseButtons.Middle)
        {
            TriggerCloseTarget();
            return;
        }

        if (e.Button == WinForms.MouseButtons.Left)
        {
            var wasOpen = _renderer.IsOpen;
            if (NativeMethods.GetCursorPos(out var pt))
            {
                var localX = (float)((pt.X - _fullPhysLeft) / _dpiX);
                var localY = (float)((pt.Y - _fullPhysTop) / _dpiY);
                _renderer.UpdatePointer(localX, localY, true);
                _renderer.BeginLeftButtonDown(localX, localY, out var actionKind, out _);

                if (!wasOpen && _renderer.IsOpen)
                {
                    OrbOpened?.Invoke();
                    return;
                }

                if (actionKind == OrbActionKind.ClearAll)
                {
                    _renderer.SpawnClearAllPearls();
                    _renderer.Close();
                    ClearAllRequested?.Invoke();
                }
                else if (actionKind == OrbActionKind.RestoreSession)
                {
                    _renderer.TriggerOrbPulse(1.25f);
                    _renderer.Close();
                    RestoreSessionRequested?.Invoke();
                }
            }
        }
    }

    private void OnOrbMouseUp(object? sender, WinForms.MouseEventArgs e)
    {
        if (!_isEnabled || e.Button != WinForms.MouseButtons.Left) return;
        _renderer.EndLeftButtonUp(out var activateWin, out var splitPair);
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

    private void OnOrbMouseWheel(object? sender, WinForms.MouseEventArgs e)
    {
        if (!_isEnabled) return;
        _renderer.HandleWheel(e.Delta);
        WakePacer();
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

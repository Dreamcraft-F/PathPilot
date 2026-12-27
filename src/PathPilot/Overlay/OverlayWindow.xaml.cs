using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using PathPilot.Core.Commands;
using PathPilot.Core.Deletion;
using PathPilot.Core.Models;
using PathPilot.Platform;
using PathPilot.Storage;
using SkiaSharp.Views.Desktop;

namespace PathPilot.Overlay;

public partial class OverlayWindow : Window
{
    private const double RightDockBandWidth = 720;
    private const double BottomDockBandHeight = 340;
    private const double DormantSlimBand = 48;

    private readonly IOverlayRenderer _renderer;
    private readonly BackdropLuminanceSampler _backdropSampler = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastSeconds;
    private double _lastIdlePaintSeconds;
    private double _lastBackdropSampleSeconds = -10;
    private double _dormantIdleSeconds;
    private bool _isSlimDormant;
    private bool _isDraggingFile;
    private bool _wasExpanded;
    private IntPtr _hwnd = IntPtr.Zero;
    private bool _isClickThroughApplied;
    private HwndSource? _hwndSource;

    public bool AutoAdaptiveTheme { get; set; } = true;
    public FileDropAction DefaultDropAction { get; set; } = FileDropAction.Move;

    public event Action<string>? PathJumpRequested;
    public event Action<string, WaveShellCommand>? ShellCommandRequested;
    public event Action<WaveBuiltInAction>? BuiltInActionRequested;
    public event Action<WaveNode>? FavoriteToggleRequested;
    public event Action<string>? PathCopyRequested;
    public event Action<DeleteResolution>? PathDeleteRequested;
    public event Action<string[], string, FileDropAction>? FilesDroppedOnPath;
    public event Action<string>? SearchQueryChanged;
    public event Action? WaveExpanded;

    public OverlayWindow(IOverlayRenderer renderer)
    {
        InitializeComponent();
        _renderer = renderer;
        ApplyDockGeometry();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += OnClosed;

        MouseLeftButtonDown += OnMouseLeftDown;
        MouseRightButtonUp += OnMouseRightUp;
        MouseDown += OnMouseMiddleDown;
        MouseWheel += OnMouseWheel;
        DragEnter += OnDragEnterOrOver;
        DragOver += OnDragEnterOrOver;
        DragLeave += (_, _) => _isDraggingFile = false;
        Drop += OnFilesDrop;
    }

    public void ApplyDockGeometry() => ApplyDockGeometry(slim: false);

    private void ApplyDockGeometry(bool slim)
    {
        _isSlimDormant = slim;
        var work = SystemParameters.WorkArea;
        double targetLeft, targetTop, targetWidth, targetHeight;
        if (_renderer.Dock == DockEdge.Right)
        {
            targetWidth = slim ? DormantSlimBand : Math.Min(RightDockBandWidth, work.Width * 0.55);
            targetHeight = work.Height;
            targetLeft = work.Right - targetWidth;
            targetTop = work.Top;
        }
        else if (_renderer.Dock == DockEdge.Left)
        {
            targetWidth = slim ? DormantSlimBand : Math.Min(RightDockBandWidth, work.Width * 0.55);
            targetHeight = work.Height;
            targetLeft = work.Left;
            targetTop = work.Top;
        }
        else
        {
            targetWidth = work.Width;
            targetHeight = slim ? DormantSlimBand : Math.Min(BottomDockBandHeight, work.Height * 0.45);
            targetLeft = work.Left;
            targetTop = work.Bottom - targetHeight;
        }

        // 若窗口句柄已就绪，使用 Win32 SetWindowPos 单次原子更新位置与尺寸，彻底消除缩放瞬间的视觉闪跳与跨屏溢出
        if (_hwnd != IntPtr.Zero)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var pxX = (int)Math.Round(targetLeft * dpi.DpiScaleX);
            var pxY = (int)Math.Round(targetTop * dpi.DpiScaleY);
            var pxW = Math.Max(1, (int)Math.Round(targetWidth * dpi.DpiScaleX));
            var pxH = Math.Max(1, (int)Math.Round(targetHeight * dpi.DpiScaleY));
            NativeMethods.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                pxX, pxY, pxW, pxH,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        Left = targetLeft;
        Top = targetTop;
        Width = targetWidth;
        Height = targetHeight;
        if (!slim) _lastBackdropSampleSeconds = -10;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        var exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        // 初始即附带 WS_EX_TRANSPARENT（内核级 100% 鼠标穿透，绝不拦截底层浏览器滚动条）
        NativeMethods.SetWindowLong(
            _hwnd,
            NativeMethods.GWL_EXSTYLE,
            exStyle | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT);
        _isClickThroughApplied = true;

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    private void SetClickThrough(bool clickThrough)
    {
        if (_hwnd == IntPtr.Zero || _isClickThroughApplied == clickThrough) return;
        var exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        if (clickThrough)
            exStyle |= NativeMethods.WS_EX_TRANSPARENT;
        else
            exStyle &= ~NativeMethods.WS_EX_TRANSPARENT;
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle);
        _isClickThroughApplied = clickThrough;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyDockGeometry();
        _lastSeconds = _clock.Elapsed.TotalSeconds;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        CompositionTarget.Rendering += OnRenderTick;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() => ApplyDockGeometry());
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        CompositionTarget.Rendering -= OnRenderTick;
        _hwndSource?.RemoveHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 绝不因点击而激活并抢夺底层窗口（IDE / 对话框）焦点
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return (IntPtr)NativeMethods.MA_NOACTIVATE;
        }

        // 选择性鼠标穿透：仅边缘热区与展开后的光波/支脉区域接管鼠标，其余全部返回 HTTRANSPARENT
        if (msg == NativeMethods.WM_NCHITTEST)
        {
            var physX = (short)(lParam.ToInt64() & 0xFFFF);
            var physY = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
            try
            {
                var localDip = PointFromScreen(new System.Windows.Point(physX, physY));
                var interactive = _renderer.IsPointInteractive(
                    (float)localDip.X,
                    (float)localDip.Y,
                    (float)ActualWidth,
                    (float)ActualHeight);

                handled = true;
                return (IntPtr)(interactive ? NativeMethods.HTCLIENT : NativeMethods.HTTRANSPARENT);
            }
            catch
            {
                handled = true;
                return (IntPtr)NativeMethods.HTTRANSPARENT;
            }
        }

        return IntPtr.Zero;
    }

    private void OnRenderTick(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed.TotalSeconds;
        var dt = (float)Math.Clamp(now - _lastSeconds, 0.001, 0.05);
        _lastSeconds = now;

        // 通过全局光标位置 + 鼠标按键态 + 系统拖放态 (SysDragImage) 实时感知：
        // - 平时拖动浏览器滚动条：无 SysDragImage，保持 100% WS_EX_TRANSPARENT 穿透零干扰；
        // - 从桌面/资源管理器拖文件到屏幕边缘：检测到 SysDragImage，立刻解除穿透并唤醒光波接收原生 Drag&Drop！
        var leftButtonDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0;
        var sysDragActive = leftButtonDown && NativeMethods.IsSystemDragInProgress();
        var effectiveDragging = _isDraggingFile || sysDragActive;
        if (effectiveDragging)
        {
            var effectiveAction = ResolveEffectiveDropAction();
            _renderer.SetDragDropVerb(effectiveAction == FileDropAction.Copy ? "复制" : "移动");
        }
        var pointerInteractive = false;
        var hasCursor = NativeMethods.GetCursorPos(out var pt);

        // 休眠态动态瘦身（48px 极细光波带，Skia 离屏显存与内存骤降 93%+）：
        // 严格对齐渲染器的安全唤醒带（避开右上角关闭按钮 86px、底部 54px、浏览器滚动条拖动中），绝不误触发 48↔720 抖动
        var nearWakeEdge = false;
        if (hasCursor && (!leftButtonDown || effectiveDragging) && ActualWidth > 1 && ActualHeight > 1)
        {
            try
            {
                var probe = PointFromScreen(new System.Windows.Point(pt.X, pt.Y));
                var edgeBand = effectiveDragging ? 26.0 : 8.0;
                nearWakeEdge = _renderer.Dock switch
                {
                    DockEdge.Right => probe.X >= ActualWidth - edgeBand && probe.X <= ActualWidth + 3 &&
                                      probe.Y >= 86.0 && probe.Y <= ActualHeight - 54.0,
                    DockEdge.Left => probe.X <= edgeBand && probe.X >= -3 &&
                                     probe.Y >= 86.0 && probe.Y <= ActualHeight - 54.0,
                    _ => probe.Y >= ActualHeight - edgeBand && probe.Y <= ActualHeight + 3 &&
                         probe.X >= ActualWidth * 0.10 && probe.X <= ActualWidth * 0.90
                };
            }
            catch { }
        }

        // 仅在真正需要全幅画布时扩容（切窗口深/浅色过渡不膨大 48px 休眠带）
        var needsFullCanvas =
            effectiveDragging ||
            nearWakeEdge ||
            _renderer.IsExpanded ||
            _renderer.IsCursorInWaveArea ||
            _renderer.NeedsFullCanvas;

        if (needsFullCanvas)
        {
            _dormantIdleSeconds = 0;
            if (_isSlimDormant)
            {
                ApplyDockGeometry(slim: false);
                UpdateLayout();
            }
        }
        else
        {
            _dormantIdleSeconds += dt;
            if (!_isSlimDormant && _dormantIdleSeconds >= 0.45)
            {
                ApplyDockGeometry(slim: true);
                UpdateLayout();
            }
        }

        if (hasCursor && ActualWidth > 1 && ActualHeight > 1)
        {
            try
            {
                var local = PointFromScreen(new System.Windows.Point(pt.X, pt.Y));
                var inside = local.X >= -2 && local.X <= ActualWidth + 2 && local.Y >= -2 && local.Y <= ActualHeight + 2;
                _renderer.UpdatePointer((float)local.X, (float)local.Y, inside, effectiveDragging, leftButtonDown);
                pointerInteractive = inside && _renderer.IsPointInteractive(
                    (float)local.X, (float)local.Y, (float)ActualWidth, (float)ActualHeight);
            }
            catch
            {
                _renderer.UpdatePointer(-999f, -999f, false, false, false);
            }
        }

        // 拖动真实文件进入边缘感应区或展开区时，立刻关闭穿透让 WPF 接管 DragOver/Drop
        SetClickThrough(!pointerInteractive && !_isDraggingFile);

        // 每 350ms 采样 7 段真实背景色，生成液态同色系折射渐变 + 文字明暗自适应
        if (AutoAdaptiveTheme && !_renderer.IsExpanded && now - _lastBackdropSampleSeconds >= 0.35 && ActualWidth > 1 && ActualHeight > 1)
        {
            _lastBackdropSampleSeconds = now;
            var dpi = VisualTreeHelper.GetDpi(this);
            var physLeft = (int)(Left * dpi.DpiScaleX);
            var physTop = (int)(Top * dpi.DpiScaleY);
            var physW = (int)(ActualWidth * dpi.DpiScaleX);
            var physH = (int)(ActualHeight * dpi.DpiScaleY);
            var sample = _backdropSampler.SampleEdgeSegments(_renderer.Dock, physLeft, physTop, physW, physH);

            _renderer.SetAdaptiveBackdrop(sample.SegmentLine0, sample.SegmentLine1, sample.SegmentGlow);

            // 文字明暗带迟滞阈值防闪烁
            if (sample.AverageLuminance < 0.52f && !_renderer.IsDarkTheme)
                _renderer.IsDarkTheme = true;
            else if (sample.AverageLuminance > 0.62f && _renderer.IsDarkTheme)
                _renderer.IsDarkTheme = false;
        }

        _renderer.Step(dt, (float)ActualWidth, (float)ActualHeight);

        if (_renderer.IsExpanded && !_wasExpanded)
        {
            _wasExpanded = true;
            WaveExpanded?.Invoke();
        }
        else if (!_renderer.IsExpanded && _wasExpanded)
        {
            _wasExpanded = false;
        }

        Cursor = _renderer.WantsPointerCursor ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;

        // 展开/交互/涟漪/变色过渡期满帧 60fps；完全休眠呼吸时降至 ~25fps 降低 CPU 与内存压力
        if (_renderer.IsExpanded || _renderer.IsCursorInWaveArea || _renderer.HasActiveAnimation || now - _lastIdlePaintSeconds >= 0.04)
        {
            _lastIdlePaintSeconds = now;
            SkiaCanvas.InvalidateVisual();
        }
    }

    private void OnPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        var dpi = VisualTreeHelper.GetDpi(this);
        canvas.Save();
        canvas.Scale((float)dpi.DpiScaleX, (float)dpi.DpiScaleY);
        _renderer.Render(canvas, (float)ActualWidth, (float)ActualHeight);
        canvas.Restore();
    }

    private void OnMouseLeftDown(object sender, MouseButtonEventArgs e)
    {
        var target = _renderer.HandleLeftClick();
        if (!string.IsNullOrEmpty(target))
        {
            PathJumpRequested?.Invoke(target);
        }
    }

    private void OnMouseRightUp(object sender, MouseButtonEventArgs e)
    {
        var node = _renderer.HandleRightClick();
        if (node != null)
        {
            FavoriteToggleRequested?.Invoke(node);
        }
    }

    private void OnMouseMiddleDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        TriggerCopyCurrentTarget();
        e.Handled = true;
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _renderer.HandleWheel(e.Delta);
        e.Handled = true;
    }

    private FileDropAction ResolveEffectiveDropAction()
    {
        var ctrl = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;
        var shift = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;
        if (ctrl && !shift) return FileDropAction.Copy;
        if (shift && !ctrl) return FileDropAction.Move;
        return DefaultDropAction;
    }

    private void OnDragEnterOrOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            _isDraggingFile = true;
            var action = ResolveEffectiveDropAction();
            _renderer.SetDragDropVerb(action == FileDropAction.Copy ? "复制" : "移动");
            var pos = e.GetPosition(this);
            _renderer.UpdatePointer((float)pos.X, (float)pos.Y, true, true, true);
            if (_renderer.IsHoveringMissingNode)
            {
                e.Effects = System.Windows.DragDropEffects.None;
            }
            else
            {
                e.Effects = action == FileDropAction.Copy
                    ? System.Windows.DragDropEffects.Copy
                    : System.Windows.DragDropEffects.Move;
            }
        }
        else
        {
            e.Effects = System.Windows.DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnFilesDrop(object sender, System.Windows.DragEventArgs e)
    {
        _isDraggingFile = false;
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) &&
            e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            var action = ResolveEffectiveDropAction();
            var dest = _renderer.HandleFileDrop(files);
            if (!string.IsNullOrEmpty(dest))
            {
                FilesDroppedOnPath?.Invoke(files, dest, action);
            }
        }
        e.Handled = true;
    }

    public void DispatchCopyHovered()
    {
        Dispatcher.BeginInvoke(TriggerCopyCurrentTarget);
    }

    public void DispatchSelectAll()
    {
        Dispatcher.BeginInvoke(() => _renderer.ToggleSelectAllForClear());
    }

    public void DispatchDeleteHovered()
    {
        Dispatcher.BeginInvoke(() =>
        {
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
            PathCopyRequested?.Invoke(path);
        }
    }

    public void DispatchSearchChar(char ch)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _renderer.AppendSearchChar(ch);
            SearchQueryChanged?.Invoke(_renderer.SearchQuery);
        });
    }

    public void DispatchSearchBackspace()
    {
        Dispatcher.BeginInvoke(() =>
        {
            _renderer.BackspaceSearch();
            SearchQueryChanged?.Invoke(_renderer.SearchQuery);
        });
    }

    public void DispatchSearchClear()
    {
        Dispatcher.BeginInvoke(() =>
        {
            _renderer.ClearSearch();
            SearchQueryChanged?.Invoke(string.Empty);
        });
    }

    public void DispatchSearchConfirm()
    {
        Dispatcher.BeginInvoke(() =>
        {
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

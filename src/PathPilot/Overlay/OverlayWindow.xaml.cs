using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using PathPilot.Core.Models;
using PathPilot.Platform;
using SkiaSharp.Views.Desktop;

namespace PathPilot.Overlay;

public partial class OverlayWindow : Window
{
    private const double RightDockBandWidth = 500;
    private const double BottomDockBandHeight = 300;

    private readonly IOverlayRenderer _renderer;
    private readonly BackdropLuminanceSampler _backdropSampler = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastSeconds;
    private double _lastIdlePaintSeconds;
    private double _lastBackdropSampleSeconds = -10;
    private bool _isDraggingFile;
    private HwndSource? _hwndSource;

    public bool AutoAdaptiveTheme { get; set; } = true;

    public event Action<string>? PathJumpRequested;
    public event Action<WaveNode>? FavoriteToggleRequested;
    public event Action<string[], string>? FilesDroppedOnPath;
    public event Action<string>? SearchQueryChanged;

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
        MouseWheel += OnMouseWheel;
        DragEnter += OnDragEnterOrOver;
        DragOver += OnDragEnterOrOver;
        DragLeave += (_, _) => _isDraggingFile = false;
        Drop += OnFilesDrop;
    }

    public void ApplyDockGeometry()
    {
        var work = SystemParameters.WorkArea;
        if (_renderer.Dock == DockEdge.Right)
        {
            Width = Math.Min(RightDockBandWidth, work.Width * 0.45);
            Height = work.Height;
            Left = work.Right - Width;
            Top = work.Top;
        }
        else
        {
            Width = work.Width;
            Height = Math.Min(BottomDockBandHeight, work.Height * 0.4);
            Left = work.Left;
            Top = work.Bottom - Height;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        // TOOLWINDOW: 不出现在 Alt+Tab；NOACTIVATE: 点击不抢占当前前台软件焦点
        NativeMethods.SetWindowLong(
            hwnd,
            NativeMethods.GWL_EXSTYLE,
            exStyle | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyDockGeometry();
        _lastSeconds = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnRenderTick;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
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

        // 通过全局光标位置实时感知靠近边缘，即便其他应用拥有焦点也能丝滑唤醒
        if (NativeMethods.GetCursorPos(out var pt) && ActualWidth > 1 && ActualHeight > 1)
        {
            try
            {
                var local = PointFromScreen(new System.Windows.Point(pt.X, pt.Y));
                var inside = local.X >= 0 && local.X <= ActualWidth && local.Y >= 0 && local.Y <= ActualHeight;
                _renderer.UpdatePointer((float)local.X, (float)local.Y, inside, _isDraggingFile);
            }
            catch
            {
                _renderer.UpdatePointer(-999f, -999f, false, false);
            }
        }

        // 每 350ms 极轻量采样一次停靠边内侧真实背景亮度（避开光波本身），自动平滑切换暗底月白 / 亮底墨灰
        if (AutoAdaptiveTheme && !_renderer.IsExpanded && now - _lastBackdropSampleSeconds >= 0.35 && ActualWidth > 1 && ActualHeight > 1)
        {
            _lastBackdropSampleSeconds = now;
            var dpi = VisualTreeHelper.GetDpi(this);
            var physLeft = (int)(Left * dpi.DpiScaleX);
            var physTop = (int)(Top * dpi.DpiScaleY);
            var physW = (int)(ActualWidth * dpi.DpiScaleX);
            var physH = (int)(ActualHeight * dpi.DpiScaleY);
            var lum = _backdropSampler.SampleEdgeLuminance(_renderer.Dock == DockEdge.Right, physLeft, physTop, physW, physH);

            // 带迟滞阈值（<0.52 切暗底月白光波，>0.62 切亮底银灰光波），避免彩霞/渐变壁纸边缘反复闪烁
            if (lum < 0.52f && !_renderer.IsDarkTheme)
                _renderer.IsDarkTheme = true;
            else if (lum > 0.62f && _renderer.IsDarkTheme)
                _renderer.IsDarkTheme = false;
        }

        _renderer.Step(dt, (float)ActualWidth, (float)ActualHeight);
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

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _renderer.HandleWheel(e.Delta);
        e.Handled = true;
    }

    private void OnDragEnterOrOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            _isDraggingFile = true;
            var pos = e.GetPosition(this);
            _renderer.UpdatePointer((float)pos.X, (float)pos.Y, true, true);
            e.Effects = System.Windows.DragDropEffects.Move;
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
            var dest = _renderer.HandleFileDrop(files);
            if (!string.IsNullOrEmpty(dest))
            {
                FilesDroppedOnPath?.Invoke(files, dest);
            }
        }
        e.Handled = true;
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
            var path = _renderer.ConfirmSearchSelection();
            SearchQueryChanged?.Invoke(string.Empty);
            if (!string.IsNullOrEmpty(path))
            {
                PathJumpRequested?.Invoke(path);
            }
        });
    }
}

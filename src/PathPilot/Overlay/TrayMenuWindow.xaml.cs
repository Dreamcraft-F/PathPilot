using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PathPilot.Platform;
using PathPilot.Storage;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace PathPilot.Overlay;

/// <summary>
/// 极简现代 Win11 风格托盘悬浮卡片（仅保留 4 项高频控制：停靠边缘 / 拖放默认 / 开机自启 / 退出）。
/// 彻底告别 Win98 灰白 ContextMenuStrip，自动跟随 Windows 深/浅色并点击外部即收起。
/// </summary>
public partial class TrayMenuWindow : Window
{
    private bool _enableWave = true;
    private bool _enableOrb = true;
    private DockEdge _dock = DockEdge.Right;
    private FileDropAction _dropAction = FileDropAction.Move;
    private bool _autostartEnabled;
    private bool _isDark;

    public event Action<bool>? WaveModuleToggled;
    public event Action<bool>? OrbModuleToggled;
    public event Action<DockEdge>? DockSelected;
    public event Action<FileDropAction>? DropActionSelected;
    public event Action? AutostartToggled;
    public event Action? ExitRequested;

    public TrayMenuWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => HideSafe();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) HideSafe();
        };
    }

    public void ShowNearCursor(
        bool enableWave,
        bool enableOrb,
        DockEdge dock,
        FileDropAction dropAction,
        bool autostartEnabled)
    {
        _enableWave = enableWave;
        _enableOrb = enableOrb;
        _dock = dock;
        _dropAction = dropAction;
        _autostartEnabled = autostartEnabled;
        _isDark = NativeMethods.IsWindowsDarkMode();

        ApplyThemeAndState();

        // 先测量再精准定位在任务栏上方光标附近，绝不越出工作区边界
        Opacity = 0;
        Show();
        UpdateLayout();

        var work = SystemParameters.WorkArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        double targetLeft = work.Right - ActualWidth - 6;
        double targetTop = work.Bottom - ActualHeight - 6;

        if (NativeMethods.GetCursorPos(out var pt))
        {
            var curX = pt.X / dpi.DpiScaleX;
            var curY = pt.Y / dpi.DpiScaleY;
            targetLeft = curX - ActualWidth * 0.5;
            targetTop = curY - ActualHeight - 8;
        }

        Left = Math.Clamp(targetLeft, work.Left + 6, Math.Max(work.Left + 6, work.Right - ActualWidth - 6));
        Top = Math.Clamp(targetTop, work.Top + 6, Math.Max(work.Top + 6, work.Bottom - ActualHeight - 6));
        Opacity = 1;
        Activate();
    }

    public void RefreshAutostartState(bool enabled)
    {
        _autostartEnabled = enabled;
        ApplyThemeAndState();
    }

    private void ApplyThemeAndState()
    {
        var bg = _isDark ? BrushFrom(242, 26, 29, 36) : BrushFrom(248, 250, 251, 253);
        var border = _isDark ? BrushFrom(48, 255, 255, 255) : BrushFrom(28, 15, 23, 42);
        var textPrimary = _isDark ? BrushFrom(236, 241, 245, 249) : BrushFrom(236, 24, 32, 46);
        var textMuted = _isDark ? BrushFrom(168, 203, 213, 225) : BrushFrom(165, 71, 85, 105);
        var pillTrack = _isDark ? BrushFrom(36, 255, 255, 255) : BrushFrom(16, 15, 23, 42);
        var pillActiveBg = _isDark ? BrushFrom(230, 56, 65, 82) : BrushFrom(255, 255, 255, 255);
        var pillActiveFg = _isDark ? BrushFrom(255, 248, 250, 252) : BrushFrom(255, 15, 23, 42);
        var divider = _isDark ? BrushFrom(26, 255, 255, 255) : BrushFrom(20, 15, 23, 42);

        CardBorder.Background = bg;
        CardBorder.BorderBrush = border;
        LblModules.Foreground = textPrimary;
        LblDock.Foreground = textPrimary;
        LblDrop.Foreground = textPrimary;
        LblAutostart.Foreground = textPrimary;
        TxtExit.Foreground = textMuted;
        DividerLine.Fill = divider;

        ModulesPillTrack.Background = pillTrack;
        DockPillTrack.Background = pillTrack;
        DropPillTrack.Background = pillTrack;

        StylePill(BtnModWave, TxtModWave, _enableWave, pillActiveBg, pillActiveFg, textMuted);
        StylePill(BtnModOrb, TxtModOrb, _enableOrb, pillActiveBg, pillActiveFg, textMuted);

        StylePill(BtnDockLeft, TxtDockLeft, _dock == DockEdge.Left, pillActiveBg, pillActiveFg, textMuted);
        StylePill(BtnDockRight, TxtDockRight, _dock == DockEdge.Right, pillActiveBg, pillActiveFg, textMuted);
        StylePill(BtnDockBottom, TxtDockBottom, _dock == DockEdge.Bottom, pillActiveBg, pillActiveFg, textMuted);

        StylePill(BtnDropMove, TxtDropMove, _dropAction == FileDropAction.Move, pillActiveBg, pillActiveFg, textMuted);
        StylePill(BtnDropCopy, TxtDropCopy, _dropAction == FileDropAction.Copy, pillActiveBg, pillActiveFg, textMuted);

        // 优雅开关样式
        ToggleTrack.Background = _autostartEnabled
            ? (_isDark ? BrushFrom(235, 96, 165, 250) : BrushFrom(235, 37, 99, 235))
            : pillTrack;
        ToggleThumb.Fill = _autostartEnabled
            ? WpfBrushes.White
            : (_isDark ? BrushFrom(195, 203, 213, 225) : BrushFrom(215, 100, 116, 139));
        ToggleThumb.HorizontalAlignment = _autostartEnabled ? WpfHorizontalAlignment.Right : WpfHorizontalAlignment.Left;
    }

    private static void StylePill(
        System.Windows.Controls.Border pill,
        System.Windows.Controls.TextBlock text,
        bool active,
        WpfBrush activeBg,
        WpfBrush activeFg,
        WpfBrush mutedFg)
    {
        pill.Background = active ? activeBg : WpfBrushes.Transparent;
        text.Foreground = active ? activeFg : mutedFg;
        text.FontWeight = active ? FontWeights.Medium : FontWeights.Normal;
    }

    private static SolidColorBrush BrushFrom(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(WpfColor.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private void OnModWaveClick(object sender, MouseButtonEventArgs e)
    {
        _enableWave = !_enableWave;
        ApplyThemeAndState();
        WaveModuleToggled?.Invoke(_enableWave);
    }

    private void OnModOrbClick(object sender, MouseButtonEventArgs e)
    {
        _enableOrb = !_enableOrb;
        ApplyThemeAndState();
        OrbModuleToggled?.Invoke(_enableOrb);
    }

    private void OnDockLeftClick(object sender, MouseButtonEventArgs e)
    {
        _dock = DockEdge.Left;
        ApplyThemeAndState();
        DockSelected?.Invoke(_dock);
    }

    private void OnDockRightClick(object sender, MouseButtonEventArgs e)
    {
        _dock = DockEdge.Right;
        ApplyThemeAndState();
        DockSelected?.Invoke(_dock);
    }

    private void OnDockBottomClick(object sender, MouseButtonEventArgs e)
    {
        _dock = DockEdge.Bottom;
        ApplyThemeAndState();
        DockSelected?.Invoke(_dock);
    }

    private void OnDropMoveClick(object sender, MouseButtonEventArgs e)
    {
        _dropAction = FileDropAction.Move;
        ApplyThemeAndState();
        DropActionSelected?.Invoke(_dropAction);
    }

    private void OnDropCopyClick(object sender, MouseButtonEventArgs e)
    {
        _dropAction = FileDropAction.Copy;
        ApplyThemeAndState();
        DropActionSelected?.Invoke(_dropAction);
    }

    private void OnAutostartClick(object sender, MouseButtonEventArgs e)
    {
        HideSafe();
        AutostartToggled?.Invoke();
    }

    private void OnExitMouseEnter(object sender, WpfMouseEventArgs e)
    {
        BtnExit.Background = _isDark ? BrushFrom(42, 239, 68, 68) : BrushFrom(24, 220, 38, 38);
        TxtExit.Foreground = _isDark ? BrushFrom(255, 252, 165, 165) : BrushFrom(255, 185, 28, 28);
    }

    private void OnExitMouseLeave(object sender, WpfMouseEventArgs e)
    {
        BtnExit.Background = WpfBrushes.Transparent;
        TxtExit.Foreground = _isDark ? BrushFrom(168, 203, 213, 225) : BrushFrom(165, 71, 85, 105);
    }

    private void OnExitClick(object sender, MouseButtonEventArgs e)
    {
        HideSafe();
        ExitRequested?.Invoke();
    }

    private void HideSafe()
    {
        try
        {
            if (IsVisible) Hide();
        }
        catch { }
    }
}

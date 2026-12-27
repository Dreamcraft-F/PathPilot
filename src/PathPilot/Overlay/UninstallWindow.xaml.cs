using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PathPilot.Platform;
using PathPilot.Storage;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;

namespace PathPilot.Overlay;

/// <summary>
/// 现代 Win11 风格图形化卸载界面（零黑框 cmd 窗口）：
/// - 停止运行中的 PathPilot 实例；
/// - 彻底清除 HKCU\Run、StartupApproved 与任务计划程序 PathPilot_AutoStart；
/// - 可选删除同级 data\ 目录；
/// - 可选通过白名单安全静默移除 PathPilot 自身程序文件（若目录变空则一并移除空目录，绝不误删用户其他文件）。
/// </summary>
public partial class UninstallWindow : Window
{
    private static readonly string[] KnownAppFiles =
    {
        "PathPilot.exe",
        "Uninstall.exe",
        "libSkiaSharp.dll",
        "e_sqlite3.dll",
        "使用说明.txt",
        "uninstall.bat"
    };

    private readonly StartupManager _startupManager;
    private readonly bool _isDark;
    private bool _deleteData = true;
    private bool _deleteProgramFiles = true;
    private bool _isBusy;
    private bool _completed;

    public UninstallWindow(StartupManager startupManager)
    {
        InitializeComponent();
        _startupManager = startupManager;
        _isDark = NativeMethods.IsWindowsDarkMode();
        ApplyTheme();

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_isBusy) Close();
        };
    }

    private void ApplyTheme()
    {
        var bg = _isDark ? BrushFrom(248, 26, 29, 36) : BrushFrom(252, 250, 251, 253);
        var border = _isDark ? BrushFrom(48, 255, 255, 255) : BrushFrom(28, 15, 23, 42);
        var panelBg = _isDark ? BrushFrom(24, 255, 255, 255) : BrushFrom(12, 15, 23, 42);
        var textPrimary = _isDark ? BrushFrom(242, 241, 245, 249) : BrushFrom(242, 20, 27, 40);
        var textMuted = _isDark ? BrushFrom(170, 196, 208, 224) : BrushFrom(170, 71, 85, 105);
        var trackOff = _isDark ? BrushFrom(42, 255, 255, 255) : BrushFrom(30, 15, 23, 42);
        var trackOn = _isDark ? BrushFrom(235, 96, 165, 250) : BrushFrom(235, 37, 99, 235);
        var thumbOff = _isDark ? BrushFrom(200, 203, 213, 225) : BrushFrom(215, 100, 116, 139);

        CardBorder.Background = bg;
        CardBorder.BorderBrush = border;
        OptionsPanel.Background = panelBg;
        TxtTitle.Foreground = textPrimary;
        TxtSubtitle.Foreground = textMuted;
        LblDeleteData.Foreground = textPrimary;
        SubDeleteData.Foreground = textMuted;
        LblDeleteFiles.Foreground = textPrimary;
        SubDeleteFiles.Foreground = textMuted;

        TrackDeleteData.Background = _deleteData ? trackOn : trackOff;
        ThumbDeleteData.Fill = _deleteData ? WpfBrushes.White : thumbOff;
        ThumbDeleteData.HorizontalAlignment = _deleteData ? WpfHorizontalAlignment.Right : WpfHorizontalAlignment.Left;

        TrackDeleteFiles.Background = _deleteProgramFiles ? trackOn : trackOff;
        ThumbDeleteFiles.Fill = _deleteProgramFiles ? WpfBrushes.White : thumbOff;
        ThumbDeleteFiles.HorizontalAlignment = _deleteProgramFiles ? WpfHorizontalAlignment.Right : WpfHorizontalAlignment.Left;

        BtnCancel.Background = panelBg;
        TxtCancel.Foreground = textPrimary;

        BtnConfirm.Background = _completed
            ? trackOn
            : (_isDark ? BrushFrom(225, 220, 68, 68) : BrushFrom(235, 210, 56, 56));
        TxtConfirm.Foreground = WpfBrushes.White;
    }

    private void OnCardDragMove(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource == CardBorder)
        {
            try { DragMove(); } catch { }
        }
    }

    private void OnToggleDeleteData(object sender, MouseButtonEventArgs e)
    {
        if (_isBusy || _completed) return;
        _deleteData = !_deleteData;
        ApplyTheme();
    }

    private void OnToggleDeleteFiles(object sender, MouseButtonEventArgs e)
    {
        if (_isBusy || _completed) return;
        _deleteProgramFiles = !_deleteProgramFiles;
        ApplyTheme();
    }

    private void OnCancelClick(object sender, MouseButtonEventArgs e)
    {
        if (_isBusy) return;
        Close();
    }

    private async void OnConfirmClick(object sender, MouseButtonEventArgs e)
    {
        if (_isBusy) return;
        if (_completed)
        {
            Close();
            return;
        }

        _isBusy = true;
        ShowStatus("正在停止运行中的 PathPilot 并清理自启项…", isError: false);
        TxtConfirm.Text = "清理中…";

        var appDir = AppDataPaths.GetExecutableDirectory();
        var dataDir = AppDataPaths.GetPortableDataDirectoryWithoutProbe();
        var deleteData = _deleteData;
        var deleteFiles = _deleteProgramFiles;

        var result = await Task.Run(() =>
        {
            // 1. 先关闭其他正在运行的 PathPilot 实例，释放文件锁与托盘图标
            StopOtherPathPilotInstances();

            // 2. 彻底清除全部自启项（注册表 + 计划任务）
            var autoRes = _startupManager.DisableAll(allowUacForTask: true);
            if (!autoRes.Succeeded)
            {
                return (Ok: false, Message: autoRes.Message);
            }

            // 3. 如勾选，删除同级 data\ 目录
            if (deleteData)
            {
                TryDeleteDirectorySafe(dataDir);
            }

            return (Ok: true, Message: string.Empty);
        });

        _isBusy = false;

        if (!result.Ok)
        {
            TxtConfirm.Text = "重试卸载";
            ShowStatus($"未完成清理：{result.Message}（已保护本地数据不被误删）", isError: true);
            return;
        }

        if (deleteFiles && CanScheduleSafeSelfCleanup(appDir))
        {
            ScheduleSilentWhitelistCleanup(appDir);
            Close();
            return;
        }

        _completed = true;
        OptionsPanel.IsEnabled = false;
        OptionsPanel.Opacity = 0.55;
        BtnCancel.Visibility = Visibility.Collapsed;
        TxtConfirm.Text = "完成";
        ApplyTheme();
        ShowStatus(
            deleteData
                ? "已完成清理（自启项与 data 目录均已移除）。你可以直接关闭窗口并删除该文件夹。"
                : "已清除自启项并退出程序（data 目录已为你保留）。",
            isError: false);
    }

    private void ShowStatus(string text, bool isError)
    {
        TxtStatus.Text = text;
        TxtStatus.Foreground = isError
            ? (_isDark ? BrushFrom(255, 252, 165, 165) : BrushFrom(255, 185, 28, 28))
            : (_isDark ? BrushFrom(215, 148, 197, 255) : BrushFrom(230, 37, 99, 235));
        TxtStatus.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 校验目录是否允许执行退出后静默白名单清理（防止在源码 bin/Debug 等开发目录误删）。
    /// </summary>
    public static bool CanScheduleSafeSelfCleanup(string appDir)
    {
        if (string.IsNullOrWhiteSpace(appDir) || !Directory.Exists(appDir)) return false;
        var full = Path.GetFullPath(appDir).TrimEnd('\\', '/');
        if (full.Length <= 3) return false; // 绝不对盘符根目录执行
        // 仅当目录内同时存在 PathPilot.exe 与 Uninstall.exe（即绿色发布目录）时才允许自动移除自身文件
        return File.Exists(Path.Combine(full, "PathPilot.exe")) &&
               File.Exists(Path.Combine(full, "Uninstall.exe"));
    }

    /// <summary>
    /// 构造退出后 100% 安全的白名单清理命令：
    /// 逐一仅删除 PathPilot 自身已知文件，随后用不带 /s 的 rd 尝试移除空目录——
    /// 若用户把程序解压在桌面或公共工具目录里，绝不会误删任何一个无关文件！
    /// </summary>
    public static string BuildSafeWhitelistCleanupCommand(string appDir)
    {
        var full = Path.GetFullPath(appDir).TrimEnd('\\', '/');
        var cmds = new List<string> { "ping 127.0.0.1 -n 2 >nul" };
        foreach (var file in KnownAppFiles)
        {
            var p = Path.Combine(full, file);
            cmds.Add($"if exist \"{p}\" del /f /q \"{p}\"");
        }
        // 不带 /s 的 rd 仅在目录已完全为空时才移除目录本身，100% 防误删
        cmds.Add($"rd \"{full}\" 2>nul");
        return string.Join(" & ", cmds);
    }

    private static void ScheduleSilentWhitelistCleanup(string appDir)
    {
        try
        {
            var cmd = BuildSafeWhitelistCleanupCommand(appDir);
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {cmd}",
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false
            };
            using var _ = Process.Start(psi);
        }
        catch { }
    }

    private static void StopOtherPathPilotInstances()
    {
        var currentPid = Environment.ProcessId;
        foreach (var proc in Process.GetProcessesByName("PathPilot"))
        {
            try
            {
                if (proc.Id != currentPid)
                {
                    try { proc.CloseMainWindow(); } catch { }
                    if (!proc.WaitForExit(1500))
                    {
                        proc.Kill(entireProcessTree: false);
                        proc.WaitForExit(3000);
                    }
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }
    }

    private static void TryDeleteDirectorySafe(string dir)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch { }
    }

    private static SolidColorBrush BrushFrom(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(WpfColor.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}

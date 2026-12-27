using System.Diagnostics;
using System.IO;

namespace PathPilot.Platform;

public sealed record JumpResult(bool Succeeded, string Message);

/// <summary>
/// 智能跳转路由器：
/// 1. 前台若为 Windows 标准打开/保存文件对话框 (#32770)，直接原位注入目标路径（不抢焦点、不污染剪贴板）；
/// 2. 否则优先激活已打开该路径的资源管理器窗口；
/// 3. 未打开则通过 ShellExecute 拉起新资源管理器窗口。
/// </summary>
public sealed class JumpRouter
{
    private readonly ShellInterop _shell;
    private readonly FileDialogInjector _dialogInjector;

    public JumpRouter(ShellInterop shell, FileDialogInjector? dialogInjector = null)
    {
        _shell = shell;
        _dialogInjector = dialogInjector ?? new FileDialogInjector();
    }

    public async Task<JumpResult> JumpToAsync(string targetPath, IntPtr? foregroundHwndHint = null)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || !Directory.Exists(targetPath))
        {
            return new JumpResult(false, $"目录不存在：{targetPath}");
        }

        // 1. 后台单次检测前台是否为标准文件对话框 (#32770)，若是则原位注入路径
        var fgHwnd = foregroundHwndHint ?? NativeMethods.GetForegroundWindow();
        if (fgHwnd != IntPtr.Zero)
        {
            var attempt = await _dialogInjector.TryInjectWithStatusAsync(fgHwnd, targetPath);
            if (attempt.Succeeded)
            {
                return new JumpResult(true, $"对话框已切至 → {targetPath}");
            }
            if (attempt.WasSupportedFileDialog)
            {
                // 前台确为文件对话框但注入失败（例如高权限 UIPI 窗口），不强弹资源管理器覆盖模态框
                return new JumpResult(false, "无法注入该对话框（可能为管理员权限窗口）");
            }
        }

        // 2. 查找并激活已打开该路径的资源管理器窗口
        var activated = await _shell.TryActivateExistingExplorerAsync(targetPath);
        if (activated)
        {
            return new JumpResult(true, $"已激活窗口 → {targetPath}");
        }

        // 3. 未找到则后台通过 ShellExecute 直接打开目录（避免 explorer.exe "D:\" 尾斜杠转义引号导致盘符根打不开）
        try
        {
            await Task.Run(() =>
            {
                Process.Start(BuildLaunchStartInfo(targetPath));
            });
            return new JumpResult(true, $"→ {targetPath}");
        }
        catch (Exception ex)
        {
            return new JumpResult(false, $"打开失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 构造目录打开启动参数：使用 UseShellExecute 直接以路径为 FileName 调用系统默认文件夹处理器，
    /// 彻底规避 Windows 命令行对盘符根目录尾随反斜杠（如 "D:\"）的引号转义问题。
    /// </summary>
    public static ProcessStartInfo BuildLaunchStartInfo(string targetPath) => new()
    {
        FileName = targetPath,
        UseShellExecute = true
    };
}

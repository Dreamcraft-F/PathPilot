using System.Diagnostics;
using System.IO;

namespace PathPilot.Platform;

public sealed record JumpResult(bool Succeeded, string Message);

/// <summary>
/// 智能跳转路由器：
/// 1. 优先激活当前激活标签页正好位于目标路径的资源管理器窗口；
/// 2. 未打开则通过 ShellExecute 直接打开目录（规避 explorer.exe "D:\" 尾斜杠转义引号问题）。
/// </summary>
public sealed class JumpRouter
{
    private readonly ShellInterop _shell;

    public JumpRouter(ShellInterop shell)
    {
        _shell = shell;
    }

    public async Task<JumpResult> JumpToAsync(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || !Directory.Exists(targetPath))
        {
            return new JumpResult(false, $"目录不存在：{targetPath}");
        }

        // 1. 查找并激活已打开该路径的资源管理器窗口
        var activated = await _shell.TryActivateExistingExplorerAsync(targetPath);
        if (activated)
        {
            return new JumpResult(true, $"已激活窗口 → {targetPath}");
        }

        // 2. 未找到则后台通过 ShellExecute 直接打开目录（避免 explorer.exe "D:\" 尾斜杠转义引号导致盘符根打不开）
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

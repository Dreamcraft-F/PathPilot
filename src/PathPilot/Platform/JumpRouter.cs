using System.Diagnostics;
using System.IO;

namespace PathPilot.Platform;

public sealed record JumpResult(bool Succeeded, string Message);

/// <summary>
/// 智能跳转路由器（M2：优先激活已打开的资源管理器窗口，未打开则新开窗口；M3 将扩展 #32770 文件对话框原地注入）。
/// 全程异步执行，绝不阻塞 WPF 渲染线程。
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

        // 1. 优先查找并激活已打开该路径的资源管理器窗口
        var activated = await _shell.TryActivateExistingExplorerAsync(targetPath);
        if (activated)
        {
            return new JumpResult(true, $"已激活窗口 → {targetPath}");
        }

        // 2. 未找到则后台拉起新资源管理器窗口
        try
        {
            await Task.Run(() =>
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{targetPath}\"")
                {
                    UseShellExecute = true
                });
            });
            return new JumpResult(true, $"→ {targetPath}");
        }
        catch (Exception ex)
        {
            return new JumpResult(false, $"打开失败：{ex.Message}");
        }
    }
}

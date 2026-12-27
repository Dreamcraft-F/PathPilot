using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace PathPilot.Platform;

/// <summary>
/// Alt + 左键快捷终端启动器：优先拉起 Windows Terminal (wt.exe)，未安装时优雅回退至 PowerShell。
/// </summary>
public sealed class TerminalLauncher
{
    public async Task<JumpResult> OpenInTerminalAsync(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || !Directory.Exists(targetPath))
        {
            return new JumpResult(false, $"目录不存在：{targetPath}");
        }

        var dirName = Path.GetFileName(targetPath.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(dirName)) dirName = targetPath;

        return await Task.Run(() =>
        {
            try
            {
                using var proc = Process.Start(BuildWindowsTerminalStartInfo(targetPath));
                return new JumpResult(true, $"终端已打开 → {dirName}");
            }
            catch (Win32Exception)
            {
                // 系统未安装 Windows Terminal 时优雅回退到 PowerShell
                try
                {
                    using var psProc = Process.Start(BuildFallbackPowerShellStartInfo(targetPath));
                    return new JumpResult(true, $"PowerShell 已打开 → {dirName}");
                }
                catch (Exception ex)
                {
                    return new JumpResult(false, $"打开终端失败：{ex.Message}");
                }
            }
            catch (Exception ex)
            {
                return new JumpResult(false, $"打开终端失败：{ex.Message}");
            }
        });
    }

    /// <summary>
    /// 构造 Windows Terminal 启动参数：
    /// 按 Microsoft wt.exe CLI 规范将 `;` 转义为 `\;`，防止合法含分号目录打不开或恶意目录名命令注入。
    /// </summary>
    public static ProcessStartInfo BuildWindowsTerminalStartInfo(string targetPath)
    {
        var escapedDir = (targetPath ?? string.Empty).Trim().Replace(";", "\\;");
        var psi = new ProcessStartInfo
        {
            FileName = "wt.exe",
            UseShellExecute = false
        };
        psi.ArgumentList.Add("-d");
        psi.ArgumentList.Add(escapedDir);
        return psi;
    }

    public static ProcessStartInfo BuildFallbackPowerShellStartInfo(string targetPath) => new()
    {
        FileName = "powershell.exe",
        WorkingDirectory = targetPath,
        UseShellExecute = true
    };
}

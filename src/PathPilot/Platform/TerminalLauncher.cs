using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using PathPilot.Core.Commands;

namespace PathPilot.Platform;

/// <summary>
/// 多终端启动器：支持 wt / pwsh / powershell / cmd 及管理员提权 (UAC runas)，
/// 严格规避 runas 忽略 WorkingDirectory 与 wt.exe 分号命令分隔符陷阱。
/// </summary>
public sealed class TerminalLauncher
{
    public Task<JumpResult> OpenInTerminalAsync(string targetPath) =>
        OpenShellAsync(targetPath, new WaveShellCommand(WaveShellKind.WindowsTerminal, false, "Windows Terminal"));

    public async Task<JumpResult> OpenShellAsync(string targetPath, WaveShellCommand command)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || !Directory.Exists(targetPath))
        {
            return new JumpResult(false, $"目录不存在：{targetPath}");
        }

        var dirName = Path.GetFileName(targetPath.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(dirName)) dirName = targetPath;
        var adminTag = command.RunAsAdmin ? " (管理员)" : string.Empty;

        return await Task.Run(() =>
        {
            try
            {
                using var proc = Process.Start(BuildShellStartInfo(targetPath, command));
                return new JumpResult(true, $"{command.DisplayName}{adminTag} → {dirName}");
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return new JumpResult(false, "已取消管理员授权");
            }
            catch (Win32Exception) when (command.Kind is WaveShellKind.WindowsTerminal or WaveShellKind.PowerShell7)
            {
                // 系统未安装 Windows Terminal 或 PowerShell 7 时优雅回退到内置 Windows PowerShell
                try
                {
                    var fallbackCmd = new WaveShellCommand(WaveShellKind.WindowsPowerShell, command.RunAsAdmin, "PowerShell");
                    using var psProc = Process.Start(BuildShellStartInfo(targetPath, fallbackCmd));
                    return new JumpResult(true, $"PowerShell{adminTag} → {dirName}");
                }
                catch (Win32Exception ex2) when (ex2.NativeErrorCode == 1223)
                {
                    return new JumpResult(false, "已取消管理员授权");
                }
                catch (Exception ex2)
                {
                    return new JumpResult(false, $"打开终端失败：{ex2.Message}");
                }
            }
            catch (Exception ex)
            {
                return new JumpResult(false, $"打开终端失败：{ex.Message}");
            }
        });
    }

    public static ProcessStartInfo BuildShellStartInfo(string targetPath, WaveShellCommand command)
    {
        var cleanPath = (targetPath ?? string.Empty).Trim();
        return command.Kind switch
        {
            WaveShellKind.WindowsTerminal => BuildWindowsTerminalStartInfo(cleanPath, command.RunAsAdmin),
            WaveShellKind.PowerShell7 => BuildPowerShellStartInfo("pwsh.exe", cleanPath, command.RunAsAdmin),
            WaveShellKind.WindowsPowerShell => BuildPowerShellStartInfo("powershell.exe", cleanPath, command.RunAsAdmin),
            WaveShellKind.Cmd => BuildCmdStartInfo(cleanPath, command.RunAsAdmin),
            _ => BuildWindowsTerminalStartInfo(cleanPath, command.RunAsAdmin)
        };
    }

    /// <summary>
    /// 构造 Windows Terminal 启动参数：
    /// 按 Microsoft wt.exe CLI 规范将 `;` 转义为 `\;`，防止合法含分号目录打不开或恶意目录名命令注入。
    /// </summary>
    public static ProcessStartInfo BuildWindowsTerminalStartInfo(string targetPath, bool runAsAdmin = false)
    {
        var escapedDir = (targetPath ?? string.Empty).Trim().Replace(";", "\\;");
        if (runAsAdmin)
        {
            // Verb="runas" 要求 UseShellExecute=true；盘符尾斜杠需转义防命令行引号吞并
            var argDir = escapedDir.EndsWith('\\') ? escapedDir + "\\" : escapedDir;
            return new ProcessStartInfo
            {
                FileName = "wt.exe",
                Arguments = $"-d \"{argDir}\"",
                UseShellExecute = true,
                Verb = "runas"
            };
        }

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

    /// <summary>
    /// 构造 PowerShell / PowerShell 7 启动参数：
    /// 显式使用 Set-Location -LiteralPath '...'，确保在 UAC runas 管理员提权模式下也准确落在目标目录（不会退回 System32），
    /// 且天然免疫盘符尾斜杠、空格、分号与特殊通配符。
    /// </summary>
    public static ProcessStartInfo BuildPowerShellStartInfo(string exeName, string targetPath, bool runAsAdmin)
    {
        var singleQuoted = (targetPath ?? string.Empty).Replace("'", "''");
        var psi = new ProcessStartInfo
        {
            FileName = exeName,
            Arguments = $"-NoExit -Command \"Set-Location -LiteralPath '{singleQuoted}'\"",
            UseShellExecute = true
        };
        if (runAsAdmin)
        {
            psi.Verb = "runas";
        }
        else
        {
            psi.WorkingDirectory = targetPath;
        }
        return psi;
    }

    /// <summary>
    /// 构造 CMD 启动参数：显式使用 /K cd /d "<path>"，管理员提权下同样精准进入目标目录（含跨盘符）。
    /// </summary>
    public static ProcessStartInfo BuildCmdStartInfo(string targetPath, bool runAsAdmin)
    {
        var safePath = (targetPath ?? string.Empty).Replace("\"", string.Empty);
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/K cd /d \"{safePath}\"",
            UseShellExecute = true
        };
        if (runAsAdmin)
        {
            psi.Verb = "runas";
        }
        else
        {
            psi.WorkingDirectory = targetPath;
        }
        return psi;
    }
}

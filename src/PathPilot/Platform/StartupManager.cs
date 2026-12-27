using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;

namespace PathPilot.Platform;

public enum AutostartMode
{
    None,
    RegistryRun,
    FastLogonTask
}

public sealed record AutostartStatus(AutostartMode Mode, string? RegisteredExePath)
{
    public bool IsEnabled => Mode != AutostartMode.None;
}

public sealed record AutostartOperationResult(bool Succeeded, AutostartMode ActiveMode, string Message);

/// <summary>
/// 双轨极速开机自启与彻底卸载清理管理器：
/// 1. 极速模式（FastLogonTask）：通过任务计划程序创建 0 延迟登录触发任务（Delay=PT0S，不限电池，无 72 小时超时，
///    普通用户权限运行，直接绕过 Win11 Explorer 的 10 秒自启节流；仅设置/移除时触发一次 UAC）；
/// 2. 兼容模式（RegistryRun）：免管理员写入 HKCU\...\Run；当极速模式首次开启被取消 UAC 时自动回退；
/// 3. 路径自愈与彻底清理：移动程序目录时自动修正注册表路径（绝不静默弹 UAC）；卸载时彻底清除 Run、StartupApproved 与计划任务。
/// </summary>
public sealed class StartupManager
{
    public const string RegistryRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string StartupApprovedSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    public const string ValueName = "PathPilot";
    public const string ScheduledTaskName = "PathPilot_AutoStart";

    public AutostartStatus GetStatus()
    {
        if (TryQueryScheduledTaskCommand(out var taskExe))
        {
            return new AutostartStatus(AutostartMode.FastLogonTask, taskExe);
        }

        var regExe = ReadRegistryRunPath();
        if (!string.IsNullOrWhiteSpace(regExe) && !IsDisabledInStartupApproved())
        {
            return new AutostartStatus(AutostartMode.RegistryRun, regExe);
        }

        return new AutostartStatus(AutostartMode.None, null);
    }

    public static bool IsRunningFromTempDirectory(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        try
        {
            var full = Path.GetFullPath(exePath).TrimEnd('\\', '/');
            var temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\', '/');
            return full.StartsWith(temp + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public AutostartOperationResult EnableFastOrFallback(string exePath)
    {
        var fullExe = Path.GetFullPath(exePath);
        if (!File.Exists(fullExe))
        {
            return new AutostartOperationResult(false, GetStatus().Mode, "找不到当前可执行文件路径");
        }

        var hadExistingTask = TryQueryScheduledTaskCommand(out _);

        // 尝试注册 0 延迟任务计划程序（绕过 Win11 10 秒启动延迟）
        if (TryRegisterFastLogonTask(fullExe, out var uacCancelled))
        {
            // 移除重复的 HKCU\Run 防止开机双拉起
            RemoveRegistryEntries();
            return new AutostartOperationResult(true, AutostartMode.FastLogonTask, "已开启极速开机自启（零延迟抢跑）");
        }

        // 若原本已有计划任务且本次只是用户取消了 UAC，保持原状态绝不再弹第二次 UAC！
        if (hadExistingTask)
        {
            return new AutostartOperationResult(false, AutostartMode.FastLogonTask, "已取消 UAC，保持原有极速自启不变");
        }

        // 无旧任务时，优雅回退至免管理员注册表自启
        WriteRegistryRunValue(fullExe);
        var msg = uacCancelled
            ? "已取消 UAC，已自动开启免管理员注册表自启"
            : "已开启注册表开机自启";
        return new AutostartOperationResult(true, AutostartMode.RegistryRun, msg);
    }

    public AutostartOperationResult EnableRegistryAutostart(string exePath)
    {
        var fullExe = Path.GetFullPath(exePath);
        if (!File.Exists(fullExe))
        {
            return new AutostartOperationResult(false, GetStatus().Mode, "找不到当前可执行文件路径");
        }

        // 若此前启用了计划任务极速自启，必须先成功移除计划任务再写注册表，严禁取消 UAC 后出现双自启！
        if (TryQueryScheduledTaskCommand(out _))
        {
            if (!TryDeleteScheduledTask())
            {
                return new AutostartOperationResult(false, AutostartMode.FastLogonTask, "取消了 UAC，未能切换为注册表自启");
            }
        }

        WriteRegistryRunValue(fullExe);
        return new AutostartOperationResult(true, AutostartMode.RegistryRun, "已开启注册表开机自启");
    }

    public AutostartOperationResult DisableAll(bool allowUacForTask = true)
    {
        RemoveRegistryEntries();

        if (TryQueryScheduledTaskCommand(out _))
        {
            if (allowUacForTask)
            {
                var deleted = TryDeleteScheduledTask();
                if (!deleted)
                {
                    return new AutostartOperationResult(false, AutostartMode.FastLogonTask, "取消了 UAC，未能移除极速自启任务");
                }
            }
            else
            {
                return new AutostartOperationResult(false, AutostartMode.FastLogonTask, "存在极速计划任务，需要 UAC 移除");
            }
        }

        return new AutostartOperationResult(true, AutostartMode.None, "已关闭开机自启并清理注册表");
    }

    /// <summary>
    /// 启动时静默自愈：若注册表自启指向的旧 exe 路径已失效或与当前路径不同，直接静默刷新注册表键值（绝不弹 UAC）。
    /// </summary>
    public void HealRegistryPathIfNeeded(string currentExePath)
    {
        try
        {
            var regExe = ReadRegistryRunPath();
            if (string.IsNullOrWhiteSpace(regExe)) return;

            var fullCurrent = Path.GetFullPath(currentExePath);
            if (!File.Exists(fullCurrent)) return;

            if (!string.Equals(regExe, fullCurrent, StringComparison.OrdinalIgnoreCase))
            {
                WriteRegistryRunValue(fullCurrent);
            }
        }
        catch
        {
            // ignore self-heal failures
        }
    }

    /// <summary>
    /// 生成 Windows Task Scheduler 1.2 XML 定义：
    /// - 显式关闭电池限制与 72 小时强杀限制；
    /// - Delay=PT0S（零延迟抢跑）；
    /// - Priority=4（高于普通登录后台任务）；
    /// - 含空格的 Command 自动加双引号，避免 Task Scheduler 路径解析歧义；
    /// - RunLevel=LeastPrivilege（开机后以普通用户静默运行，零 UAC 弹窗）。
    /// </summary>
    public static string BuildFastLogonTaskXml(string exePath, string userId)
    {
        var fullExe = Path.GetFullPath(exePath);
        var workDir = Path.GetDirectoryName(fullExe) ?? string.Empty;
        var quotedExe = fullExe.Contains(' ') ? $"\"{fullExe}\"" : fullExe;
        var escUser = SecurityElement.Escape(userId) ?? string.Empty;
        var escExe = SecurityElement.Escape(quotedExe) ?? string.Empty;
        var escDir = SecurityElement.Escape(workDir) ?? string.Empty;

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>PathPilot v2 zero-delay logon autostart</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{escUser}</UserId>
                  <Delay>PT0S</Delay>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{escUser}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{escExe}</Command>
                  <WorkingDirectory>{escDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    public static string? ExtractExePathFromCommand(string? rawCommand)
    {
        if (string.IsNullOrWhiteSpace(rawCommand)) return null;
        var s = rawCommand.Trim();

        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            var inside = end > 1 ? s[1..end] : s.Trim('"');
            return string.IsNullOrWhiteSpace(inside) ? null : inside.Trim();
        }

        // 未加引号但可能包含空格的可执行路径（如 C:\Program Files\PathPilot\PathPilot.exe --arg）
        var exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx >= 0)
        {
            var endIdx = exeIdx + 4;
            if (endIdx == s.Length || char.IsWhiteSpace(s[endIdx]))
            {
                return s[..endIdx].Trim();
            }
        }

        var space = s.IndexOf(' ');
        var result = space > 0 ? s[..space] : s;
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }

    private static void WriteRegistryRunValue(string fullExe)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RegistryRunSubKey, writable: true)
                        ?? Registry.CurrentUser.CreateSubKey(RegistryRunSubKey, writable: true);
        key?.SetValue(ValueName, $"\"{fullExe}\"", RegistryValueKind.String);
        RemoveStartupApprovedEntry();
    }

    private static string? ReadRegistryRunPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryRunSubKey, writable: false);
            var val = key?.GetValue(ValueName) as string;
            return ExtractExePathFromCommand(val);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsDisabledInStartupApproved()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupApprovedSubKey, writable: false);
            if (key?.GetValue(ValueName) is byte[] bytes && bytes.Length > 0)
            {
                // Windows StartupApproved 约定：偶数 (0x02/0x06) 表示启用，奇数 (0x03/0x07 等) 表示已在任务管理器禁用
                return (bytes[0] & 0x01) == 1;
            }
        }
        catch { }
        return false;
    }

    private static void RemoveRegistryEntries()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryRunSubKey, writable: true);
            if (key?.GetValue(ValueName) != null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch { }

        RemoveStartupApprovedEntry();
    }

    private static void RemoveStartupApprovedEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupApprovedSubKey, writable: true);
            if (key?.GetValue(ValueName) != null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch { }
    }

    private static bool TryQueryScheduledTaskCommand(out string? exePath)
    {
        exePath = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{ScheduledTaskName}\" /XML",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;

            var readTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(3000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return false;
            }

            if (proc.ExitCode != 0) return false;

            var output = readTask.Wait(1000) ? readTask.Result : string.Empty;
            if (!string.IsNullOrWhiteSpace(output))
            {
                try
                {
                    var doc = XDocument.Parse(output);
                    var cmdNode = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "Command");
                    if (cmdNode != null)
                    {
                        exePath = ExtractExePathFromCommand(cmdNode.Value);
                    }
                }
                catch { }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryRegisterFastLogonTask(string fullExePath, out bool uacCancelled)
    {
        uacCancelled = false;
        var tmpXml = Path.Combine(Path.GetTempPath(), $"PathPilot_Task_{Guid.NewGuid():N}.xml");
        try
        {
            // 优先使用当前用户稳定 SID（兼容 Microsoft Account / Azure AD 账户），失败时回退账户名
            var identity = WindowsIdentity.GetCurrent();
            var userId = identity.User?.Value ?? identity.Name;
            var xml = BuildFastLogonTaskXml(fullExePath, userId);
            File.WriteAllText(tmpXml, xml, Encoding.Unicode);

            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Create /TN \"{ScheduledTaskName}\" /XML \"{tmpXml}\" /F",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            if (!proc.WaitForExit(15000))
            {
                try { proc.Kill(); } catch { }
                return false;
            }
            return proc.ExitCode == 0;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            uacCancelled = true;
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            try { if (File.Exists(tmpXml)) File.Delete(tmpXml); } catch { }
        }
    }

    private static bool TryDeleteScheduledTask()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Delete /TN \"{ScheduledTaskName}\" /F",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            if (!proc.WaitForExit(15000))
            {
                try { proc.Kill(); } catch { }
                return false;
            }
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}

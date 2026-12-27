namespace PathPilot.Core.Commands;

public enum WaveShellKind
{
    WindowsTerminal,
    PowerShell7,
    WindowsPowerShell,
    Cmd
}

public sealed record WaveShellCommand(
    WaveShellKind Kind,
    bool RunAsAdmin,
    string DisplayName);

public sealed record WaveCommandParseResult(
    string FilterQuery,
    WaveShellCommand? ShellCommand,
    bool UseHoveredAnchor);

/// <summary>
/// 光波内键盘终端命令解析器（替代 Alt+左键）：
/// - 悬停在任意目录时直接输入：wt / pwsh / ps / powershell / cmd（加 ! 或空格 admin/su 即管理员权限），按 Enter 直接在该目录拉起；
/// - 也可显式用 `>` 分隔「搜索筛选 + 终端命令」，例如 `sjms >pwsh!`、`pathpilot >cmd admin`、`>wt`。
/// </summary>
public static class WaveCommandParser
{
    public static WaveCommandParseResult Parse(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return new WaveCommandParseResult(string.Empty, null, false);
        }

        var trimmed = rawInput.Trim();

        // 1. 显式命令分隔符 `>`（如 `>pwsh!`、`sjms >cmd admin`）
        var gtIdx = trimmed.IndexOf('>');
        if (gtIdx >= 0)
        {
            var filterPart = trimmed[..gtIdx].Trim();
            var cmdPart = trimmed[(gtIdx + 1)..].Trim();
            var cmd = TryParseShellSpec(cmdPart);
            return new WaveCommandParseResult(
                FilterQuery: filterPart,
                ShellCommand: cmd,
                UseHoveredAnchor: string.IsNullOrEmpty(filterPart));
        }

        // 2. 悬停直输模式（如 `pwsh`、`cmd!`、`powershell admin`、`wt!`）：
        // 仍然保留 FilterQuery 供用户鼠标点击同名目录，同时在顶部提示按 Enter 启动对应终端
        var directCmd = TryParseShellSpec(trimmed);
        if (directCmd != null)
        {
            return new WaveCommandParseResult(
                FilterQuery: trimmed,
                ShellCommand: directCmd,
                UseHoveredAnchor: true);
        }

        return new WaveCommandParseResult(trimmed, null, false);
    }

    public static WaveShellCommand? TryParseShellSpec(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        var tokens = spec.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0 || tokens.Length > 2) return null;

        var head = tokens[0].ToLowerInvariant();
        var runAsAdmin = false;

        if (head.EndsWith('!'))
        {
            runAsAdmin = true;
            head = head[..^1];
        }

        if (tokens.Length == 2)
        {
            var flag = tokens[1].ToLowerInvariant();
            if (flag is "admin" or "su" or "sudo" or "!" or "-a")
            {
                runAsAdmin = true;
            }
            else
            {
                return null;
            }
        }

        return head switch
        {
            "wt" or "terminal" => new WaveShellCommand(WaveShellKind.WindowsTerminal, runAsAdmin, "Windows Terminal"),
            "pwsh" or "ps7" => new WaveShellCommand(WaveShellKind.PowerShell7, runAsAdmin, "PowerShell 7"),
            "ps" or "powershell" => new WaveShellCommand(WaveShellKind.WindowsPowerShell, runAsAdmin, "PowerShell"),
            "cmd" => new WaveShellCommand(WaveShellKind.Cmd, runAsAdmin, "CMD"),
            _ => null
        };
    }
}

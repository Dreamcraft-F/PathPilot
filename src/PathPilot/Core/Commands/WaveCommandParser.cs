namespace PathPilot.Core.Commands;

public enum WaveShellKind
{
    WindowsTerminal,
    PowerShell7,
    WindowsPowerShell,
    Cmd
}

public enum WaveBuiltInAction
{
    None,
    ClearHistory,
    PruneMissing
}

public sealed record WaveShellCommand(
    WaveShellKind Kind,
    bool RunAsAdmin,
    string DisplayName);

public sealed record WaveCommandParseResult(
    string FilterQuery,
    WaveShellCommand? ShellCommand,
    bool UseHoveredAnchor,
    WaveBuiltInAction BuiltInAction = WaveBuiltInAction.None);

/// <summary>
/// 光波内键盘指令解析器：
/// - 终端启动：悬停目录直输 wt / pwsh / ps / powershell / cmd（加 ! 或空格 admin 即管理员），
///   或搜索组合 `sjms >pwsh!`、`pathpilot >cmd admin`；
/// - 历史清理：输入 `clear` / `>clear` 一键清空非收藏历史（保留 ★ 收藏）；
///   输入 `clean` / `prune` / `>clean` 立即触发失效路径全量巡检。
/// </summary>
public static class WaveCommandParser
{
    public static WaveCommandParseResult Parse(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return new WaveCommandParseResult(string.Empty, null, false, WaveBuiltInAction.None);
        }

        var trimmed = rawInput.Trim();

        // 1. 显式命令分隔符 `>`（如 `>pwsh!`、`sjms >cmd admin`、`>clear`、`>clean`）
        var gtIdx = trimmed.IndexOf('>');
        if (gtIdx >= 0)
        {
            var filterPart = trimmed[..gtIdx].Trim();
            var cmdPart = trimmed[(gtIdx + 1)..].Trim();

            if (string.IsNullOrEmpty(filterPart))
            {
                var builtIn = TryParseBuiltInAction(cmdPart);
                if (builtIn != WaveBuiltInAction.None)
                {
                    return new WaveCommandParseResult(string.Empty, null, false, builtIn);
                }
            }

            var cmd = TryParseShellSpec(cmdPart);
            return new WaveCommandParseResult(
                FilterQuery: filterPart,
                ShellCommand: cmd,
                UseHoveredAnchor: string.IsNullOrEmpty(filterPart),
                BuiltInAction: WaveBuiltInAction.None);
        }

        // 2. 内置光波清理指令（clear / clean / prune）：保留 FilterQuery 以防真有同名文件夹可供鼠标点击
        var directBuiltIn = TryParseBuiltInAction(trimmed);
        if (directBuiltIn != WaveBuiltInAction.None)
        {
            return new WaveCommandParseResult(trimmed, null, false, directBuiltIn);
        }

        // 3. 悬停直输终端模式（如 `pwsh`、`cmd!`、`powershell admin`、`wt!`）
        var directCmd = TryParseShellSpec(trimmed);
        if (directCmd != null)
        {
            return new WaveCommandParseResult(
                FilterQuery: trimmed,
                ShellCommand: directCmd,
                UseHoveredAnchor: true,
                BuiltInAction: WaveBuiltInAction.None);
        }

        return new WaveCommandParseResult(trimmed, null, false, WaveBuiltInAction.None);
    }

    public static WaveBuiltInAction TryParseBuiltInAction(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return WaveBuiltInAction.None;
        return spec.Trim().ToLowerInvariant() switch
        {
            "clear" or "cls" => WaveBuiltInAction.ClearHistory,
            "clean" or "prune" => WaveBuiltInAction.PruneMissing,
            _ => WaveBuiltInAction.None
        };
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

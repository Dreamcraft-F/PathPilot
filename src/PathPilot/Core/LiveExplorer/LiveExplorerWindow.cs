using PathPilot.Core.Models;

namespace PathPilot.Core.LiveExplorer;

public sealed record LiveExplorerEntry(string Name, bool IsDirectory);

/// <summary>
/// 当前系统内一个已打开且可见的文件资源管理器窗口（按顶层 CabinetWClass 窗口去重，多标签页取当前激活标签）：
/// - 支持真实文件系统目录（带完整左到右地址栏与顶层只读目录透视）；
/// - 仅在模块 B 感知停留在「主文件夹 / 此电脑」等虚拟壳页面的可见窗口（绝不写入模块 A 光波历史）。
/// </summary>
public sealed class LiveExplorerWindow
{
    public IntPtr Hwnd { get; init; }
    public string DisplayPath { get; init; } = string.Empty;
    public string NormPath { get; init; } = string.Empty;
    public IReadOnlyList<string> ParentSegments { get; init; } = Array.Empty<string>();
    public string CurrentFolder { get; init; } = string.Empty;
    public IReadOnlyList<LiveExplorerEntry> Entries { get; set; } = Array.Empty<LiveExplorerEntry>();
    public int MoreCount { get; set; }
    public bool IsSnapshotLoaded { get; set; }
    public bool IsSkippedNonLocal { get; set; }
    public bool IsVirtualShell { get; init; }

    public string Key => Hwnd != IntPtr.Zero ? Hwnd.ToInt64().ToString() : NormPath;

    public static LiveExplorerWindow Create(IntPtr hwnd, string rawPath)
    {
        var display = PathRecord.CleanDisplay(rawPath);
        var norm = PathRecord.Normalize(display);
        var (parents, current) = SplitAddressBar(display);

        return new LiveExplorerWindow
        {
            Hwnd = hwnd,
            DisplayPath = display,
            NormPath = norm,
            ParentSegments = parents,
            CurrentFolder = current,
            IsVirtualShell = false
        };
    }

    public static LiveExplorerWindow CreateVirtual(IntPtr hwnd, string rawWindowTitle)
    {
        var title = CleanVirtualWindowTitle(rawWindowTitle);
        return new LiveExplorerWindow
        {
            Hwnd = hwnd,
            DisplayPath = title,
            NormPath = "virtual:" + title.ToLowerInvariant(),
            ParentSegments = Array.Empty<string>(),
            CurrentFolder = title,
            Entries = Array.Empty<LiveExplorerEntry>(),
            MoreCount = 0,
            IsSnapshotLoaded = true,
            IsVirtualShell = true
        };
    }

    public static string CleanVirtualWindowTitle(string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle)) return "文件资源管理器";
        var t = rawTitle.Trim();
        string[] suffixes =
        {
            " - 文件资源管理器",
            " - File Explorer",
            " - Windows 资源管理器",
            " 和另外"
        };
        foreach (var suffix in suffixes)
        {
            var idx = t.IndexOf(suffix, StringComparison.OrdinalIgnoreCase);
            if (idx > 0)
            {
                t = t[..idx].Trim();
            }
        }
        return string.IsNullOrWhiteSpace(t) ? "文件资源管理器" : t;
    }

    /// <summary>
    /// 将真实路径拆分为从左到右的地址栏分段（上级分段 + 末级当前目录名）。
    /// - 盘符根目录（如 D:\）返回空上级 + "D:\"；
    /// - 普通路径（如 D:\Workspace\Projects\PathPilot）返回 ["D:", "Workspace", "Projects"] + "PathPilot"；
    /// - UNC 路径（如 \\nas\share\docs）返回 ["\\nas", "share"] + "docs"。
    /// </summary>
    public static (IReadOnlyList<string> ParentSegments, string CurrentFolder) SplitAddressBar(string displayPath)
    {
        var cleaned = PathRecord.CleanDisplay(displayPath);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return (Array.Empty<string>(), string.Empty);
        }

        if (cleaned.Length == 3 && cleaned[1] == ':' && cleaned[2] == '\\')
        {
            return (Array.Empty<string>(), cleaned);
        }

        var parts = PathRecord.SplitSegments(cleaned);
        if (parts.Length == 0)
        {
            return (Array.Empty<string>(), cleaned);
        }

        if (parts.Length == 1)
        {
            return (Array.Empty<string>(), parts[0]);
        }

        var parents = new string[parts.Length - 1];
        Array.Copy(parts, 0, parents, 0, parts.Length - 1);
        return (parents, parts[^1]);
    }
}

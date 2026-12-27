using PathPilot.Core.Models;

namespace PathPilot.Core.Filtering;

/// <summary>
/// 路径过滤器：屏蔽系统目录、临时目录、开发构建产物噪音与虚拟 Shell 路径。
/// </summary>
public sealed class PathFilter
{
    private static readonly string[] ExcludedPrefixes =
    {
        @"c:\windows",
        @"c:\program files",
        @"c:\program files (x86)",
        @"c:\$recycle.bin",
        @"c:\system volume information",
        @"c:\recovery",
        @"c:\boot",
        @"c:\perflogs"
    };

    private static readonly HashSet<string> ExcludedSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "$recycle.bin",
        "system volume information",
        ".git",
        ".svn",
        ".hg",
        "node_modules",
        "__pycache__",
        ".pytest_cache",
        ".vs",
        "obj",
        "temp",
        "tmp",
        "appdata"
    };

    public int MaxDepth { get; set; } = 12;

    public bool ShouldExclude(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return true;

        var trimmed = rawPath.Trim();
        // 屏蔽虚拟 Shell 路径（此电脑、回收站、控制面板等）与非本地 URL
        if (trimmed.StartsWith("::", StringComparison.Ordinal) ||
            trimmed.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var norm = PathRecord.Normalize(trimmed);
        if (string.IsNullOrEmpty(norm)) return true;

        // 仅允许标准本地盘符或有效 UNC 共享路径（至少 \\server\share）
        var isDrive = norm.Length >= 3 && char.IsLetter(norm[0]) && norm[1] == ':' && norm[2] == '\\';
        var isUnc = norm.StartsWith(@"\\", StringComparison.Ordinal);
        if (!isDrive && !isUnc) return true;

        foreach (var prefix in ExcludedPrefixes)
        {
            if (norm == prefix || norm.StartsWith(prefix + @"\", StringComparison.Ordinal))
                return true;
        }

        var segments = PathRecord.SplitSegments(norm);
        if (isUnc && segments.Length < 2) return true;
        if (segments.Length > MaxDepth) return true;

        for (var i = 1; i < segments.Length; i++)
        {
            if (ExcludedSegments.Contains(segments[i]))
                return true;
        }

        return false;
    }
}

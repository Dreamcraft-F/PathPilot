namespace PathPilot.Core.Models;

/// <summary>
/// 持久化路径记录：严格分离原始展示大小写与规范化比较键，保留盘符根目录尾随 '\'。
/// </summary>
public sealed class PathRecord
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string DisplayPath { get; set; } = string.Empty;
    public string NormPath { get; set; } = string.Empty;
    public DateTimeOffset FirstVisitUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastVisitUtc { get; set; } = DateTimeOffset.UtcNow;
    public int VisitCount { get; set; } = 1;
    public long TotalDwellMs { get; set; }
    public bool IsFavorite { get; set; }
    public bool IsDeleted { get; set; }

    public static string Normalize(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return string.Empty;
        var p = rawPath.Trim().Replace('/', '\\');
        while (p.Contains("\\\\") && !p.StartsWith("\\\\"))
        {
            p = p.Replace("\\\\", "\\");
        }

        // 保留盘符根目录尾随 '\'（例如 "d:\"），避免退化为 "d:"
        if (p.Length == 2 && p[1] == ':')
        {
            return (p + "\\").ToLowerInvariant();
        }
        if (p.Length == 3 && p[1] == ':' && p[2] == '\\')
        {
            return p.ToLowerInvariant();
        }

        return p.TrimEnd('\\').ToLowerInvariant();
    }

    public static string CleanDisplay(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return string.Empty;
        var p = rawPath.Trim().Replace('/', '\\');
        if (p.Length == 2 && p[1] == ':') return p.ToUpperInvariant() + "\\";
        if (p.Length == 3 && p[1] == ':' && p[2] == '\\') return p.ToUpperInvariant();
        return p.TrimEnd('\\');
    }

    public static string[] SplitSegments(string path)
    {
        return path.Replace('/', '\\')
            .Split('\\', StringSplitOptions.RemoveEmptyEntries);
    }

    public static string JoinSegments(IReadOnlyList<string> parts, int count = -1)
    {
        var n = count < 0 ? parts.Count : Math.Min(count, parts.Count);
        if (n <= 0) return string.Empty;
        if (n == 1 && parts[0].EndsWith(':')) return parts[0] + "\\";
        return string.Join("\\", parts.Take(n));
    }

    public string FormatRelativeTime()
    {
        var diff = DateTimeOffset.UtcNow - LastVisitUtc;
        if (diff.TotalMinutes < 2) return "刚刚";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes}m";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours}h";
        if (diff.TotalDays < 2) return "昨天";
        return LastVisitUtc.ToLocalTime().ToString("MM-dd");
    }
}

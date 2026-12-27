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
        var cleaned = CollapseSlashes(rawPath);
        return cleaned.ToLowerInvariant();
    }

    public static string CleanDisplay(string rawPath)
    {
        var cleaned = CollapseSlashes(rawPath);
        if (cleaned.Length == 3 && cleaned[1] == ':' && cleaned[2] == '\\')
        {
            return char.ToUpperInvariant(cleaned[0]) + ":\\";
        }
        return cleaned;
    }

    private static string CollapseSlashes(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return string.Empty;
        var p = rawPath.Trim().Replace('/', '\\');

        // UNC 路径（\\server\share\...）：严格保留前导 "\\" 并折叠内部多余反斜杠
        if (p.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var rest = p[2..];
            while (rest.Contains(@"\\", StringComparison.Ordinal))
            {
                rest = rest.Replace(@"\\", @"\", StringComparison.Ordinal);
            }
            rest = rest.Trim('\\');
            return string.IsNullOrEmpty(rest) ? string.Empty : @"\\" + rest;
        }

        while (p.Contains(@"\\", StringComparison.Ordinal))
        {
            p = p.Replace(@"\\", @"\", StringComparison.Ordinal);
        }

        // 保留盘符根目录尾随 '\'（例如 "D:\"），避免退化为 "D:"
        if (p.Length == 2 && p[1] == ':')
        {
            return p + "\\";
        }
        if (p.Length == 3 && p[1] == ':' && p[2] == '\\')
        {
            return p;
        }

        return p.TrimEnd('\\');
    }

    public static string[] SplitSegments(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Array.Empty<string>();
        var cleaned = path.Trim().Replace('/', '\\');
        var isUnc = cleaned.StartsWith(@"\\", StringComparison.Ordinal);
        var parts = cleaned.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (isUnc && parts.Length > 0)
        {
            parts[0] = @"\\" + parts[0];
        }
        return parts;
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

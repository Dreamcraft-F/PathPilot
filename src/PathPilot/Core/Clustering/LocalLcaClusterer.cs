using PathPilot.Core.Models;

namespace PathPilot.Core.Clustering;

/// <summary>
/// 纯拓扑「局部最小分叉 (Local LCA)」聚类器：
/// 完全不依赖 .git / README.md 等脆弱特征文件，对代码目录、学习资料、办公素材 100% 通用。
/// </summary>
public sealed class LocalLcaClusterer
{
    private const int MaxBranchDistance = 2;

    private sealed class TrieNode
    {
        public string Part { get; init; } = string.Empty;
        public string[] Parts { get; init; } = Array.Empty<string>();
        public Dictionary<string, TrieNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<PathRecord> Records { get; } = new();
    }

    public List<WaveNode> BuildNodes(IEnumerable<PathRecord> allRecords, string? searchQuery = null)
    {
        var active = allRecords.Where(r => !r.IsDeleted && !string.IsNullOrWhiteSpace(r.DisplayPath)).ToList();
        var q = (searchQuery ?? string.Empty).Trim();

        // 盲打穿透模式：直接打平所有分组与层级，全量模糊筛选
        if (!string.IsNullOrEmpty(q))
        {
            return active
                .Where(r => r.DisplayPath.Contains(q, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.IsFavorite)
                .ThenByDescending(r => r.LastVisitUtc)
                .Select(r =>
                {
                    var parts = PathRecord.SplitSegments(r.DisplayPath);
                    var label = parts.Length > 0 ? parts[^1] : r.DisplayPath;
                    return new WaveNode
                    {
                        Key = "flat:" + r.NormPath,
                        Label = label,
                        RootPath = r.DisplayPath,
                        RootParts = parts,
                        IsFavorite = r.IsFavorite,
                        LatestVisitUtc = r.LastVisitUtc,
                        TimeLabel = r.FormatRelativeTime(),
                        IsCluster = false,
                        Branches = new List<PathBranch>
                        {
                            new()
                            {
                                RecordId = r.Id,
                                FullPath = r.DisplayPath,
                                FullParts = parts,
                                RelativeParts = new[] { label },
                                TimeLabel = r.FormatRelativeTime(),
                                IsFavorite = r.IsFavorite,
                                LastVisitUtc = r.LastVisitUtc
                            }
                        }
                    };
                })
                .ToList();
        }

        // 构建路径前缀树 (Radix Trie)
        var root = new TrieNode();
        foreach (var rec in active)
        {
            var parts = PathRecord.SplitSegments(rec.DisplayPath);
            var cur = root;
            for (var i = 0; i < parts.Length; i++)
            {
                var seg = parts[i];
                if (!cur.Children.TryGetValue(seg, out var next))
                {
                    next = new TrieNode
                    {
                        Part = seg,
                        Parts = parts[..(i + 1)]
                    };
                    cur.Children[seg] = next;
                }
                cur = next;
            }
            cur.Records.Add(rec);
        }

        var result = new List<WaveNode>();

        // 自底向上寻找最深有效分叉点（Local LCA）
        List<PathRecord> Collect(TrieNode node)
        {
            var free = new List<PathRecord>(node.Records);
            foreach (var child in node.Children.Values)
            {
                free.AddRange(Collect(child));
            }

            if (free.Count >= 2 && !IsForbiddenContainer(node.Parts))
            {
                var maxDist = free.Max(r => PathRecord.SplitSegments(r.DisplayPath).Length - node.Parts.Length);
                if (maxDist <= MaxBranchDistance)
                {
                    var sorted = free.OrderByDescending(r => r.LastVisitUtc).ToList();
                    var rootPath = PathRecord.JoinSegments(node.Parts);
                    result.Add(new WaveNode
                    {
                        Key = "cluster:" + PathRecord.Normalize(rootPath),
                        Label = node.Part,
                        RootPath = rootPath,
                        RootParts = node.Parts,
                        IsFavorite = sorted.Any(r => r.IsFavorite),
                        LatestVisitUtc = sorted[0].LastVisitUtc,
                        TimeLabel = sorted[0].FormatRelativeTime(),
                        IsCluster = true,
                        Branches = sorted.Select(r =>
                        {
                            var p = PathRecord.SplitSegments(r.DisplayPath);
                            var rel = p.Skip(node.Parts.Length).ToArray();
                            return new PathBranch
                            {
                                RecordId = r.Id,
                                FullPath = r.DisplayPath,
                                FullParts = p,
                                RelativeParts = rel.Length > 0 ? rel : new[] { "(根目录)" },
                                IsRootSelf = rel.Length == 0,
                                TimeLabel = r.FormatRelativeTime(),
                                IsFavorite = r.IsFavorite,
                                LastVisitUtc = r.LastVisitUtc
                            };
                        }).ToList()
                    });
                    return new List<PathRecord>(); // 已被局部 LCA 吸收，不再向上冒泡
                }
            }

            return free;
        }

        var leftovers = Collect(root);
        foreach (var r in leftovers)
        {
            var parts = PathRecord.SplitSegments(r.DisplayPath);
            var label = parts.Length > 0 ? parts[^1] : r.DisplayPath;
            result.Add(new WaveNode
            {
                Key = "single:" + r.NormPath,
                Label = label,
                RootPath = r.DisplayPath,
                RootParts = parts,
                IsFavorite = r.IsFavorite,
                LatestVisitUtc = r.LastVisitUtc,
                TimeLabel = r.FormatRelativeTime(),
                IsCluster = false,
                Branches = new List<PathBranch>
                {
                    new()
                    {
                        RecordId = r.Id,
                        FullPath = r.DisplayPath,
                        FullParts = parts,
                        RelativeParts = new[] { label },
                        TimeLabel = r.FormatRelativeTime(),
                        IsFavorite = r.IsFavorite,
                        LastVisitUtc = r.LastVisitUtc
                    }
                }
            });
        }

        // 左侧收藏锚点稳固置前，右侧按最近访问流淌
        return result
            .OrderByDescending(n => n.IsFavorite)
            .ThenByDescending(n => n.LatestVisitUtc)
            .ToList();
    }

    private static bool IsForbiddenContainer(string[] parts)
    {
        // 禁止将盘符根目录 (C:\ / D:\) 或 C:\Users / C:\Users\<user> 作为聚合根
        if (parts.Length <= 1) return true;
        if (parts[0].Equals("C:", StringComparison.OrdinalIgnoreCase) &&
            parts[1].Equals("Users", StringComparison.OrdinalIgnoreCase) &&
            parts.Length <= 3)
        {
            return true;
        }
        return false;
    }
}

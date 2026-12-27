using PathPilot.Core.Models;

namespace PathPilot.Core.Clustering;

/// <summary>
/// 纯拓扑「局部最小分叉 (Local LCA)」聚类器：
/// 1. 祖先自吸收（Ancestor Subsumption）：若父目录本身与其子目录同时被访问，不再生成多余的「(根目录)」假分支，
///    而是由主节点本身和顶部面包屑直接承载父目录跳转；单链父子（如 函数式编程 -> 函数式编程\doc）不构成假分叉，
///    会自然向上归并进同一个局部工作区（Notes -> 函数式编程 / doc），彻底消灭两处重复显示。
/// 2. 完全不依赖 .git / README.md 等特征文件，对代码与非代码目录 100% 通用。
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
                .Select(CreateFlatNode)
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

        // 自底向上归集：返回尚未被下层聚合的游离终点记录
        List<PathRecord> Collect(TrieNode node)
        {
            var descendantFree = new List<PathRecord>();
            foreach (var child in node.Children.Values)
            {
                descendantFree.AddRange(Collect(child));
            }

            // 祖先自吸收：若当前目录自身被访问过，且它下面已有真实子目录游离终点：
            // 不把“自身”当成独立分支（彻底消除“(根目录)”与单链假分叉），但继承自身的最新访问时间与收藏态。
            var selfRec = node.Records.OrderByDescending(r => r.LastVisitUtc).FirstOrDefault();
            if (descendantFree.Count == 0)
            {
                // 若子节点已全部自成聚合块，且当前节点自身有独立访问记录：
                // 仅当当前节点本身是终端叶子（无子聚合吸收）或用户收藏时才保留；否则已被子聚合面包屑覆盖
                return selfRec != null && node.Children.Count == 0
                    ? new List<PathRecord> { selfRec }
                    : new List<PathRecord>();
            }

            if (selfRec != null)
            {
                // 把父目录自身的新鲜度/收藏态温和反映到最近活跃的子节点（不破坏子路径本身）
                var latestChild = descendantFree.OrderByDescending(r => r.LastVisitUtc).First();
                if (selfRec.LastVisitUtc > latestChild.LastVisitUtc)
                {
                    // 用副本更新排序时间戳，不修改原始 DB 实体
                    var idx = descendantFree.IndexOf(latestChild);
                    descendantFree[idx] = CloneWithFreshness(latestChild, selfRec.LastVisitUtc, latestChild.IsFavorite || selfRec.IsFavorite);
                }
                else if (selfRec.IsFavorite && !latestChild.IsFavorite)
                {
                    var idx = descendantFree.IndexOf(latestChild);
                    descendantFree[idx] = CloneWithFreshness(latestChild, latestChild.LastVisitUtc, true);
                }
            }

            // 只有真正存在 >= 2 条不同子分支时，才在当前局部 LCA 处形成聚合节点
            if (descendantFree.Count >= 2 && !IsForbiddenContainer(node.Parts))
            {
                var maxDist = descendantFree.Max(r => PathRecord.SplitSegments(r.DisplayPath).Length - node.Parts.Length);
                if (maxDist <= MaxBranchDistance)
                {
                    var sorted = descendantFree.OrderByDescending(r => r.LastVisitUtc).ToList();
                    var rootPath = PathRecord.JoinSegments(node.Parts);
                    var anyFav = sorted.Any(r => r.IsFavorite) || (selfRec?.IsFavorite ?? false);
                    var latestTime = selfRec != null && selfRec.LastVisitUtc > sorted[0].LastVisitUtc
                        ? selfRec.LastVisitUtc
                        : sorted[0].LastVisitUtc;

                    result.Add(new WaveNode
                    {
                        Key = "cluster:" + PathRecord.Normalize(rootPath),
                        Label = node.Part,
                        RootPath = rootPath,
                        RootParts = node.Parts,
                        IsFavorite = anyFav,
                        LatestVisitUtc = latestTime,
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
                                RelativeParts = rel,
                                IsRootSelf = false,
                                TimeLabel = r.FormatRelativeTime(),
                                IsFavorite = r.IsFavorite,
                                LastVisitUtc = r.LastVisitUtc
                            };
                        }).ToList()
                    });
                    return new List<PathRecord>(); // 已被局部 LCA 吸收，不再向上冒泡
                }
            }

            return descendantFree;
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

        return result
            .OrderByDescending(n => n.IsFavorite)
            .ThenByDescending(n => n.LatestVisitUtc)
            .ToList();
    }

    private static WaveNode CreateFlatNode(PathRecord r)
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
    }

    private static PathRecord CloneWithFreshness(PathRecord src, DateTimeOffset lastVisit, bool isFav) => new()
    {
        Id = src.Id,
        DisplayPath = src.DisplayPath,
        NormPath = src.NormPath,
        FirstVisitUtc = src.FirstVisitUtc,
        LastVisitUtc = lastVisit,
        VisitCount = src.VisitCount,
        TotalDwellMs = src.TotalDwellMs,
        IsFavorite = isFav,
        IsDeleted = src.IsDeleted
    };

    private static bool IsForbiddenContainer(string[] parts)
    {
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

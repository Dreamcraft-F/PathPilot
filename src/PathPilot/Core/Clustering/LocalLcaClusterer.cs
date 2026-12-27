using PathPilot.Core.Models;
using PathPilot.Core.Search;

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

    public List<WaveNode> BuildNodes(
        IEnumerable<PathRecord> validRecords,
        string? searchQuery = null,
        IEnumerable<PathRecord>? missingFavorites = null)
    {
        var active = validRecords.Where(r => !r.IsDeleted && !string.IsNullOrWhiteSpace(r.DisplayPath)).ToList();
        var missingFavList = (missingFavorites ?? Enumerable.Empty<PathRecord>())
            .Where(r => !r.IsDeleted && !string.IsNullOrWhiteSpace(r.DisplayPath))
            .ToList();
        var q = (searchQuery ?? string.Empty).Trim();

        // 盲打穿透模式：英文 + 中文拼音全拼/首字母全量模糊筛选（不合并层级，直达任意目录）
        if (!string.IsNullOrEmpty(q))
        {
            var matchedValid = active
                .Where(r => PinyinMatcher.IsMatch(r.DisplayPath, q))
                .OrderByDescending(r => r.IsFavorite)
                .ThenByDescending(r => r.LastVisitUtc)
                .Select(r => CreateFlatNode(r, isMissing: false));

            var matchedMissing = missingFavList
                .Where(r => PinyinMatcher.IsMatch(r.DisplayPath, q))
                .OrderByDescending(r => r.LastVisitUtc)
                .Select(r => CreateFlatNode(r, isMissing: true));

            return matchedValid.Concat(matchedMissing).ToList();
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

        // 自底向上归集：每个游离项携带自身原始记录，以及向上吸收的祖先元信息（绝不篡改子分支的收藏态与时间戳）
        List<FreeItem> Collect(TrieNode node)
        {
            var descendantFree = new List<FreeItem>();
            foreach (var child in node.Children.Values)
            {
                descendantFree.AddRange(Collect(child));
            }

            var selfRec = node.Records.OrderByDescending(r => r.LastVisitUtc).FirstOrDefault();
            if (descendantFree.Count == 0)
            {
                // 若子节点已全部自成聚合块，仅当当前节点本身是终端叶子或用户明确收藏时保留，绝不吞掉已收藏父目录
                return selfRec != null && (node.Children.Count == 0 || selfRec.IsFavorite)
                    ? new List<FreeItem> { FreeItem.FromRecord(selfRec) }
                    : new List<FreeItem>();
            }

            // 只有存在 >= 2 条距离 <= MaxBranchDistance 的近邻子支脉时，在当前局部 LCA 处形成聚合块；
            // 超深游离孤点（dist > MaxBranchDistance）单独继续向上冒泡，绝不拖垮或炸毁同级兄弟的正常聚类
            if (descendantFree.Count >= 2 && !IsForbiddenContainer(node.Parts))
            {
                var near = new List<FreeItem>();
                var far = new List<FreeItem>();
                foreach (var item in descendantFree)
                {
                    var dist = PathRecord.SplitSegments(item.Record.DisplayPath).Length - node.Parts.Length;
                    if (dist <= MaxBranchDistance) near.Add(item);
                    else far.Add(item);
                }

                if (near.Count >= 2)
                {
                    var sorted = near.OrderByDescending(i => i.EffectiveLatestUtc).ToList();
                    var rootPath = PathRecord.JoinSegments(node.Parts);
                    var anyFav = sorted.Any(i => i.EffectiveIsFavorite) || (selfRec?.IsFavorite ?? false);
                    var latestTime = sorted[0].EffectiveLatestUtc;
                    var timeLabelSource = sorted[0].Record;
                    if (selfRec != null && selfRec.LastVisitUtc > latestTime)
                    {
                        latestTime = selfRec.LastVisitUtc;
                        timeLabelSource = selfRec;
                    }

                    var subsumedIds = new List<string>();
                    if (selfRec != null) subsumedIds.Add(selfRec.Id);
                    foreach (var item in sorted)
                    {
                        subsumedIds.AddRange(item.SubsumedIds);
                    }

                    result.Add(new WaveNode
                    {
                        Key = "cluster:" + PathRecord.Normalize(rootPath),
                        Label = node.Part,
                        RootPath = rootPath,
                        RootParts = node.Parts,
                        IsFavorite = anyFav,
                        LatestVisitUtc = latestTime,
                        TimeLabel = timeLabelSource.FormatRelativeTime(),
                        IsCluster = true,
                        SubsumedRecordIds = subsumedIds.Distinct().ToList(),
                        Branches = sorted.Select(i =>
                        {
                            var r = i.Record;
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

                    return far; // 近邻子集已被局部 LCA 吸收，超深孤点继续向上冒泡
                }
            }

            // 未在本层形成聚合：若当前节点自身也被访问过，把新鲜度/收藏态/RecordId 挂接到最近子项的元数据中
            // （绝不修改子记录本身的 IsFavorite 或 LastVisitUtc）
            if (selfRec != null)
            {
                var bestIdx = 0;
                for (var i = 1; i < descendantFree.Count; i++)
                {
                    if (descendantFree[i].EffectiveLatestUtc > descendantFree[bestIdx].EffectiveLatestUtc)
                        bestIdx = i;
                }
                descendantFree[bestIdx] = descendantFree[bestIdx].WithSubsumedAncestor(selfRec);
            }

            return descendantFree;
        }

        var leftovers = Collect(root);
        foreach (var item in leftovers)
        {
            var r = item.Record;
            var parts = PathRecord.SplitSegments(r.DisplayPath);
            var label = parts.Length > 0 ? parts[^1] : r.DisplayPath;
            result.Add(new WaveNode
            {
                Key = "single:" + r.NormPath,
                Label = label,
                RootPath = r.DisplayPath,
                RootParts = parts,
                IsFavorite = item.EffectiveIsFavorite,
                LatestVisitUtc = item.EffectiveLatestUtc,
                TimeLabel = FormatRelativeTime(item.EffectiveLatestUtc),
                IsCluster = false,
                SubsumedRecordIds = item.SubsumedIds,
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

        // 失效的收藏路径不参与 Local LCA 聚合（绝不拖累有效新路径合并），独立以失效态展示供用户手动 Delete 移除
        foreach (var mf in missingFavList)
        {
            result.Add(CreateFlatNode(mf, isMissing: true));
        }

        return result
            .OrderBy(n => n.IsMissing)          // 有效节点优先，失效收藏排后不抢主视觉
            .ThenByDescending(n => n.IsFavorite)
            .ThenByDescending(n => n.LatestVisitUtc)
            .ToList();
    }

    private sealed class FreeItem
    {
        public required PathRecord Record { get; init; }
        public DateTimeOffset EffectiveLatestUtc { get; init; }
        public bool EffectiveIsFavorite { get; init; }
        public IReadOnlyList<string> SubsumedIds { get; init; } = Array.Empty<string>();

        public static FreeItem FromRecord(PathRecord r) => new()
        {
            Record = r,
            EffectiveLatestUtc = r.LastVisitUtc,
            EffectiveIsFavorite = r.IsFavorite
        };

        public FreeItem WithSubsumedAncestor(PathRecord ancestor)
        {
            var ids = new List<string>(SubsumedIds.Count + 1);
            ids.AddRange(SubsumedIds);
            ids.Add(ancestor.Id);
            return new FreeItem
            {
                Record = Record,
                EffectiveLatestUtc = ancestor.LastVisitUtc > EffectiveLatestUtc ? ancestor.LastVisitUtc : EffectiveLatestUtc,
                EffectiveIsFavorite = EffectiveIsFavorite || ancestor.IsFavorite,
                SubsumedIds = ids
            };
        }
    }

    private static string FormatRelativeTime(DateTimeOffset utc)
    {
        var diff = DateTimeOffset.UtcNow - utc;
        if (diff.TotalMinutes < 2) return "刚刚";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes}m";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours}h";
        if (diff.TotalDays < 2) return "昨天";
        return utc.ToLocalTime().ToString("MM-dd");
    }

    private static WaveNode CreateFlatNode(PathRecord r, bool isMissing = false)
    {
        var parts = PathRecord.SplitSegments(r.DisplayPath);
        var label = parts.Length > 0 ? parts[^1] : r.DisplayPath;
        return new WaveNode
        {
            Key = (isMissing ? "missing:" : "flat:") + r.NormPath,
            Label = label,
            RootPath = r.DisplayPath,
            RootParts = parts,
            IsFavorite = r.IsFavorite,
            LatestVisitUtc = r.LastVisitUtc,
            TimeLabel = isMissing ? "已失效" : r.FormatRelativeTime(),
            IsCluster = false,
            IsMissing = isMissing,
            Branches = new List<PathBranch>
            {
                new()
                {
                    RecordId = r.Id,
                    FullPath = r.DisplayPath,
                    FullParts = parts,
                    RelativeParts = new[] { label },
                    TimeLabel = isMissing ? "已失效" : r.FormatRelativeTime(),
                    IsFavorite = r.IsFavorite,
                    LastVisitUtc = r.LastVisitUtc
                }
            }
        };
    }

    private static bool IsForbiddenContainer(string[] parts)
    {
        if (parts.Length <= 1) return true;
        // 禁止在 UNC 共享根（\\server\share）直接无脑大聚合
        if (parts[0].StartsWith(@"\\", StringComparison.Ordinal) && parts.Length <= 2)
        {
            return true;
        }
        if (parts[0].Equals("C:", StringComparison.OrdinalIgnoreCase) &&
            parts[1].Equals("Users", StringComparison.OrdinalIgnoreCase) &&
            parts.Length <= 3)
        {
            return true;
        }
        return false;
    }
}

namespace PathPilot.Core.Models;

/// <summary>
/// 聚合节点下的一条活跃子支脉。
/// </summary>
public sealed class PathBranch
{
    public required string RecordId { get; init; }
    public required string FullPath { get; init; }
    public required string[] FullParts { get; init; }
    public required string[] RelativeParts { get; init; }
    public bool IsRootSelf { get; init; }
    public required string TimeLabel { get; init; }
    public bool IsFavorite { get; init; }
    public DateTimeOffset LastVisitUtc { get; init; }
}

/// <summary>
/// 一级光波上呈现的焦点节点（单终点或 Local LCA 聚合节点）。
/// </summary>
public sealed class WaveNode
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public required string RootPath { get; init; }
    public required string[] RootParts { get; init; }
    public bool IsFavorite { get; init; }
    public DateTimeOffset LatestVisitUtc { get; init; }
    public required string TimeLabel { get; init; }
    public bool IsCluster { get; init; }
    public bool IsMissing { get; init; }
    public required List<PathBranch> Branches { get; init; }

    /// <summary>
    /// 被祖先自吸收（Ancestor Subsumption）归并进本节点的父目录记录 ID 列表，
    /// 确保右键取消收藏等操作同步更新被吸收的父目录，彻底杜绝僵尸收藏。
    /// </summary>
    public IReadOnlyList<string> SubsumedRecordIds { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 返回与本节点关联的全部持久化记录 ID（含子支脉与被吸收的祖先目录）。
    /// </summary>
    public IEnumerable<string> GetAllRecordIds() =>
        SubsumedRecordIds
            .Concat(Branches.Select(b => b.RecordId))
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct();
}

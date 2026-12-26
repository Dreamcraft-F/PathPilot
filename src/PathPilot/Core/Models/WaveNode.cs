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
    public required List<PathBranch> Branches { get; init; }
}

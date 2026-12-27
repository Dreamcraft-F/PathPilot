using PathPilot.Core.Models;

namespace PathPilot.Core.Deletion;

public enum DeleteTargetKind
{
    None,
    SingleRecord,
    ClusterRoot,
    BranchSegment,
    BlockedUpstreamBreadcrumb
}

public sealed record DeleteResolution(
    DeleteTargetKind Kind,
    string? TargetPrefix,
    string? DisplayLabel,
    string? FeedbackMessage);

/// <summary>
/// 4 场景精准 Delete 键删除解析器（无撤回、防误杀）：
/// 1. 单终点主节点 → 软删该条记录；
/// 2. 聚合主节点（如 Notes）→ 级联软删该聚合根及其全部子支脉；
/// 3. 支脉中的某一段（如 函数式编程/doc 中的 doc 或 函数式编程）→ 按该段前缀精准软删；
/// 4. 上方空气面包屑中的上游父目录（如 D: / Workspace）→ 严格禁止删除，防止误清整盘或整工作区。
/// </summary>
public static class DeleteTargetResolver
{
    public static DeleteResolution Resolve(
        WaveNode? activeMainNode,
        string? hoveredSubKind,
        string? hoveredSubPath,
        string? hoveredSubLabel)
    {
        // 情况 4：悬停在上方空气面包屑（上游父目录）→ 禁止删除
        if (hoveredSubKind == "crumb")
        {
            return new DeleteResolution(
                DeleteTargetKind.BlockedUpstreamBreadcrumb,
                null,
                hoveredSubLabel,
                "上游路径仅用于导航，不支持删除");
        }

        // 情况 3：悬停在具体支脉的某一段 → 按该段路径前缀精准软删
        if (hoveredSubKind == "branch" && !string.IsNullOrWhiteSpace(hoveredSubPath))
        {
            return new DeleteResolution(
                DeleteTargetKind.BranchSegment,
                hoveredSubPath,
                hoveredSubLabel ?? hoveredSubPath,
                $"已移除支脉「{hoveredSubLabel}」");
        }

        // 情况 1 & 2：悬停在一级光波主节点本身
        if (activeMainNode != null)
        {
            if (activeMainNode.IsCluster)
            {
                return new DeleteResolution(
                    DeleteTargetKind.ClusterRoot,
                    activeMainNode.RootPath,
                    activeMainNode.Label,
                    $"已移除分组「{activeMainNode.Label}」及其子路径");
            }

            return new DeleteResolution(
                DeleteTargetKind.SingleRecord,
                activeMainNode.RootPath,
                activeMainNode.Label,
                $"已移除「{activeMainNode.Label}」");
        }

        return new DeleteResolution(DeleteTargetKind.None, null, null, null);
    }
}

using System.IO;
using PathPilot.Core.Clustering;
using PathPilot.Core.Deletion;
using PathPilot.Core.Dwell;
using PathPilot.Core.Filtering;
using PathPilot.Core.Models;
using PathPilot.Core.Search;
using PathPilot.Core.Validation;
using PathPilot.Overlay;
using PathPilot.Overlay.FluidWave;
using PathPilot.Platform;
using PathPilot.Storage;
using SkiaSharp;
using Xunit;

namespace PathPilot.Tests;

/// <summary>
/// 独立对抗性 QA 测试集：覆盖真实文件系统变更（移动/重命名/删除/重建/嵌套移动）、
/// Delete 键多场景、收藏保护与一致性、UNC/特殊字符路径、Local LCA 聚类边界、
/// 拼音盲打搜索、拖放归档服务与 FluidWaveRenderer 交互状态机。
///
/// 约定：
/// - 所有磁盘与 SQLite 测试均在独立临时目录中执行并彻底清理，绝不触碰 %LOCALAPPDATA%\PathPilot；
/// - 标有 [BugRepro] 注释的用例均按「正确产品预期」断言，当前应失败，修复对应缺陷后作为回归验收基准。
/// </summary>
public sealed class IndependentQaTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly List<PathRepository> _reposToDispose = new();

    public IndependentQaTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), $"PathPilot_QA_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_sandboxRoot);
    }

    public void Dispose()
    {
        foreach (var repo in _reposToDispose)
        {
            try { repo.Dispose(); } catch { }
        }
        try
        {
            if (Directory.Exists(_sandboxRoot))
            {
                Directory.Delete(_sandboxRoot, recursive: true);
            }
        }
        catch { }
    }

    private PathRepository CreateIsolatedRepo(string name = "qa.db")
    {
        var dbPath = Path.Combine(_sandboxRoot, $"{Guid.NewGuid():N}_{name}");
        var repo = new PathRepository(dbPath);
        repo.Initialize();
        _reposToDispose.Add(repo);
        return repo;
    }

    private string CreateDir(params string[] relativeParts)
    {
        var full = Path.Combine(new[] { _sandboxRoot }.Concat(relativeParts).ToArray());
        Directory.CreateDirectory(full);
        return full;
    }

    private static PathRecord MakeRecord(string path, int minutesAgo = 0, bool fav = false, string? id = null) => new()
    {
        Id = id ?? Guid.NewGuid().ToString("N"),
        DisplayPath = PathRecord.CleanDisplay(path),
        NormPath = PathRecord.Normalize(path),
        LastVisitUtc = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
        IsFavorite = fav
    };

    // =========================================================================
    // 1. 真实文件系统生命周期（移动 / 重命名 / 删除 / 重建 / 嵌套移动）
    // =========================================================================

    [Fact]
    public void Lifecycle_DeleteAndRecreateFolder_NormalRecordPrunedThenRejoinsCluster()
    {
        var repo = CreateIsolatedRepo();
        var checker = new PathExistenceChecker();
        var clusterer = new LocalLcaClusterer();

        var dirA = CreateDir("Work", "Notes", "Alpha");
        var dirB = CreateDir("Work", "Notes", "Beta");

        repo.UpsertVisit(dirA, visitTime: DateTimeOffset.UtcNow.AddMinutes(-2));
        repo.UpsertVisit(dirB, visitTime: DateTimeOffset.UtcNow.AddMinutes(-1));

        // 初始：正常聚合成 Notes
        var eval1 = checker.Evaluate(repo.GetActiveRecords());
        var nodes1 = clusterer.BuildNodes(eval1.ValidRecords, missingFavorites: eval1.MissingFavorites);
        var cluster1 = Assert.Single(nodes1);
        Assert.True(cluster1.IsCluster);
        Assert.Equal("Notes", cluster1.Label);
        Assert.Equal(2, cluster1.Branches.Count);

        // 删除 Alpha：校验后应从聚类剥离，仅剩 Beta 单节点
        Directory.Delete(dirA, recursive: true);
        var eval2 = checker.Evaluate(repo.GetActiveRecords());
        Assert.Single(eval2.MissingNonFavorites);
        foreach (var dead in eval2.MissingNonFavorites)
            repo.SoftDeleteByPrefix(dead.DisplayPath);

        var nodes2 = clusterer.BuildNodes(eval2.ValidRecords, missingFavorites: eval2.MissingFavorites);
        var single2 = Assert.Single(nodes2);
        Assert.False(single2.IsCluster);
        Assert.Equal("Beta", single2.Label);

        // 原路径重建并重新访问 Alpha：必须复活并重新合入 Notes 聚类
        Directory.CreateDirectory(dirA);
        repo.UpsertVisit(dirA, visitTime: DateTimeOffset.UtcNow);
        var eval3 = checker.Evaluate(repo.GetActiveRecords());
        var nodes3 = clusterer.BuildNodes(eval3.ValidRecords, missingFavorites: eval3.MissingFavorites);
        var cluster3 = Assert.Single(nodes3);
        Assert.True(cluster3.IsCluster);
        Assert.Equal(2, cluster3.Branches.Count);
    }

    [Fact]
    public void Lifecycle_FavoriteDeletedAndRecreated_RecoversWithoutPollutingValidCluster()
    {
        var repo = CreateIsolatedRepo();
        var checker = new PathExistenceChecker();
        var clusterer = new LocalLcaClusterer();

        var dirFav = CreateDir("Proj", "Docs", "Spec");
        var dirLive1 = CreateDir("Proj", "Docs", "Api");
        var dirLive2 = CreateDir("Proj", "Docs", "Guide");

        var favRec = repo.UpsertVisit(dirFav, visitTime: DateTimeOffset.UtcNow.AddMinutes(-3));
        repo.SetFavoriteByIds(new[] { favRec.Id }, true);
        repo.UpsertVisit(dirLive1, visitTime: DateTimeOffset.UtcNow.AddMinutes(-2));
        repo.UpsertVisit(dirLive2, visitTime: DateTimeOffset.UtcNow.AddMinutes(-1));

        // 删除已收藏的 Spec 目录
        Directory.Delete(dirFav, recursive: true);

        var eval = checker.Evaluate(repo.GetActiveRecords());
        Assert.Equal(2, eval.ValidRecords.Count);
        Assert.Single(eval.MissingFavorites);
        Assert.Empty(eval.MissingNonFavorites);

        var nodes = clusterer.BuildNodes(eval.ValidRecords, missingFavorites: eval.MissingFavorites);
        Assert.Equal(2, nodes.Count);

        // 有效节点排前且聚合成 Docs；失效收藏独立排后，不污染聚合
        Assert.False(nodes[0].IsMissing);
        Assert.True(nodes[0].IsCluster);
        Assert.Equal("Docs", nodes[0].Label);
        Assert.Equal(2, nodes[0].Branches.Count);

        Assert.True(nodes[1].IsMissing);
        Assert.True(nodes[1].IsFavorite);
        Assert.Equal("Spec", nodes[1].Label);
        Assert.Equal("已失效", nodes[1].TimeLabel);

        // 之后磁盘上恢复 Spec 目录：再次校验自动恢复正常并合回 Docs 聚合
        Directory.CreateDirectory(dirFav);
        var evalRecovered = checker.Evaluate(repo.GetActiveRecords());
        Assert.Empty(evalRecovered.MissingFavorites);
        Assert.Equal(3, evalRecovered.ValidRecords.Count);

        var nodesRecovered = clusterer.BuildNodes(evalRecovered.ValidRecords, missingFavorites: evalRecovered.MissingFavorites);
        var clusterRecovered = Assert.Single(nodesRecovered);
        Assert.True(clusterRecovered.IsCluster);
        Assert.True(clusterRecovered.IsFavorite);
        Assert.Equal(3, clusterRecovered.Branches.Count);
    }

    [Fact]
    public void Lifecycle_RenameFolder_OldPathDisappearsAndNewPathMergesWithSibling()
    {
        var repo = CreateIsolatedRepo();
        var checker = new PathExistenceChecker();
        var clusterer = new LocalLcaClusterer();

        var oldDir = CreateDir("Study", "Math", "Chapter1");
        var siblingDir = CreateDir("Study", "Math", "Chapter2");
        var newDir = Path.Combine(_sandboxRoot, "Study", "Math", "Chapter1_Renamed");

        repo.UpsertVisit(oldDir, visitTime: DateTimeOffset.UtcNow.AddMinutes(-2));
        repo.UpsertVisit(siblingDir, visitTime: DateTimeOffset.UtcNow.AddMinutes(-1));

        Directory.Move(oldDir, newDir);
        repo.UpsertVisit(newDir, visitTime: DateTimeOffset.UtcNow);

        var eval = checker.Evaluate(repo.GetActiveRecords());
        Assert.Single(eval.MissingNonFavorites, r => r.NormPath == PathRecord.Normalize(oldDir));
        foreach (var dead in eval.MissingNonFavorites)
            repo.SoftDeleteByPrefix(dead.DisplayPath);

        var nodes = clusterer.BuildNodes(eval.ValidRecords, missingFavorites: eval.MissingFavorites);
        var math = Assert.Single(nodes);
        Assert.True(math.IsCluster);
        Assert.Equal(2, math.Branches.Count);
        Assert.Contains(math.Branches, b => b.FullPath.EndsWith("Chapter1_Renamed", StringComparison.Ordinal));
        Assert.DoesNotContain(math.Branches, b => b.FullPath.EndsWith("Chapter1", StringComparison.Ordinal));
    }

    [Fact]
    public void BugRepro_PruneMissingDirectories_MustNotDeleteUncOrNetworkPaths()
    {
        // [BugRepro - P1] PathRepository.PruneMissingDirectories() 直接调用 Directory.Exists，
        // 绕过 PathExistenceChecker 的本地固定盘检查，导致离线 SMB/UNC 共享目录被误删。
        var repo = CreateIsolatedRepo();
        var missingLocal = Path.Combine(_sandboxRoot, "DefinitelyMissingLocalDir");
        var offlineUnc = @"\\nonexistent-qa-nas-01\team-share\docs";

        repo.UpsertVisit(missingLocal);
        repo.UpsertVisit(offlineUnc);

        repo.PruneMissingDirectories();

        var remaining = repo.GetActiveRecords();
        Assert.DoesNotContain(remaining, r => r.NormPath == PathRecord.Normalize(missingLocal));
        Assert.Contains(remaining, r => r.NormPath == PathRecord.Normalize(offlineUnc));
    }

    // =========================================================================
    // 2. Local LCA 聚类器核心逻辑漏洞与盲点
    // =========================================================================

    [Fact]
    public void BugRepro_Clusterer_MustNotDropFavoritedParentWhenChildrenFormCluster()
    {
        // [BugRepro - P0/P1] LocalLcaClusterer.cs:88-96：
        // 注释声称「仅当当前节点本身是终端叶子或用户收藏时才保留」，但代码漏写 `|| selfRec.IsFavorite`，
        // 导致父目录被收藏（且刚刚访问）时，只要下方子目录自成聚合块，该收藏父目录便彻底从光波消失！
        var clusterer = new LocalLcaClusterer();
        var records = new[]
        {
            MakeRecord(@"D:\Workspace\Notes", minutesAgo: 0, fav: true),
            MakeRecord(@"D:\Workspace\Notes\Design\PatternA", minutesAgo: 300, fav: false),
            MakeRecord(@"D:\Workspace\Notes\Design\PatternB", minutesAgo: 310, fav: false)
        };

        var nodes = clusterer.BuildNodes(records);

        Assert.Contains(nodes, n =>
            n.IsFavorite &&
            string.Equals(PathRecord.Normalize(n.RootPath), @"d:\workspace\notes", StringComparison.Ordinal));
    }

    [Fact]
    public void BugRepro_Clusterer_FavoriteSubsumedParent_CanNeverBeUnfavoritedViaBranchRecordIds()
    {
        // [BugRepro - P0/P1] LocalLcaClusterer 祖先自吸收将父目录的 IsFavorite 嫁接到子分支/聚合节点，
        // 但父目录的 RecordId 不在 WaveNode.Branches 中；当用户在 UI 右键取消收藏时，
        // App.OnFavoriteToggleRequested 仅调用 SetFavoriteByIds(node.Branches.Select(b => b.RecordId), false)，
        // 父目录在数据库中仍保持 IsFavorite=1，刷新后变成永远无法取消的「僵尸收藏」！
        var repo = CreateIsolatedRepo();
        var clusterer = new LocalLcaClusterer();

        var parentRec = repo.UpsertVisit(@"D:\Workspace\Notes", visitTime: DateTimeOffset.UtcNow.AddMinutes(-1));
        repo.SetFavoriteByIds(new[] { parentRec.Id }, true);
        repo.UpsertVisit(@"D:\Workspace\Notes\Design", visitTime: DateTimeOffset.UtcNow.AddMinutes(-5));
        repo.UpsertVisit(@"D:\Workspace\Notes\Java", visitTime: DateTimeOffset.UtcNow.AddMinutes(-6));

        var nodesBefore = clusterer.BuildNodes(repo.GetActiveRecords());
        var clusterBefore = Assert.Single(nodesBefore);
        Assert.True(clusterBefore.IsFavorite);

        // 模拟 App.OnFavoriteToggleRequested 的真实取消收藏操作（通过 WaveNode.GetAllRecordIds() 同步清除被吸收的父目录）
        var allIds = clusterBefore.GetAllRecordIds().ToList();
        repo.SetFavoriteByIds(allIds, false);

        var nodesAfter = clusterer.BuildNodes(repo.GetActiveRecords());
        var clusterAfter = Assert.Single(nodesAfter);
        Assert.False(clusterAfter.IsFavorite);
    }

    [Fact]
    public void Regression_DeadNonFavoriteParent_SoftDeleteByIds_MustPreserveFavoritedChild()
    {
        // [P0-1 回归] 非收藏父目录被移走/删除后，按 ID 清理普通死路径绝不能连带抹除其下的收藏子目录
        var repo = CreateIsolatedRepo();
        var checker = new PathExistenceChecker();

        var parentDir = CreateDir("Clients", "ClientA");
        var favChildDir = CreateDir("Clients", "ClientA", "Contract");

        repo.UpsertVisit(parentDir, visitTime: DateTimeOffset.UtcNow.AddMinutes(-2));
        var favChild = repo.UpsertVisit(favChildDir, visitTime: DateTimeOffset.UtcNow.AddMinutes(-1));
        repo.SetFavoriteByIds(new[] { favChild.Id }, true);

        Directory.Delete(parentDir, recursive: true);

        var eval = checker.Evaluate(repo.GetActiveRecords());
        Assert.Single(eval.MissingNonFavorites);
        Assert.Single(eval.MissingFavorites);

        repo.SoftDeleteByIds(eval.MissingNonFavorites.Select(r => r.Id));

        var remaining = repo.GetActiveRecords();
        var kept = Assert.Single(remaining);
        Assert.Equal(favChild.Id, kept.Id);
        Assert.True(kept.IsFavorite);
    }

    [Fact]
    public void Regression_SingleRecordExactDelete_OnDriveRoot_MustNotWipeSubtree()
    {
        // [P0-2 回归] 单终点 Delete（如删单节点 D:\）走 SoftDeleteExact，绝不能级联清光整盘历史与收藏
        var repo = CreateIsolatedRepo();
        repo.UpsertVisit(@"D:\");
        var sub = repo.UpsertVisit(@"D:\Workspace\Notes");
        repo.SetFavoriteByIds(new[] { sub.Id }, true);

        var removed = repo.SoftDeleteExact(@"D:\");
        Assert.Equal(1, removed);

        var remaining = repo.GetActiveRecords();
        var kept = Assert.Single(remaining);
        Assert.Equal(sub.Id, kept.Id);
        Assert.True(kept.IsFavorite);
    }

    [Fact]
    public void BugRepro_Clusterer_SubsumingParentFreshness_MustNotFalsifyChildBranchFavoriteFlag()
    {
        // [BugRepro - P1] 当父目录被收藏而子目录未收藏时，CloneWithFreshness 直接把最近活跃子分支的
        // PathBranch.IsFavorite 篡改为 true，导致未收藏的子分支也显示为收藏状态。
        var clusterer = new LocalLcaClusterer();
        var records = new[]
        {
            MakeRecord(@"D:\Workspace\Notes", minutesAgo: 0, fav: true),
            MakeRecord(@"D:\Workspace\Notes\SubA", minutesAgo: 10, fav: false),
            MakeRecord(@"D:\Workspace\Notes\SubB", minutesAgo: 20, fav: false)
        };

        var nodes = clusterer.BuildNodes(records);
        var cluster = Assert.Single(nodes);
        Assert.All(cluster.Branches, b => Assert.False(b.IsFavorite));
    }

    [Fact]
    public void BugRepro_Clusterer_OneDeepNestedPath_MustNotShatterSiblingCluster()
    {
        // [BugRepro - P1] 真实场景：用户把 Notes 下的某个目录嵌套移动到 Notes\Archive\2026\Deep（距离 3），
        // 由于 LocalLcaClusterer.cs:117 对所有 descendantFree 取 Max > MaxBranchDistance(2)，
        // 导致原本正常聚类的 A / B / C 全部炸裂成散落单节点，破坏整个工作区聚合！
        var clusterer = new LocalLcaClusterer();
        var records = new[]
        {
            MakeRecord(@"D:\Workspace\Notes\A", minutesAgo: 1),
            MakeRecord(@"D:\Workspace\Notes\B", minutesAgo: 2),
            MakeRecord(@"D:\Workspace\Notes\C", minutesAgo: 3),
            MakeRecord(@"D:\Workspace\Notes\Archive\2026\Deep", minutesAgo: 4)
        };

        var nodes = clusterer.BuildNodes(records);

        var notesCluster = Assert.Single(nodes, n => n.IsCluster && n.Label == "Notes");
        Assert.True(notesCluster.Branches.Count >= 3);
    }

    // =========================================================================
    // 3. UNC 路径、大小写、尾斜杠与特殊字符路径规范化漏洞
    // =========================================================================

    [Fact]
    public void BugRepro_UncPath_ClusterRootPathAndDeleteMustPreserveLeadingDoubleBackslash()
    {
        // [BugRepro - P0/P1] PathRecord.SplitSegments 会剥离 UNC 前导 "\\" 而 JoinSegments 不会恢复，
        // 导致 UNC 聚合节点的 RootPath 变成无效路径 "nas\team\docs"，点击跳转失败、复制路径损坏、
        // 且按 Delete 调用 SoftDeleteByPrefix("nas\team\docs") 删除 0 条记录变成删不掉的僵尸节点！
        var repo = CreateIsolatedRepo();
        var clusterer = new LocalLcaClusterer();

        repo.UpsertVisit(@"\\nas\team\docs\spec", visitTime: DateTimeOffset.UtcNow.AddMinutes(-1));
        repo.UpsertVisit(@"\\nas\team\docs\api", visitTime: DateTimeOffset.UtcNow.AddMinutes(-2));

        var nodes = clusterer.BuildNodes(repo.GetActiveRecords());
        var cluster = Assert.Single(nodes);
        Assert.True(cluster.IsCluster);
        Assert.Equal(@"\\nas\team\docs", cluster.RootPath);

        var deleted = repo.SoftDeleteByPrefix(cluster.RootPath);
        Assert.Equal(2, deleted);
        Assert.Empty(repo.GetActiveRecords());
    }

    [Fact]
    public void BugRepro_PathRecord_CleanDisplayAndNormalize_DuplicateSlashesAndDriveRoot()
    {
        // [BugRepro - P1] CleanDisplay(@"D:\\") 返回 "D:"（丢失盘符尾斜杠，违背防坑录铁律 #3），
        // CleanDisplay(@"D:\Work\\Notes") 不折叠内部多余反斜杠，
        // Normalize(@"\\nas\share\\sub") 不折叠 UNC 内部多余反斜杠导致重复入库。
        Assert.Equal(@"D:\", PathRecord.CleanDisplay(@"D:\\"));
        Assert.Equal(@"D:\", PathRecord.CleanDisplay(@"D://"));
        Assert.Equal(@"D:\Work\Notes", PathRecord.CleanDisplay(@"D:\Work\\Notes"));
        Assert.Equal(@"\\nas\share\sub", PathRecord.Normalize(@"\\nas\share\\sub"));
    }

    [Fact]
    public void PathRepository_SpecialCharactersInFolderName_LikeWildcardsEscapedSafely()
    {
        var repo = CreateIsolatedRepo();
        repo.UpsertVisit(@"D:\Work\100%_test!a");
        repo.UpsertVisit(@"D:\Work\100%_test!a\sub'1#hash");
        repo.UpsertVisit(@"D:\Work\100x_test!a\keep");
        repo.UpsertVisit(@"D:\Work\100%Xtest!a\keep2");

        var deleted = repo.SoftDeleteByPrefix(@"D:\Work\100%_test!a");
        Assert.Equal(2, deleted);

        var remaining = repo.GetActiveRecords();
        Assert.Equal(2, remaining.Count);
        Assert.Contains(remaining, r => r.DisplayPath == @"D:\Work\100x_test!a\keep");
        Assert.Contains(remaining, r => r.DisplayPath == @"D:\Work\100%Xtest!a\keep2");
    }

    [Fact]
    public void PathRepository_CaseOnlyFolderRename_UpdatesDisplayPathWithoutDuplicateRow()
    {
        var repo = CreateIsolatedRepo();
        var r1 = repo.UpsertVisit(@"D:\Workspace\myproject", initialDwellMs: 1500);
        var r2 = repo.UpsertVisit(@"D:\Workspace\MyProject", initialDwellMs: 2000);

        Assert.Equal(r1.Id, r2.Id);
        Assert.Equal(@"D:\Workspace\MyProject", r2.DisplayPath);
        Assert.Equal(2, r2.VisitCount);
        Assert.Equal(3500, r2.TotalDwellMs);
        Assert.Single(repo.GetActiveRecords());
    }

    [Fact]
    public void BugRepro_PathFilter_MustExcludeNonCDriveRecycleBinSystemVolumeAndBareUncServer()
    {
        // [BugRepro - P2] PathFilter 仅硬编码排除 c:\$recycle.bin 与 c:\system volume information，
        // 放行了 D:\$RECYCLE.BIN 与 E:\System Volume Information，且放行了无效的纯服务器名 "\\server"。
        var filter = new PathFilter();
        Assert.True(filter.ShouldExclude(@"D:\$RECYCLE.BIN"));
        Assert.True(filter.ShouldExclude(@"E:\System Volume Information"));
        Assert.True(filter.ShouldExclude(@"\\fileserver"));
    }

    // =========================================================================
    // 4. Delete 键 4 场景解析器与防误杀验证
    // =========================================================================

    [Fact]
    public void DeleteTargetResolver_AllFourScenarios_ResolveCorrectly()
    {
        var cluster = new WaveNode
        {
            Key = "cluster:d:\\workspace\\notes",
            Label = "Notes",
            RootPath = @"D:\Workspace\Notes",
            RootParts = new[] { "D:", "Workspace", "Notes" },
            TimeLabel = "刚刚",
            IsCluster = true,
            Branches = new List<PathBranch>()
        };
        var single = new WaveNode
        {
            Key = "single:d:\\workspace\\demo",
            Label = "demo",
            RootPath = @"D:\Workspace\demo",
            RootParts = new[] { "D:", "Workspace", "demo" },
            TimeLabel = "刚刚",
            IsCluster = false,
            Branches = new List<PathBranch>()
        };

        // 场景 4：悬停上游面包屑 -> 严格禁止删除
        var blocked = DeleteTargetResolver.Resolve(cluster, "crumb", @"D:\Workspace", "Workspace");
        Assert.Equal(DeleteTargetKind.BlockedUpstreamBreadcrumb, blocked.Kind);
        Assert.Null(blocked.TargetPrefix);

        // 场景 3：悬停支脉段 -> 按该段前缀精准软删
        var branch = DeleteTargetResolver.Resolve(cluster, "branch", @"D:\Workspace\Notes\函数式编程", "函数式编程");
        Assert.Equal(DeleteTargetKind.BranchSegment, branch.Kind);
        Assert.Equal(@"D:\Workspace\Notes\函数式编程", branch.TargetPrefix);

        // 场景 2：悬停聚合主节点 -> 级联软删整块
        var clusterDel = DeleteTargetResolver.Resolve(cluster, null, null, null);
        Assert.Equal(DeleteTargetKind.ClusterRoot, clusterDel.Kind);
        Assert.Equal(@"D:\Workspace\Notes", clusterDel.TargetPrefix);

        // 场景 1：悬停单终点主节点 -> 单条软删
        var singleDel = DeleteTargetResolver.Resolve(single, null, null, null);
        Assert.Equal(DeleteTargetKind.SingleRecord, singleDel.Kind);
        Assert.Equal(@"D:\Workspace\demo", singleDel.TargetPrefix);

        // 无目标 -> None
        var none = DeleteTargetResolver.Resolve(null, null, null, null);
        Assert.Equal(DeleteTargetKind.None, none.Kind);
    }

    // =========================================================================
    // 5. 拼音与中英文盲打搜索边界
    // =========================================================================

    [Fact]
    public void PinyinMatcher_StandardGb2312Level1FullAndInitials_Work()
    {
        Assert.True(PinyinMatcher.IsMatch(@"D:\Workspace\Notes\设计模式", "sjms"));
        Assert.True(PinyinMatcher.IsMatch(@"D:\Workspace\Notes\设计模式", "sheji"));
        Assert.True(PinyinMatcher.IsMatch(@"D:\资料\高数\第三章\习题", "gs"));
        Assert.True(PinyinMatcher.IsMatch(@"D:\Workspace\Notes\函数式编程", "hssbc"));
        Assert.True(PinyinMatcher.IsMatch(@"D:\Workspace\Notes\javaWeb黑马", "heima"));
        Assert.True(PinyinMatcher.IsMatch(@"D:\Workspace\Notes\javaWeb黑马", "hm"));
        Assert.False(PinyinMatcher.IsMatch(@"D:\Workspace\Notes\设计模式", "zzzz"));
    }

    [Fact]
    public void BugRepro_PinyinMatcher_ForwardSlashAndMultiTokenAndCommonLevel2Chars()
    {
        // [BugRepro - P1/P2]
        // 1. UI 支脉以 " / " 展示（如 "函数式编程 / doc"），用户自然输入 "docs/design" 或 "hssbc/doc" 却返回 0 命中；
        // 2. 用户盲打空格分隔父子关键词 "notes sjms" 无法匹配；
        // 3. 注释声称含「常用高频二级字补充」，但代码实际未实现，常见二级字目录（如 "哔哩哔哩" / "鑫源" / "睿智"）完全无法拼音搜索。
        Assert.True(PinyinMatcher.IsMatch(@"D:\Workspace\Pathpilot\docs\design", "docs/design"));
        Assert.True(PinyinMatcher.IsMatch(@"D:\Workspace\Notes\设计模式", "notes sjms"));
        Assert.True(PinyinMatcher.IsMatch(@"D:\Downloads\哔哩哔哩", "blbl"));
        Assert.True(PinyinMatcher.IsMatch(@"D:\Projects\鑫源财务", "xycw"));
    }

    // =========================================================================
    // 6. 文件拖放归档服务 FileArchiveService 边界与数据安全
    // =========================================================================

    [Fact]
    public async Task FileArchiveService_DuplicateName_AutoRenamesWithoutOverwrite()
    {
        var srcDir = CreateDir("DropSrc");
        var dstDir = CreateDir("DropDst");
        var srcFile = Path.Combine(srcDir, "notes.md");
        var existingDst = Path.Combine(dstDir, "notes.md");
        File.WriteAllText(srcFile, "NEW_CONTENT");
        File.WriteAllText(existingDst, "ORIGINAL_CONTENT");

        var svc = new FileArchiveService();
        var res = await svc.ArchiveAsync(new[] { srcFile }, dstDir, FileDropAction.Copy);

        Assert.Equal(1, res.SucceededCount);
        Assert.Equal(0, res.FailedCount);
        Assert.Equal("ORIGINAL_CONTENT", File.ReadAllText(existingDst));
        Assert.Equal("NEW_CONTENT", File.ReadAllText(Path.Combine(dstDir, "notes (1).md")));
    }

    [Fact]
    public async Task FileArchiveService_MovingDirectoryIntoItself_IsBlocked()
    {
        var folder = CreateDir("SelfMove");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "hello");

        var svc = new FileArchiveService();
        var res = await svc.ArchiveAsync(new[] { folder }, folder, FileDropAction.Move);

        Assert.Equal(0, res.SucceededCount);
        Assert.Equal(1, res.FailedCount);
        Assert.True(File.Exists(Path.Combine(folder, "a.txt")));
    }

    [Fact]
    public async Task BugRepro_FileArchiveService_MovingFileOrDirOntoOwnParent_MustNotRenameToSuffix1()
    {
        // [BugRepro - P0/P1] FileArchiveService.cs:33 先调用 GetUniqueFilePath 得到 "report (1).txt"，
        // 导致下一行 `src == destFile` 判断沦为死代码，把文件拖回所在原目录时竟将原文件静默改名为 "report (1).txt"！
        // 同理，把子目录拖回其父目录也会将其静默改名为 "SubFolder (1)"！
        var parentDir = CreateDir("SameParent");
        var filePath = Path.Combine(parentDir, "report.txt");
        File.WriteAllText(filePath, "important");

        var subDir = CreateDir("SameParent", "SubFolder");
        File.WriteAllText(Path.Combine(subDir, "inside.txt"), "data");

        var svc = new FileArchiveService();
        await svc.ArchiveAsync(new[] { filePath }, parentDir, FileDropAction.Move);
        await svc.ArchiveAsync(new[] { subDir }, parentDir, FileDropAction.Move);

        Assert.True(File.Exists(filePath), "原文件不应被改名消失");
        Assert.False(File.Exists(Path.Combine(parentDir, "report (1).txt")), "拖回原目录不应生成 report (1).txt");
        Assert.True(Directory.Exists(subDir), "原目录不应被改名消失");
        Assert.False(Directory.Exists(Path.Combine(parentDir, "SubFolder (1)")), "拖回原父目录不应生成 SubFolder (1)");
    }

    [Fact]
    public async Task BugRepro_FileArchiveService_TrailingForwardSlashAndFileDirNameCollision()
    {
        // [BugRepro - P1]
        // 1. 目录源路径带尾随正斜杠 '/' 时，TrimEnd('\\') 未去除 '/'，Path.GetFileName 返回空串导致失败；
        // 2. 目标目录下已存在同名子目录 "readme" 时，归档无扩展名文件 "readme" 未避让目录名直接抛异常失败。
        var srcDir = CreateDir("SrcSlash", "Pack");
        File.WriteAllText(Path.Combine(srcDir, "x.txt"), "1");
        var dstDir = CreateDir("DstSlash");

        var srcFile = Path.Combine(CreateDir("SrcCollision"), "readme");
        File.WriteAllText(srcFile, "file-body");
        CreateDir("DstCollision", "readme"); // 同名目录占位
        var dstCollision = Path.Combine(_sandboxRoot, "DstCollision");

        var svc = new FileArchiveService();
        var res1 = await svc.ArchiveAsync(new[] { srcDir.Replace('\\', '/') + "/" }, dstDir, FileDropAction.Copy);
        var res2 = await svc.ArchiveAsync(new[] { srcFile }, dstCollision, FileDropAction.Copy);

        Assert.Equal(1, res1.SucceededCount);
        Assert.True(File.Exists(Path.Combine(dstDir, "Pack", "x.txt")));

        Assert.Equal(1, res2.SucceededCount);
        Assert.True(File.Exists(Path.Combine(dstCollision, "readme (1)")));
    }

    // =========================================================================
    // 7. FluidWaveRenderer 交互与状态机测试（无窗口离线渲染）
    // =========================================================================

    private static FluidWaveRenderer CreateExpandedRenderer(
        IReadOnlyList<WaveNode> nodes,
        DockEdge dock = DockEdge.Right,
        float width = 720f,
        float height = 900f)
    {
        var renderer = new FluidWaveRenderer { Dock = dock };
        renderer.SetNodes(nodes);

        // 模拟鼠标贴边唤醒光波至完全展开
        var wakeX = dock switch
        {
            DockEdge.Right => width - 2f,
            DockEdge.Left => 2f,
            _ => width * 0.5f
        };
        var wakeY = dock == DockEdge.Bottom ? height - 2f : height * 0.52f;
        renderer.UpdatePointer(wakeX, wakeY, insideWindow: true, draggingFile: false, mouseButtonDown: false);

        using var surface = SKSurface.Create(new SKImageInfo((int)width, (int)height));
        for (var i = 0; i < 40; i++)
        {
            renderer.Step(0.02f, width, height);
            renderer.Render(surface.Canvas, width, height);
        }

        Assert.True(renderer.IsExpanded);
        return renderer;
    }

    [Fact]
    public void BugRepro_Renderer_HandleFileDrop_OnClusterMainNode_MustDropToRootNotFirstBranch()
    {
        // [BugRepro - P0] 悬停聚合主节点 Notes 时，UI 明确提示「松手移动 → Notes」，
        // 但 HandleFileDrop 却返回 Branches.FirstOrDefault().FullPath（D:\Workspace\Notes\SubA），
        // 导致用户以为归档到 Notes 根目录，文件却被静默塞进第一个子目录！
        var cluster = new WaveNode
        {
            Key = "cluster:d:\\workspace\\notes",
            Label = "Notes",
            RootPath = @"D:\Workspace\Notes",
            RootParts = new[] { "D:", "Workspace", "Notes" },
            TimeLabel = "刚刚",
            IsCluster = true,
            Branches = new List<PathBranch>
            {
                new()
                {
                    RecordId = "b1",
                    FullPath = @"D:\Workspace\Notes\SubA",
                    FullParts = new[] { "D:", "Workspace", "Notes", "SubA" },
                    RelativeParts = new[] { "SubA" },
                    TimeLabel = "刚刚"
                },
                new()
                {
                    RecordId = "b2",
                    FullPath = @"D:\Workspace\Notes\SubB",
                    FullParts = new[] { "D:", "Workspace", "Notes", "SubB" },
                    RelativeParts = new[] { "SubB" },
                    TimeLabel = "5m"
                }
            }
        };

        const float w = 720f, h = 900f;
        using var renderer = CreateExpandedRenderer(new[] { cluster }, DockEdge.Right, w, h);

        // 鼠标正悬停在单槽位主节点 Notes 上（x = width - 64, y = height * 0.52）
        renderer.UpdatePointer(w - 70f, h * 0.52f, insideWindow: true, draggingFile: true, mouseButtonDown: true);
        using var surface = SKSurface.Create(new SKImageInfo((int)w, (int)h));
        for (var i = 0; i < 20; i++)
        {
            renderer.Step(0.02f, w, h);
            renderer.Render(surface.Canvas, w, h);
        }

        // 左键点击主节点确实打开 RootPath
        Assert.Equal(@"D:\Workspace\Notes", renderer.ResolveCopyTarget());

        // 拖放文件到同一主节点也必须归档到 RootPath，而不是第一个子支脉 SubA！
        var dropDest = renderer.HandleFileDrop(new[] { @"C:\temp\invoice.pdf" });
        Assert.Equal(@"D:\Workspace\Notes", dropDest);
    }

    [Fact]
    public void BugRepro_Renderer_HandleFileDrop_InEmptyAreaWithoutActiveTarget_MustReturnNull()
    {
        // [BugRepro - P0] 鼠标在光波空白处（未命中任何节点或支脉）松手放开文件时，
        // HandleFileDrop 兜底返回 `_nodes.FirstOrDefault()?.RootPath`，静默把文件移进第 1 个历史目录！
        var node = new WaveNode
        {
            Key = "single:d:\\workspace\\important",
            Label = "important",
            RootPath = @"D:\Workspace\important",
            RootParts = new[] { "D:", "Workspace", "important" },
            TimeLabel = "刚刚",
            IsCluster = false,
            Branches = new List<PathBranch>
            {
                new()
                {
                    RecordId = "s1",
                    FullPath = @"D:\Workspace\important",
                    FullParts = new[] { "D:", "Workspace", "important" },
                    RelativeParts = new[] { "important" },
                    TimeLabel = "刚刚"
                }
            }
        };

        const float w = 720f, h = 900f;
        using var renderer = CreateExpandedRenderer(new[] { node }, DockEdge.Right, w, h);

        // 把鼠标移到光波区最顶部远离节点的位置（y = 120，而节点在 y = 468）
        renderer.UpdatePointer(w - 60f, 120f, insideWindow: true, draggingFile: true, mouseButtonDown: true);
        using var surface = SKSurface.Create(new SKImageInfo((int)w, (int)h));
        for (var i = 0; i < 10; i++)
        {
            renderer.Step(0.02f, w, h);
            renderer.Render(surface.Canvas, w, h);
        }

        Assert.Null(renderer.ResolveCopyTarget()); // 确认没有任何悬停目标
        var dropDest = renderer.HandleFileDrop(new[] { @"C:\temp\accident.pdf" });
        Assert.Null(dropDest);
    }

    [Fact]
    public void BugRepro_Renderer_ConfirmSearchSelection_WhenHoveringSecondBranch_MustJumpToHoveredBranch()
    {
        // [BugRepro - P1] 当光标悬停在聚合节点的第 2 条支脉并按 Enter 时，
        // ConfirmSearchSelection 完全忽略 _hoveredHit，错误跳转到第 1 条支脉 SubA！
        var cluster = new WaveNode
        {
            Key = "cluster:d:\\workspace\\notes",
            Label = "Notes",
            RootPath = @"D:\Workspace\Notes",
            RootParts = new[] { "D:", "Workspace", "Notes" },
            TimeLabel = "刚刚",
            IsCluster = true,
            Branches = new List<PathBranch>
            {
                new()
                {
                    RecordId = "b1",
                    FullPath = @"D:\Workspace\Notes\SubA",
                    FullParts = new[] { "D:", "Workspace", "Notes", "SubA" },
                    RelativeParts = new[] { "SubA" },
                    TimeLabel = "刚刚"
                },
                new()
                {
                    RecordId = "b2",
                    FullPath = @"D:\Workspace\Notes\SubB",
                    FullParts = new[] { "D:", "Workspace", "Notes", "SubB" },
                    RelativeParts = new[] { "SubB" },
                    TimeLabel = "5m"
                }
            }
        };

        const float w = 720f, h = 900f;
        using var renderer = CreateExpandedRenderer(new[] { cluster }, DockEdge.Right, w, h);
        using var surface = SKSurface.Create(new SKImageInfo((int)w, (int)h));

        // 1. 先悬停主节点展开支脉
        renderer.UpdatePointer(w - 70f, h * 0.52f, insideWindow: true, draggingFile: false, mouseButtonDown: false);
        for (var i = 0; i < 25; i++)
        {
            renderer.Step(0.02f, w, h);
            renderer.Render(surface.Canvas, w, h);
        }

        // 2. 在支脉区域扫描命中第 2 条支脉 SubB（避免硬编码字体测量像素）
        var foundSubB = false;
        for (var y = h * 0.52f; y <= h * 0.52f + 40f && !foundSubB; y += 3f)
        {
            for (var x = w - 260f; x <= w - 120f; x += 4f)
            {
                renderer.UpdatePointer(x, y, insideWindow: true, draggingFile: false, mouseButtonDown: false);
                renderer.Step(0.016f, w, h);
                renderer.Render(surface.Canvas, w, h);
                if (renderer.ResolveCopyTarget() == @"D:\Workspace\Notes\SubB")
                {
                    foundSubB = true;
                    break;
                }
            }
        }

        Assert.True(foundSubB, "前置条件：应能在支脉区域悬停命中 SubB");

        // 此时悬停在 SubB，按 Enter 应跳转到 SubB 而不是 SubA
        var jumped = renderer.ConfirmSearchSelection();
        Assert.Equal(@"D:\Workspace\Notes\SubB", jumped);
    }

    [Fact]
    public void BugRepro_Renderer_BottomDock_SingleNodeOwnLeaf_MustNotBeBlockedAsUpstreamBreadcrumb()
    {
        // [BugRepro - P2] Right/Left 停靠对单节点仅绘制 parentParts (RootParts[..^1]) 为 crumb，
        // 但 Bottom 停靠 (FluidWaveRenderer.cs:1079) 把完整 node.RootParts（含末级目录本身）全部画为 kind="crumb"，
        // 导致用户在底部模式悬停末级目录自身按 Delete 时被误判为「上游路径不支持删除」！
        var single = new WaveNode
        {
            Key = "single:d:\\workspace\\demo",
            Label = "demo",
            RootPath = @"D:\Workspace\demo",
            RootParts = new[] { "D:", "Workspace", "demo" },
            TimeLabel = "刚刚",
            IsCluster = false,
            Branches = new List<PathBranch>
            {
                new()
                {
                    RecordId = "s1",
                    FullPath = @"D:\Workspace\demo",
                    FullParts = new[] { "D:", "Workspace", "demo" },
                    RelativeParts = new[] { "demo" },
                    TimeLabel = "刚刚"
                }
            }
        };

        const float w = 1200f, h = 340f;
        using var renderer = CreateExpandedRenderer(new[] { single }, DockEdge.Bottom, w, h);
        using var surface = SKSurface.Create(new SKImageInfo((int)w, (int)h));

        // 1. 悬停底部主节点展开上方路径条
        renderer.UpdatePointer(w * 0.5f, h - 62f, insideWindow: true, draggingFile: false, mouseButtonDown: false);
        for (var i = 0; i < 25; i++)
        {
            renderer.Step(0.02f, w, h);
            renderer.Render(surface.Canvas, w, h);
        }

        // 2. 先定位到上方路径条所在行（命中 "Workspace" 的 y 坐标），再向右扫到同一行的末级段 "demo"
        float? barY = null;
        float workspaceEndX = 0f;
        for (var y = h - 115f; y <= h - 80f && barY == null; y += 2f)
        {
            for (var x = w * 0.5f - 120f; x <= w * 0.5f + 120f; x += 3f)
            {
                renderer.UpdatePointer(x, y, insideWindow: true, draggingFile: false, mouseButtonDown: false);
                renderer.Step(0.016f, w, h);
                renderer.Render(surface.Canvas, w, h);
                if (renderer.ResolveCopyTarget() == @"D:\Workspace")
                {
                    barY = y;
                    workspaceEndX = x;
                    break;
                }
            }
        }
        Assert.NotNull(barY);

        // 沿同一条路径条向右继续扫过 "Workspace"，到达末级段 "demo" 的命中盒
        var hitLeafCrumb = false;
        DeleteResolution? leafDel = null;
        for (var x = workspaceEndX; x <= w * 0.5f + 140f; x += 2f)
        {
            renderer.UpdatePointer(x, barY.Value, insideWindow: true, draggingFile: false, mouseButtonDown: false);
            renderer.Step(0.016f, w, h);
            renderer.Render(surface.Canvas, w, h);
            var del = renderer.ResolveDeleteTarget();
            if (del.DisplayLabel == "demo" && del.Kind == DeleteTargetKind.BlockedUpstreamBreadcrumb)
            {
                hitLeafCrumb = true;
                leafDel = del;
                break;
            }
            if (renderer.ResolveCopyTarget() == @"D:\Workspace\demo" && del.Kind == DeleteTargetKind.SingleRecord && x > workspaceEndX + 20f)
            {
                leafDel = del;
            }
        }

        Assert.NotNull(leafDel);
        Assert.False(hitLeafCrumb, "底部停靠模式不应把单节点自身的末级目录 demo 当成上游面包屑禁止删除");
        Assert.NotEqual(DeleteTargetKind.BlockedUpstreamBreadcrumb, leafDel!.Kind);
    }

    [Fact]
    public void BugRepro_Renderer_SetNodes_AfterDeletingBranch_MustClearStaleHoveredHit()
    {
        // [BugRepro - P1] 当用户按 Delete 删除某条支脉、SetNodes 刷新为不含该支脉的新节点列表后，
        // FluidWaveRenderer.SetNodes 未清空 _hoveredHit；在下一帧 Render 之前若再次按键/复制/点击，
        // ResolveCopyTarget / ResolveDeleteTarget 仍返回已被删除的幽灵支脉！
        WaveNode MakeCluster(bool includeSubB)
        {
            var branches = new List<PathBranch>
            {
                new()
                {
                    RecordId = "b1",
                    FullPath = @"D:\Workspace\Notes\SubA",
                    FullParts = new[] { "D:", "Workspace", "Notes", "SubA" },
                    RelativeParts = new[] { "SubA" },
                    TimeLabel = "刚刚"
                },
                new()
                {
                    RecordId = "b3",
                    FullPath = @"D:\Workspace\Notes\SubC",
                    FullParts = new[] { "D:", "Workspace", "Notes", "SubC" },
                    RelativeParts = new[] { "SubC" },
                    TimeLabel = "5m"
                }
            };
            if (includeSubB)
            {
                branches.Insert(1, new PathBranch
                {
                    RecordId = "b2",
                    FullPath = @"D:\Workspace\Notes\SubB",
                    FullParts = new[] { "D:", "Workspace", "Notes", "SubB" },
                    RelativeParts = new[] { "SubB" },
                    TimeLabel = "2m"
                });
            }
            return new WaveNode
            {
                Key = "cluster:d:\\workspace\\notes",
                Label = "Notes",
                RootPath = @"D:\Workspace\Notes",
                RootParts = new[] { "D:", "Workspace", "Notes" },
                TimeLabel = "刚刚",
                IsCluster = true,
                Branches = branches
            };
        }

        const float w = 720f, h = 900f;
        using var renderer = CreateExpandedRenderer(new[] { MakeCluster(includeSubB: true) }, DockEdge.Right, w, h);
        using var surface = SKSurface.Create(new SKImageInfo((int)w, (int)h));

        renderer.UpdatePointer(w - 70f, h * 0.52f, insideWindow: true, draggingFile: false, mouseButtonDown: false);
        for (var i = 0; i < 25; i++)
        {
            renderer.Step(0.02f, w, h);
            renderer.Render(surface.Canvas, w, h);
        }

        var foundSubB = false;
        for (var y = h * 0.52f - 20f; y <= h * 0.52f + 25f && !foundSubB; y += 3f)
        {
            for (var x = w - 260f; x <= w - 120f; x += 4f)
            {
                renderer.UpdatePointer(x, y, insideWindow: true, draggingFile: false, mouseButtonDown: false);
                renderer.Step(0.016f, w, h);
                renderer.Render(surface.Canvas, w, h);
                if (renderer.ResolveCopyTarget() == @"D:\Workspace\Notes\SubB")
                {
                    foundSubB = true;
                    break;
                }
            }
        }
        Assert.True(foundSubB, "前置条件：应悬停命中 SubB");

        // 模拟 SubB 被删除后 SetNodes 刷新（Notes 仍为聚合节点，仅剩 SubA / SubC）
        renderer.SetNodes(new[] { MakeCluster(includeSubB: false) });

        Assert.NotEqual(@"D:\Workspace\Notes\SubB", renderer.ResolveCopyTarget());
        Assert.NotEqual(@"D:\Workspace\Notes\SubB", renderer.ResolveDeleteTarget().TargetPrefix);
    }

    // =========================================================================
    // 8. DwellTracker 与 SQLite 并发/边界行为
    // =========================================================================

    [Fact]
    public async Task PathRepository_ConcurrentReadsAndWrites_RemainConsistent()
    {
        var repo = CreateIsolatedRepo();
        var tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 25; i++)
            {
                var path = $@"D:\Concurrent\Worker{worker}\Dir{i % 5}";
                repo.UpsertVisit(path, initialDwellMs: 100);
                repo.AddDwellDuration(path, 50);
                _ = repo.GetActiveRecords(100);
            }
        })).ToArray();

        await Task.WhenAll(tasks);

        var all = repo.GetActiveRecords(200);
        Assert.Equal(40, all.Count); // 8 workers * 5 unique dirs
        Assert.All(all, r => Assert.Equal(5, r.VisitCount));
        Assert.All(all, r => Assert.Equal(750, r.TotalDwellMs));
    }

    [Fact]
    public async Task DwellTracker_RapidBounceBetweenFolders_RespectsCooldownAndFlushesExtraDwell()
    {
        using var tracker = new DwellTracker(minDwellMs: 80, reconfirmCooldownMs: 2000);
        var confirmed = new List<string>();
        var flushed = new List<(string path, long ms)>();
        tracker.PathConfirmed += (p, _, _) => confirmed.Add(p);
        tracker.DwellFlushed += (p, ms) => flushed.Add((p, ms));

        tracker.Observe(@"D:\Work\A");
        await Task.Delay(380); // 确认后继续停留 ~300ms（超过 200ms flush 阈值）
        tracker.Observe(@"D:\Work\B");
        await Task.Delay(30);  // 路过 B 不足 80ms，取消
        tracker.Observe(@"D:\Work\A"); // 仍在 2000ms 冷却期内，不应重复触发 PathConfirmed
        await Task.Delay(150);

        Assert.Single(confirmed);
        Assert.Equal(@"D:\Work\A", confirmed[0]);
        Assert.Single(flushed);
        Assert.Equal(@"D:\Work\A", flushed[0].path);
        Assert.True(flushed[0].ms >= 200);
    }

    [Fact]
    public void SettingsStore_CorruptedJson_FallsBackGracefullyToDefaults()
    {
        var path = Path.Combine(_sandboxRoot, "broken_settings.json");
        File.WriteAllText(path, "{ not valid json !!!");

        var store = new SettingsStore(path);
        var loaded = store.Load();

        Assert.Equal(DockEdge.Right, loaded.Dock);
        Assert.Equal(1500, loaded.MinDwellMs);
        Assert.Equal(FileDropAction.Move, loaded.FileDropAction);
    }

    [Fact]
    public void Regression_JumpRouter_DriveRootPath_AvoidsTrailingBackslashQuoteEscaping()
    {
        var psi = JumpRouter.BuildLaunchStartInfo(@"D:\");
        Assert.True(psi.UseShellExecute);
        Assert.Equal(@"D:\", psi.FileName);
        Assert.True(string.IsNullOrEmpty(psi.Arguments));
    }

    [Fact]
    public void Regression_FavoriteClusterRootOnly_DeletingTempChildLeavesZeroMissingFavorites()
    {
        var repo = CreateIsolatedRepo();
        var checker = new PathExistenceChecker();
        var clusterer = new LocalLcaClusterer();

        var rootDir = CreateDir("FavRoot", "Notes");
        var subA = CreateDir("FavRoot", "Notes", "TempSub");
        var subB = CreateDir("FavRoot", "Notes", "KeepSub");

        repo.UpsertVisit(subA, visitTime: DateTimeOffset.UtcNow.AddMinutes(-2));
        repo.UpsertVisit(subB, visitTime: DateTimeOffset.UtcNow.AddMinutes(-1));

        // 仅收藏聚合根 Notes，不给临时子目录打收藏
        repo.SetFavoriteByPath(rootDir, true);

        var nodes1 = clusterer.BuildNodes(checker.Evaluate(repo.GetActiveRecords()).ValidRecords);
        var cluster = Assert.Single(nodes1);
        Assert.True(cluster.IsFavorite);
        Assert.All(cluster.Branches, b => Assert.False(b.IsFavorite));

        // 删除临时子目录 TempSub：应被静默清理，绝不残留「已失效收藏」
        Directory.Delete(subA, recursive: true);
        var eval2 = checker.Evaluate(repo.GetActiveRecords());
        Assert.Empty(eval2.MissingFavorites);
        Assert.Single(eval2.MissingNonFavorites);
    }
}

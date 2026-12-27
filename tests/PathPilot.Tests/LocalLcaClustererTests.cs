using PathPilot.Core.Clustering;
using PathPilot.Core.Models;
using Xunit;

namespace PathPilot.Tests;

public sealed class LocalLcaClustererTests
{
    private static PathRecord Make(string path, int minutesAgo = 0, bool fav = false) => new()
    {
        DisplayPath = PathRecord.CleanDisplay(path),
        NormPath = PathRecord.Normalize(path),
        LastVisitUtc = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
        IsFavorite = fav
    };

    [Fact]
    public void Normalize_PreservesDriveRootTrailingSlash()
    {
        Assert.Equal(@"d:\", PathRecord.Normalize(@"D:\"));
        Assert.Equal(@"d:\", PathRecord.Normalize(@"D:"));
        Assert.Equal(@"D:\", PathRecord.CleanDisplay(@"d:"));
        Assert.Equal(@"d:\workspace\pathpilot", PathRecord.Normalize(@"D:\Workspace\Pathpilot\"));
        Assert.Equal(@"D:\Workspace\Pathpilot", PathRecord.CleanDisplay(@"D:\Workspace\Pathpilot\"));
    }

    [Fact]
    public void Clusterer_MergesCodeAndNonCodeByLocalLca_WithoutFeatureFiles()
    {
        var clusterer = new LocalLcaClusterer();
        var records = new[]
        {
            Make(@"D:\Workspace\Projects\Pathpilot\docs\design", 1, fav: true),
            Make(@"D:\Workspace\Projects\Pathpilot\prototypes\direction-a-fluid-wave", 2, fav: true),
            Make(@"D:\资料\高数\第三章\习题", 5),
            Make(@"D:\资料\高数\第五章\笔记", 6),
            Make(@"D:\Workspace\Projects\shibei\www\js", 8),
            Make(@"C:\Users\dream\Downloads", 10)
        };

        var nodes = clusterer.BuildNodes(records);

        Assert.Equal(4, nodes.Count);

        var pathpilot = Assert.Single(nodes, n => n.Label == "Pathpilot");
        Assert.True(pathpilot.IsCluster);
        Assert.Equal(2, pathpilot.Branches.Count);

        var math = Assert.Single(nodes, n => n.Label == "高数");
        Assert.True(math.IsCluster);
        Assert.Equal(2, math.Branches.Count);

        var singleJs = Assert.Single(nodes, n => n.Label == "js");
        Assert.False(singleJs.IsCluster);

        var downloads = Assert.Single(nodes, n => n.Label == "Downloads");
        Assert.False(downloads.IsCluster);
    }

    [Fact]
    public void Clusterer_DoesNotMergeIntoDriveRootOrUserProfileRoot()
    {
        var clusterer = new LocalLcaClusterer();
        var records = new[]
        {
            Make(@"D:\FolderA", 1),
            Make(@"D:\FolderB", 2),
            Make(@"C:\Users\dream\Downloads", 3),
            Make(@"C:\Users\dream\Desktop", 4)
        };

        var nodes = clusterer.BuildNodes(records);

        Assert.Equal(4, nodes.Count);
        Assert.All(nodes, n => Assert.False(n.IsCluster));
    }

    [Fact]
    public void Clusterer_FlattensAllLevels_WhenBlindTypingSearch()
    {
        var clusterer = new LocalLcaClusterer();
        var records = new[]
        {
            Make(@"D:\Workspace\Projects\Pathpilot\docs\design", 1),
            Make(@"D:\Workspace\Projects\Pathpilot\prototypes\direction-a-fluid-wave", 2),
            Make(@"D:\资料\高数\第三章\习题", 3)
        };

        var nodes = clusterer.BuildNodes(records, "design");

        var hit = Assert.Single(nodes);
        Assert.False(hit.IsCluster);
        Assert.Equal("design", hit.Label);
        Assert.Equal(@"D:\Workspace\Projects\Pathpilot\docs\design", hit.RootPath);
    }

    [Fact]
    public void Clusterer_SubsumesParentSelfAndAvoidsDuplicateSubtreeClusters()
    {
        var clusterer = new LocalLcaClusterer();
        var records = new[]
        {
            Make(@"D:\Workspace\Notes", 1),
            Make(@"D:\Workspace\Notes\设计模式", 2),
            Make(@"D:\Workspace\Notes\老杜", 3),
            Make(@"D:\Workspace\Notes\javaWeb黑马", 4),
            Make(@"D:\Workspace\Notes\hsp-java", 5),
            Make(@"D:\Workspace\Notes\函数式编程", 6),
            Make(@"D:\Workspace\Notes\函数式编程\doc", 7)
        };

        var nodes = clusterer.BuildNodes(records);

        // 所有条目应干净收敛为唯一的 Notes 节点：既不出现“(根目录)”，也不出现重复的独立“函数式编程”节点
        var notes = Assert.Single(nodes);
        Assert.True(notes.IsCluster);
        Assert.Equal("Notes", notes.Label);
        Assert.Equal(5, notes.Branches.Count);
        Assert.DoesNotContain(notes.Branches, b => b.RelativeParts.Contains("(根目录)"));
        Assert.Contains(notes.Branches, b => string.Join("/", b.RelativeParts) == "函数式编程/doc");
    }
}

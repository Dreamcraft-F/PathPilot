using System.IO;
using PathPilot.Core.Dwell;
using PathPilot.Core.Filtering;
using PathPilot.Storage;
using Xunit;

namespace PathPilot.Tests;

public sealed class StorageAndCaptureTests
{
    private static PathRepository CreateTempRepo(out string dbPath)
    {
        dbPath = Path.Combine(Path.GetTempPath(), $"pathpilot_test_{Guid.NewGuid():N}.db");
        var repo = new PathRepository(dbPath);
        repo.Initialize();
        return repo;
    }

    [Fact]
    public void SoftDeleteByPrefix_NeverDeletesSiblingDirectory()
    {
        using var repo = CreateTempRepo(out var dbPath);
        try
        {
            repo.UpsertVisit(@"D:\Project");
            repo.UpsertVisit(@"D:\Project\SubA");
            repo.UpsertVisit(@"D:\Project2");
            repo.UpsertVisit(@"D:\Projects\Alpha");

            var deleted = repo.SoftDeleteByPrefix(@"D:\Project");
            Assert.Equal(2, deleted);

            var remaining = repo.GetActiveRecords();
            Assert.Equal(2, remaining.Count);
            Assert.Contains(remaining, r => r.DisplayPath == @"D:\Project2");
            Assert.Contains(remaining, r => r.DisplayPath == @"D:\Projects\Alpha");
        }
        finally
        {
            repo.Dispose();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public void UpsertVisit_ReactivatesPreviouslySoftDeletedPath()
    {
        using var repo = CreateTempRepo(out var dbPath);
        try
        {
            repo.UpsertVisit(@"D:\Workspace\PathPilot");
            repo.SoftDeleteByPrefix(@"D:\Workspace\PathPilot");
            Assert.Empty(repo.GetActiveRecords());

            // 再次访问同一个路径必须复活且保留累计访问次数
            var revived = repo.UpsertVisit(@"D:\Workspace\PathPilot", initialDwellMs: 2000);
            Assert.False(revived.IsDeleted);
            Assert.Equal(2, revived.VisitCount);
            Assert.Equal(2000, revived.TotalDwellMs);
            Assert.Single(repo.GetActiveRecords());
        }
        finally
        {
            repo.Dispose();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public void PathFilter_ExcludesSystemTempDevAndVirtualPaths()
    {
        var filter = new PathFilter();
        Assert.True(filter.ShouldExclude(@"C:\Windows\System32"));
        Assert.True(filter.ShouldExclude(@"D:\Workspace\App\node_modules\lodash"));
        Assert.True(filter.ShouldExclude(@"D:\Workspace\App\.git\objects"));
        Assert.True(filter.ShouldExclude(@"::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"));
        Assert.False(filter.ShouldExclude(@"D:\"));
        Assert.False(filter.ShouldExclude(@"D:\Workspace\Projects\Pathpilot\docs\design"));
        Assert.False(filter.ShouldExclude(@"D:\资料\高数\第三章\习题"));
    }

    [Fact]
    public async Task DwellTracker_FiltersTransientCorridorsAndConfirmsEndpoint()
    {
        using var tracker = new DwellTracker(minDwellMs: 120, reconfirmCooldownMs: 0);
        var confirmed = new List<string>();
        tracker.PathConfirmed += (p, _, _) => confirmed.Add(p);

        // 快速路过 2 个走廊，最终停留在终点
        tracker.Observe(@"D:\Workspace");
        await Task.Delay(30);
        tracker.Observe(@"D:\Workspace\Projects");
        await Task.Delay(30);
        tracker.Observe(@"D:\Workspace\Projects\Pathpilot");
        await Task.Delay(220);

        var only = Assert.Single(confirmed);
        Assert.Equal(@"D:\Workspace\Projects\Pathpilot", only);
    }
}

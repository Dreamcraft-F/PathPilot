using System.IO;
using PathPilot.Core.LiveExplorer;
using PathPilot.Overlay.CelestialOrb;
using PathPilot.Storage;
using SkiaSharp;
using Xunit;

namespace PathPilot.Tests;

public sealed class LiveExplorerAndSessionTests
{
    [Fact]
    public void SplitAddressBar_NormalDriveAndUncPaths_ProducesLeftToRightSegments()
    {
        var (p1, c1) = LiveExplorerWindow.SplitAddressBar(@"D:\Workspace\Projects\PathPilot\");
        Assert.Equal(new[] { "D:", "Workspace", "Projects" }, p1);
        Assert.Equal("PathPilot", c1);

        var (p2, c2) = LiveExplorerWindow.SplitAddressBar(@"D:\");
        Assert.Empty(p2);
        Assert.Equal(@"D:\", c2);

        var (p3, c3) = LiveExplorerWindow.SplitAddressBar(@"\\nas\share\docs");
        Assert.Equal(new[] { @"\\nas", "share" }, p3);
        Assert.Equal("docs", c3);
    }

    [Fact]
    public void DirectorySnapshotReader_DirsBeforeFiles_FiltersNoise_AndComputesMoreCount()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "PathPilot_SnapTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "beta_dir"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "alpha_dir"));
            File.WriteAllText(Path.Combine(tempRoot, "desktop.ini"), "noise");
            File.WriteAllText(Path.Combine(tempRoot, "Thumbs.db"), "noise");

            for (var i = 1; i <= 10; i++)
            {
                File.WriteAllText(Path.Combine(tempRoot, $"file_{i:D2}.txt"), "ok");
            }

            var reader = new DirectorySnapshotReader(_ => true);
            var snap = reader.ReadSnapshot(tempRoot, maxDisplay: 9);

            Assert.False(snap.SkippedNonLocal);
            Assert.Equal(9, snap.Entries.Count);
            Assert.Equal(3, snap.MoreCount); // 2 dirs + 10 files = 12 valid items -> 9 shown + 3 more
            Assert.True(snap.Entries[0].IsDirectory);
            Assert.Equal("alpha_dir", snap.Entries[0].Name);
            Assert.True(snap.Entries[1].IsDirectory);
            Assert.Equal("beta_dir", snap.Entries[1].Name);
            Assert.False(snap.Entries[2].IsDirectory);
            Assert.DoesNotContain(snap.Entries, e => e.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(snap.Entries, e => e.Name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DirectorySnapshotReader_SkipsNonLocalAndMissingDirectoriesSafely()
    {
        var nonLocalReader = new DirectorySnapshotReader(_ => false);
        var skipped = nonLocalReader.ReadSnapshot(@"\\nas\slow\folder");
        Assert.True(skipped.SkippedNonLocal);
        Assert.Empty(skipped.Entries);

        var localReader = new DirectorySnapshotReader(_ => true);
        var missing = localReader.ReadSnapshot(Path.Combine(Path.GetTempPath(), "DoesNotExist_" + Guid.NewGuid().ToString("N")));
        Assert.False(missing.SkippedNonLocal);
        Assert.Empty(missing.Entries);
        Assert.Equal(0, missing.MoreCount);
    }

    [Fact]
    public void SessionSnapshotStore_SingleSlotOverwrite_DeduplicatesAndCapsWithoutGrowing()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), "PathPilot_Session_" + Guid.NewGuid().ToString("N"), "session.json");
        try
        {
            var store = new SessionSnapshotStore(tempFile);
            Assert.False(store.HasSnapshot());

            store.Save(new[]
            {
                @"D:\Workspace\Projects\PathPilot",
                @"d:\workspace\projects\pathpilot\",
                @"C:\Users\dream\Downloads"
            });

            Assert.True(store.HasSnapshot());
            var loaded1 = store.Load();
            Assert.NotNull(loaded1);
            Assert.Equal(2, loaded1!.Paths.Count);
            Assert.Equal(@"D:\Workspace\Projects\PathPilot", loaded1.Paths[0]);

            // 覆盖写入单槽（不累计、不增长），且超过 24 条自动截断
            var many = Enumerable.Range(1, 40).Select(i => $@"D:\Folder_{i:D2}").ToList();
            store.Save(many);

            var loaded2 = store.Load();
            Assert.NotNull(loaded2);
            Assert.Equal(24, loaded2!.Paths.Count);
            Assert.True(new FileInfo(tempFile).Length < 2048);

            // 损坏文件静默降级不抛异常
            File.WriteAllText(tempFile, "{ broken json");
            Assert.Null(store.Load());

            store.Save(new[] { @"D:\One" });
            store.Clear();
            Assert.False(store.HasSnapshot());
        }
        finally
        {
            var dir = Path.GetDirectoryName(tempFile);
            if (!string.IsNullOrEmpty(dir))
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public void CelestialOrbRenderer_IdlePowerState_OpenRenderAndFrontRangeWheelSync()
    {
        using var renderer = new CelestialOrbRenderer();

        // 0 个窗口且无快照 -> 完全休眠（允许节拍器停摆 0% CPU）
        renderer.SetLiveState(Array.Empty<LiveExplorerWindow>(), hasSavedSession: false);
        Assert.True(renderer.IsCompletelyIdle);
        Assert.False(renderer.HasAnyPresence);

        // 0 个窗口但有上次现场快照 -> 保持微弱虚线环在线
        renderer.SetLiveState(Array.Empty<LiveExplorerWindow>(), hasSavedSession: true);
        Assert.False(renderer.IsCompletelyIdle);
        Assert.True(renderer.HasAnyPresence);

        // 注入 3 个在场资源管理器窗口，展开并逐帧模拟 + 离屏 Skia 渲染验证无异常
        var wins = new[]
        {
            LiveExplorerWindow.Create(new IntPtr(101), @"D:\Workspace\Projects\PathPilot"),
            LiveExplorerWindow.Create(new IntPtr(102), @"D:\Workspace\Notes\函数式编程"),
            LiveExplorerWindow.Create(new IntPtr(103), @"C:\Users\dream\Downloads")
        };
        wins[0].Entries = new[] { new LiveExplorerEntry("src", true), new LiveExplorerEntry("README.md", false) };
        wins[0].IsSnapshotLoaded = true;

        renderer.SetLiveState(wins, hasSavedSession: false);
        renderer.Open();
        Assert.True(renderer.IsOpen);
        Assert.True(renderer.NeedsFullCanvas);

        for (var i = 0; i < 45; i++)
        {
            renderer.Step(1f / 60f, 1440f, 900f, out _);
        }

        using var surface = SKSurface.Create(new SKImageInfo(1440, 900, SKColorType.Bgra8888, SKAlphaType.Premul));
        Assert.NotNull(surface);
        renderer.Render(surface!.Canvas, 1440f, 900f);

        var dumpDir = Environment.GetEnvironmentVariable("PATHPILOT_DUMP_ORB_DIR");
        if (!string.IsNullOrWhiteSpace(dumpDir))
        {
            Directory.CreateDirectory(dumpDir);
            using (var darkImg = surface.Snapshot())
            using (var darkData = darkImg.Encode(SKEncodedImageFormat.Png, 100))
            using (var fs = File.OpenWrite(Path.Combine(dumpDir, "skia_orb_dark.png")))
                darkData.SaveTo(fs);

            renderer.IsDarkTheme = false;
            for (var i = 0; i < 60; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
            renderer.Render(surface.Canvas, 1440f, 900f);
            using (var lightImg = surface.Snapshot())
            using (var lightData = lightImg.Encode(SKEncodedImageFormat.Png, 100))
            using (var fs = File.OpenWrite(Path.Combine(dumpDir, "skia_orb_light.png")))
                lightData.SaveTo(fs);

            renderer.IsDarkTheme = true;
            for (var i = 0; i < 60; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
            renderer.Render(surface.Canvas, 1440f, 900f);
        }

        // 验证初始焦点星点可解析关闭目标
        var targetBefore = renderer.ResolveCloseTarget(out _, out _);
        Assert.NotNull(targetBefore);
        Assert.Equal(wins[0].Hwnd, targetBefore!.Hwnd);

        // 细腻滚轮多次推进后，当前前方视野范围内的焦点应顺滑切换至相邻星点
        for (var k = 0; k < 7; k++) renderer.HandleWheel(-120);
        for (var i = 0; i < 90; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        renderer.Render(surface.Canvas, 1440f, 900f);

        var targetAfter = renderer.ResolveCloseTarget(out _, out _);
        Assert.NotNull(targetAfter);
        Assert.NotEqual(targetBefore.Hwnd, targetAfter!.Hwnd);

        // 验证 SettingsStore 持久化构造者双模块独立开关
        var settingsFile = Path.Combine(Path.GetTempPath(), "PathPilot_Settings_" + Guid.NewGuid().ToString("N"), "settings.json");
        try
        {
            var store = new SettingsStore(settingsFile);
            store.Save(new AppSettings { EnableFluidWave = false, EnableCelestialOrb = true });
            var loaded = store.Load();
            Assert.False(loaded.EnableFluidWave);
            Assert.True(loaded.EnableCelestialOrb);
        }
        finally
        {
            var dir = Path.GetDirectoryName(settingsFile);
            if (!string.IsNullOrEmpty(dir))
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }
    }
}

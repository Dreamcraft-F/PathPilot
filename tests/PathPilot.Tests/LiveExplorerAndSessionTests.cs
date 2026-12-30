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
    public void CreateVirtual_StripsExplorerSuffixAndMarksVirtualOnlyForModuleB()
    {
        var v1 = LiveExplorerWindow.CreateVirtual(new IntPtr(77), "主文件夹 - 文件资源管理器");
        Assert.True(v1.IsVirtualShell);
        Assert.Equal("主文件夹", v1.CurrentFolder);
        Assert.Empty(v1.ParentSegments);
        Assert.True(v1.IsSnapshotLoaded);

        var v2 = LiveExplorerWindow.CreateVirtual(new IntPtr(78), "此电脑 和另外 2 个标签页 - 文件资源管理器");
        Assert.Equal("此电脑", v2.CurrentFolder);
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
            Assert.Equal(3, snap.MoreCount);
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
    public void AdaptiveAcrylicBackdrop_FixesGdiZeroAlpha_DetectsLightDark_AndGenuinelyBlurs()
    {
        const int sw = 160, sh = 90;
        // 模拟 GDI StretchBlt 输出：亮白底 + 中央锐利黑条，且第 4 字节 Alpha 全部为 0x00！
        var whitePixels = new int[sw * sh];
        for (var y = 0; y < sh; y++)
        {
            for (var x = 0; x < sw; x++)
            {
                var isBlackBar = x >= 76 && x <= 84;
                whitePixels[y * sw + x] = isBlackBar ? 0x00000000 : 0x00F8F8F6; // Alpha byte intentionally 0x00!
            }
        }

        var (lightImg, lightStageIsDark) = CelestialOrbWindow.BakeAdaptiveAcrylicBackdrop(whitePixels, sw, sh, 320, 180);
        Assert.NotNull(lightImg);
        Assert.False(lightStageIsDark);

        using (lightImg)
        using (var bmp = SKBitmap.FromImage(lightImg))
        {
            var centerPx = bmp.GetPixel(160, 90);
            Assert.Equal(255, centerPx.Alpha); // 100% 不透明，绝不穿透锐利文字
            Assert.True(centerPx.Red > 200);   // 瓷白亚克力，黑条已被高斯虚化融开
        }

        // 模拟暗色桌面（同样 Alpha = 0x00）
        var darkPixels = new int[sw * sh];
        Array.Fill(darkPixels, 0x00101624);
        var (darkImg, darkStageIsDark) = CelestialOrbWindow.BakeAdaptiveAcrylicBackdrop(darkPixels, sw, sh, 320, 180);
        Assert.NotNull(darkImg);
        Assert.True(darkStageIsDark);
        using (darkImg)
        using (var bmp = SKBitmap.FromImage(darkImg))
        {
            var px = bmp.GetPixel(160, 90);
            Assert.Equal(255, px.Alpha);
            Assert.True(px.Red < 40);
        }
    }

    [Fact]
    public void CelestialOrbRenderer_IdlePower_SingleWindowWheel_ClickCenterPreview_AndBuilderSettings()
    {
        using var renderer = new CelestialOrbRenderer();

        // 0 个窗口 -> 休眠态静默空星核常驻；直接点击秒开此电脑；悬停亦顺滑展开纯净 3D 空星环并呈现中央「打开此电脑」
        renderer.SetLiveState(Array.Empty<LiveExplorerWindow>());
        Assert.True(renderer.IsQuietEmptyState);
        Assert.False(renderer.HasOpenWindows);
        Assert.True(renderer.HasAnyPresence);

        var emptyOrbPos = CelestialOrbRenderer.GetOrbCenter(1440f, 900f);
        renderer.UpdatePointer(emptyOrbPos.X, emptyOrbPos.Y, inside: true);
        renderer.BeginLeftButtonDown(emptyOrbPos.X, emptyOrbPos.Y, out var emptyDirectAct, out _, out _);
        Assert.Equal(OrbActionKind.OpenThisPc, emptyDirectAct);

        // 悬停空星核 -> 展开纯净空 3D 星环
        for (var i = 0; i < 20; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        Assert.True(renderer.IsOpen);

        using var surface = SKSurface.Create(new SKImageInfo(1440, 900, SKColorType.Bgra8888, SKAlphaType.Premul));
        Assert.NotNull(surface);
        for (var i = 0; i < 35; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        renderer.Render(surface!.Canvas, 1440f, 900f);

        // 点击空星环中央浮空的「打开此电脑」-> 返回 OpenThisPc 并收起星环
        var openPcY = 900f * 0.615f - 205f - 4f;
        renderer.UpdatePointer(720f, openPcY, inside: true);
        renderer.BeginLeftButtonDown(720f, openPcY, out var emptyStageAct, out _, out _);
        Assert.Equal(OrbActionKind.OpenThisPc, emptyStageAct);
        Assert.False(renderer.IsOpen);

        // 仅 1 个窗口时也允许滚轮顺滑转环 + 点击中央预览区直接切窗
        var single = new[]
        {
            LiveExplorerWindow.Create(new IntPtr(101), @"D:\Workspace\Projects\PathPilot")
        };
        single[0].Entries = new[] { new LiveExplorerEntry("src", true), new LiveExplorerEntry("README.md", false) };
        single[0].IsSnapshotLoaded = true;

        renderer.SetLiveState(single);
        renderer.UpdatePointer(720f, 540f, inside: true);
        renderer.Open();
        for (var i = 0; i < 45; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);

        renderer.Render(surface!.Canvas, 1440f, 900f);

        // 单窗滚轮转动验证
        renderer.HandleWheel(-120);
        for (var i = 0; i < 30; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        Assert.True(renderer.HasActiveAnimation || renderer.IsOpen);

        // 按下鼠标左键拖动经过右下角时严禁误唤醒星环
        renderer.UpdatePointer(500f, 500f, inside: true);
        renderer.Close();
        for (var i = 0; i < 45; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        var orbCenter = CelestialOrbRenderer.GetOrbCenter(1440f, 900f);
        renderer.UpdatePointer(orbCenter.X, orbCenter.Y, inside: true, mouseButtonDown: true, systemDragActive: false, wakeSuppressed: false);
        for (var i = 0; i < 20; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        Assert.False(renderer.IsOpen);

        // 正常重新展开并验证 Enter 直接激活当前目录
        renderer.UpdatePointer(720f, 540f, inside: true);
        renderer.Open();
        for (var i = 0; i < 45; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        renderer.Render(surface.Canvas, 1440f, 900f);
        var enterWin = renderer.ActivateCurrentByKey();
        Assert.NotNull(enterWin);
        Assert.Equal(single[0].Hwnd, enterWin!.Hwnd);
        Assert.False(renderer.IsOpen);

        // 重新展开测试悬停并左键点击中央浮空目录预览区 -> 直接返回待激活窗口并收起星环
        renderer.Open();
        for (var i = 0; i < 45; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        renderer.Render(surface.Canvas, 1440f, 900f);
        renderer.UpdatePointer(720f, 320f, true);
        renderer.BeginLeftButtonDown(720f, 320f, out var act, out var directWin, out var shouldClose);
        Assert.Equal(OrbActionKind.None, act);
        Assert.False(shouldClose);
        Assert.NotNull(directWin);
        Assert.Equal(single[0].Hwnd, directWin!.Hwnd);
        Assert.False(renderer.IsOpen);

        // 多窗口 + 虚拟窗口（主文件夹）共存渲染与滚轮切换验证
        var multi = new[]
        {
            single[0],
            LiveExplorerWindow.CreateVirtual(new IntPtr(102), "主文件夹 - 文件资源管理器"),
            LiveExplorerWindow.Create(new IntPtr(103), @"C:\Users\dream\Downloads")
        };
        renderer.SetLiveState(multi);
        renderer.Open();
        for (var i = 0; i < 45; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        renderer.Render(surface.Canvas, 1440f, 900f);

        var targetBefore = renderer.ResolveCloseTarget(out _, out _);
        Assert.NotNull(targetBefore);
        for (var k = 0; k < 7; k++) renderer.HandleWheel(-120);
        for (var i = 0; i < 90; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        renderer.Render(surface.Canvas, 1440f, 900f);
        var targetAfter = renderer.ResolveCloseTarget(out _, out _);
        Assert.NotNull(targetAfter);
        Assert.NotEqual(targetBefore!.Hwnd, targetAfter!.Hwnd);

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

    [Fact]
    public void CelestialOrbRenderer_DragStarOntoAnotherStar_ProducesSplitPairAndCloses()
    {
        using var renderer = new CelestialOrbRenderer();
        var winA = LiveExplorerWindow.Create(new IntPtr(201), @"D:\Workspace\Projects\Alpha");
        var winB = LiveExplorerWindow.Create(new IntPtr(202), @"D:\Workspace\Projects\Beta");
        renderer.SetLiveState(new[] { winA, winB });
        renderer.Open();

        using var surface = SKSurface.Create(new SKImageInfo(1440, 900, SKColorType.Bgra8888, SKAlphaType.Premul));
        Assert.NotNull(surface);
        for (var i = 0; i < 45; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        renderer.Render(surface!.Canvas, 1440f, 900f);

        // 使用与 Get3DCamera / Project3DOrbit / BaseOrbitOffset 一致的 3D 透视坐标定位两颗卫星
        float cx = 720f;
        float cy = 900f * 0.615f;
        float radius = 485f;
        float pitch = 0.22f;
        float fov = 1320f;
        float angA = MathF.PI * 0.5f - 0.12f;
        float angB = angA + MathF.PI;

        static (float X, float Y) Proj(float ang, float r, float p, float ox, float oy, float f)
        {
            var x0 = MathF.Cos(ang) * r;
            var z0 = MathF.Sin(ang) * r;
            var y1 = z0 * MathF.Sin(p);
            var z1 = z0 * MathF.Cos(p);
            var persp = f / (f - z1);
            return (ox + x0 * persp, oy + y1 * persp);
        }

        var (frontX, frontY) = Proj(angA, radius, pitch, cx, cy, fov);
        var (backX, backY) = Proj(angB, radius, pitch, cx, cy, fov);

        // 1. 先验证左键单击卫星（无拖拽）-> 结算返回 activateWin 并收起星环
        renderer.UpdatePointer(frontX, frontY, inside: true);
        renderer.BeginLeftButtonDown(frontX, frontY, out var clickAct, out var clickDirect, out var clickClose);
        Assert.Equal(OrbActionKind.None, clickAct);
        Assert.Null(clickDirect);
        Assert.False(clickClose);
        Assert.True(renderer.HasPendingDrag);
        renderer.EndLeftButtonUp(out var clickedWin, out var clickSplit);
        Assert.NotNull(clickedWin);
        Assert.Null(clickSplit);
        Assert.False(renderer.IsOpen);

        // 2. 重新展开，验证拖动第一颗卫星至第二颗卫星上方 -> 松手返回 (Left, Right) 50/50 并排窗口对并收起星环
        renderer.Open();
        for (var i = 0; i < 45; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        renderer.Render(surface.Canvas, 1440f, 900f);

        renderer.UpdatePointer(frontX, frontY, inside: true);
        renderer.BeginLeftButtonDown(frontX, frontY, out var act, out var directWin, out var shouldClose);
        Assert.Equal(OrbActionKind.None, act);
        Assert.Null(directWin);
        Assert.False(shouldClose);
        Assert.True(renderer.HasPendingDrag);

        renderer.UpdatePointer(backX, backY, inside: true, mouseButtonDown: true);
        Assert.True(renderer.IsDragging);

        renderer.EndLeftButtonUp(out var activateWin, out var splitPair);
        Assert.Null(activateWin);
        Assert.True(splitPair.HasValue);
        Assert.NotEqual(splitPair!.Value.Left.Hwnd, splitPair.Value.Right.Hwnd);
        Assert.False(renderer.IsOpen);
    }

    [Fact]
    public void CelestialOrbRenderer_KeyboardDeleteAfterOrbitStep_ClosesPreviewWindowNotStationaryMouseStar()
    {
        using var renderer = new CelestialOrbRenderer();
        var winA = LiveExplorerWindow.Create(new IntPtr(301), @"D:\Workspace\Projects\Alpha");
        var winB = LiveExplorerWindow.Create(new IntPtr(302), @"D:\Workspace\Projects\Beta");
        renderer.SetLiveState(new[] { winA, winB });
        renderer.Open();

        using var surface = SKSurface.Create(new SKImageInfo(1440, 900, SKColorType.Bgra8888, SKAlphaType.Premul));
        Assert.NotNull(surface);
        for (var i = 0; i < 45; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        renderer.Render(surface!.Canvas, 1440f, 900f);

        // 将静止鼠标停在后排星点 B 所在位置
        float cx = 720f;
        float cy = 900f * 0.615f;
        float radius = 485f;
        float pitch = 0.22f;
        float fov = 1320f;
        float angB = MathF.PI * 0.5f - 0.12f + MathF.PI;
        var x0 = MathF.Cos(angB) * radius;
        var z0 = MathF.Sin(angB) * radius;
        var y1 = z0 * MathF.Sin(pitch);
        var z1 = z0 * MathF.Cos(pitch);
        var persp = fov / (fov - z1);
        var backX = cx + x0 * persp;
        var backY = cy + y1 * persp;

        renderer.UpdatePointer(backX, backY, inside: true);
        renderer.Step(1f / 60f, 1440f, 900f, out _);
        renderer.Render(surface.Canvas, 1440f, 900f);

        // 按方向键旋转 180°，鼠标保持静止：此时 B 转到前排成为中央预览窗口，而 A 转到了静止鼠标正下方
        renderer.StepOrbitByKey(1);
        for (var i = 0; i < 120; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        renderer.Render(surface.Canvas, 1440f, 900f);

        // 键盘 Delete (preferHover: false) 必须精准关闭中央预览展示的 B，绝不误关静止鼠标下的 A
        var deleteTarget = renderer.ResolveCloseTarget(out _, out _, preferHover: false);
        Assert.NotNull(deleteTarget);
        Assert.Equal(winB.Hwnd, deleteTarget!.Hwnd);

        // 鼠标中键 (preferHover: true) 则仍尊重鼠标指针正下方的星点 A
        var middleClickTarget = renderer.ResolveCloseTarget(out _, out _, preferHover: true);
        Assert.NotNull(middleClickTarget);
        Assert.Equal(winA.Hwnd, middleClickTarget!.Hwnd);
    }

    [Fact]
    public void CelestialOrbRenderer_AutoClosesOnMouseLeaveAfterEnteringMainArena()
    {
        using var renderer = new CelestialOrbRenderer();
        var winA = LiveExplorerWindow.Create(new IntPtr(401), @"D:\Workspace\Projects\Alpha");
        renderer.SetLiveState(new[] { winA });

        // 1. 右下角悬停展开，短暂停留入口与过渡走廊期间绝不误关
        var orbPos = CelestialOrbRenderer.GetOrbCenter(1440f, 900f);
        renderer.UpdatePointer(orbPos.X, orbPos.Y, inside: true);
        for (var i = 0; i < 20; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        Assert.True(renderer.IsOpen);

        // 沿右下走廊滑向中央星环，保持展开
        renderer.UpdatePointer(1260f, 700f, inside: true);
        for (var i = 0; i < 30; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        Assert.True(renderer.IsOpen);

        // 2. 进入中央星环主舞台，保持展开
        renderer.UpdatePointer(720f, 540f, inside: true);
        for (var i = 0; i < 30; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        Assert.True(renderer.IsOpen);

        // 3. 鼠标滑离星环场域到左上角工作区，约 150ms 后自动丝滑收起
        renderer.UpdatePointer(80f, 80f, inside: true);
        for (var i = 0; i < 20; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        Assert.False(renderer.IsOpen);

        // 4. 链接拖放松手后光标仍停在星核上：绝不立刻悬停弹出大星环遮挡刚打开的资源管理器；离开再回后才恢复正常展开
        renderer.UpdatePointer(orbPos.X, orbPos.Y, inside: true);
        renderer.SuppressHoverWakeUntilPointerLeaves();
        for (var i = 0; i < 30; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        Assert.False(renderer.IsOpen);

        renderer.UpdatePointer(800f, 500f, inside: true);
        renderer.Step(1f / 60f, 1440f, 900f, out _);
        renderer.UpdatePointer(orbPos.X, orbPos.Y, inside: true);
        for (var i = 0; i < 20; i++) renderer.Step(1f / 60f, 1440f, 900f, out _);
        Assert.True(renderer.IsOpen);
    }

    [Fact]
    public void LocalLinkParser_ExtractsFileUrisHtmlHrefsAndStripsFragments_WhileRejectingWebUrls()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"D:\Workspace\Projects\PathPilot\OverlayWindow.cs",
            @"D:\工作区\设计 笔记\复盘.md"
        };
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"D:\Workspace\Projects\PathPilot"
        };

        bool HasFile(string p) => files.Contains(p);
        bool HasDir(string p) => dirs.Contains(p);

        // 1. 标准 file:/// + 行号片段 #L10-L20（以及 Antigravity/VSCode 盘符冒号编码 %3A）
        var r1 = LocalLinkParser.TryResolveFromText(
            "file:///d:/Workspace/Projects/PathPilot/OverlayWindow.cs#L10-L20",
            HasFile, HasDir);
        Assert.True(r1.HasValue);
        Assert.False(r1!.Value.IsDirectory);
        Assert.Equal("OverlayWindow.cs", r1.Value.DisplayName);

        var r1EncodedColon = LocalLinkParser.TryResolveFromText(
            "file:///d%3A/Workspace/Projects/PathPilot/OverlayWindow.cs#L10-L20",
            HasFile, HasDir);
        Assert.True(r1EncodedColon.HasValue);
        Assert.Equal(@"D:\Workspace\Projects\PathPilot\OverlayWindow.cs", r1EncodedColon!.Value.FullPath, ignoreCase: true);

        // 2. URL 编码中文与空格
        var r2 = LocalLinkParser.TryResolveFromText(
            "file:///D:/%E5%B7%A5%E4%BD%9C%E5%8C%BA/%E8%AE%BE%E8%AE%A1%20%E7%AC%94%E8%AE%B0/%E5%A4%8D%E7%9B%98.md",
            HasFile, HasDir);
        Assert.True(r2.HasValue);
        Assert.Equal(@"D:\工作区\设计 笔记\复盘.md", r2!.Value.FullPath);

        // 3. Chromium HTML 拖拽片段中的 <a href="file:///...">
        var html = "Version:0.9\r\n<!--StartFragment--><a href=\"file:///d:/Workspace/Projects/PathPilot/OverlayWindow.cs#L55\">OverlayWindow.cs</a><!--EndFragment-->";
        var r3 = LocalLinkParser.TryResolveFromHtml(html, HasFile, HasDir);
        Assert.True(r3.HasValue);
        Assert.Equal("OverlayWindow.cs", r3!.Value.DisplayName);

        // 4. 目录链接与 IDE 自定义协议 vscode://file/...
        var r4 = LocalLinkParser.TryResolveFromText("vscode://file/d:/Workspace/Projects/PathPilot", HasFile, HasDir);
        Assert.True(r4.HasValue);
        Assert.True(r4!.Value.IsDirectory);
        Assert.Equal("PathPilot", r4.Value.DisplayName);

        // 5. 纯路径带 :行号:列号 后缀
        var r5 = LocalLinkParser.TryResolveFromText(@"D:\Workspace\Projects\PathPilot\OverlayWindow.cs:142:8", HasFile, HasDir);
        Assert.True(r5.HasValue);
        Assert.Equal("OverlayWindow.cs", r5!.Value.DisplayName);

        // 6. 严禁接收网页链接或不存在的路径
        Assert.Null(LocalLinkParser.TryResolveFromText("https://github.com/Dreamcraft-F/PathPilot", HasFile, HasDir));
        Assert.Null(LocalLinkParser.TryResolveFromText("file:///d:/DoesNotExist/nope.txt", HasFile, HasDir));
    }
}

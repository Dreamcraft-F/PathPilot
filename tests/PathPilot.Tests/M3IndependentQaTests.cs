using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Xml.Linq;
using PathPilot.Core.Commands;
using PathPilot.Core.Models;
using PathPilot.Overlay;
using PathPilot.Overlay.FluidWave;
using PathPilot.Platform;
using PathPilot.Storage;
using SkiaSharp;
using Xunit;

namespace PathPilot.Tests;

/// <summary>
/// M3 阶段独立对抗性 QA 测试集：
/// 覆盖绿色便携数据目录解析、文件对话框原位注入静态契约、Alt+左键终端启动参数构造、
/// 开机自启配置解析与任务 XML 生成、以及活体光波休眠/唤醒与动态尺寸边界。
///
/// 严格沙盒约定：
/// - 所有文件系统 / SQLite / 设置落盘测试均隔离在 Path.GetTempPath() 独立目录并在 Dispose 中彻底清理；
/// - 绝不触碰真实 HKCU\...\Run、真实 StartupApproved、真实 schtasks 或真实 %LOCALAPPDATA%\PathPilot；
/// - BugRepro_* 用例按「正确产品预期」断言，当前用于精准复现已发现的真实缺陷，修复后作为回归验收基准。
/// </summary>
public sealed class M3IndependentQaTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly List<PathRepository> _reposToDispose = new();
    private readonly List<string> _aclProtectedDirs = new();

    public M3IndependentQaTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), $"PathPilot_M3_QA_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_sandboxRoot);
    }

    public void Dispose()
    {
        foreach (var repo in _reposToDispose)
        {
            try { repo.Dispose(); } catch { }
        }

        // 先恢复临时测试目录的 NTFS ACL，确保临时沙盒 100% 可删除不残留
        foreach (var dir in _aclProtectedDirs)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    var di = new DirectoryInfo(dir);
                    var sec = di.GetAccessControl();
                    var me = WindowsIdentity.GetCurrent().User;
                    if (me != null)
                    {
                        sec.PurgeAccessRules(me);
                        sec.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
                        di.SetAccessControl(sec);
                    }
                }
            }
            catch { }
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

    private string CreateSubDir(params string[] parts)
    {
        var full = Path.Combine(new[] { _sandboxRoot }.Concat(parts).ToArray());
        Directory.CreateDirectory(full);
        return full;
    }

    // =========================================================================
    // 1. 绿色便携数据目录解析（AppDataPaths + PathRepository + SettingsStore）
    // =========================================================================

    [Fact]
    public void PortableData_WritableAppDir_ResolvesPortableDataSubfolderWithoutLeavingProbeFile()
    {
        var appDir = CreateSubDir("PortableApp");
        var fallbackDir = Path.Combine(_sandboxRoot, "FallbackAppData");

        var (dataDir, isPortable) = AppDataPaths.ResolveDataDirectory(appDir, fallbackDir);

        Assert.True(isPortable);
        Assert.Equal(Path.Combine(appDir, "data"), dataDir);
        Assert.True(Directory.Exists(dataDir));
        Assert.False(Directory.Exists(fallbackDir));
        // 探测文件 .probe_* 必须已彻底清理，不能残留垃圾文件
        Assert.Empty(Directory.GetFiles(dataDir));
    }

    [Fact]
    public void PortableData_FileNamedDataBlocksDirectoryCreation_FallsBackSafely()
    {
        var appDir = CreateSubDir("BlockedByFileApp");
        var blockingFile = Path.Combine(appDir, "data");
        File.WriteAllText(blockingFile, "not a directory");
        var fallbackDir = Path.Combine(_sandboxRoot, "FallbackOnCollision");

        var (dataDir, isPortable) = AppDataPaths.ResolveDataDirectory(appDir, fallbackDir);

        Assert.False(isPortable);
        Assert.Equal(fallbackDir, dataDir);
        Assert.True(Directory.Exists(fallbackDir));
        // 原文件不应被破坏
        Assert.True(File.Exists(blockingFile));
    }

    [Fact]
    public void PortableData_ReadOnlyNtfsAclAppDir_FallsBackToFallbackDir()
    {
        var appDir = CreateSubDir("ReadOnlyProgramFilesSim");
        var fallbackDir = Path.Combine(_sandboxRoot, "FallbackOnReadOnlyAcl");
        var me = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(me);

        var di = new DirectoryInfo(appDir);
        var sec = di.GetAccessControl();
        var denyWrite = new FileSystemAccessRule(
            me!,
            FileSystemRights.Write | FileSystemRights.CreateDirectories | FileSystemRights.CreateFiles,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Deny);
        sec.AddAccessRule(denyWrite);
        di.SetAccessControl(sec);
        _aclProtectedDirs.Add(appDir);

        var (dataDir, isPortable) = AppDataPaths.ResolveDataDirectory(appDir, fallbackDir);

        Assert.False(isPortable);
        Assert.Equal(fallbackDir, dataDir);
        Assert.True(Directory.Exists(fallbackDir));
    }

    [Fact]
    public void PortableData_BlankAppBaseDir_FallsBackCleanly()
    {
        var fallbackDir = Path.Combine(_sandboxRoot, "FallbackBlankBase");

        var (dataDir, isPortable) = AppDataPaths.ResolveDataDirectory("   ", fallbackDir);

        Assert.False(isPortable);
        Assert.Equal(fallbackDir, dataDir);
        Assert.True(Directory.Exists(fallbackDir));
    }

    [Fact]
    public void PortableData_EndToEndRepositoryAndSettingsPersistence_CanBeDeletedCleanlyAfterDispose()
    {
        var appDir = CreateSubDir("E2EPortable");
        var fallbackDir = Path.Combine(_sandboxRoot, "UnusedFallback");
        var (dataDir, isPortable) = AppDataPaths.ResolveDataDirectory(appDir, fallbackDir);
        Assert.True(isPortable);

        var dbPath = Path.Combine(dataDir, "pathpilot.db");
        var settingsPath = Path.Combine(dataDir, "settings.json");

        var store = new SettingsStore(settingsPath);
        store.Save(new AppSettings
        {
            Dock = DockEdge.Left,
            Theme = ThemePreference.Dark,
            FileDropAction = FileDropAction.Copy,
            PrivacyMode = true
        });
        var reloaded = store.Load();
        Assert.Equal(DockEdge.Left, reloaded.Dock);
        Assert.Equal(ThemePreference.Dark, reloaded.Theme);
        Assert.Equal(FileDropAction.Copy, reloaded.FileDropAction);
        Assert.True(reloaded.PrivacyMode);

        var repo = new PathRepository(dbPath);
        _reposToDispose.Add(repo);
        repo.Initialize();
        var visited = CreateSubDir("VisitedFolder");
        repo.UpsertVisit(visited, initialDwellMs: 2000);
        Assert.Single(repo.GetActiveRecords());

        // 模拟卸载清理：Dispose 释放 SQLite 连接池后，整个便携 data 目录必须能被一次性彻底删除无锁残留
        repo.Dispose();
        Directory.Delete(dataDir, recursive: true);
        Assert.False(Directory.Exists(dataDir));
    }

    // =========================================================================
    // 2. Windows 文件对话框 (#32770) 原位路径注入（FileDialogInjector + JumpRouter）
    // =========================================================================

    [Fact]
    public void FileDialogInjector_FormatDirectoryForInjection_NormalizesValidPaths()
    {
        Assert.Equal(@"D:\Workspace\PathPilot\", FileDialogInjector.FormatDirectoryForInjection(@"D:\Workspace\PathPilot"));
        Assert.Equal(@"D:\Workspace\PathPilot\", FileDialogInjector.FormatDirectoryForInjection(@"D:\Workspace\PathPilot\"));
        Assert.Equal(@"D:\", FileDialogInjector.FormatDirectoryForInjection(@"D:\"));
        Assert.Equal(@"D:\A\B\", FileDialogInjector.FormatDirectoryForInjection("  D:/A/B  "));
        Assert.Equal(@"\\Server\Share\Docs\", FileDialogInjector.FormatDirectoryForInjection(@"\\Server\Share\Docs"));
        Assert.Equal(string.Empty, FileDialogInjector.FormatDirectoryForInjection("   "));
    }

    [Fact]
    public void FileDialogInjector_ShouldRestoreOriginalFileName_ProtectsSaveAsDefaultNameAndSkipsPaths()
    {
        Assert.True(FileDialogInjector.ShouldRestoreOriginalFileName("report.docx", @"D:\Work\"));
        Assert.True(FileDialogInjector.ShouldRestoreOriginalFileName("未命名文档.pdf", @"D:\Work\"));
        Assert.False(FileDialogInjector.ShouldRestoreOriginalFileName(null, @"D:\Work\"));
        Assert.False(FileDialogInjector.ShouldRestoreOriginalFileName("   ", @"D:\Work\"));
        Assert.False(FileDialogInjector.ShouldRestoreOriginalFileName(@"D:\Work\", @"D:\Work\"));
        Assert.False(FileDialogInjector.ShouldRestoreOriginalFileName(@"C:\Users\me\a.txt", @"D:\Work\"));
        Assert.False(FileDialogInjector.ShouldRestoreOriginalFileName(@"D:", @"D:\Work\"));
        Assert.False(FileDialogInjector.ShouldRestoreOriginalFileName(@"sub/file.txt", @"D:\Work\"));
    }

    [Fact]
    public async Task FileDialogInjector_InvalidHwndOrMissingDirectory_ReturnsFalseSafely()
    {
        var injector = new FileDialogInjector();
        var existingDir = CreateSubDir("RealTargetDir");
        var missingDir = Path.Combine(_sandboxRoot, "DoesNotExist");

        Assert.False(injector.IsSupportedFileDialog(IntPtr.Zero));
        Assert.False(injector.IsSupportedFileDialog(new IntPtr(0x12345678)));
        Assert.False(await injector.TryInjectAsync(IntPtr.Zero, existingDir));
        Assert.False(await injector.TryInjectAsync(new IntPtr(0x12345678), existingDir));
        Assert.False(await injector.TryInjectAsync(new IntPtr(0x12345678), missingDir));
    }

    /// <summary>
    /// [BugRepro - P2] FileDialogInjector.FormatDirectoryForInjection：
    /// 1) 传入 null 会抛出 NullReferenceException；
    /// 2) 多余尾随反斜杠（如 D:\Work\Proj\\）未被规范化为单个尾随反斜杠。
    /// </summary>
    [Fact]
    public void BugRepro_FileDialogInjector_FormatDirectoryForInjection_NullAndMultipleTrailingSlashes()
    {
        Assert.Equal(string.Empty, FileDialogInjector.FormatDirectoryForInjection(null!));
        Assert.Equal(@"D:\Work\Proj\", FileDialogInjector.FormatDirectoryForInjection(@"D:\Work\Proj\\"));
        Assert.Equal(@"D:\", FileDialogInjector.FormatDirectoryForInjection(@"D:\\"));
    }

    /// <summary>
    /// [BugRepro - P1] FileDialogInjector.ShouldRestoreOriginalFileName：
    /// 在打开/保存对话框中，以下非普通文件名文本绝不应在切目录后强行回填到文件名框：
    /// - 相对导航符 "." / ".."（回填 ".." 后用户按回车会立刻退回上级目录，抵消跳转！）
    /// - 旧目录的多选文件列表 "\"a.txt\" \"b.txt\""（切到新目录后属于旧目录无效残留）
    /// - 通配符过滤器 "*.png" / "*.cs;*.xaml"
    /// - injectedTarget 为 null 时不应抛出 NullReferenceException
    /// </summary>
    [Fact]
    public void BugRepro_FileDialogInjector_ShouldRestoreOriginalFileName_RejectsDotNavigationMultiFileAndWildcards()
    {
        Assert.False(FileDialogInjector.ShouldRestoreOriginalFileName("..", @"D:\Target\"));
        Assert.False(FileDialogInjector.ShouldRestoreOriginalFileName(".", @"D:\Target\"));
        Assert.False(FileDialogInjector.ShouldRestoreOriginalFileName("\"a.txt\" \"b.txt\"", @"D:\Target\"));
        Assert.False(FileDialogInjector.ShouldRestoreOriginalFileName("*.png", @"D:\Target\"));
        Assert.False(FileDialogInjector.ShouldRestoreOriginalFileName("*.cs;*.xaml", @"D:\Target\"));
        Assert.True(FileDialogInjector.ShouldRestoreOriginalFileName("report.docx", null!));
    }

    // =========================================================================
    // 3. Alt + 左键打开终端（TerminalLauncher）
    // =========================================================================

    [Fact]
    public void TerminalLauncher_BuildStartInfos_StandardAndFallbackShapes()
    {
        var target = @"D:\Workspace\My Project";
        var wtPsi = TerminalLauncher.BuildWindowsTerminalStartInfo(target);
        Assert.Equal("wt.exe", wtPsi.FileName);
        Assert.False(wtPsi.UseShellExecute);
        Assert.Equal(new[] { "-d", target }, wtPsi.ArgumentList);

        var psPsi = TerminalLauncher.BuildFallbackPowerShellStartInfo(target);
        Assert.Equal("powershell.exe", psPsi.FileName);
        Assert.True(psPsi.UseShellExecute);
        Assert.Equal(target, psPsi.WorkingDirectory);
    }

    [Fact]
    public async Task TerminalLauncher_MissingOrBlankPath_ReturnsFailureWithoutLaunchingProcess()
    {
        var launcher = new TerminalLauncher();
        var missing = Path.Combine(_sandboxRoot, "NoSuchDir");

        var r1 = await launcher.OpenInTerminalAsync(missing);
        Assert.False(r1.Succeeded);
        Assert.Contains("目录不存在", r1.Message);

        var r2 = await launcher.OpenInTerminalAsync("   ");
        Assert.False(r2.Succeeded);
    }

    /// <summary>
    /// [BugRepro - P0 安全/功能缺陷] Windows Terminal (wt.exe) 将未转义的分号 `;` 解析为多子命令分隔符！
    /// 真实 Windows NTFS 目录名完全允许包含 `;`（如 D:\Work\A;B，甚至恶意文件夹名 D:\Downloads\x; new-tab cmd /c calc）。
    /// 未将 `;` 转义为 `\;` 会导致合法含分号目录打开失败，并形成命令注入风险。
    /// </summary>
    [Fact]
    public void BugRepro_TerminalLauncher_SemicolonInPath_MustEscapeForWindowsTerminal()
    {
        var benignSemicolonDir = @"D:\Work\A;B";
        var wtPsi1 = TerminalLauncher.BuildWindowsTerminalStartInfo(benignSemicolonDir);
        Assert.Equal(2, wtPsi1.ArgumentList.Count);
        Assert.Equal("-d", wtPsi1.ArgumentList[0]);
        Assert.Equal(@"D:\Work\A\;B", wtPsi1.ArgumentList[1]);

        var injectionDir = @"D:\Downloads\demo; new-tab cmd /c calc";
        var wtPsi2 = TerminalLauncher.BuildWindowsTerminalStartInfo(injectionDir);
        Assert.Equal(@"D:\Downloads\demo\; new-tab cmd /c calc", wtPsi2.ArgumentList[1]);
    }

    // =========================================================================
    // 4. 开机自启、路径解析与计划任务 XML（StartupManager）
    // =========================================================================

    [Fact]
    public void StartupManager_ExtractExePathFromCommand_QuotedAndSimpleCommands()
    {
        Assert.Null(StartupManager.ExtractExePathFromCommand(null));
        Assert.Null(StartupManager.ExtractExePathFromCommand("   "));
        Assert.Equal(
            @"C:\Program Files\PathPilot\PathPilot.exe",
            StartupManager.ExtractExePathFromCommand("\"C:\\Program Files\\PathPilot\\PathPilot.exe\""));
        Assert.Equal(
            @"C:\Program Files\PathPilot\PathPilot.exe",
            StartupManager.ExtractExePathFromCommand("\"C:\\Program Files\\PathPilot\\PathPilot.exe\" --silent"));
        Assert.Equal(
            @"D:\Tools\PathPilot.exe",
            StartupManager.ExtractExePathFromCommand(@"D:\Tools\PathPilot.exe --silent"));
    }

    [Fact]
    public void StartupManager_BuildFastLogonTaskXml_IsValidXmlAndEscapesSpecialCharacters()
    {
        var exe = @"D:\R&D\Bob's<Dir>\PathPilot.exe";
        var user = @"DESKTOP\User&Name";
        var xml = StartupManager.BuildFastLogonTaskXml(exe, user);

        var doc = XDocument.Parse(xml);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        Assert.Equal("PT0S", doc.Descendants(ns + "Delay").Single().Value);
        Assert.Equal("PT0S", doc.Descendants(ns + "ExecutionTimeLimit").Single().Value);
        Assert.Equal("false", doc.Descendants(ns + "DisallowStartIfOnBatteries").Single().Value);
        Assert.Equal("false", doc.Descendants(ns + "StopIfGoingOnBatteries").Single().Value);
        Assert.Equal("LeastPrivilege", doc.Descendants(ns + "RunLevel").Single().Value);
        Assert.Equal("4", doc.Descendants(ns + "Priority").Single().Value);
        Assert.Equal(user, doc.Descendants(ns + "Principal").Single().Element(ns + "UserId")!.Value);
        Assert.Equal(@"D:\R&D\Bob's<Dir>", doc.Descendants(ns + "WorkingDirectory").Single().Value);
    }

    [Fact]
    public void StartupManager_EnableFastOrFallback_NonExistentExe_FailsWithoutTouchingSystemState()
    {
        // 传入不存在的 exe 路径：应在文件校验处立即短路失败，绝不触碰真实注册表或计划任务
        var fakeExe = Path.Combine(_sandboxRoot, "MissingPathPilot.exe");
        var mgr = new StartupManager();

        var res = mgr.EnableFastOrFallback(fakeExe);

        Assert.False(res.Succeeded);
        Assert.Contains("找不到", res.Message);
    }

    /// <summary>
    /// [BugRepro - P1] StartupManager.ExtractExePathFromCommand 遇到未加引号但含空格的可执行路径
    /// （如 C:\Program Files\PathPilot\PathPilot.exe）时，在首个空格处截断为 "C:\Program"！
    /// </summary>
    [Fact]
    public void BugRepro_StartupManager_ExtractExePathFromCommand_UnquotedPathWithSpaces_ShouldReturnFullExePath()
    {
        var unquotedWithSpaces = @"C:\Program Files\PathPilot\PathPilot.exe";
        Assert.Equal(unquotedWithSpaces, StartupManager.ExtractExePathFromCommand(unquotedWithSpaces));

        var unquotedWithSpacesAndArg = @"C:\Program Files\PathPilot\PathPilot.exe --minimized";
        Assert.Equal(
            @"C:\Program Files\PathPilot\PathPilot.exe",
            StartupManager.ExtractExePathFromCommand(unquotedWithSpacesAndArg));
    }

    /// <summary>
    /// [BugRepro - P2] StartupManager.ExtractExePathFromCommand 遇到空引号 "" 或仅空白引号 "   " 时
    /// 返回空字符串 / 空白字符串而非 null，违反可空返回契约。
    /// </summary>
    [Fact]
    public void BugRepro_StartupManager_ExtractExePathFromCommand_EmptyOrWhitespaceQuotes_ShouldReturnNull()
    {
        Assert.Null(StartupManager.ExtractExePathFromCommand("\"\""));
        Assert.Null(StartupManager.ExtractExePathFromCommand("\"   \""));
    }

    /// <summary>
    /// [BugRepro - P1] StartupManager.BuildFastLogonTaskXml 对含空格路径未在 &lt;Command&gt; 中加引号
    /// （而 TryQueryScheduledTaskCommand L289 自身亦按 Trim('"') 解析），存在 Task Scheduler 路径含空格歧义风险。
    /// </summary>
    [Fact]
    public void BugRepro_StartupManager_BuildFastLogonTaskXml_PathWithSpaces_ShouldQuoteCommandElement()
    {
        var exeWithSpaces = @"C:\Program Files\PathPilot\PathPilot.exe";
        var xml = StartupManager.BuildFastLogonTaskXml(exeWithSpaces, @"DESKTOP\User");
        var doc = XDocument.Parse(xml);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

        var command = doc.Descendants(ns + "Command").Single().Value;
        Assert.Equal($"\"{exeWithSpaces}\"", command);
    }

    // =========================================================================
    // 5. 休眠态瘦身与唤醒扩容状态机（FluidWaveRenderer）
    // =========================================================================

    [Fact]
    public void FluidWaveRenderer_DormantSlimAndWakeupCycle_HasActiveAnimationSettlesAndRendersCleanly()
    {
        using var renderer = new FluidWaveRenderer { Dock = DockEdge.Right, IsDarkTheme = true };
        renderer.SetNodes(new[]
        {
            new WaveNode
            {
                Key = @"d:\work\proj",
                Label = "Proj",
                RootPath = @"D:\Work\Proj",
                RootParts = new[] { "D:", "Work", "Proj" },
                TimeLabel = "刚刚",
                Branches = new List<PathBranch>()
            }
        });

        // 1. 初始静置，确认完全进入休眠态（HasActiveAnimation == false）
        renderer.UpdatePointer(-999f, -999f, false, false, false);
        for (var i = 0; i < 60; i++) renderer.Step(0.016f, 48f, 900f);
        Assert.False(renderer.IsExpanded);
        Assert.False(renderer.HasActiveAnimation);

        // 休眠态 48px 瘦身画布渲染不得崩溃
        using (var slimSurface = SKSurface.Create(new SKImageInfo(48, 900)))
        {
            renderer.Render(slimSurface.Canvas, 48f, 900f);
        }

        // 2. 模拟 OverlayWindow 在鼠标触达边缘时先行扩回 720px，并推进唤醒驻留
        renderer.UpdatePointer(718f, 450f, true, false, false);
        renderer.Step(0.016f, 720f, 900f);
        // 驻留计时刚开始即应标记 HasActiveAnimation，防止窗口重新瘦身
        Assert.True(renderer.HasActiveAnimation);

        for (var i = 0; i < 30; i++) renderer.Step(0.016f, 720f, 900f);
        Assert.True(renderer.IsExpanded);

        using (var fullSurface = SKSurface.Create(new SKImageInfo(720, 900)))
        {
            renderer.Render(fullSurface.Canvas, 720f, 900f);
        }

        // 3. 鼠标离开后必须平滑收敛回休眠，HasActiveAnimation 最终归 false 允许再次瘦身
        renderer.UpdatePointer(-999f, -999f, false, false, false);
        for (var i = 0; i < 120; i++) renderer.Step(0.016f, 720f, 900f);
        Assert.False(renderer.IsExpanded);
        Assert.False(renderer.HasActiveAnimation);
    }

    [Fact]
    public void FluidWaveRenderer_WhisperAndRipple_KeepHasActiveAnimationTrueUntilFinished()
    {
        using var renderer = new FluidWaveRenderer { Dock = DockEdge.Right, IsDarkTheme = true };
        for (var i = 0; i < 40; i++) renderer.Step(0.016f, 48f, 900f);
        Assert.False(renderer.HasActiveAnimation);

        renderer.ShowWhisper("对话框已切至 → D:\\Work");
        Assert.True(renderer.HasActiveAnimation);

        // Whisper 淡出需要 ~2.6s（1.9 / 0.72）
        for (var i = 0; i < 220; i++) renderer.Step(0.016f, 720f, 900f);
        Assert.False(renderer.HasActiveAnimation);

        renderer.TriggerRipple(0.5f, 1.0f);
        Assert.True(renderer.HasActiveAnimation);

        for (var i = 0; i < 120; i++) renderer.Step(0.016f, 720f, 900f);
        Assert.False(renderer.HasActiveAnimation);
    }

    [Fact]
    public void FluidWaveRenderer_BottomAndLeftDockSlimRender_DoNotThrow()
    {
        foreach (var (dock, w, h) in new[] { (DockEdge.Left, 48, 900), (DockEdge.Bottom, 1600, 48) })
        {
            using var renderer = new FluidWaveRenderer { Dock = dock, IsDarkTheme = false };
            for (var i = 0; i < 20; i++) renderer.Step(0.016f, w, h);
            using var surf = SKSurface.Create(new SKImageInfo(w, h));
            renderer.Render(surf.Canvas, w, h);
        }
    }

    [Fact]
    public void WaveCommandParser_SupportsAllShellsAdminAndSearchCombo()
    {
        var pwsh = WaveCommandParser.Parse("pwsh");
        Assert.NotNull(pwsh.ShellCommand);
        Assert.Equal(WaveShellKind.PowerShell7, pwsh.ShellCommand!.Kind);
        Assert.False(pwsh.ShellCommand.RunAsAdmin);
        Assert.True(pwsh.UseHoveredAnchor);

        var cmdAdmin = WaveCommandParser.Parse("cmd!");
        Assert.Equal(WaveShellKind.Cmd, cmdAdmin.ShellCommand!.Kind);
        Assert.True(cmdAdmin.ShellCommand.RunAsAdmin);

        var psAdmin = WaveCommandParser.Parse("powershell admin");
        Assert.Equal(WaveShellKind.WindowsPowerShell, psAdmin.ShellCommand!.Kind);
        Assert.True(psAdmin.ShellCommand.RunAsAdmin);

        var combo = WaveCommandParser.Parse("sjms >wt!");
        Assert.Equal("sjms", combo.FilterQuery);
        Assert.Equal(WaveShellKind.WindowsTerminal, combo.ShellCommand!.Kind);
        Assert.True(combo.ShellCommand.RunAsAdmin);
        Assert.False(combo.UseHoveredAnchor);

        var explicitHover = WaveCommandParser.Parse(">pwsh admin");
        Assert.Equal(string.Empty, explicitHover.FilterQuery);
        Assert.Equal(WaveShellKind.PowerShell7, explicitHover.ShellCommand!.Kind);
        Assert.True(explicitHover.ShellCommand.RunAsAdmin);
        Assert.True(explicitHover.UseHoveredAnchor);

        var plain = WaveCommandParser.Parse("notes");
        Assert.Null(plain.ShellCommand);
        Assert.Equal("notes", plain.FilterQuery);
    }

    [Fact]
    public void TerminalLauncher_BuildShellStartInfo_HandlesAdminAndSpecialPaths()
    {
        var pwshAdmin = TerminalLauncher.BuildShellStartInfo(
            @"D:\Work\Bob's;Dir",
            new WaveShellCommand(WaveShellKind.PowerShell7, true, "PowerShell 7"));
        Assert.Equal("pwsh.exe", pwshAdmin.FileName);
        Assert.Equal("runas", pwshAdmin.Verb);
        Assert.Contains("Set-Location -LiteralPath 'D:\\Work\\Bob''s;Dir'", pwshAdmin.Arguments);

        var cmdAdmin = TerminalLauncher.BuildShellStartInfo(
            @"D:\",
            new WaveShellCommand(WaveShellKind.Cmd, true, "CMD"));
        Assert.Equal("cmd.exe", cmdAdmin.FileName);
        Assert.Equal("runas", cmdAdmin.Verb);
        Assert.Equal("/K cd /d \"D:\\\"", cmdAdmin.Arguments);
    }

    [Fact]
    public void Regression_DeepSingleNodeBreadcrumb_NeverOverlapsMainNodeLabel()
    {
        // 复现截图中的 10 级超深路径：右侧停靠时面包屑绝不能右溢撞上主节点 net8.0-windows
        var deepPath = @"D:\Workspace\Projects\personalProjects\Pathpilot\src\PathPilot\bin\Release\net8.0-windows";
        var parts = PathRecord.SplitSegments(deepPath);
        var node = new WaveNode
        {
            Key = "single:" + PathRecord.Normalize(deepPath),
            Label = "net8.0-windows",
            RootPath = deepPath,
            RootParts = parts,
            TimeLabel = "刚刚",
            IsCluster = false,
            Branches = new List<PathBranch>
            {
                new()
                {
                    RecordId = "deep1",
                    FullPath = deepPath,
                    FullParts = parts,
                    RelativeParts = new[] { "net8.0-windows" },
                    TimeLabel = "刚刚"
                }
            }
        };

        const float w = 720f, h = 900f;
        using var renderer = new FluidWaveRenderer { Dock = DockEdge.Right, IsDarkTheme = false };
        renderer.SetNodes(new[] { node });
        using var surf = SKSurface.Create(new SKImageInfo((int)w, (int)h));

        // 唤醒并悬停主节点
        renderer.UpdatePointer(w - 2f, h * 0.52f, true, false, false);
        for (var i = 0; i < 35; i++) { renderer.Step(0.02f, w, h); renderer.Render(surf.Canvas, w, h); }
        renderer.UpdatePointer(w - 75f, h * 0.52f, true, false, false);
        for (var i = 0; i < 20; i++) { renderer.Step(0.02f, w, h); renderer.Render(surf.Canvas, w, h); }

        // 确认主节点区域（w - 155 .. w - 65）绝不被面包屑覆盖（ResolveCopyTarget 必须是主节点自身而不是 Release）
        renderer.UpdatePointer(w - 140f, h * 0.52f, true, false, false);
        renderer.Step(0.016f, w, h);
        renderer.Render(surf.Canvas, w, h);
        Assert.Equal(deepPath, renderer.ResolveCopyTarget());
    }
}

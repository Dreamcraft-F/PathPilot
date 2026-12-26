using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using PathPilot.Core.Clustering;
using PathPilot.Core.Models;
using PathPilot.Overlay;
using PathPilot.Overlay.FluidWave;
using PathPilot.Platform;
using WinForms = System.Windows.Forms;

namespace PathPilot;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\PathPilot_v2_SingleInstance_Mutex";

    private Mutex? _singleInstanceMutex;
    private FluidWaveRenderer? _renderer;
    private OverlayWindow? _overlayWindow;
    private KeyboardFilterHook? _keyboardHook;
    private WinForms.NotifyIcon? _trayIcon;

    private readonly LocalLcaClusterer _clusterer = new();
    private readonly List<PathRecord> _records = new();
    private ThemePreference _themePref = ThemePreference.AutoAdaptive;
    private int _branchDemoIdx;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, exArgs) =>
        {
            LogCrash("DispatcherUnhandledException", exArgs.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            if (exArgs.ExceptionObject is Exception ex) LogCrash("UnhandledException", ex);
        };

        _singleInstanceMutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        SeedInitialRecords();

        _renderer = new FluidWaveRenderer
        {
            Dock = DockEdge.Right,
            IsDarkTheme = NativeMethods.IsWindowsDarkMode(),
            Palette = WavePaletteKind.MoonSilver,
            BranchStyle = BranchStyleKind.SilkFilament
        };

        _overlayWindow = new OverlayWindow(_renderer);
        _overlayWindow.PathJumpRequested += OnPathJumpRequested;
        _overlayWindow.FavoriteToggleRequested += OnFavoriteToggleRequested;
        _overlayWindow.FilesDroppedOnPath += OnFilesDroppedOnPath;
        _overlayWindow.SearchQueryChanged += RefreshNodes;

        RefreshNodes(string.Empty);

        _keyboardHook = new KeyboardFilterHook(
            shouldIntercept: () => _renderer.IsExpanded && _renderer.IsCursorInWaveArea,
            onChar: ch => _overlayWindow.DispatchSearchChar(ch),
            onBackspace: () => _overlayWindow.DispatchSearchBackspace(),
            onEnter: () => _overlayWindow.DispatchSearchConfirm(),
            onEscape: () => _overlayWindow.DispatchSearchClear());
        _keyboardHook.Start();

        SetupTrayIcon();
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

        _overlayWindow.Show();
        _renderer.TriggerRipple(0.5f, 1.0f);
    }

    private void SeedInitialRecords()
    {
        var now = DateTimeOffset.UtcNow;
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = Path.Combine(userProfile, "Downloads");

        AddRecord(@"D:\Workspace\Projects\personalProjects\Pathpilot\docs\design", now.AddMinutes(-1), fav: true);
        AddRecord(@"D:\Workspace\Projects\personalProjects\Pathpilot\prototypes\direction-a-fluid-wave", now.AddMinutes(-3), fav: true);
        AddRecord(@"D:\Workspace\Projects\personalProjects\Pathpilot\src\PathPilot", now.AddMinutes(-5), fav: true);
        AddRecord(downloads, now.AddMinutes(-18), fav: false);
        AddRecord(@"D:\资料\高数\第三章\习题", now.AddMinutes(-24), fav: false);
        AddRecord(@"D:\资料\高数\第五章\笔记", now.AddMinutes(-32), fav: false);
        AddRecord(@"D:\Workspace\Projects\shibei\www\js", now.AddHours(-1), fav: true);
        AddRecord(@"D:\Study\Java\SpringBoot-Notes", now.AddHours(-3), fav: false);
    }

    private void AddRecord(string rawPath, DateTimeOffset visitTime, bool fav)
    {
        var norm = PathRecord.Normalize(rawPath);
        var display = PathRecord.CleanDisplay(rawPath);
        var existing = _records.FirstOrDefault(r => r.NormPath == norm);
        if (existing != null)
        {
            existing.DisplayPath = display;
            existing.LastVisitUtc = visitTime;
            existing.VisitCount++;
            existing.IsDeleted = false;
            return;
        }

        _records.Add(new PathRecord
        {
            DisplayPath = display,
            NormPath = norm,
            FirstVisitUtc = visitTime,
            LastVisitUtc = visitTime,
            IsFavorite = fav
        });
    }

    private void RefreshNodes(string query)
    {
        if (_renderer == null) return;
        var nodes = _clusterer.BuildNodes(_records, query);
        _renderer.SetNodes(nodes);
    }

    private void OnPathJumpRequested(string path)
    {
        if (Directory.Exists(path))
        {
            // 放到后台线程异步拉起资源管理器，绝不阻塞 WPF 主渲染线程导致点击涟漪动画卡顿
            _ = Task.Run(() =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(() => _renderer?.ShowWhisper($"打开失败：{ex.Message}"));
                }
            });
        }
        else
        {
            _renderer?.ShowWhisper($"演示路径（磁盘不存在）：{path}");
        }
    }

    private void OnFavoriteToggleRequested(WaveNode node)
    {
        var nextFav = !node.IsFavorite;
        var ids = node.Branches.Select(b => b.RecordId).ToHashSet();
        foreach (var rec in _records)
        {
            if (ids.Contains(rec.Id)) rec.IsFavorite = nextFav;
        }
        RefreshNodes(_renderer?.SearchQuery ?? string.Empty);
        _renderer?.ShowWhisper(nextFav ? $"★ 已收藏「{node.Label}」" : $"已取消收藏「{node.Label}」");
    }

    private void OnFilesDroppedOnPath(string[] files, string destDir)
    {
        // M1 阶段仅做安全演示提示，避免未确认直接移动用户的真实文件；M2 接入可配置复制/移动归档服务
        _renderer?.ShowWhisper($"M1 拖放命中 → {destDir}（{files.Length} 个文件）");
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new WinForms.NotifyIcon
        {
            Text = "PathPilot v2 · 活体光波 (M1)",
            Icon = CreateMinimalWaveIcon(),
            Visible = true
        };

        var menu = new WinForms.ContextMenuStrip();

        // 停靠位置（新增屏幕左侧边缘选项：天然零滚动条）
        var dockMenu = new WinForms.ToolStripMenuItem("停靠位置");
        var dockRight = new WinForms.ToolStripMenuItem("屏幕右侧边缘", null, (_, _) => SwitchDock(DockEdge.Right)) { Checked = true };
        var dockLeft = new WinForms.ToolStripMenuItem("屏幕左侧边缘（无滚动条）", null, (_, _) => SwitchDock(DockEdge.Left));
        var dockBottom = new WinForms.ToolStripMenuItem("底部任务栏上沿", null, (_, _) => SwitchDock(DockEdge.Bottom));
        dockMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { dockRight, dockLeft, dockBottom });

        // 主题模式
        var themeMenu = new WinForms.ToolStripMenuItem("主题适配");
        var themeAdaptive = new WinForms.ToolStripMenuItem("7段实时背景折射渐变（推荐）", null, (_, _) => SwitchTheme(ThemePreference.AutoAdaptive)) { Checked = true };
        var themeAuto = new WinForms.ToolStripMenuItem("跟随 Windows 系统", null, (_, _) => SwitchTheme(ThemePreference.FollowSystem));
        var themeDark = new WinForms.ToolStripMenuItem("静谧暗色", null, (_, _) => SwitchTheme(ThemePreference.Dark));
        var themeLight = new WinForms.ToolStripMenuItem("温润浅色", null, (_, _) => SwitchTheme(ThemePreference.Light));
        themeMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { themeAdaptive, themeAuto, themeDark, themeLight });

        // 光波配色
        var paletteMenu = new WinForms.ToolStripMenuItem("光波配色");
        var palSilver = new WinForms.ToolStripMenuItem("月白液银", null, (_, _) => SwitchPalette(WavePaletteKind.MoonSilver)) { Checked = true };
        var palCyan = new WinForms.ToolStripMenuItem("青岚微光", null, (_, _) => SwitchPalette(WavePaletteKind.CyanMist));
        var palSand = new WinForms.ToolStripMenuItem("暖砂纸墨", null, (_, _) => SwitchPalette(WavePaletteKind.WarmSand));
        paletteMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { palSilver, palCyan, palSand });

        // 支脉样式
        var branchMenu = new WinForms.ToolStripMenuItem("支脉样式");
        var brSilk = new WinForms.ToolStripMenuItem("并流光丝（推荐）", null, (_, _) => SwitchBranchStyle(BranchStyleKind.SilkFilament)) { Checked = true };
        var brClean = new WinForms.ToolStripMenuItem("纯留白", null, (_, _) => SwitchBranchStyle(BranchStyleKind.MinimalClean));
        branchMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { brSilk, brClean });

        // M1 体验模拟项
        var demoMenu = new WinForms.ToolStripMenuItem("M1 交互测试");
        demoMenu.DropDownItems.Add("+ 模拟捕获同源子目录（看自动聚合）", null, (_, _) => SimulateSameTreeCapture());
        demoMenu.DropDownItems.Add("+ 模拟逛 8 个杂目录（测滚轮水流）", null, (_, _) => SimulateRandomBurst());

        menu.Opening += (_, _) =>
        {
            if (_renderer == null) return;
            dockRight.Checked = _renderer.Dock == DockEdge.Right;
            dockLeft.Checked = _renderer.Dock == DockEdge.Left;
            dockBottom.Checked = _renderer.Dock == DockEdge.Bottom;
            themeAdaptive.Checked = _themePref == ThemePreference.AutoAdaptive;
            themeAuto.Checked = _themePref == ThemePreference.FollowSystem;
            themeDark.Checked = _themePref == ThemePreference.Dark;
            themeLight.Checked = _themePref == ThemePreference.Light;
            palSilver.Checked = _renderer.Palette == WavePaletteKind.MoonSilver;
            palCyan.Checked = _renderer.Palette == WavePaletteKind.CyanMist;
            palSand.Checked = _renderer.Palette == WavePaletteKind.WarmSand;
            brSilk.Checked = _renderer.BranchStyle == BranchStyleKind.SilkFilament;
            brClean.Checked = _renderer.BranchStyle == BranchStyleKind.MinimalClean;
        };

        menu.Items.Add(dockMenu);
        menu.Items.Add(themeMenu);
        menu.Items.Add(paletteMenu);
        menu.Items.Add(branchMenu);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(demoMenu);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("退出 PathPilot", null, (_, _) => Shutdown());

        _trayIcon.ContextMenuStrip = menu;
    }

    private void SwitchDock(DockEdge edge)
    {
        if (_renderer == null || _overlayWindow == null) return;
        _renderer.Dock = edge;
        _overlayWindow.ApplyDockGeometry();
        _renderer.TriggerRipple(0.5f, 1.0f);
    }

    private void SwitchTheme(ThemePreference pref)
    {
        _themePref = pref;
        if (_renderer == null || _overlayWindow == null) return;
        _overlayWindow.AutoAdaptiveTheme = pref == ThemePreference.AutoAdaptive;
        if (pref != ThemePreference.AutoAdaptive)
        {
            _renderer.SetAdaptiveBackdrop(null, null, null);
            _renderer.IsDarkTheme = pref switch
            {
                ThemePreference.Dark => true,
                ThemePreference.Light => false,
                _ => NativeMethods.IsWindowsDarkMode()
            };
        }
        _renderer.TriggerRipple(0.5f, 0.8f);
    }

    private void SwitchPalette(WavePaletteKind kind)
    {
        if (_renderer == null) return;
        _renderer.Palette = kind;
        _renderer.TriggerRipple(0.5f, 0.9f);
    }

    private void SwitchBranchStyle(BranchStyleKind style)
    {
        if (_renderer == null) return;
        _renderer.BranchStyle = style;
        _renderer.TriggerRipple(0.5f, 0.7f);
    }

    private void SimulateSameTreeCapture()
    {
        string[] samples =
        {
            @"D:\Workspace\Projects\shibei\data\source",
            @"D:\Study\Java\JUC-Concurrency",
            @"D:\资料\高数\第六章\错题"
        };
        var p = samples[_branchDemoIdx++ % samples.Length];
        AddRecord(p, DateTimeOffset.UtcNow, fav: false);
        RefreshNodes(_renderer?.SearchQuery ?? string.Empty);
        _renderer?.TriggerRipple(0.25f, 1.45f);
        _renderer?.ShowWhisper($"无感吸纳新路径 · {p}");
    }

    private void SimulateRandomBurst()
    {
        string[] burst =
        {
            @"E:\素材\视频剪辑\转场音效",
            @"D:\工作\2026\12月报销单",
            @"C:\ProgramData\Docker\config",
            @"E:\摄影\2026秋\RAW原片",
            @"D:\Tools\Nginx\conf",
            @"E:\电子书\计算机网络",
            @"D:\Datasets\COLMAP\scene01",
            @"D:\Temp\导出截图"
        };
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < burst.Length; i++)
        {
            AddRecord(burst[i], now.AddMinutes(-(40 + i * 5)), fav: false);
        }
        RefreshNodes(_renderer?.SearchQuery ?? string.Empty);
        _renderer?.TriggerRipple(0.75f, 1.5f);
        _renderer?.ShowWhisper("已模拟逛 8 个杂目录（滚轮沿光波流淌）");
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_themePref == ThemePreference.FollowSystem && _renderer != null)
        {
            _renderer.IsDarkTheme = NativeMethods.IsWindowsDarkMode();
        }
    }

    private static Icon CreateMinimalWaveIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        using var pen = new Pen(Color.FromArgb(235, 241, 245, 249), 2.4f);
        g.DrawBezier(pen, 3, 18, 10, 6, 22, 26, 29, 14);
        using var pen2 = new Pen(Color.FromArgb(130, 186, 230, 253), 1.4f);
        g.DrawBezier(pen2, 4, 21, 12, 10, 20, 28, 28, 17);
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static void LogCrash(string kind, Exception ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PathPilot");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, "crash.log"),
                $"[{DateTimeOffset.Now:O}] {kind}: {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // ignore
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        _keyboardHook?.Dispose();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _overlayWindow?.Close();
        _renderer?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}

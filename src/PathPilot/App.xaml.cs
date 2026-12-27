using System.Drawing;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using PathPilot.Core.Clustering;
using PathPilot.Core.Dwell;
using PathPilot.Core.Filtering;
using PathPilot.Core.Models;
using PathPilot.Overlay;
using PathPilot.Overlay.FluidWave;
using PathPilot.Platform;
using PathPilot.Storage;
using WinForms = System.Windows.Forms;

namespace PathPilot;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Local\PathPilot_v2_SingleInstance_Mutex";

    private Mutex? _singleInstanceMutex;
    private SettingsStore? _settingsStore;
    private AppSettings _settings = new();
    private PathRepository? _repository;
    private ShellInterop? _shellInterop;
    private ExplorerMonitor? _explorerMonitor;
    private DwellTracker? _dwellTracker;
    private JumpRouter? _jumpRouter;
    private readonly PathFilter _pathFilter = new();
    private readonly FileArchiveService _archiveService = new();
    private readonly LocalLcaClusterer _clusterer = new();

    private FluidWaveRenderer? _renderer;
    private OverlayWindow? _overlayWindow;
    private KeyboardFilterHook? _keyboardHook;
    private WinForms.NotifyIcon? _trayIcon;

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

        // 1. 加载持久化配置与 SQLite 数据库 (%LOCALAPPDATA%\PathPilot\)
        _settingsStore = new SettingsStore();
        _settings = _settingsStore.Load();

        _repository = new PathRepository();
        _repository.Initialize();

        // 2. 初始化 Windows 原生 STA Shell 互操作、跳转路由与事件驱动监控器
        _shellInterop = new ShellInterop();
        _jumpRouter = new JumpRouter(_shellInterop);

        _dwellTracker = new DwellTracker(minDwellMs: _settings.MinDwellMs);
        _dwellTracker.PathConfirmed += OnDwellPathConfirmed;
        _dwellTracker.DwellFlushed += OnDwellFlushed;

        _explorerMonitor = new ExplorerMonitor(_shellInterop, Dispatcher)
        {
            IsPaused = _settings.PrivacyMode
        };
        _explorerMonitor.ExplorerLocationChanged += OnExplorerLocationChanged;

        // 3. 初始化活体光波渲染器与透明穿透窗口
        _renderer = new FluidWaveRenderer
        {
            Dock = _settings.Dock,
            IsDarkTheme = ResolveInitialDarkTheme(_settings.Theme),
            Palette = _settings.Palette,
            BranchStyle = _settings.BranchStyle
        };

        _overlayWindow = new OverlayWindow(_renderer)
        {
            AutoAdaptiveTheme = _settings.Theme == ThemePreference.AutoAdaptive
        };
        _overlayWindow.PathJumpRequested += OnPathJumpRequested;
        _overlayWindow.FavoriteToggleRequested += OnFavoriteToggleRequested;
        _overlayWindow.FilesDroppedOnPath += OnFilesDroppedOnPath;
        _overlayWindow.SearchQueryChanged += RefreshNodesFromDb;

        // 4. 首次空库时，无感导入当前已打开的真实资源管理器标签页（若都没有，仅放真实存在的常用目录）
        InitializeRecordsIfEmptyAsync();
        RefreshNodesFromDb(string.Empty);

        // 5. 启动无焦点盲打钩子、系统托盘与 WinEvent 监控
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
        _explorerMonitor.Start();
        _renderer.TriggerRipple(0.5f, 1.0f);
    }

    private async void InitializeRecordsIfEmptyAsync()
    {
        if (_repository == null || _shellInterop == null) return;
        if (_repository.GetActiveRecords(1).Count > 0) return;

        // 优先扫描此刻用户已经打开的所有资源管理器窗口/标签页
        var openPaths = await _shellInterop.GetAllOpenExplorerPathsAsync();
        var added = 0;
        var now = DateTimeOffset.UtcNow;

        foreach (var p in openPaths)
        {
            if (!_pathFilter.ShouldExclude(p) && Directory.Exists(p))
            {
                _repository.UpsertVisit(p, initialDwellMs: 1500, visitTime: now.AddSeconds(-added * 5));
                added++;
            }
        }

        // 若此刻没有任何打开的资源管理器，仅放入当前机器上真实存在的 Downloads 与桌面，避免空屏
        if (added == 0)
        {
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] realDefaults =
            {
                Path.Combine(userProfile, "Downloads"),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };
            foreach (var dir in realDefaults)
            {
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    _repository.UpsertVisit(dir, initialDwellMs: 0, visitTime: now.AddMinutes(-(++added)));
                }
            }
        }

        await Dispatcher.InvokeAsync(() => RefreshNodesFromDb(_renderer?.SearchQuery ?? string.Empty));
    }

    private void OnExplorerLocationChanged(string? rawPath, IntPtr hwnd)
    {
        if (_dwellTracker == null) return;
        if (string.IsNullOrWhiteSpace(rawPath) || _pathFilter.ShouldExclude(rawPath))
        {
            _dwellTracker.Observe(null);
            return;
        }
        _dwellTracker.Observe(rawPath, hwnd.ToInt64());
    }

    private void OnDwellPathConfirmed(string displayPath, long initialDwellMs, long windowHwnd)
    {
        if (_repository == null) return;
        _repository.UpsertVisit(displayPath, initialDwellMs, windowHwnd);

        Dispatcher.BeginInvoke(() =>
        {
            RefreshNodesFromDb(_renderer?.SearchQuery ?? string.Empty);
            // 无感吸纳新路径：光波轻轻荡起一道优雅涟漪
            _renderer?.TriggerRipple(0.28f, 1.35f);
        });
    }

    private void OnDwellFlushed(string displayPath, long extraDwellMs)
    {
        _repository?.AddDwellDuration(displayPath, extraDwellMs);
    }

    private void RefreshNodesFromDb(string query)
    {
        if (_renderer == null || _repository == null) return;
        var records = _repository.GetActiveRecords(300);
        var nodes = _clusterer.BuildNodes(records, query);
        _renderer.SetNodes(nodes);
    }

    private async void OnPathJumpRequested(string path)
    {
        if (_jumpRouter == null) return;
        var result = await _jumpRouter.JumpToAsync(path);
        if (!result.Succeeded)
        {
            await Dispatcher.InvokeAsync(() => _renderer?.ShowWhisper(result.Message));
        }
        else if (result.Message.StartsWith("已激活窗口", StringComparison.Ordinal))
        {
            await Dispatcher.InvokeAsync(() => _renderer?.ShowWhisper(result.Message));
        }
    }

    private void OnFavoriteToggleRequested(WaveNode node)
    {
        if (_repository == null) return;
        var nextFav = !node.IsFavorite;
        var ids = node.Branches.Select(b => b.RecordId).ToList();
        _repository.SetFavoriteByIds(ids, nextFav);
        RefreshNodesFromDb(_renderer?.SearchQuery ?? string.Empty);
        _renderer?.ShowWhisper(nextFav ? $"★ 已收藏「{node.Label}」" : $"已取消收藏「{node.Label}」");
    }

    private async void OnFilesDroppedOnPath(string[] files, string destDir)
    {
        var result = await _archiveService.ArchiveAsync(files, destDir, _settings.FileDropAction);
        await Dispatcher.InvokeAsync(() => _renderer?.ShowWhisper(result.Summary));
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new WinForms.NotifyIcon
        {
            Text = "PathPilot v2 · 活体光波",
            Icon = CreateMinimalWaveIcon(_settings.PrivacyMode),
            Visible = true
        };

        var menu = new WinForms.ContextMenuStrip();

        // 停靠位置
        var dockMenu = new WinForms.ToolStripMenuItem("停靠位置");
        var dockRight = new WinForms.ToolStripMenuItem("屏幕右侧边缘", null, (_, _) => SwitchDock(DockEdge.Right));
        var dockLeft = new WinForms.ToolStripMenuItem("屏幕左侧边缘（无滚动条）", null, (_, _) => SwitchDock(DockEdge.Left));
        var dockBottom = new WinForms.ToolStripMenuItem("底部任务栏上沿", null, (_, _) => SwitchDock(DockEdge.Bottom));
        dockMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { dockRight, dockLeft, dockBottom });

        // 主题模式
        var themeMenu = new WinForms.ToolStripMenuItem("主题适配");
        var themeAdaptive = new WinForms.ToolStripMenuItem("7段实时背景折射渐变（推荐）", null, (_, _) => SwitchTheme(ThemePreference.AutoAdaptive));
        var themeAuto = new WinForms.ToolStripMenuItem("跟随 Windows 系统", null, (_, _) => SwitchTheme(ThemePreference.FollowSystem));
        var themeDark = new WinForms.ToolStripMenuItem("静谧暗色", null, (_, _) => SwitchTheme(ThemePreference.Dark));
        var themeLight = new WinForms.ToolStripMenuItem("温润浅色", null, (_, _) => SwitchTheme(ThemePreference.Light));
        themeMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { themeAdaptive, themeAuto, themeDark, themeLight });

        // 光波配色（固定主题时生效）
        var paletteMenu = new WinForms.ToolStripMenuItem("固定主题配色");
        var palSilver = new WinForms.ToolStripMenuItem("月白液银", null, (_, _) => SwitchPalette(WavePaletteKind.MoonSilver));
        var palCyan = new WinForms.ToolStripMenuItem("青岚微光", null, (_, _) => SwitchPalette(WavePaletteKind.CyanMist));
        var palSand = new WinForms.ToolStripMenuItem("暖砂纸墨", null, (_, _) => SwitchPalette(WavePaletteKind.WarmSand));
        paletteMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { palSilver, palCyan, palSand });

        // 支脉样式
        var branchMenu = new WinForms.ToolStripMenuItem("支脉样式");
        var brSilk = new WinForms.ToolStripMenuItem("并流光丝（推荐）", null, (_, _) => SwitchBranchStyle(BranchStyleKind.SilkFilament));
        var brClean = new WinForms.ToolStripMenuItem("纯留白", null, (_, _) => SwitchBranchStyle(BranchStyleKind.MinimalClean));
        branchMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { brSilk, brClean });

        // 拖放归档模式
        var dropMenu = new WinForms.ToolStripMenuItem("拖放文件到光波");
        var dropMove = new WinForms.ToolStripMenuItem("移动文件（推荐）", null, (_, _) => SwitchDropAction(FileDropAction.Move));
        var dropCopy = new WinForms.ToolStripMenuItem("复制文件", null, (_, _) => SwitchDropAction(FileDropAction.Copy));
        dropMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { dropMove, dropCopy });

        // 隐私模式
        var privacyItem = new WinForms.ToolStripMenuItem("隐私模式（暂停无感记录）", null, (_, _) => TogglePrivacyMode());

        // 数据维护
        var dataMenu = new WinForms.ToolStripMenuItem("历史记录管理");
        dataMenu.DropDownItems.Add("立即导入当前打开的文件夹", null, async (_, _) => await ImportOpenExplorerNowAsync());
        dataMenu.DropDownItems.Add("清理已不存在的失效路径", null, (_, _) => PruneMissingPaths());
        dataMenu.DropDownItems.Add("清空非收藏历史记录", null, (_, _) => ClearNonFavoriteHistory());

        menu.Opening += (_, _) =>
        {
            if (_renderer == null) return;
            dockRight.Checked = _settings.Dock == DockEdge.Right;
            dockLeft.Checked = _settings.Dock == DockEdge.Left;
            dockBottom.Checked = _settings.Dock == DockEdge.Bottom;
            themeAdaptive.Checked = _settings.Theme == ThemePreference.AutoAdaptive;
            themeAuto.Checked = _settings.Theme == ThemePreference.FollowSystem;
            themeDark.Checked = _settings.Theme == ThemePreference.Dark;
            themeLight.Checked = _settings.Theme == ThemePreference.Light;
            palSilver.Checked = _settings.Palette == WavePaletteKind.MoonSilver;
            palCyan.Checked = _settings.Palette == WavePaletteKind.CyanMist;
            palSand.Checked = _settings.Palette == WavePaletteKind.WarmSand;
            brSilk.Checked = _settings.BranchStyle == BranchStyleKind.SilkFilament;
            brClean.Checked = _settings.BranchStyle == BranchStyleKind.MinimalClean;
            dropMove.Checked = _settings.FileDropAction == FileDropAction.Move;
            dropCopy.Checked = _settings.FileDropAction == FileDropAction.Copy;
            privacyItem.Checked = _settings.PrivacyMode;
        };

        menu.Items.Add(dockMenu);
        menu.Items.Add(themeMenu);
        menu.Items.Add(paletteMenu);
        menu.Items.Add(branchMenu);
        menu.Items.Add(dropMenu);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(privacyItem);
        menu.Items.Add(dataMenu);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("退出 PathPilot", null, (_, _) => Shutdown());

        _trayIcon.ContextMenuStrip = menu;
    }

    private void SwitchDock(DockEdge edge)
    {
        if (_renderer == null || _overlayWindow == null) return;
        _settings.Dock = edge;
        _settingsStore?.Save(_settings);
        _renderer.Dock = edge;
        _overlayWindow.ApplyDockGeometry();
        _renderer.TriggerRipple(0.5f, 1.0f);
    }

    private void SwitchTheme(ThemePreference pref)
    {
        if (_renderer == null || _overlayWindow == null) return;
        _settings.Theme = pref;
        _settingsStore?.Save(_settings);
        _overlayWindow.AutoAdaptiveTheme = pref == ThemePreference.AutoAdaptive;
        if (pref != ThemePreference.AutoAdaptive)
        {
            _renderer.SetAdaptiveBackdrop(null, null, null);
            _renderer.IsDarkTheme = ResolveInitialDarkTheme(pref);
        }
        _renderer.TriggerRipple(0.5f, 0.8f);
    }

    private void SwitchPalette(WavePaletteKind kind)
    {
        if (_renderer == null) return;
        _settings.Palette = kind;
        _settingsStore?.Save(_settings);
        _renderer.Palette = kind;
        _renderer.TriggerRipple(0.5f, 0.9f);
    }

    private void SwitchBranchStyle(BranchStyleKind style)
    {
        if (_renderer == null) return;
        _settings.BranchStyle = style;
        _settingsStore?.Save(_settings);
        _renderer.BranchStyle = style;
        _renderer.TriggerRipple(0.5f, 0.7f);
    }

    private void SwitchDropAction(FileDropAction action)
    {
        _settings.FileDropAction = action;
        _settingsStore?.Save(_settings);
        _renderer?.ShowWhisper(action == FileDropAction.Move ? "拖放模式：移动文件" : "拖放模式：复制文件");
    }

    private void TogglePrivacyMode()
    {
        _settings.PrivacyMode = !_settings.PrivacyMode;
        _settingsStore?.Save(_settings);
        if (_explorerMonitor != null) _explorerMonitor.IsPaused = _settings.PrivacyMode;
        if (_trayIcon != null)
        {
            _trayIcon.Icon = CreateMinimalWaveIcon(_settings.PrivacyMode);
            _trayIcon.Text = _settings.PrivacyMode ? "PathPilot v2 · 隐私模式（已暂停记录）" : "PathPilot v2 · 活体光波";
        }
        _renderer?.ShowWhisper(_settings.PrivacyMode ? "隐私模式已开启（暂停记录）" : "隐私模式已关闭（恢复无感记录）");
    }

    private async Task ImportOpenExplorerNowAsync()
    {
        if (_shellInterop == null || _repository == null) return;
        var openPaths = await _shellInterop.GetAllOpenExplorerPathsAsync();
        var count = 0;
        foreach (var p in openPaths)
        {
            if (!_pathFilter.ShouldExclude(p) && Directory.Exists(p))
            {
                _repository.UpsertVisit(p, initialDwellMs: 1500);
                count++;
            }
        }
        await Dispatcher.InvokeAsync(() =>
        {
            RefreshNodesFromDb(_renderer?.SearchQuery ?? string.Empty);
            _renderer?.TriggerRipple(0.4f, 1.3f);
            _renderer?.ShowWhisper(count > 0 ? $"已导入 {count} 个已打开的文件夹" : "当前没有已打开的资源管理器窗口");
        });
    }

    private void PruneMissingPaths()
    {
        if (_repository == null) return;
        var removed = _repository.PruneMissingDirectories();
        RefreshNodesFromDb(_renderer?.SearchQuery ?? string.Empty);
        _renderer?.ShowWhisper(removed > 0 ? $"已清理 {removed} 条失效路径" : "所有路径均有效");
    }

    private void ClearNonFavoriteHistory()
    {
        if (_repository == null) return;
        var removed = _repository.ClearHistory(keepFavorites: true);
        _dwellTracker?.Reset();
        RefreshNodesFromDb(_renderer?.SearchQuery ?? string.Empty);
        _renderer?.ShowWhisper($"已清空 {removed} 条非收藏历史");
    }

    private static bool ResolveInitialDarkTheme(ThemePreference pref) => pref switch
    {
        ThemePreference.Dark => true,
        ThemePreference.Light => false,
        _ => NativeMethods.IsWindowsDarkMode()
    };

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_settings.Theme == ThemePreference.FollowSystem && _renderer != null)
        {
            _renderer.IsDarkTheme = NativeMethods.IsWindowsDarkMode();
        }
    }

    private static Icon CreateMinimalWaveIcon(bool privacyMuted)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        var c1 = privacyMuted ? Color.FromArgb(140, 148, 163, 184) : Color.FromArgb(238, 241, 245, 249);
        var c2 = privacyMuted ? Color.FromArgb(80, 148, 163, 184) : Color.FromArgb(145, 186, 230, 253);
        using var pen = new Pen(c1, 2.4f);
        g.DrawBezier(pen, 3, 18, 10, 6, 22, 26, 29, 14);
        using var pen2 = new Pen(c2, 1.4f);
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
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        _explorerMonitor?.Dispose();
        _dwellTracker?.Dispose();
        _keyboardHook?.Dispose();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _overlayWindow?.Close();
        _renderer?.Dispose();
        _shellInterop?.Dispose();
        _repository?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}

using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using PathPilot.Core.Clustering;
using PathPilot.Core.Commands;
using PathPilot.Core.Deletion;
using PathPilot.Core.Dwell;
using PathPilot.Core.Filtering;
using PathPilot.Core.Models;
using PathPilot.Core.Validation;
using PathPilot.Overlay;
using PathPilot.Overlay.FluidWave;
using PathPilot.Platform;
using PathPilot.Storage;
using WinForms = System.Windows.Forms;

namespace PathPilot;

public partial class App : System.Windows.Application
{
    static App()
    {
        // 在 WPF Application 静态初始化最早期即锁定纯软件合成，彻底阻止加载 Direct3D 9 / Intel 显卡驱动 DLL
        System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
    }

    private const string MutexName = @"Local\PathPilot_v2_SingleInstance_Mutex";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private SettingsStore? _settingsStore;
    private AppSettings _settings = new();
    private PathRepository? _repository;
    private ShellInterop? _shellInterop;
    private ExplorerMonitor? _explorerMonitor;
    private DwellTracker? _dwellTracker;
    private JumpRouter? _jumpRouter;
    private DispatcherTimer? _existenceTimer;

    private readonly PathFilter _pathFilter = new();
    private readonly PathExistenceChecker _existenceChecker = new();
    private readonly FileArchiveService _archiveService = new();
    private readonly LocalLcaClusterer _clusterer = new();
    private readonly TerminalLauncher _terminalLauncher = new();
    private readonly StartupManager _startupManager = new();

    private FluidWaveRenderer? _renderer;
    private OverlayWindow? _overlayWindow;
    private KeyboardFilterHook? _keyboardHook;
    private WinForms.NotifyIcon? _trayIcon;

    // 缓存最新一次后台存在性校验结果（保证 60fps 渲染与聚类零磁盘 I/O 阻塞）
    private List<PathRecord> _cachedValidRecords = new();
    private List<PathRecord> _cachedMissingFavorites = new();
    private DateTimeOffset _lastExistenceCheckUtc = DateTimeOffset.MinValue;
    private int _existenceCheckRunning;
    private int _existenceRerunRequested;
    private long _syncGeneration;
    private volatile AutostartStatus _cachedAutostartStatus = new(AutostartMode.None, null);
    private volatile bool _isUninstalling;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 关键内存优化：SkiaSharp SKElement 本身已走高速 CPU 光栅化，强制 WPF 纯软件合成可彻底阻止加载
        // 140MB+ 的 Direct3D 9 / Intel 显卡驱动与着色器编译器 DLL，并消除 D3D9 渲染目标显存/内存增长！
        System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        base.OnStartup(e);

        DispatcherUnhandledException += (_, exArgs) =>
        {
            LogCrash("DispatcherUnhandledException", exArgs.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            if (exArgs.ExceptionObject is Exception ex) LogCrash("UnhandledException", ex);
        };

        // 支持命令行静默卸载：PathPilot.exe --uninstall（仅清自启）/ --uninstall-all（清自启 + 本地 data 目录）
        if (TryHandleCliUninstall(e.Args))
        {
            Shutdown();
            return;
        }

        _singleInstanceMutex = new Mutex(true, MutexName, out var createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        // 启动时静默自愈注册表自启路径（移动程序目录或覆盖升级后绝不留下失效自启项）
        _startupManager.HealRegistryPathIfNeeded(AppDataPaths.GetExecutablePath());

        // 1. 加载持久化配置与 SQLite 数据库（绿色便携 <exe目录>\data\）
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
            AutoAdaptiveTheme = _settings.Theme == ThemePreference.AutoAdaptive,
            DefaultDropAction = _settings.FileDropAction
        };
        _overlayWindow.PathJumpRequested += OnPathJumpRequested;
        _overlayWindow.ShellCommandRequested += OnShellCommandRequested;
        _overlayWindow.FavoriteToggleRequested += OnFavoriteToggleRequested;
        _overlayWindow.PathCopyRequested += OnPathCopyRequested;
        _overlayWindow.PathDeleteRequested += OnPathDeleteRequested;
        _overlayWindow.FilesDroppedOnPath += OnFilesDroppedOnPath;
        _overlayWindow.SearchQueryChanged += RebuildWaveFromCache;
        _overlayWindow.WaveExpanded += () => TriggerBackgroundExistenceSync(force: false);

        // 4. 先立刻展示已落库记录抢跑首帧，后台延迟执行路径存在性校验与首次空库导入，最大化冷启动速度
        _cachedValidRecords = _repository.GetActiveRecords(300);
        RebuildWaveFromCache(string.Empty);

        // 每 30 秒后台温和巡检一次本地固定盘路径是否被移走/改名/删除
        _existenceTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _existenceTimer.Tick += (_, _) => TriggerBackgroundExistenceSync(force: true);
        _existenceTimer.Start();

        // 5. 启动无焦点光波键盘钩子（盲打英文/拼音 + Ctrl+C 复制 + Delete 精准删除）
        _keyboardHook = new KeyboardFilterHook(
            shouldIntercept: () => _renderer.IsExpanded && _renderer.IsCursorInWaveArea,
            hasActionTarget: () => _renderer.WantsPointerCursor,
            isSearchEmpty: () => string.IsNullOrEmpty(_renderer.SearchQuery),
            onChar: ch => _overlayWindow.DispatchSearchChar(ch),
            onBackspace: () => _overlayWindow.DispatchSearchBackspace(),
            onEnter: () => _overlayWindow.DispatchSearchConfirm(),
            onEscape: () => _overlayWindow.DispatchSearchClear(),
            onCopy: () => _overlayWindow.DispatchCopyHovered(),
            onDelete: () => _overlayWindow.DispatchDeleteHovered());
        _keyboardHook.Start();

        SetupTrayIcon();
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

        _overlayWindow.Show();
        _explorerMonitor.Start();
        _renderer.TriggerRipple(0.5f, 1.0f);

        // 延迟 900ms 在后台启动首次空库扫描、存在性校验与异步自启状态读取，不抢占开机首帧
        _ = Task.Run(async () =>
        {
            await Task.Delay(900);
            _cachedAutostartStatus = _startupManager.GetStatus();
            await Dispatcher.InvokeAsync(() =>
            {
                InitializeRecordsIfEmptyAsync();
                TriggerBackgroundExistenceSync(force: true);
            });
        });
    }

    private async void InitializeRecordsIfEmptyAsync()
    {
        if (_repository == null || _shellInterop == null) return;
        if (_repository.GetActiveRecords(1).Count > 0) return;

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

        TriggerBackgroundExistenceSync(force: true);
    }

    /// <summary>
    /// 在后台线程执行存在性校验（严格先于 Local LCA 聚类）：
    /// - 普通死路径静默软删，彻底消除对新路径合并的污染；
    /// - 失效收藏剥离出正常聚合块，单独以温和失效态提示。
    /// </summary>
    private void TriggerBackgroundExistenceSync(bool force)
    {
        if (_repository == null) return;
        var now = DateTimeOffset.UtcNow;
        if (!force && (now - _lastExistenceCheckUtc).TotalSeconds < 6) return;

        // 若后台巡检已在执行中，遇到强制刷新请求（删除/收藏/新访问）登记重跑脏标记，绝不丢弃或让旧快照覆盖新状态
        if (Interlocked.Exchange(ref _existenceCheckRunning, 1) == 1)
        {
            if (force)
            {
                Interlocked.Exchange(ref _existenceRerunRequested, 1);
            }
            return;
        }

        _lastExistenceCheckUtc = now;
        var gen = Interlocked.Increment(ref _syncGeneration);

        _ = Task.Run(() =>
        {
            try
            {
                var all = _repository.GetActiveRecords(300);
                var eval = _existenceChecker.Evaluate(all);

                // 仅按精确记录 ID 软删已不存在的普通路径，绝不用前缀删以免波及子目录下的收藏记录！
                if (eval.MissingNonFavorites.Count > 0)
                {
                    _repository.SoftDeleteByIds(eval.MissingNonFavorites.Select(r => r.Id));
                }

                Dispatcher.BeginInvoke(() =>
                {
                    if (gen != Interlocked.Read(ref _syncGeneration)) return;
                    _cachedValidRecords = eval.ValidRecords;
                    _cachedMissingFavorites = eval.MissingFavorites;
                    RebuildWaveFromCache(_renderer?.SearchQuery ?? string.Empty);
                });
            }
            catch
            {
                // ignore background validation errors
            }
            finally
            {
                Interlocked.Exchange(ref _existenceCheckRunning, 0);
                if (Interlocked.Exchange(ref _existenceRerunRequested, 0) == 1)
                {
                    TriggerBackgroundExistenceSync(force: true);
                }
            }
        });
    }

    private void RebuildWaveFromCache(string query)
    {
        if (_renderer == null) return;
        var filterQuery = WaveCommandParser.Parse(query).FilterQuery;
        var nodes = _clusterer.BuildNodes(_cachedValidRecords, filterQuery, _cachedMissingFavorites);
        _renderer.SetNodes(nodes);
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
            TriggerBackgroundExistenceSync(force: true);
            _renderer?.TriggerRipple(0.28f, 1.35f);
        });
    }

    private void OnDwellFlushed(string displayPath, long extraDwellMs)
    {
        _repository?.AddDwellDuration(displayPath, extraDwellMs);
    }

    private async void OnPathJumpRequested(string path)
    {
        if (_jumpRouter == null) return;
        // 立刻捕获当前前台窗口句柄，确保 #32770 文件对话框原位注入在后台线程上拿到准确目标
        var fgHwnd = NativeMethods.GetForegroundWindow();
        var result = await _jumpRouter.JumpToAsync(path, fgHwnd);
        if (!result.Succeeded)
        {
            // 若点击时发现该目录刚刚被删/移走，立即触发一次后台同步把死路径清干净
            TriggerBackgroundExistenceSync(force: true);
            await Dispatcher.InvokeAsync(() => _renderer?.ShowWhisper(result.Message));
        }
        else if (result.Message.StartsWith("已激活窗口", StringComparison.Ordinal) ||
                 result.Message.StartsWith("对话框已切至", StringComparison.Ordinal))
        {
            await Dispatcher.InvokeAsync(() => _renderer?.ShowWhisper(result.Message));
        }
    }

    private async void OnShellCommandRequested(string path, WaveShellCommand command)
    {
        var result = await _terminalLauncher.OpenShellAsync(path, command);
        if (!result.Succeeded && result.Message.StartsWith("目录不存在", StringComparison.Ordinal))
        {
            TriggerBackgroundExistenceSync(force: true);
        }
        await Dispatcher.InvokeAsync(() => _renderer?.ShowWhisper(result.Message));
    }

    private void OnPathCopyRequested(string path)
    {
        try
        {
            System.Windows.Clipboard.SetText(path);
            _renderer?.ShowWhisper($"已复制 · {path}");
        }
        catch
        {
            _renderer?.ShowWhisper("复制路径失败（剪贴板被占用）");
        }
    }

    private void OnPathDeleteRequested(DeleteResolution resolution)
    {
        if (resolution.Kind == DeleteTargetKind.BlockedUpstreamBreadcrumb)
        {
            _renderer?.ShowWhisper(resolution.FeedbackMessage ?? "上游路径仅用于导航，不支持删除");
            return;
        }

        if (_repository == null || string.IsNullOrWhiteSpace(resolution.TargetPrefix))
            return;

        // 单终点节点仅精确软删该条记录（绝不级联清光子路径或整盘历史）；聚合根与支脉段按前缀精准级联软删
        var isPrefixDelete = resolution.Kind is DeleteTargetKind.ClusterRoot or DeleteTargetKind.BranchSegment;
        if (isPrefixDelete)
        {
            _repository.SoftDeleteByPrefix(resolution.TargetPrefix);
        }
        else
        {
            _repository.SoftDeleteExact(resolution.TargetPrefix);
        }

        _dwellTracker?.InvalidatePath(resolution.TargetPrefix, isPrefixDelete);
        _renderer?.TriggerRipple(0.5f, 0.85f);
        _renderer?.ShowWhisper(resolution.FeedbackMessage ?? "已移除路径");
        TriggerBackgroundExistenceSync(force: true);
    }

    private void OnFavoriteToggleRequested(WaveNode node)
    {
        if (_repository == null) return;
        var nextFav = !node.IsFavorite;
        if (nextFav)
        {
            // 收藏时仅精准收藏该节点自身的 RootPath（不连带把聚合下临时子目录全打上收藏，避免子目录删后残留失效收藏）
            _repository.SetFavoriteByPath(node.RootPath, true);
        }
        else
        {
            // 取消收藏时同步清除子支脉与被祖先自吸收的父目录记录，彻底杜绝僵尸收藏
            var ids = node.GetAllRecordIds().ToList();
            _repository.SetFavoriteByIds(ids, false);
            _repository.SetFavoriteByPath(node.RootPath, false);
        }
        TriggerBackgroundExistenceSync(force: true);
        _renderer?.ShowWhisper(nextFav ? $"★ 已收藏「{node.Label}」" : $"已取消收藏「{node.Label}」");
    }

    private async void OnFilesDroppedOnPath(string[] files, string destDir, FileDropAction action)
    {
        var result = await _archiveService.ArchiveAsync(files, destDir, action);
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

        var dockMenu = new WinForms.ToolStripMenuItem("停靠位置");
        var dockRight = new WinForms.ToolStripMenuItem("屏幕右侧边缘", null, (_, _) => SwitchDock(DockEdge.Right));
        var dockLeft = new WinForms.ToolStripMenuItem("屏幕左侧边缘（无滚动条）", null, (_, _) => SwitchDock(DockEdge.Left));
        var dockBottom = new WinForms.ToolStripMenuItem("底部任务栏上沿", null, (_, _) => SwitchDock(DockEdge.Bottom));
        dockMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { dockRight, dockLeft, dockBottom });

        var themeMenu = new WinForms.ToolStripMenuItem("主题适配");
        var themeAdaptive = new WinForms.ToolStripMenuItem("7段实时背景折射渐变（推荐）", null, (_, _) => SwitchTheme(ThemePreference.AutoAdaptive));
        var themeAuto = new WinForms.ToolStripMenuItem("跟随 Windows 系统", null, (_, _) => SwitchTheme(ThemePreference.FollowSystem));
        var themeDark = new WinForms.ToolStripMenuItem("静谧暗色", null, (_, _) => SwitchTheme(ThemePreference.Dark));
        var themeLight = new WinForms.ToolStripMenuItem("温润浅色", null, (_, _) => SwitchTheme(ThemePreference.Light));
        themeMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { themeAdaptive, themeAuto, themeDark, themeLight });

        var paletteMenu = new WinForms.ToolStripMenuItem("固定主题配色");
        var palSilver = new WinForms.ToolStripMenuItem("月白液银", null, (_, _) => SwitchPalette(WavePaletteKind.MoonSilver));
        var palCyan = new WinForms.ToolStripMenuItem("青岚微光", null, (_, _) => SwitchPalette(WavePaletteKind.CyanMist));
        var palSand = new WinForms.ToolStripMenuItem("暖砂纸墨", null, (_, _) => SwitchPalette(WavePaletteKind.WarmSand));
        paletteMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { palSilver, palCyan, palSand });

        var branchMenu = new WinForms.ToolStripMenuItem("支脉样式");
        var brSilk = new WinForms.ToolStripMenuItem("并流光丝（推荐）", null, (_, _) => SwitchBranchStyle(BranchStyleKind.SilkFilament));
        var brClean = new WinForms.ToolStripMenuItem("纯留白", null, (_, _) => SwitchBranchStyle(BranchStyleKind.MinimalClean));
        branchMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { brSilk, brClean });

        var dropMenu = new WinForms.ToolStripMenuItem("拖放文件默认动作（拖时按 Ctrl 复制 / Shift 移动）");
        var dropMove = new WinForms.ToolStripMenuItem("移动文件（推荐）", null, (_, _) => SwitchDropAction(FileDropAction.Move));
        var dropCopy = new WinForms.ToolStripMenuItem("复制文件", null, (_, _) => SwitchDropAction(FileDropAction.Copy));
        dropMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { dropMove, dropCopy });

        var privacyItem = new WinForms.ToolStripMenuItem("隐私模式（暂停无感记录）", null, (_, _) => TogglePrivacyMode());

        var autostartMenu = new WinForms.ToolStripMenuItem("开机自动启动");
        var autostartFast = new WinForms.ToolStripMenuItem("极速抢跑自启（零延迟，需一次 UAC）", null, (_, _) => ToggleAutostart(fastMode: true));
        var autostartReg = new WinForms.ToolStripMenuItem("普通注册表自启（免管理员）", null, (_, _) => ToggleAutostart(fastMode: false));
        var autostartOff = new WinForms.ToolStripMenuItem("关闭开机自启", null, (_, _) => DisableAutostart());
        autostartMenu.DropDownItems.AddRange(new WinForms.ToolStripItem[] { autostartFast, autostartReg, autostartOff });

        var dataMenu = new WinForms.ToolStripMenuItem("历史与数据管理");
        dataMenu.DropDownItems.Add("立即导入当前打开的文件夹", null, async (_, _) => await ImportOpenExplorerNowAsync());
        dataMenu.DropDownItems.Add("打开便携数据目录 (data)", null, (_, _) => OpenPortableDataDirectory());
        dataMenu.DropDownItems.Add("清理已不存在的失效路径", null, (_, _) => PruneMissingPaths());
        dataMenu.DropDownItems.Add("清空非收藏历史记录", null, (_, _) => ClearNonFavoriteHistory());
        dataMenu.DropDownItems.Add(new WinForms.ToolStripSeparator());
        dataMenu.DropDownItems.Add("卸载准备：清除自启项并退出（保留 data）", null, (_, _) => RunInAppUninstall(deleteData: false));
        dataMenu.DropDownItems.Add("彻底清理：清除自启项与 data 并退出", null, (_, _) => RunInAppUninstall(deleteData: true));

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

            // 使用后台缓存的自启状态，绝不在 UI 线程 menu.Opening 中同步拉起 schtasks.exe 造成右键卡顿
            var autoStatus = _cachedAutostartStatus;
            autostartFast.Checked = autoStatus.Mode == AutostartMode.FastLogonTask;
            autostartReg.Checked = autoStatus.Mode == AutostartMode.RegistryRun;
            autostartOff.Checked = autoStatus.Mode == AutostartMode.None;
            _ = Task.Run(() => _cachedAutostartStatus = _startupManager.GetStatus());
        };

        menu.Items.Add(dockMenu);
        menu.Items.Add(themeMenu);
        menu.Items.Add(paletteMenu);
        menu.Items.Add(branchMenu);
        menu.Items.Add(dropMenu);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(autostartMenu);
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
        if (_overlayWindow != null) _overlayWindow.DefaultDropAction = action;
        _renderer?.ShowWhisper(action == FileDropAction.Move ? "默认拖放模式：移动文件" : "默认拖放模式：复制文件");
    }

    private void TogglePrivacyMode()
    {
        _settings.PrivacyMode = !_settings.PrivacyMode;
        _settingsStore?.Save(_settings);
        if (_explorerMonitor != null) _explorerMonitor.IsPaused = _settings.PrivacyMode;
        if (_trayIcon != null)
        {
            var oldIcon = _trayIcon.Icon;
            _trayIcon.Icon = CreateMinimalWaveIcon(_settings.PrivacyMode);
            oldIcon?.Dispose();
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
            TriggerBackgroundExistenceSync(force: true);
            _renderer?.TriggerRipple(0.4f, 1.3f);
            _renderer?.ShowWhisper(count > 0 ? $"已导入 {count} 个已打开的文件夹" : "当前没有已打开的资源管理器窗口");
        });
    }

    private async void PruneMissingPaths()
    {
        if (_repository == null) return;
        var removed = await Task.Run(() => _repository.PruneMissingDirectories());
        TriggerBackgroundExistenceSync(force: true);
        await Dispatcher.InvokeAsync(() =>
            _renderer?.ShowWhisper(removed > 0 ? $"已清理 {removed} 条失效路径" : "所有路径均有效"));
    }

    private void ClearNonFavoriteHistory()
    {
        if (_repository == null) return;
        var removed = _repository.ClearHistory(keepFavorites: true);
        _dwellTracker?.Reset();
        TriggerBackgroundExistenceSync(force: true);
        _renderer?.ShowWhisper($"已清空 {removed} 条非收藏历史");
    }

    private async void ToggleAutostart(bool fastMode)
    {
        var exe = AppDataPaths.GetExecutablePath();
        var res = await Task.Run(() => fastMode
            ? _startupManager.EnableFastOrFallback(exe)
            : _startupManager.EnableRegistryAutostart(exe));
        _cachedAutostartStatus = await Task.Run(() => _startupManager.GetStatus());
        await Dispatcher.InvokeAsync(() => _renderer?.ShowWhisper(res.Message));
    }

    private async void DisableAutostart()
    {
        var res = await Task.Run(() => _startupManager.DisableAll(allowUacForTask: true));
        _cachedAutostartStatus = await Task.Run(() => _startupManager.GetStatus());
        await Dispatcher.InvokeAsync(() => _renderer?.ShowWhisper(res.Message));
    }

    private static void OpenPortableDataDirectory()
    {
        try
        {
            Directory.CreateDirectory(AppDataPaths.DataDirectory);
            Process.Start(JumpRouter.BuildLaunchStartInfo(AppDataPaths.DataDirectory));
        }
        catch { }
    }

    private async void RunInAppUninstall(bool deleteData)
    {
        var res = await Task.Run(() => _startupManager.DisableAll(allowUacForTask: true));
        _cachedAutostartStatus = await Task.Run(() => _startupManager.GetStatus());
        if (!res.Succeeded)
        {
            await Dispatcher.InvokeAsync(() => _renderer?.ShowWhisper(res.Message));
            return;
        }

        _isUninstalling = true;
        _existenceTimer?.Stop();
        _explorerMonitor?.Dispose();
        _explorerMonitor = null;
        _dwellTracker?.Dispose();
        _dwellTracker = null;
        _keyboardHook?.Dispose();
        _keyboardHook = null;

        if (deleteData)
        {
            // 等待在途后台存在性巡检退出后再释放数据库并删除 data 目录，杜绝 SQLite 文件锁与 crash.log 复燃
            await Task.Run(() =>
            {
                for (var i = 0; i < 30 && Volatile.Read(ref _existenceCheckRunning) == 1; i++)
                {
                    Thread.Sleep(50);
                }
            });

            _repository?.Dispose();
            _repository = null;
            TryDeleteDirectorySafe(AppDataPaths.DataDirectory);
        }

        Shutdown();
    }

    private bool TryHandleCliUninstall(string[] args)
    {
        if (args.Length == 0) return false;
        var deleteAll = args.Any(a => a.Equals("--uninstall-all", StringComparison.OrdinalIgnoreCase));
        var uninstallOnly = deleteAll || args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));
        if (!uninstallOnly) return false;

        _isUninstalling = true;

        // 1. 先温和关闭其他正在运行的 PathPilot 实例，超时再强制结束，释放托盘图标与数据库锁
        var currentPid = Environment.ProcessId;
        foreach (var proc in Process.GetProcessesByName("PathPilot"))
        {
            try
            {
                if (proc.Id != currentPid)
                {
                    try { proc.CloseMainWindow(); } catch { }
                    if (!proc.WaitForExit(1500))
                    {
                        proc.Kill(entireProcessTree: false);
                        proc.WaitForExit(3000);
                    }
                }
            }
            catch { }
            finally { proc.Dispose(); }
        }

        // 2. 彻底移除所有自启注册表项与极速计划任务；若用户取消 UAC 失败，返回非零退出码且绝不误删数据
        var res = _startupManager.DisableAll(allowUacForTask: true);
        if (!res.Succeeded)
        {
            Environment.ExitCode = 1;
            return true;
        }

        // 3. 若指定 --uninstall-all，直接清理同级 data 目录（不触发探测创建）
        if (deleteAll)
        {
            TryDeleteDirectorySafe(AppDataPaths.GetPortableDataDirectoryWithoutProbe());
        }

        Environment.ExitCode = 0;
        return true;
    }

    private static void TryDeleteDirectorySafe(string dir)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch { }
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
        var hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(hIcon);
        }
    }

    private void LogCrash(string kind, Exception ex)
    {
        if (_isUninstalling) return;
        try
        {
            var crashPath = AppDataPaths.CrashLogPath;
            var dir = Path.GetDirectoryName(crashPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.AppendAllText(
                crashPath,
                $"[{DateTimeOffset.Now:O}] {kind}: {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        _existenceTimer?.Stop();
        _explorerMonitor?.Dispose();
        _dwellTracker?.Dispose();
        _keyboardHook?.Dispose();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            var icon = _trayIcon.Icon;
            _trayIcon.Icon = null;
            icon?.Dispose();
            _trayIcon.Dispose();
        }
        _overlayWindow?.Close();
        _renderer?.Dispose();
        _shellInterop?.Dispose();
        _repository?.Dispose();
        if (_ownsMutex)
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}

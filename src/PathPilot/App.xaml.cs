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
using PathPilot.Core.LiveExplorer;
using PathPilot.Core.Models;
using PathPilot.Core.Validation;
using PathPilot.Overlay;
using PathPilot.Overlay.CelestialOrb;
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

    private const string MutexName = @"Local\PathPilot_SingleInstance_Mutex";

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
    private readonly DirectorySnapshotReader _snapshotReader = new();
    private LiveExplorerService? _liveExplorerService;

    private FluidWaveRenderer? _renderer;
    private OverlayWindow? _overlayWindow;
    private CelestialOrbRenderer? _orbRenderer;
    private CelestialOrbWindow? _orbWindow;
    private TrayMenuWindow? _trayMenu;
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

        // 支持图形化卸载界面：PathPilot.exe --uninstall-ui（由同目录 Uninstall.exe 零黑框唤起）
        if (e.Args.Any(a => a.Equals("--uninstall-ui", StringComparison.OrdinalIgnoreCase)))
        {
            _isUninstalling = true;
            var ui = new UninstallWindow(_startupManager);
            ui.ShowDialog();
            Shutdown();
            return;
        }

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

        _explorerMonitor = new ExplorerMonitor(_shellInterop, Dispatcher);
        _explorerMonitor.ExplorerLocationChanged += OnExplorerLocationChanged;
        _explorerMonitor.LiveWindowsChanged += OnLiveExplorerWindowsChanged;

        // 2.5 初始化模块 B「在场资源管理器」服务（极简纯粹，不留冗余恢复现场）
        _liveExplorerService = new LiveExplorerService(_shellInterop, _snapshotReader);
        _liveExplorerService.LiveStateUpdated += OnLiveExplorerStateUpdated;

        // 3. 初始化模块 A「活体光波」渲染器与原生零拷贝宿主窗口
        _renderer = new FluidWaveRenderer
        {
            Dock = _settings.Dock,
            IsDarkTheme = NativeMethods.IsWindowsDarkMode(),
            Palette = WavePaletteKind.MoonSilver,
            BranchStyle = BranchStyleKind.SilkFilament
        };

        _overlayWindow = new OverlayWindow(_renderer)
        {
            AutoAdaptiveTheme = true,
            DefaultDropAction = _settings.FileDropAction
        };
        _overlayWindow.PathJumpRequested += OnPathJumpRequested;
        _overlayWindow.ShellCommandRequested += OnShellCommandRequested;
        _overlayWindow.BuiltInActionRequested += OnBuiltInActionRequested;
        _overlayWindow.FavoriteToggleRequested += OnFavoriteToggleRequested;
        _overlayWindow.PathCopyRequested += OnPathCopyRequested;
        _overlayWindow.PathDeleteRequested += OnPathDeleteRequested;
        _overlayWindow.FilesDroppedOnPath += OnFilesDroppedOnPath;
        _overlayWindow.SearchQueryChanged += RebuildWaveFromCache;
        _overlayWindow.WaveExpanded += () => TriggerBackgroundExistenceSync(force: false);

        // 3.5 初始化模块 B「在场星环」3D 土星环渲染器与原生零拷贝宿主窗口
        _renderer.ReserveBottomRightForOrb = _settings.EnableCelestialOrb;
        _orbRenderer = new CelestialOrbRenderer
        {
            IsDarkTheme = NativeMethods.IsWindowsDarkMode()
        };
        _orbWindow = new CelestialOrbWindow(_orbRenderer)
        {
            // 仅托盘菜单展开时抑制星环；允许从光波无缝滑入星环并自动接力收起光波
            IsWakeSuppressed = () => _trayMenu?.IsVisible == true
        };
        _overlayWindow.IsSuppressed = () => _orbWindow?.IsOrbOpen == true;

        _orbWindow.TopLevelShellWindowEvent += (hwnd, created) =>
            _explorerMonitor?.NotifyTopLevelWindowShellEvent(hwnd, created);
        _orbWindow.OrbOpened += OnOrbOpened;
        _orbWindow.OpenThisPcRequested += OnOpenThisPcRequested;
        _orbWindow.LinkDropRequested += OnOrbLinkDropRequested;
        _orbWindow.WindowActivateRequested += OnLiveWindowActivateRequested;
        _orbWindow.WindowCloseRequested += OnLiveWindowCloseRequested;
        _orbWindow.SplitTileRequested += OnLiveSplitTileRequested;
        _orbWindow.ClearAllRequested += OnLiveClearAllRequested;

        _explorerMonitor.LiveTrackingEnabled = _settings.EnableCelestialOrb;

        // 4. 先立刻展示已落库记录抢跑首帧，后台延迟执行路径存在性校验与首次空库导入，最大化冷启动速度
        _cachedValidRecords = _repository.GetActiveRecords(300);
        RebuildWaveFromCache(string.Empty);

        // 每 30 秒后台温和巡检一次本地固定盘路径是否被移走/改名/删除（模块 A 关闭时静默跳过）
        _existenceTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _existenceTimer.Tick += (_, _) =>
        {
            if (_settings.EnableFluidWave) TriggerBackgroundExistenceSync(force: true);
        };
        _existenceTimer.Start();

        // 5. 启动无焦点键盘过滤器（模块 A 展开盲打/复制/删除；模块 B 展开仅轻量 Esc/Enter/Delete/方向键，零全局热键）
        _keyboardHook = new KeyboardFilterHook(
            shouldIntercept: () => _settings.EnableFluidWave && (_orbWindow?.IsOrbOpen != true) && _renderer.IsExpanded && _renderer.IsCursorInWaveArea,
            hasActionTarget: () => _renderer.WantsPointerCursor,
            isSelectAllActive: () => _renderer.IsSelectAllActive,
            isSearchEmpty: () => string.IsNullOrEmpty(_renderer.SearchQuery),
            onChar: ch => _overlayWindow.DispatchSearchChar(ch),
            onBackspace: () => _overlayWindow.DispatchSearchBackspace(),
            onEnter: () => _overlayWindow.DispatchSearchConfirm(),
            onEscape: () => _overlayWindow.DispatchSearchClear(),
            onCopy: () => _overlayWindow.DispatchCopyHovered(),
            onSelectAll: () => _overlayWindow.DispatchSelectAll(),
            onDelete: () => _overlayWindow.DispatchDeleteHovered(),
            isOrbOpen: () => _settings.EnableCelestialOrb && (_orbWindow?.IsOrbOpen == true),
            onOrbEscape: () => _orbWindow?.DispatchEscape(),
            onOrbDelete: () => _orbWindow?.DispatchDeleteActive(),
            onOrbEnter: () => _orbWindow?.DispatchEnterActivate(),
            onOrbArrow: dir => _orbWindow?.DispatchArrowStep(dir));
        _keyboardHook.Start();

        SetupTrayIcon();
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

        _overlayWindow.SetModuleEnabled(_settings.EnableFluidWave);
        _overlayWindow.Show();

        _orbWindow.SetModuleEnabled(_settings.EnableCelestialOrb);
        _orbWindow.Show();

        _explorerMonitor.Start();
        if (_settings.EnableFluidWave)
        {
            _renderer.TriggerRipple(0.5f, 1.0f);
        }

        // 延迟 900ms 在后台启动首次空库扫描、在场窗口首扫、存在性校验与异步自启状态读取，不抢占开机首帧
        _ = Task.Run(async () =>
        {
            await Task.Delay(900);
            _cachedAutostartStatus = _startupManager.GetStatus();
            if (_settings.EnableCelestialOrb)
            {
                await RefreshLiveExplorerAsync(includeSnapshots: true, pulseOnChange: false);
            }
            if (_settings.EnableFluidWave)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    InitializeRecordsIfEmptyAsync();
                    TriggerBackgroundExistenceSync(force: true);
                });
            }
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

                // 保留巡检快照，写回时跳过检查期间新收藏或重新访问的路径。
                _repository.PruneMissingRecords(eval.MissingNonFavorites);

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
        var result = await _jumpRouter.JumpToAsync(path);
        if (!result.Succeeded)
        {
            // 若点击时发现该目录刚刚被删/移走，立即触发一次后台同步把死路径清干净
            TriggerBackgroundExistenceSync(force: true);
            await Dispatcher.InvokeAsync(() => _renderer?.ShowWhisper(result.Message));
        }
        else if (result.Message.StartsWith("已激活窗口", StringComparison.Ordinal))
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

    private void OnBuiltInActionRequested(WaveBuiltInAction action)
    {
        if (action == WaveBuiltInAction.ClearHistory)
        {
            ClearNonFavoriteHistory();
        }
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
        _trayMenu = new TrayMenuWindow();
        _trayMenu.WaveModuleToggled += ToggleWaveModule;
        _trayMenu.OrbModuleToggled += ToggleOrbModule;
        _trayMenu.DockSelected += SwitchDock;
        _trayMenu.DropActionSelected += SwitchDropAction;
        _trayMenu.AutostartToggled += ToggleAutostartSingle;
        _trayMenu.ExitRequested += () => Shutdown();

        _trayIcon = new WinForms.NotifyIcon
        {
            Text = "PathPilot",
            Icon = CreateMinimalWaveIcon(),
            Visible = true
        };

        // 左键或右键点击托盘图标均弹出极简现代悬浮卡片，彻底告别 Win98 ContextMenuStrip
        _trayIcon.MouseUp += (_, e) =>
        {
            if (e.Button is WinForms.MouseButtons.Left or WinForms.MouseButtons.Right)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_trayMenu == null) return;
                    if (_trayMenu.IsVisible)
                    {
                        _trayMenu.Hide();
                        return;
                    }
                    _trayMenu.ShowNearCursor(
                        _settings.EnableFluidWave,
                        _settings.EnableCelestialOrb,
                        _settings.Dock,
                        _settings.FileDropAction,
                        _cachedAutostartStatus.IsEnabled);
                    _ = Task.Run(() =>
                    {
                        var fresh = _startupManager.GetStatus();
                        _cachedAutostartStatus = fresh;
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (_trayMenu?.IsVisible == true)
                                _trayMenu.RefreshAutostartState(fresh.IsEnabled);
                        });
                    });
                });
            }
        };
    }

    private void ToggleWaveModule(bool enabled)
    {
        _settings.EnableFluidWave = enabled;
        _settingsStore?.Save(_settings);
        _overlayWindow?.SetModuleEnabled(enabled);
        if (enabled)
        {
            _renderer?.TriggerRipple(0.5f, 1.0f);
        }
    }

    private void ToggleOrbModule(bool enabled)
    {
        _settings.EnableCelestialOrb = enabled;
        _settingsStore?.Save(_settings);
        if (_renderer != null) _renderer.ReserveBottomRightForOrb = enabled;
        if (_explorerMonitor != null) _explorerMonitor.LiveTrackingEnabled = enabled;
        _orbWindow?.SetModuleEnabled(enabled);
        if (enabled)
        {
            _ = RefreshLiveExplorerAsync(includeSnapshots: true, pulseOnChange: true);
        }
    }

    private void OnLiveExplorerWindowsChanged()
    {
        if (!_settings.EnableCelestialOrb) return;
        _ = RefreshLiveExplorerAsync(includeSnapshots: _orbWindow?.IsOrbOpen == true, pulseOnChange: true);
    }

    private void OnOrbOpened()
    {
        _overlayWindow?.ForceCollapseForOrbHandoff();
        _ = RefreshLiveExplorerAsync(includeSnapshots: true, pulseOnChange: false);
    }

    private void OnOpenThisPcRequested()
    {
        ShellInterop.OpenThisPc();
    }

    private void OnOrbLinkDropRequested(ResolvedLocalTarget target, bool openExternal)
    {
        if (openExternal && !target.IsDirectory)
        {
            ShellInterop.OpenWithDefaultApp(target.FullPath);
            return;
        }

        if (target.IsDirectory && _jumpRouter != null)
        {
            _ = _jumpRouter.JumpToAsync(target.FullPath);
            return;
        }

        ShellInterop.RevealInExplorer(target.FullPath, target.IsDirectory);
    }

    private async Task RefreshLiveExplorerAsync(bool includeSnapshots, bool pulseOnChange)
    {
        if (_liveExplorerService == null) return;
        try
        {
            var prevCount = _liveExplorerService.CurrentWindows.Count;
            var wins = await _liveExplorerService.RefreshAsync(includeSnapshots);
            _explorerMonitor?.ReplaceKnownExplorerHwnds(wins.Select(w => w.Hwnd));
            if (pulseOnChange && wins.Count != prevCount)
            {
                await Dispatcher.InvokeAsync(() => _orbRenderer?.TriggerOrbPulse(0.85f));
            }
        }
        catch
        {
            // ignore background refresh error
        }
    }

    private void OnLiveExplorerStateUpdated(IReadOnlyList<LiveExplorerWindow> windows)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _orbWindow?.NotifyLiveStateUpdated(windows, pulseOnChange: false);
        });
    }

    private void OnLiveWindowActivateRequested(LiveExplorerWindow win)
    {
        if (_liveExplorerService == null) return;
        if (_liveExplorerService.ActivateWindow(win.Hwnd))
        {
            _orbWindow?.ShowWhisper($"已切换 · {win.DisplayPath}");
        }
        else
        {
            _ = RefreshLiveExplorerAsync(includeSnapshots: true, pulseOnChange: false);
        }
    }

    private void OnLiveWindowCloseRequested(LiveExplorerWindow win)
    {
        if (_liveExplorerService == null) return;
        if (!_liveExplorerService.CloseWindow(win.Hwnd)) return;
        _orbWindow?.ShowWhisper($"已关闭 · {win.DisplayPath}");

        _ = Task.Run(async () =>
        {
            await Task.Delay(260);
            await RefreshLiveExplorerAsync(includeSnapshots: _orbWindow?.IsOrbOpen == true, pulseOnChange: false);
        });
    }

    private void OnLiveSplitTileRequested(LiveExplorerWindow left, LiveExplorerWindow right)
    {
        if (_liveExplorerService == null) return;
        if (_liveExplorerService.TileSideBySide(left.Hwnd, right.Hwnd))
        {
            _orbWindow?.ShowWhisper($"左右 50/50 并排 · {left.CurrentFolder} ⇄ {right.CurrentFolder}");
        }
    }

    private void OnLiveClearAllRequested()
    {
        if (_liveExplorerService == null) return;
        var count = _liveExplorerService.ClearAllWindows();
        if (count > 0)
        {
            _orbWindow?.ShowWhisper($"已全部关闭 {count} 个资源管理器");
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(320);
            await RefreshLiveExplorerAsync(includeSnapshots: false, pulseOnChange: false);
        });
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

    private void SwitchDropAction(FileDropAction action)
    {
        _settings.FileDropAction = action;
        _settingsStore?.Save(_settings);
        if (_overlayWindow != null) _overlayWindow.DefaultDropAction = action;
        _renderer?.ShowWhisper(action == FileDropAction.Move ? "默认拖放：移动文件" : "默认拖放：复制文件");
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
        _renderer?.TriggerRipple(0.5f, 1.0f);
        _renderer?.ShowWhisper(removed > 0 ? $"已清空 {removed} 条非收藏历史（收藏已保留）" : "当前没有可清空的非收藏历史");
    }

    private async void ToggleAutostartSingle()
    {
        var currentlyEnabled = _cachedAutostartStatus.IsEnabled;
        if (currentlyEnabled)
        {
            var res = await Task.Run(() => _startupManager.DisableAll(allowUacForTask: true));
            _cachedAutostartStatus = await Task.Run(() => _startupManager.GetStatus());
            await Dispatcher.InvokeAsync(() => _renderer?.ShowWhisper(res.Message));
            return;
        }

        var exe = AppDataPaths.GetExecutablePath();
        if (StartupManager.IsRunningFromTempDirectory(exe))
        {
            _renderer?.ShowWhisper("请先将压缩包解压到固定目录，再开启开机自启");
            return;
        }

        // 默认自动优先尝试零延迟极速自启，若取消 UAC 则静默回退免管理员自启，无需用户理解底层机制
        var enableRes = await Task.Run(() => _startupManager.EnableFastOrFallback(exe));
        _cachedAutostartStatus = await Task.Run(() => _startupManager.GetStatus());
        await Dispatcher.InvokeAsync(() => _renderer?.ShowWhisper(enableRes.Message));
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

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || _trayIcon == null) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_trayIcon == null) return;
            var oldIcon = _trayIcon.Icon;
            _trayIcon.Icon = CreateMinimalWaveIcon();
            oldIcon?.Dispose();
        });
    }

    private static Icon CreateMinimalWaveIcon()
    {
        try
        {
            var resName = NativeMethods.IsWindowsTaskbarDarkMode()
                ? "PathPilot.Assets.tray_dark.ico"
                : "PathPilot.Assets.tray_light.ico";
            using var stream = typeof(App).Assembly.GetManifestResourceStream(resName);
            if (stream != null)
            {
                return new Icon(stream, new System.Drawing.Size(32, 32));
            }
        }
        catch { }

        return SystemIcons.Application;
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
        _trayMenu?.Close();
        _orbWindow?.Close();
        _orbRenderer?.Dispose();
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

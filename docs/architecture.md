# PathPilot · 系统架构蓝图（方向 A 收官版）

> 目标：打造一款轻量、零卡顿、无传统窗口感的 Windows 11 环境态路径导航工具。
> 底层采集、聚类与跳转引擎与视觉表现层彻底解耦，当前已完成 **方向 A（活体光波）** 完整闭环，未来可无痛插拔 **方向 B（灵体航迹）** 与 **方向 C（极简桌宠）**。

---

## 1. 技术选型与实测指标

| 维度 | 选型 | 实测指标与说明 |
|---|---|---|
| 运行时与语言 | **C# / .NET 8 (`net8.0-windows`)** | Windows 原生 Win32/COM 一等公民，R2R 预编译开机秒起 |
| 窗口宿主与托盘 | **WPF (`RenderMode.SoftwareOnly`) + WinForms `NotifyIcon`** | 强制软件合成阻止加载 140MB+ D3D9 显卡驱动 DLL；自绘现代 4 行 WPF 托盘卡片 |
| 60fps 无框渲染 | **SkiaSharp (`SkiaSharp.Views.WPF`)** | 高速 CPU 矢量光栅化，展开稳帧 ~60fps、休眠呼吸 ~24fps |
| 本地存储 | **SQLite (`Microsoft.Data.Sqlite`)** | WAL 模式，绿色便携存放于 `<exe目录>\data\pathpilot.db`（只读目录时回退 `%LOCALAPPDATA%\PathPilot\`） |
| 实测资源占用 | 常驻 Private 内存 `~58 MB` · 轻量 R2R 分发包 `5.72 MB`（4 个纯净文件：`PathPilot.exe`、`Uninstall.exe`、`libSkiaSharp.dll`、`e_sqlite3.dll`） | 66/66 自动化与独立对抗性 QA 用例全通过 |

---

## 2. 实际目录与模块结构（`src/`）

```text
src/
├── PathPilot/
│   ├── PathPilot.csproj                        # net8.0-windows, Version 1.0.0, 低内存 Workstation GC
│   ├── Assets/
│   │   ├── app.ico                             # 方案 B 极简光波分叉丝脉（深墨色，exe 图标）
│   │   ├── tray_light.ico                      # 浅色任务栏托盘图标（深墨色）
│   │   └── tray_dark.ico                       # 深色任务栏托盘图标（月白色）
│   ├── App.xaml / App.xaml.cs                  # 入口、SoftwareOnly 锁定、单实例 Mutex、依赖装配、托盘与卸载入口
│   ├── Core/                                   # 纯领域逻辑（零 Win32/UI 依赖，100% 可单测）
│   │   ├── Models/
│   │   │   ├── PathRecord.cs                   # 持久化记录（分离 DisplayPath/NormPath，保留盘符根 '\' 与 UNC 前导 '\\'）
│   │   │   ├── WaveNode.cs                     # 光波焦点节点（含 SubsumedRecordIds 防僵尸收藏）
│   │   │   └── PathBranch.cs                   # 聚合节点下的子支脉
│   │   ├── Clustering/
│   │   │   └── LocalLcaClusterer.cs            # 纯拓扑 Radix Trie + 局部 LCA（maxDist <= 2、祖先自吸收、超深孤点隔离）
│   │   ├── Commands/
│   │   │   └── WaveCommandParser.cs            # 光波内指令解析：wt/pwsh/powershell/cmd + !/admin、搜索>终端、clear
│   │   ├── Deletion/
│   │   │   └── DeleteTargetResolver.cs         # 4 场景 Delete 解析（单节点 / 聚合根 / 支脉段 / 上游面包屑禁删）
│   │   ├── Filtering/
│   │   │   └── PathFilter.cs                   # 系统目录/全盘回收站/无效 UNC/24 级深度过滤
│   │   ├── Search/
│   │   │   └── PinyinMatcher.cs                # GB2312 一级字库 + 高频二级字拼音全拼/首字母/空格多词/斜杠匹配
│   │   ├── Validation/
│   │   │   └── PathExistenceChecker.cs         # 本地固定盘存在性校验（先于聚类，跳过网络盘/U盘，隔离失效收藏）
│   │   └── Dwell/
│   │       └── DwellTracker.cs                 # 停留防抖结算（>= 1.5s 入库，精准 InvalidatePath）
│   ├── Storage/                                # 绿色便携持久化层
│   │   ├── AppDataPaths.cs                     # <exe目录>\data\ 可写探测（DeleteOnClose）与只读回退
│   │   ├── PathRepository.cs                   # SQLite WAL（仅保留 path_records，零冗余事件日志表）
│   │   └── SettingsStore.cs                    # 原子写入 JSON 配置（停靠边、拖放默认动作）
│   ├── Platform/                               # Windows 原生互操作层
│   │   ├── NativeMethods.cs                    # P/Invoke（SetWinEventHook, WH_KEYBOARD_LL, WS_EX_TRANSPARENT, 主题检测）
│   │   ├── ShellInterop.cs                     # 专用 STA 线程读取 Win11 多标签 ShellTabWindowClass / IShellWindows
│   │   ├── ExplorerMonitor.cs                  # SetWinEventHook 纯事件驱动（仅认 CabinetWClass）
│   │   ├── JumpRouter.cs                       # 智能路由：优先激活匹配激活标签页窗口，否则 ShellExecute 直接打开
│   │   ├── TerminalLauncher.cs                 # 多终端启动（wt 转义分号、pwsh/powershell/cmd 提权 runas 保目录）
│   │   ├── FileArchiveService.cs               # 拖放归档（原地防改名、文件/目录重名递增避让、跳过符号链接）
│   │   ├── KeyboardFilterHook.cs               # 全局低级键盘钩子（GetAsyncKeyState + ToUnicode wFlags=4，拦截 Delete 防漏穿）
│   │   ├── BackdropLuminanceSampler.cs         # 7 段实时屏幕背景折射采样（HSL 保留色相 + 对立明度）
│   │   └── StartupManager.cs                   # 双轨开机自启（0 延迟任务计划抢跑 + HKCU\Run 自动回退 + 路径自愈）
│   └── Overlay/                                # 可插拔视觉与交互表现层
│       ├── IOverlayRenderer.cs                 # 抽象渲染器接口（供未来切换方向 B / C）
│       ├── OverlayWindow.xaml / .cs            # 透明无框顶层窗口、动态 WS_EX_TRANSPARENT、SysDragImage 拖放唤醒
│       ├── TrayMenuWindow.xaml / .cs           # 现代 Win11 风格 4 行极简托盘悬浮卡片
│       ├── UninstallWindow.xaml / .cs          # 现代 Win11 风格图形化卸载界面（白名单安全移除自身文件）
│       └── FluidWave/                          # 方向 A：活体光波实现
│           ├── FluidWaveRenderer.cs            # 3 层谐波、弹簧物理、C1 并流光丝、拖尾脉冲、Ctrl+A/clear 预览
│           └── WavePalettes.cs                 # 深/浅双套基础调色板
└── PathPilot.Uninstaller/                      # 独立极简 WinExe 引导器（约 185 KB，零黑框唤起 --uninstall-ui）
    ├── PathPilot.Uninstaller.csproj
    ├── Assets/uninstall.ico
    └── Program.cs
```

---

## 3. 核心数据流与穿透机制

### 3.1 无感捕获与自愈流
```text
Windows 前台/标题/焦点变更 (SetWinEventHook, 仅 CabinetWClass)
  ▼
ExplorerMonitor (120ms 防抖) → ShellInterop (专用 STA 线程匹配 Win11 ShellTabWindowClass)
  ▼
PathFilter (过滤系统目录/全盘回收站/超 24 级) → DwellTracker (停留 >= 1.5s)
  ▼
PathRepository.UpsertVisit (UPSERT 自动复活 is_deleted = 0)
  ▼
后台 PathExistenceChecker (固定盘存在性校验：精确 ID 清理普通死路径，剥离失效收藏)
  ▼
LocalLcaClusterer (Radix Trie 局部 LCA 聚类 + 祖先自吸收) → FluidWaveRenderer
```

### 3.2 透明窗口与零干扰鼠标穿透
- 采用 `AllowsTransparency="True"` + `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` + 动态内核级 `WS_EX_TRANSPARENT`；
- 休眠态全窗口 100% 穿透（零浏览器滚动条冲突），边缘 5px 轻驻 25ms 唤醒（避开右上角 86px 关闭按钮安全区）；拖动文件时通过 `FindWindow("SysDragImage", null)` 感知系统拖拽并在 24px 边缘即时解除穿透唤醒光波。

### 3.3 SQLite 数据表结构（`<exe目录>\data\pathpilot.db`）

```sql
CREATE TABLE IF NOT EXISTS path_records (
    id              TEXT    PRIMARY KEY,
    norm_path       TEXT    NOT NULL UNIQUE,   -- 规范化小写键（盘符保留末尾 '\'，UNC 保留 '\\'）
    display_path    TEXT    NOT NULL,          -- 原始大小写展示路径
    first_visit_utc INTEGER NOT NULL,
    last_visit_utc  INTEGER NOT NULL,
    visit_count     INTEGER NOT NULL DEFAULT 1,
    total_dwell_ms  INTEGER NOT NULL DEFAULT 0,
    is_favorite     INTEGER NOT NULL DEFAULT 0,
    is_deleted      INTEGER NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS idx_records_active_last
    ON path_records(is_deleted, is_favorite DESC, last_visit_utc DESC);
```

---

## 4. 里程碑完成状态与未来方向

- **Step 0 · 脚手架与交互定型**：✅ 已完成（三大概念留档 + 方向 A 离线原型）
- **M1 · 活体光波真机上屏**：✅ 已完成（透明穿透、7 段背景折射、$C^1$ 并流光丝、左/右/底停靠）
- **M2 · 真实采集、跳转与拖放归档**：✅ 已完成（Win11 多标签、停留防抖、SQLite WAL、文件拖拽归档）
- **M2.5 · 数据健壮与全套交互手势**：✅ 已完成（存在性自愈、4 场景 Delete、中键/`Ctrl+C` 复制、拼音搜索 + 首轮独立 QA 修复）
- **M3 · 便携绿色版、终端指令、极速自启与现代 UI 收官**：✅ 已完成（`<exe>\data\` 便携存储、光波内 `wt`/`pwsh`/`cmd!` 终端指令与 `Ctrl+A→Delete`/`clear` 清理、现代 4 行 WPF 托盘、0 延迟抢跑自启、零黑框 `Uninstall.exe` 图形卸载、单色极简分叉图标、SoftwareOnly 内存压降 -77% + 次轮独立 QA 修复）
- **后续可选演进（未阻塞 v1.0）**：官网与可视化使用教程页、全屏游戏/视频静默（按需）、键盘全局唤起快捷键（按需）、方向 B（灵体航迹）与方向 C（极简桌宠）视觉插件。

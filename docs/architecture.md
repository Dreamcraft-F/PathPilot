# PathPilot v2 · 系统架构蓝图

> 目标：打造一款轻量、零卡顿、无传统窗口感的 Windows 11 环境态路径导航工具。
> 底层采集、聚类与跳转引擎与视觉表现层彻底解耦，确保当前优先实现 **方向 A（活体光波）**，未来可无痛插拔 **方向 B（灵体航迹）** 与 **方向 C（极简桌宠）**。

---

## 1. 技术选型与性能预算

| 维度 | 选型 | 理由 / 预算 |
|---|---|---|
| 运行时与语言 | **C# / .NET 8 (`net8.0-windows`)** | Windows 原生 Win32/COM/UIA 一等公民，编译 3~8 秒 |
| 窗口宿主与托盘 | **WPF + WinForms `NotifyIcon`** | 内置托盘图标（零额外依赖），支持多屏与高 DPI |
| 60fps 无框渲染 | **SkiaSharp (`SkiaSharp.Views.WPF`)** | GPU/高速矢量渲染，直接对应原型 Canvas 的贝塞尔与流光原语 |
| 本地存储 | **SQLite (`Microsoft.Data.Sqlite`)** | WAL 模式，文件置于 `%LOCALAPPDATA%\PathPilot\pathpilot.db` |
| 资源预算 | 空闲 CPU `< 0.1%` · 展开 60fps `< 2%` · 常驻内存 `< 40MB` · 单文件发布 `< 25MB`（依赖运行时 `< 3MB`） | — |

---

## 2. 分层与目录结构规划（`src/`）

```text
src/
└── PathPilot/
    ├── PathPilot.csproj
    ├── App.xaml / App.xaml.cs                  # 启动入口、单实例 Mutex、依赖装配、系统托盘
    ├── Core/                                   # 纯领域逻辑（零 Win32/UI 依赖，100% 可单测）
    │   ├── Models/
    │   │   ├── PathRecord.cs                   # 持久化路径记录（分离 DisplayPath / NormPath）
    │   │   ├── WaveNode.cs                     # 光波展示节点（单点或 Local LCA 聚合节点）
    │   │   └── PathBranch.cs                   # 聚合节点下的子支脉
    │   ├── Clustering/
    │   │   └── LocalLcaClusterer.cs            # 纯拓扑 Radix Trie + 局部 LCA（maxDist <= 2）
    │   ├── Filtering/
    │   │   └── PathFilter.cs                   # 系统目录/临时目录/深度过滤
    │   └── Dwell/
    │       └── DwellTracker.cs                 # 停留防抖结算（>1.5s 入库 + 累计真实停留时长）
    ├── Storage/                                # 数据持久化层
    │   ├── PathRepository.cs                   # SQLite CRUD + UPSERT 复活 + 安全前缀删除
    │   └── SettingsStore.cs                    # JSON 配置（停靠边、配色、自启开关等）
    ├── Platform/                               # Windows 原生互操作层
    │   ├── NativeMethods.cs                    # P/Invoke 集中声明（SetWinEventHook, DWM, HitTest）
    │   ├── ExplorerMonitor.cs                  # SetWinEventHook + Win11 多标签 ShellTabWindowClass 读取
    │   ├── JumpRouter.cs                       # 智能路由：#32770 对话框注入 / 激活已有标签 / 新开窗口
    │   ├── FileArchiveService.cs               # 拖放文件移动/复制归档
    │   └── FullscreenDetector.cs               # 全屏游戏/视频检测（自动静默降帧）
    └── Overlay/                                # 可插拔视觉与交互表现层
        ├── IOverlayRenderer.cs                 # 抽象渲染器接口（未来可切换 A / B / C 皮肤）
        ├── OverlayWindow.xaml / .cs            # 全屏透明无框顶层窗口 + WM_NCHITTEST 选择性鼠标穿透
        └── FluidWave/                          # 方向 A：活体光波实现
            ├── FluidWaveRenderer.cs            # 3 层谐波、弹簧物理、C1 并流光丝、拖尾流光脉冲
            ├── WaveHitTester.cs                # 主轴即时切换 + 支脉侧走廊锁定 + 逐段面包屑命中
            └── WavePalettes.cs                 # 月白液银 / 青岚微光 / 暖砂纸墨（深/浅双套）
```

---

## 3. 核心数据流

### 3.1 无感捕获与停留防抖流
```text
Windows 前台/标题变更 (SetWinEventHook)
  │  仅响应 CabinetWClass（绝不因 explorer.exe 误匹配桌面/任务栏）
  ▼
ExplorerMonitor（专用 STA 线程读取 ShellTabWindowClass + IShellWindows）
  │  精准解析 Win11 当前活跃标签页真实路径（保留原始大小写 & 盘符根目录 '\'）
  ▼
PathFilter（过滤系统/临时/非法路径）
  ▼
DwellTracker（停留防抖 >= 1.5s 才触发落库；切走时结算真实 DwellMs）
  ▼
PathRepository.Upsert()（若旧记录曾被软删除，自动重置 is_deleted = 0）
  ▼
Overlay 收到 PathCaptured 事件 → 触发光波涟漪 + 重算 LocalLcaClusterer
```

### 3.2 透明窗口与零干扰鼠标穿透机制
采用 **WPF 透明置顶窗口（`AllowsTransparency="True"`, `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`）+ `WM_NCHITTEST` 选择性穿透**：
- **休眠态**：仅屏幕停靠边缘 **8px 极细感应带** 响应鼠标命中，屏幕其余 99.5% 区域返回 `HTTRANSPARENT`，所有点击、滚轮、拖拽 100% 穿透给底层软件；
- **展开态**：仅主光波、可见节点与已展开支脉的包围区域响应鼠标命中，屏幕其余区域依旧完全穿透；
- **盲打输入**：展开时监听键盘字符输入（不抢夺常规焦点，仅在鼠标悬停展开或主动激活时捕获字符），实时打平全部历史路径做模糊过滤。

### 3.3 SQLite 数据表结构（`%LOCALAPPDATA%\PathPilot\pathpilot.db`）

```sql
CREATE TABLE IF NOT EXISTS path_records (
    id              INTEGER PRIMARY KEY AUTOINCREMENT,
    norm_path       TEXT    NOT NULL UNIQUE,   -- 规范化小写键（盘符保留末尾 '\'，如 'd:\'）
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

## 4. 里程碑拆分

- **M1 · 活体光波真机上屏**：搭好 WPF + SkiaSharp 透明穿透窗口，将 `prototypes/direction-a-fluid-wave/index.html` 的全部视觉与交互手感 1:1 落地到 Win11 真机桌面（先接入内置示例数据验证帧率、穿透与多屏手感）。
- **M2 · 真实 Windows 采集与智能跳转**：接通 `SetWinEventHook` + Win11 多标签读取 + `DwellTracker` + SQLite + 资源管理器激活/打开 + 真实文件拖拽归档 + 系统托盘与单实例锁。
- **M3 · 杀手锏与日常完善**：接通 `#32770` 文件打开/保存对话框原地路径注入、自动跟随系统深/浅色、全屏静默、开机自启与单文件发布脚本。

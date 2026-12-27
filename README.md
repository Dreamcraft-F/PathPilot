# PathPilot

> 让路径导航成为电脑屏幕本身有生命感的一部分，而不是藏在后台的传统矩形软件。

基于 **C# / .NET 8 (`net8.0-windows`) + WPF + SkiaSharp + SQLite** 原生构建的 Windows 11 桌面环境态路径导航器（方向 A · 活体光波，已完成全功能闭环）。

## 核心特性

- **活体光波 · 零阻尼融入桌面**：屏幕边缘三层谐波呼吸丝线 + 7 段实时背景折射渐变；内核级动态 `WS_EX_TRANSPARENT` 鼠标穿透（零滚动条干扰、右上角关闭按钮安全区）；`SoftwareOnly` 合成使常驻独占内存稳定在 ~58 MB。
- **无感记录与纯拓扑聚合**：`SetWinEventHook` 纯事件驱动 + Win11 多标签精准识别 + 1.5s 停留防抖 + 24 级深度支持；基于局部 LCA（Radix Trie）自动把同工作区支脉收拢为 $C^1$ 并流光丝，彻底消除刷屏，并在聚类前自动剔除本地固定盘失效路径。
- **零焦点抢占全套高频手势**：
  - **左键**：智能跳转（优先激活已打开的资源管理器窗口，未打开则直接拉起新窗口）；
  - **终端命令直达**：悬停任意目录直接输入 `wt` / `pwsh` / `powershell` / `cmd`（加 `!` 或 ` admin` 即管理员提权，如 `pwsh!`、`cmd!`），或搜索组合 `sjms >pwsh!`，按 `Enter` 原地拉起对应终端；
  - **右键**：收藏/取消收藏节点（聚合节点仅精准收藏根目录本身）；
  - **鼠标中键 / 光波内 `Ctrl + C`**：复制当前悬停的精确路径；
  - **光波内 `Delete` / `Ctrl + A → Delete`**：悬停节点/支脉按 `Delete` 精准删（上游面包屑受保护）；按 `Ctrl + A` 选中全部非收藏历史再按 `Delete` 清空（`Esc` 取消），或直接盲打 `clear` + `Enter`（同步高亮非收藏项预览）；
  - **盲打搜索**：展开后直接打英文或中文拼音全拼/首字母/多词/斜杠（如 `sjms`、`notes sjms`、`docs/design`）秒筛目录；
  - **拖放归档**：拖拽文件到屏幕边缘自动唤醒光波，所见即所得提示 `松手移动 / 松手复制 → 目标`（按住 `Ctrl` 复制 / `Shift` 移动）。
- **极简现代托盘 + 100% 绿色便携 & 极速自启 & 图形化零残留卸载**：
  - 托盘采用单色极简分叉丝脉图标（自动随 Win11 任务栏深/浅色切换墨黑/月白）与原生 WPF 4 行圆角悬浮卡片（停靠边缘 / 拖放默认 / 开机自动启动 / 退出）；
  - 所有数据（`pathpilot.db`、`settings.json`）存放在程序同级 `data\` 目录，不污染系统 `AppData`；
  - 开机自启默认自动走任务计划程序 0 延迟登录抢跑（绕过 Win11 10 秒自启延迟），取消 UAC 时自动回退免管理员 `HKCU\Run`；
  - 同目录附带原生零黑框图形化卸载程序 `Uninstall.exe`（可选保留或清除 `data\` 与白名单安全自删程序文件）。

## 快速构建与发布

```powershell
# 运行全部自动化测试（66 项：单元测试 + 两轮独立对抗性 QA 回归）
dotnet test tests/PathPilot.Tests/PathPilot.Tests.csproj

# 一键打包绿色便携 R2R 版至 dist\PathPilot\ 与 dist\PathPilot-win-x64.zip（约 5.7 MB，需 .NET 8 桌面运行时）
.\publish.bat

# 如需无 .NET 环境的独立免依赖分发包：
.\publish.bat -SelfContained
```

## 目录结构

```text
Pathpilot/
├── README.md
├── publish.bat                            # 双击一键打包绿色便携 R2R 版与分发 ZIP
├── scripts/
│   └── publish.ps1                        # PowerShell 构建脚本（默认轻量绿色版，支持 -SelfContained）
├── docs/
│   ├── architecture.md                    # 系统架构蓝图、实际模块结构、数据模型与收官状态
│   ├── rules-and-pitfalls.md              # 开发铁律、视觉红线与全阶段实战防坑清单
│   └── design/
│       └── interaction-concepts.md        # 三大交互概念留档（A 活体光波 / B 灵体航迹 / C 极简桌宠）
├── prototypes/
│   └── direction-a-fluid-wave/
│       └── index.html                     # 方向 A「活体光波」高保真离线交互原型
├── src/
│   ├── PathPilot/                         # Windows 原生主客户端源码
│   └── PathPilot.Uninstaller/             # 零黑框 WinExe 图形卸载引导器（Uninstall.exe）
└── tests/PathPilot.Tests/                 # 自动化单元与独立对抗性 QA 测试集（66 项）
```

<div align="center">

<br />

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/logo-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="docs/assets/logo-light.svg" />
  <img src="docs/assets/logo-light.svg" alt="PathPilot" width="56" height="56" />
</picture>

# PathPilot

**无感记录路径，融于屏幕边缘。**

Windows 11 桌面隐形路径导航。无窗口，不抢焦点，一触即达。

<p>
  <strong>简体中文</strong> · <a href="README.en.md">English</a>
</p>

<p>
  <a href="https://dreamcraft-f.github.io/PathPilot/">官方网站 &amp; 在线试玩</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/Dreamcraft-F/PathPilot/releases/latest">下载安装包</a>
  &nbsp;·&nbsp;
  <a href="https://dreamcraft-f.github.io/PathPilot/#/guide">使用指南</a>
</p>

<p>
  <img src="https://img.shields.io/badge/Platform-Windows%2011%20x64-181D26?style=flat-square" alt="Windows 11 x64" />
  <img src="https://img.shields.io/badge/Portable-5.84%20MB-181D26?style=flat-square" alt="5.84 MB Portable" />
  <img src="https://img.shields.io/badge/RAM-~40%20MB-181D26?style=flat-square" alt="~40 MB RAM" />
  <img src="https://img.shields.io/badge/License-MIT-181D26?style=flat-square" alt="MIT License" />
</p>

</div>

<br />

<!--
  演示视频嵌入位：
  将本地导出的 website/renders/pathpilot-demo-1080p60-master.mp4 拖入任意 GitHub Issue 编辑框，
  把生成的 https://github.com/user-attachments/assets/... 链接粘贴到下方单独一行，即可在仓库首页直接播放 1080p 60fps 成片。
-->

## 设计理念

传统的路径书签工具往往藏在快捷键弹窗、悬浮球或任务栏菜单里——每次使用都在打断你的注意力。

**PathPilot** 选择另一种形态：它没有窗口，没有边框，平时只是一道贴合在屏幕边缘、随桌面光影静静呼吸的极细丝线；休眠时完全穿透鼠标与滚动条，只有当你轻贴边缘或拖来文件时，才如水流般展开。

<br />

## 双模块自由组装

PathPilot 采用**独立双模块组装**架构，你可以在托盘悬浮卡中按需单独开启或关闭任一模块：

- **光波导航（历史与归档）** — 贴合屏幕左/底/右任一边缘的极细光丝。实时 7 段折射融入桌面光影，纯事件无感记录停留目录并自动收敛为 C¹ 流动丝脉；支持盲打拼音搜目录、原地拉起 `wt` / `pwsh` / `cmd`（加 `!` 提权）以及拖拽文件贴边归档。
- **在场星环（窗口生命周期）** — 静卧于右下角的倾斜微土星环，环绕微卫星数量实时对应当前已打开的资源管理器窗口数（0 窗时保持沉静空星核，轻点直达「此电脑」）。轻触即于视野中央展开自适应明暗亚克力 3D 星环：滚轮顺滑透视目录内容、左键直达窗口、中键秒关、**拖拽任意双星松手即可左右 50/50 严丝合缝并排置顶**。

<br />

## 高频手势

| 模块 | 操作 | 作用 |
| :--- | :--- | :--- |
| **光波** | **贴近停靠边** | 25ms 轻驻丝滑展开光波；滚轮流畅翻阅历史 |
| **光波** | **左键 / 右键** | 左键逐段直达目录（优先切至已开窗口）；右键收藏/取消收藏 |
| **光波** | **中键 / `Ctrl + C`** | 复制当前悬停的精确完整路径 |
| **光波** | **盲打拼音 / `pwsh!`** | 瞬时筛选目录，或原地拉起终端（支持组合如 `zpj >pwsh!`） |
| **光波** | **`Delete` / `clear`** | 精准移除节点或清空非收藏历史（上游面包屑与收藏严格受保护） |
| **光波** | **拖拽文件贴边** | 归档文件至目标目录，按住 `Ctrl` 复制、`Shift` 移动 |
| **星环** | **悬停 / 点击右下角星核** | 有已开窗口时悬停展开 3D 在场星环；0 窗时左键直达「此电脑」 |
| **星环** | **滚轮 / 左键 / 中键** | 滚轮滑行透视目录内容；左键卫星或预览区直达；中键或 `Delete` 秒关 |
| **星环** | **拖拽双星松手** | 拖起任意一颗卫星落到另一颗上，两窗立即左右 50/50 并排置顶 |

完整命令语法、失效路径自愈与工程规格请参阅 [在线使用指南](https://dreamcraft-f.github.io/PathPilot/#/guide)。

<br />

## 下载与使用

1. 前往 [Releases](https://github.com/Dreamcraft-F/PathPilot/releases/latest) 下载 **`PathPilot-win-x64.zip`**（`5.84 MB`，仅含 4 个纯净文件）。
2. 解压至任意目录，双击 `PathPilot.exe` 即可运行（适用于 Windows 11 x64；若缺失 .NET 8 桌面运行时，系统将自动引导安装）。
3. 所有配置与历史记录均保存在程序同级 `data\` 目录，100% 本地离线、零遥测；如需移除，运行同目录 `Uninstall.exe` 即可图形化零残留卸载。

<br />

## 从源码构建

### 桌面客户端（.NET 8 / Win32 Layered / SkiaSharp / SQLite）

```powershell
# 运行全部 73 项单元与对抗性回归测试
dotnet test tests/PathPilot.Tests/PathPilot.Tests.csproj

# 一键打包绿色便携版至 dist/PathPilot-win-x64.zip
.\publish.bat

# 可选：生成免 .NET 运行时的独立分发版
.\publish.bat -SelfContained
```

### 官网与代码驱动演示视频（React 19 / Vite / Canvas 2D / Playwright）

```powershell
cd website
npm install

# 启动本地官网与交互剧场（http://127.0.0.1:5173）
npm run dev

# 导出 66 秒 1080p @ 60fps 演示母版视频至 website/renders/
npm run render:final
```

<br />

## 仓库结构

```text
PathPilot/
├── src/
│   ├── PathPilot/                  # Windows 11 原生客户端（C# / .NET 8 / WPF / SkiaSharp）
│   └── PathPilot.Uninstaller/      # 零黑框图形化卸载程序（Uninstall.exe）
├── tests/PathPilot.Tests/          # 73 项自动化单元与独立 QA 回归测试
├── website/                        # 官方网站、实时物理交互展厅与 1080p60 代码视频渲染管线
├── docs/                           # 架构文档、视觉与工程规范及交互概念留档
├── prototypes/                     # 早期视觉探索原型归档
├── scripts/publish.ps1             # 一键构建与分发打包脚本（publish.bat 入口）
└── .github/workflows/              # GitHub Pages 官网自动构建部署工作流
```

<br />

## 隐私与开源协议

- **100% 本地离线**：PathPilot 不包含任何联网请求、统计上报或云同步代码，全部路径数据仅保存在你的本机目录内。
- **开源协议**：本项目基于 [MIT License](LICENSE) 开源。

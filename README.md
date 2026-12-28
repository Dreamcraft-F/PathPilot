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
  <img src="https://img.shields.io/badge/Portable-5.73%20MB-181D26?style=flat-square" alt="5.73 MB Portable" />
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

## 六大特质

- **随光而变** — 沿边缘实时感知背景明暗与色温，7 段折射平滑融入任意壁纸与软件，休眠态零干扰穿透。
- **汇丝成脉** — 纯事件无感记录停留目录，不依赖 `.git`，按路径拓扑自动将同工作区子目录收拢为 C¹ 流动丝脉。
- **念起即达** — 无需切输入法、无需点搜索框，展开后直接敲英文或中文拼音首字母，毫秒级筛选目标路径。
- **令行清净** — 悬停任意目录键入 `wt` / `pwsh` / `cmd`（加 `!` 即管理员提权）原地拉起终端；键入 `clear` 一键清空历史且守护收藏。
- **轻落归位** — 拖拽文件靠近边缘自动唤醒，所见即所得提示移动或复制（`Ctrl` / `Shift` 实时切换），重名自动递增绝不覆盖。
- **随处安放** — 支持左、底、右三边停靠，仅 4 行原生托盘悬浮卡；绿色便携、开机零延迟就绪、内置图形化零残留卸载。

<br />

## 高频手势

| 操作 | 作用 |
| :--- | :--- |
| **贴近停靠边** | 25ms 轻驻丝滑展开光波；滚轮流畅翻阅历史 |
| **左键** | 智能直达目录（优先切至已开窗口）；支脉段与面包屑逐段可点 |
| **右键主节点** | 收藏或取消收藏（定锚顶部，聚合节点精准收藏根目录） |
| **鼠标中键 / `Ctrl + C`** | 复制当前悬停的精确路径 |
| **盲打拼音 / `pwsh!`** | 瞬时筛选目录，或原地拉起终端（支持组合如 `zpj >pwsh!`） |
| **`Delete` / `clear`** | 精准移除节点或清空非收藏历史（上游面包屑与收藏严格受保护） |
| **拖拽文件贴边** | 归档文件至目标目录，按住 `Ctrl` 复制、`Shift` 移动 |

完整命令语法、失效路径自愈与托盘说明请参阅 [在线使用指南](https://dreamcraft-f.github.io/PathPilot/#/guide)。

<br />

## 下载与使用

1. 前往 [Releases](https://github.com/Dreamcraft-F/PathPilot/releases/latest) 下载 **`PathPilot-win-x64.zip`**（`5.73 MB`，仅含 4 个纯净文件）。
2. 解压至任意目录，双击 `PathPilot.exe` 即可运行（适用于 Windows 11 x64；若缺失 .NET 8 桌面运行时，系统将自动引导安装）。
3. 所有配置与历史记录均保存在程序同级 `data\` 目录，100% 本地离线、零遥测；如需移除，运行同目录 `Uninstall.exe` 即可图形化零残留卸载。

<br />

## 从源码构建

### 桌面客户端（.NET 8 / WPF / SkiaSharp / SQLite）

```powershell
# 运行全部 66 项单元与对抗性回归测试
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
├── tests/PathPilot.Tests/          # 66 项自动化单元与独立 QA 回归测试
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

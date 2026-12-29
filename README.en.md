<div align="center">

<br />

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/logo-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="docs/assets/logo-light.svg" />
  <img src="docs/assets/logo-light.svg" alt="PathPilot" width="56" height="56" />
</picture>

# PathPilot

**Effortless path capture, woven into the edge of your screen.**

An ambient, frameless path navigator for Windows 11. No windows, no focus stealing — reach any folder from the screen edge.

<p>
  <a href="README.md">简体中文</a> · <strong>English</strong>
</p>

<p>
  <a href="https://dreamcraft-f.github.io/PathPilot/">Website &amp; Interactive Playground</a>
  &nbsp;·&nbsp;
  <a href="https://github.com/Dreamcraft-F/PathPilot/releases/latest">Download</a>
  &nbsp;·&nbsp;
  <a href="https://dreamcraft-f.github.io/PathPilot/#/guide">User Guide</a>
</p>

<p>
  <img src="https://img.shields.io/badge/Platform-Windows%2011%20x64-181D26?style=flat-square" alt="Windows 11 x64" />
  <img src="https://img.shields.io/badge/Portable-5.84%20MB-181D26?style=flat-square" alt="5.84 MB Portable" />
  <img src="https://img.shields.io/badge/RAM-~40%20MB-181D26?style=flat-square" alt="~40 MB RAM" />
  <img src="https://img.shields.io/badge/License-MIT-181D26?style=flat-square" alt="MIT License" />
</p>

</div>

<br />

## Philosophy

Traditional folder launchers live inside hotkey popups, floating bubbles, or cluttered menus — interrupting your flow every time you open them.

**PathPilot** becomes part of your display instead. While dormant, it rests as a whisper-thin harmonic wave along the edge of your screen, completely transparent to clicks and scrollbars. Approach the edge or drag a file toward it, and your recent workspace paths bloom effortlessly like liquid silk.

<br />

## Modular Two-Part Assembly

PathPilot is composed of two independent ambient modules that you can toggle freely from the minimal native tray card:

- **Fluid Wave (History & Archiving)** — A whisper-thin harmonic wave docked along the left, bottom, or right edge. Samples 7-segment desktop refraction in real time, captures visited folders into C¹ tangent-continuous silk clusters, and supports blind Pinyin/English search, inline elevated shells (`wt` / `pwsh!` / `cmd!`), and edge drag-and-drop archiving.
- **Celestial Orb (Live Explorer Steward)** — A quiet tilted Saturn ring anchored at the bottom-right corner whose orbiting satellites mirror the count of open File Explorer windows (resting as a calm empty ring at 0 windows — click to launch *This PC*). Hover to bloom a 3D orbit over adaptive light/dark optical acrylic: glide through live folder previews via scroll wheel, click to jump, middle-click to close, or **drag one satellite onto another to snap both windows into a flush 50/50 side-by-side split**.

<br />

## Essential Gestures

| Module | Gesture | Action |
| :--- | :--- | :--- |
| **Wave** | **Touch docked edge** | Smooth 25ms wake; scroll wheel glides through history |
| **Wave** | **Left / Right click** | Left click jumps to any branch or breadcrumb; right click pins/unpins favorite |
| **Wave** | **Middle click / `Ctrl + C`** | Copy the exact hovered path |
| **Wave** | **Type query / `pwsh!`** | Filter paths instantly, or launch a terminal in place (supports combos like `zpj >pwsh!`) |
| **Wave** | **`Delete` / `clear`** | Remove hovered node or clear non-favorite history (parent breadcrumbs & favorites are strictly protected) |
| **Wave** | **Drag file to edge** | Move or copy files directly into any hovered node (`Ctrl` to copy, `Shift` to move) |
| **Orb** | **Hover / Click bottom-right ring** | Hover expands the 3D live-window ring; left click when empty opens *This PC* |
| **Orb** | **Wheel / Click / Middle click** | Wheel glides directory previews; click star or preview to focus; middle click or `Delete` closes |
| **Orb** | **Drag star onto another star** | Release to tile both Explorer windows cleanly 50/50 side-by-side on top |

<br />

## Installation

1. Download **`PathPilot-win-x64.zip`** (`5.84 MB`, 4 clean files) from [Releases](https://github.com/Dreamcraft-F/PathPilot/releases/latest).
2. Extract anywhere and launch `PathPilot.exe` (Windows 11 x64; if .NET 8 Desktop Runtime is missing, Windows automatically prompts the official installer).
3. All data stays locally inside the adjacent `data\` folder — zero `AppData` clutter, zero telemetry. Run `Uninstall.exe` anytime for a clean graphical removal.

<br />

## Build from Source

### Desktop App (.NET 8 / Win32 Layered / SkiaSharp / SQLite)

```powershell
# Run all 73 unit and adversarial regression tests
dotnet test tests/PathPilot.Tests/PathPilot.Tests.csproj

# Build portable package into dist/PathPilot-win-x64.zip
.\publish.bat

# Optional: build self-contained package without .NET runtime dependency
.\publish.bat -SelfContained
```

### Website & Code-Driven Demo Cinema (React 19 / Vite / Canvas 2D / Playwright)

```powershell
cd website
npm install

# Run local website & interactive theater (http://127.0.0.1:5173)
npm run dev

# Export the 66s 1080p @ 60fps master MP4 into website/renders/
npm run render:final
```

<br />

## Repository Layout

```text
PathPilot/
├── src/
│   ├── PathPilot/                  # Native Windows 11 client (C# / .NET 8 / WPF / SkiaSharp)
│   └── PathPilot.Uninstaller/      # Frameless GUI uninstaller (Uninstall.exe)
├── tests/PathPilot.Tests/          # 73 automated unit & independent QA regression tests
├── website/                        # Official website, interactive exhibits & 1080p60 cinema renderer
├── docs/                           # Architecture blueprint, engineering rules & concept archives
├── prototypes/                     # Early visual exploration prototypes (archived)
├── scripts/publish.ps1             # Packaging pipeline (invoked via publish.bat)
└── .github/workflows/              # Automated GitHub Pages deployment workflow
```

<br />

## Privacy & License

- **100% Offline**: PathPilot makes zero network calls and collects zero telemetry. Your path history never leaves your machine.
- **License**: Released under the [MIT License](LICENSE).

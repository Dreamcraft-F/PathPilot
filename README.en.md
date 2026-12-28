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
  <img src="https://img.shields.io/badge/Portable-5.73%20MB-181D26?style=flat-square" alt="5.73 MB Portable" />
  <img src="https://img.shields.io/badge/RAM-~40%20MB-181D26?style=flat-square" alt="~40 MB RAM" />
  <img src="https://img.shields.io/badge/License-MIT-181D26?style=flat-square" alt="MIT License" />
</p>

</div>

<br />

## Philosophy

Traditional folder launchers live inside hotkey popups, floating bubbles, or cluttered menus — interrupting your flow every time you open them.

**PathPilot** becomes part of your display instead. While dormant, it rests as a whisper-thin harmonic wave along the edge of your screen, completely transparent to clicks and scrollbars. Approach the edge or drag a file toward it, and your recent workspace paths bloom effortlessly like liquid silk.

<br />

## Highlights

- **Adaptive Refraction** — Real-time 7-segment edge sampling adapts luminance and hue to any wallpaper or app; 100% click-through while dormant.
- **Organic Filament Clustering** — Pure event-driven capture (with Win11 multi-tab support) automatically converges sibling folders into C¹ tangent-continuous silk branches without needing `.git` markers.
- **Instant Blind Search** — Start typing English or Chinese Pinyin initials the moment the wave opens — no search box click, no IME switching.
- **Inline Terminals & Safe Cleanup** — Type `wt`, `pwsh`, or `cmd` (append `!` for elevation) to open a shell directly in the hovered folder; type `clear` to sweep history while keeping starred favorites intact.
- **Frictionless Drag & Archive** — Drag any file to the screen edge to wake the wave, with live WYSIWYG move/copy feedback (`Ctrl` / `Shift`) and collision-safe auto-numbering.
- **Restrained Native Engineering** — Dock along the left, bottom, or right edge via a minimal 4-row native tray card. 100% portable (`data\` folder), zero-delay logon startup, and a clean GUI uninstaller.

<br />

## Essential Gestures

| Gesture | Action |
| :--- | :--- |
| **Touch docked edge** | Smooth 25ms wake; scroll wheel glides through history |
| **Left click** | Jump to folder (activates existing Explorer window first); every branch & breadcrumb segment is clickable |
| **Right click node** | Pin / unpin favorite at the top (pins exact root on clusters) |
| **Middle click / `Ctrl + C`** | Copy the exact hovered path |
| **Type query / `pwsh!`** | Filter paths instantly, or launch a terminal in place (supports combos like `zpj >pwsh!`) |
| **`Delete` / `clear`** | Remove hovered node or clear non-favorite history (parent breadcrumbs & favorites are strictly protected) |
| **Drag file to edge** | Move or copy files directly into any hovered node (`Ctrl` to copy, `Shift` to move) |

<br />

## Installation

1. Download **`PathPilot-win-x64.zip`** (`5.73 MB`, 4 clean files) from [Releases](https://github.com/Dreamcraft-F/PathPilot/releases/latest).
2. Extract anywhere and launch `PathPilot.exe` (Windows 11 x64; if .NET 8 Desktop Runtime is missing, Windows automatically prompts the official installer).
3. All data stays locally inside the adjacent `data\` folder — zero `AppData` clutter, zero telemetry. Run `Uninstall.exe` anytime for a clean graphical removal.

<br />

## Build from Source

### Desktop App (.NET 8 / WPF / SkiaSharp / SQLite)

```powershell
# Run all 66 unit and adversarial regression tests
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
├── tests/PathPilot.Tests/          # 66 automated unit & independent QA regression tests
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

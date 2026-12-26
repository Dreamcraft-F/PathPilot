# PathPilot v2

> 让路径导航成为电脑屏幕本身有生命感的一部分，而不是藏在后台的传统矩形软件。

## 目录结构

```text
Pathpilot/
├── README.md
├── .gitignore
├── docs/
│   ├── architecture.md                    # v2 架构蓝图、数据模型与里程碑规划
│   ├── rules-and-pitfalls.md              # 开发铁律、视觉红线与 v1→v2 防坑清单
│   └── design/
│       └── interaction-concepts.md        # 三大交互概念留档（A 活体光波 / B 灵体航迹 / C 极简桌宠）
├── prototypes/
│   └── direction-a-fluid-wave/
│       └── index.html                     # 方向 A「活体光波」高保真离线交互原型（双击浏览器体验）
└── src/                                   # [M1 启动] Windows 原生客户端（C# .NET 8 + WPF + SkiaSharp）
```

## 文档导航

- 交互概念与局部 LCA 聚合规则：[docs/design/interaction-concepts.md](docs/design/interaction-concepts.md)
- 系统架构与模块设计：[docs/architecture.md](docs/architecture.md)
- 开发铁律与防坑清单：[docs/rules-and-pitfalls.md](docs/rules-and-pitfalls.md)
- 方向 A 高保真原型：[prototypes/direction-a-fluid-wave/index.html](prototypes/direction-a-fluid-wave/index.html)

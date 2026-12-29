import { useLayoutEffect } from 'react';
import { ArrowLeft, Download } from 'lucide-react';

const DOWNLOAD_URL =
  'https://github.com/Dreamcraft-F/PathPilot/releases/latest/download/PathPilot-win-x64.zip';

interface GuidePageProps {
  onBackHome: () => void;
  hashRoute: boolean;
}

const GUIDE_SECTIONS = [
  { id: 'wake', title: '唤醒、停靠与浏览' },
  { id: 'gestures', title: '收藏、复制与精准删除' },
  { id: 'search', title: '拼音盲打与终端直达' },
  { id: 'drop', title: '拖放文件归档' },
  { id: 'orb', title: '在场星环（窗口管家）' },
  { id: 'portable', title: '托盘组装、便携与卸载' },
  { id: 'engineering', title: '工程架构与透明规格' },
];

export function GuidePage({ onBackHome, hashRoute }: GuidePageProps) {
  // Keep the route in the fragment on GitHub Pages. Matching IDs preserve native anchor navigation.
  const sectionId = (id: string) => (hashRoute ? `/guide/${id}` : id);

  // A direct link or history traversal can target a section before React mounts it.
  useLayoutEffect(() => {
    const id = window.location.hash.slice(1);
    if (id) document.getElementById(id)?.scrollIntoView({ behavior: 'instant' });
  }, []);

  return (
    <main className="mx-auto max-w-[1060px] px-6 py-14 sm:py-20">
      <div className="mb-10 flex flex-wrap items-center justify-between gap-4 border-b hairline pb-7">
        <div>
          <button
            type="button"
            onClick={onBackHome}
            className="inline-flex cursor-pointer items-center gap-1.5 text-[12.5px] text-[var(--text-muted)] transition-colors hover:text-[var(--text-primary)]"
          >
            <ArrowLeft className="h-3.5 w-3.5" />
            <span>返回首页</span>
          </button>
          <h1 className="mt-3.5 text-2xl font-medium tracking-[-0.025em] text-[var(--text-primary)] sm:text-3xl">
            PathPilot 使用指南
          </h1>
          <p className="mt-2 text-[14px] text-[var(--text-secondary)]">
            全部手势、搜索语法、终端命令、便携维护与底层工程规格。
          </p>
        </div>

        <a
          href={DOWNLOAD_URL}
          className="inline-flex items-center gap-2 rounded-lg px-4 py-2 text-[13px] font-medium transition-colors"
          style={{ backgroundColor: 'var(--btn-bg)', color: 'var(--btn-text)' }}
        >
          <Download className="h-3.5 w-3.5" />
          <span>下载最新版</span>
          <span className="font-mono text-[11px] opacity-65">5.84 MB</span>
        </a>
      </div>

      <div className="grid gap-10 md:grid-cols-12">
        {/* Sticky TOC */}
        <aside className="md:col-span-3">
          <nav className="sticky top-20 space-y-1">
            <div className="mb-3 font-mono text-[10.5px] tracking-[0.14em] text-[var(--text-muted)] uppercase">
              目录
            </div>
            {GUIDE_SECTIONS.map((s) => (
              <a
                key={s.id}
                href={`#${sectionId(s.id)}`}
                className="block rounded-md px-2.5 py-1.5 text-[13px] text-[var(--text-secondary)] transition-colors hover:bg-slate-500/10 hover:text-[var(--text-primary)]"
              >
                {s.title}
              </a>
            ))}
          </nav>
        </aside>

        {/* Guide Content */}
        <div className="space-y-12 md:col-span-9">
          {/* 1. Wake & Dock */}
          <section id={sectionId('wake')} className="scroll-mt-20">
            <h2 className="text-lg font-medium text-[var(--text-primary)]">1. 唤醒、停靠与浏览</h2>
            <div className="mt-4 divide-y hairline rounded-xl border hairline text-[13.5px]">
              <GuideRow
                label="贴边唤醒"
                desc="将鼠标轻贴已停靠的屏幕物理边缘（默认右侧），轻驻 25ms 丝滑展开光波；右上角 86px 窗口关闭按钮区自动避让防误触。"
              />
              <GuideRow
                label="三边停靠"
                desc="点击系统托盘图标，可在 4 行悬浮卡片中随时切换 右侧 / 左侧 / 底部 停靠。"
              />
              <GuideRow
                label="6 槽位与滚轮"
                desc="一级视口恒定展示最多 6 个焦点节点（收藏定锚在最前，最近访问平滑流动）；历史超过 6 条时在光波内滚动滚轮浏览。"
              />
              <GuideRow
                label="自动无感记录"
                desc="在 Windows 11 资源管理器（含多标签页）中停留目录满 1.5 秒自动入库，支持最深 24 级目录；路过目录不刷屏。"
              />
              <GuideRow
                label="逐段直达"
                desc="左键点击聚合主节点直达根目录；悬停后向内展开的 C¹ 支脉段与上方面包屑均可逐段单独左键跳转，优先激活已打开的同路径窗口。"
              />
            </div>
          </section>

          {/* 2. Favorite, Copy, Delete */}
          <section id={sectionId('gestures')} className="scroll-mt-20">
            <h2 className="text-lg font-medium text-[var(--text-primary)]">2. 收藏、复制与精准删除</h2>
            <div className="mt-4 divide-y hairline rounded-xl border hairline text-[13.5px]">
              <GuideRow
                label={<kbd className="kbd-chip">右键主节点</kbd>}
                desc="收藏或取消收藏该目录（琥珀色圆点标记）。对聚合主节点右键仅精准收藏根目录本身，不污染子目录。"
              />
              <GuideRow
                label={
                  <span className="flex flex-wrap gap-1.5">
                    <kbd className="kbd-chip">鼠标中键</kbd>
                    <kbd className="kbd-chip">Ctrl + C</kbd>
                  </span>
                }
                desc="在光波展开悬停任意主节点、支脉段或面包屑时，复制对应的精确完整路径（不与 IDE 的 Ctrl + 左键冲突）。"
              />
              <GuideRow
                label={<kbd className="kbd-chip">Delete</kbd>}
                desc="光波内按 Delete 精准移除当前悬停项：单节点删自身、聚合主节点级联移除整块、支脉段按子前缀移除；上游父级面包屑严格受保护禁止误删，且按键绝不漏穿到底层窗口。"
              />
              <GuideRow
                label={
                  <span className="flex flex-wrap gap-1.5">
                    <kbd className="kbd-chip">Ctrl + A</kbd>
                    <span className="text-[var(--text-muted)]">→</span>
                    <kbd className="kbd-chip">Delete</kbd>
                  </span>
                }
                desc="选中全部非收藏历史并进入珊瑚色呼吸高亮预览，按 Delete 一键清空或 Esc 取消；顶部 ★ 收藏路径 100% 保护。亦可在光波内直接盲打 clear 后按 Enter 执行同等预览清空。"
              />
              <GuideRow
                label="失效路径自愈"
                desc="本地固定盘目录被移动、重命名或删除后，普通历史会静默自愈清理；失效收藏会独立以空心圆环轻提示，按 Delete 移除，目录重建后自动恢复。"
              />
            </div>
          </section>

          {/* 3. Blind Search & Terminal */}
          <section id={sectionId('search')} className="scroll-mt-20">
            <h2 className="text-lg font-medium text-[var(--text-primary)]">3. 拼音盲打与终端直达</h2>
            <p className="mt-2 text-[13.5px] leading-relaxed text-[var(--text-secondary)]">
              展开光波后无需点击搜索框、无需切换中文输入法，直接敲击键盘即可实时筛选或拉起终端；按 <kbd className="kbd-chip">Enter</kbd> 执行，<kbd className="kbd-chip">Esc</kbd> 清空退出。
            </p>
            <div className="mt-4 divide-y hairline rounded-xl border hairline text-[13.5px]">
              <GuideRow
                label={<kbd className="kbd-chip">sjms</kbd>}
                desc="支持英文、中文拼音全拼与首字母模糊匹配（如输入 sjms 直接命中「设计模式」）。"
              />
              <GuideRow
                label={
                  <span className="flex flex-wrap gap-1.5">
                    <kbd className="kbd-chip">notes sjms</kbd>
                    <kbd className="kbd-chip">docs/design</kbd>
                  </span>
                }
                desc="支持空格多词联合过滤与斜杠层级路径匹配。"
              />
              <GuideRow
                label={
                  <span className="flex flex-wrap gap-1.5">
                    <kbd className="kbd-chip">wt</kbd>
                    <kbd className="kbd-chip">pwsh</kbd>
                    <kbd className="kbd-chip">powershell</kbd>
                    <kbd className="kbd-chip">cmd</kbd>
                  </span>
                }
                desc="悬停在任意目录上直接盲打终端指令并按 Enter，原地在该目录启动对应终端。"
              />
              <GuideRow
                label={
                  <span className="flex flex-wrap gap-1.5">
                    <kbd className="kbd-chip">pwsh!</kbd>
                    <kbd className="kbd-chip">cmd admin</kbd>
                  </span>
                }
                desc="在终端命令末尾追加 ! 或空格 admin，即以管理员身份提权启动并精准保持当前工作目录。"
              />
              <GuideRow
                label={<kbd className="kbd-chip">sjms &gt;pwsh!</kbd>}
                desc="搜索与终端组合语法：用 > 连接筛选词与终端命令，无需移动鼠标即可锁定目标目录并管理员打开 PowerShell 7。"
              />
            </div>
          </section>

          {/* 4. Drag & Drop */}
          <section id={sectionId('drop')} className="scroll-mt-20">
            <h2 className="text-lg font-medium text-[var(--text-primary)]">4. 拖放文件归档</h2>
            <div className="mt-4 divide-y hairline rounded-xl border hairline text-[13.5px]">
              <GuideRow
                label="拖近边缘唤醒"
                desc="拖拽任意文件或文件夹靠近已停靠的屏幕边缘，光波自动唤醒并解除穿透接管归档。"
              />
              <GuideRow
                label="所见即所得落点"
                desc="悬停于主节点、支脉段或面包屑时实时提示「松手移动 / 松手复制 → 目标」；在空白处松手自动取消，绝不误投。"
              />
              <GuideRow
                label={
                  <span className="flex flex-wrap gap-1.5">
                    <kbd className="kbd-chip">Ctrl</kbd>
                    <kbd className="kbd-chip">Shift</kbd>
                  </span>
                }
                desc="默认动作可在托盘设置（移动 / 复制）；拖拽中按住 Ctrl 临时切换为复制、按住 Shift 临时切换为移动。目标目录存在同名文件时自动递增编号，绝不覆盖原文件。"
              />
            </div>
          </section>

          {/* 5. Celestial Orb (Live Explorer Steward) */}
          <section id={sectionId('orb')} className="scroll-mt-20">
            <h2 className="text-lg font-medium text-[var(--text-primary)]">5. 在场星环（已开窗口管家）</h2>
            <p className="mt-2 text-[13.5px] leading-relaxed text-[var(--text-secondary)]">
              与历史光波并行的独立模块：实时接管桌面当前所有已打开的文件资源管理器窗口，可在托盘自由开关。
            </p>
            <div className="mt-4 divide-y hairline rounded-xl border hairline text-[13.5px]">
              <GuideRow
                label="右下角微星核"
                desc="右下角静卧一颗微土星环，环绕的琥珀微卫星数量实时等于当前已开资源管理器数量；当 0 个窗口在场时，保持沉静空星核（悬停不误展开），左键轻点直达「此电脑」。"
              />
              <GuideRow
                label="3D 星环与光学亚克力"
                desc="轻触有卫星的微星核，视野中央顺滑展开 3D 立体土星环；背景自动感知当前屏幕亮度，在亮色窗口上呈现瓷白亚克力 + 深墨星环，在暗色/壁纸上呈现深曜石亚克力 + 月白星环。"
              />
              <GuideRow
                label="滚轮透视与一键切窗"
                desc="滚轮沿轨道细腻滑行，上方常驻浮空透视目标目录内的子文件夹与文件；鼠标悬停任意卫星即直显目录不转环。左键点击卫星或中央浮空预览区，或按 Enter 均可立即切窗前置。"
              />
              <GuideRow
                label="拖拽双星 50/50 并排"
                desc="在 3D 星环中按住一颗卫星拖到另一颗卫星上，出现「松手左右 50/50 并排」提示后松手，两窗自动补偿 Win11 隐形阴影边距严丝合缝左右平铺并同时置顶。"
              />
              <GuideRow
                label={
                  <span className="flex flex-wrap gap-1.5">
                    <kbd className="kbd-chip">鼠标中键</kbd>
                    <kbd className="kbd-chip">Delete</kbd>
                  </span>
                }
                desc="精准秒关当前悬停或前方聚焦的资源管理器窗口（仅作用于星环，绝不误关其他软件）；底部轻点「全部关闭」可一键清场。"
              />
            </div>
          </section>

          {/* 6. Tray, Portable & Uninstall (Single backslashes verified!) */}
          <section id={sectionId('portable')} className="scroll-mt-20">
            <h2 className="text-lg font-medium text-[var(--text-primary)]">6. 托盘组装、便携数据与卸载</h2>
            <div className="mt-4 divide-y hairline rounded-xl border hairline text-[13.5px]">
              <GuideRow
                label="5 行极简托盘"
                desc="左键或右键任务栏托盘图标弹出原生 WPF 悬浮卡片：启用模块（光波 / 星环独立开关）、停靠边缘、拖放默认动作、开机自动启动、退出，自动跟随 Windows 深/浅色。"
              />
              <GuideRow
                label="极速零延迟自启"
                desc={'开启开机自启时优先注册 0 延迟任务计划（Delay=PT0S）绕过系统常规启动排队；若取消 UAC 授权，自动无痛回退至免管理员 HKCU\\Run。'}
              />
              <GuideRow
                label="100% 绿色便携"
                desc={'数据库（pathpilot.db）与配置（settings.json）默认存于程序同级 data\\ 目录，打包搬迁即带走全部记录，不污染 AppData。'}
              />
              <GuideRow
                label="图形化零残留卸载"
                desc={'运行同目录 Uninstall.exe 唤起零黑框图形化卸载窗口，可选择保留或清除 data\\，并仅按白名单安全清理 PathPilot 自身文件。'}
              />
            </div>
          </section>

          {/* 7. Engineering Transparency (Moved here cleanly from homepage) */}
          <section id={sectionId('engineering')} className="scroll-mt-20">
            <h2 className="text-lg font-medium text-[var(--text-primary)]">7. 工程架构与透明规格</h2>
            <div className="mt-4 divide-y hairline rounded-xl border hairline text-[13.5px]">
              <GuideRow
                label="原生栈与内存控制"
                desc="基于 C# / .NET 8 (net8.0-windows) + 原生 Win32 UpdateLayeredWindow + SkiaSharp + SQLite (WAL)。绕过 WPF 软件合成双缓冲与显卡 D3D9 驱动，光波与星环休眠态分别收缩为 72 DIP 窄条与 72×72 DIP 微画布，收起 5 秒自动归还全屏 DIB，常驻 Private 内存稳定在 ~40–50 MB。"
              />
              <GuideRow
                label="穿透、采样与帧率调度"
                desc="原生 WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE 窗口配合动态 WS_EX_TRANSPARENT 内核穿透；单次 1px BitBlt 采样 7 段真实背景折射；星环展开单次预烘焙自适应亚克力散景，0 窗空星核与禁用模块自动停摆零耗电。"
              />
              <GuideRow
                label="纯事件采集与聚类"
                desc="采用 Win32 RegisterShellHookWindow 仅监听顶层窗口创建/销毁（零子控件事件风暴），配合 CabinetWClass SetWinEventHook 在专用 STA 线程通过 ShellTabWindowClass / IShellWindows 精准读取 Win11 活跃标签页；不依赖 .git，纯路径拓扑 Radix Trie 局部 LCA 聚类。"
              />
              <GuideRow
                label="100% 本地离线"
                desc="零遥测、零联网请求、零云端上传。所有路径记录仅保留在本机 SQLite 文件中，随时可查看、清理或随文件夹整体删除。"
              />
            </div>
          </section>
        </div>
      </div>
    </main>
  );
}

function GuideRow({ label, desc }: { label: React.ReactNode; desc: string }) {
  return (
    <div className="grid gap-2 px-5 py-4 sm:grid-cols-12 sm:items-start sm:gap-4">
      <div className="font-medium text-[var(--text-primary)] sm:col-span-4">{label}</div>
      <div className="leading-[1.75] text-[var(--text-secondary)] sm:col-span-8">{desc}</div>
    </div>
  );
}

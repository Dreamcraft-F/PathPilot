import { useEffect, useRef, useState } from 'react';

type OrbMode = 'inspect' | 'close' | 'split';

interface DemoEntry {
  name: string;
  isDir: boolean;
}

interface DemoExplorerWin {
  key: string;
  folder: string;
  parents: string[];
  entries: DemoEntry[];
}

interface ReturnPearl {
  sx: number;
  sy: number;
  tx: number;
  ty: number;
  t: number;
}

interface NodeHit {
  key: string;
  cx: number;
  cy: number;
  x: number;
  y: number;
  w: number;
  h: number;
  z: number;
}

const MODES: Array<{ id: OrbMode; label: string }> = [
  { id: 'inspect', label: '透视在场' },
  { id: 'close', label: '秒关清场' },
  { id: 'split', label: '双星并排' },
];

function createInitialWindows(): DemoExplorerWin[] {
  return [
    {
      key: 'pathpilot',
      folder: 'PathPilot',
      parents: ['D:', 'Workspace', 'Projects'],
      entries: [
        { name: 'src', isDir: true },
        { name: 'website', isDir: true },
        { name: 'docs', isDir: true },
        { name: 'tests', isDir: true },
        { name: 'README.md', isDir: false },
        { name: 'LICENSE', isDir: false },
      ],
    },
    {
      key: 'deliverables',
      folder: '终版交付',
      parents: ['D:', '工作区', '作品集'],
      entries: [
        { name: '宣传母版', isDir: true },
        { name: '封面定稿', isDir: true },
        { name: '图标资产', isDir: true },
        { name: 'demo-1080p.mp4', isDir: false },
        { name: 'release-notes.md', isDir: false },
        { name: 'palette.svg', isDir: false },
      ],
    },
    {
      key: 'downloads',
      folder: 'Downloads',
      parents: ['C:', 'Users', 'dream'],
      entries: [
        { name: 'installers', isDir: true },
        { name: 'screenshots', isDir: true },
        { name: 'PathPilot-x64.zip', isDir: false },
        { name: 'design-spec.pdf', isDir: false },
        { name: 'invoice-12.pdf', isDir: false },
        { name: 'archive.7z', isDir: false },
      ],
    },
    {
      key: 'notes',
      folder: '设计模式',
      parents: ['D:', 'Workspace', 'Notes'],
      entries: [
        { name: 'diagrams', isDir: true },
        { name: '04-建造者模式.md', isDir: false },
        { name: '07-观察者模式.md', isDir: false },
        { name: '11-享元模式.md', isDir: false },
        { name: 'summary.md', isDir: false },
        { name: 'refs.txt', isDir: false },
      ],
    },
  ];
}

const BASE_OFFSET = Math.PI * 0.5 - 0.14;

function project3D(angle: number, radius: number, pitch: number, cx: number, cy: number) {
  const x0 = Math.cos(angle) * radius;
  const z0 = Math.sin(angle) * radius;
  const y1 = z0 * Math.sin(pitch);
  const z1 = z0 * Math.cos(pitch);
  const fov = 960;
  const persp = fov / (fov - z1);
  const depth = Math.max(0, Math.min(1, (z1 / Math.max(1, radius) + 1) * 0.5));
  return { x: cx + x0 * persp, y: cy + y1 * persp, z: z1, persp, depth };
}

interface OrbShowcaseDemoProps {
  siteDark: boolean;
}

/**
 * Interactive Exhibit 4 — 在场星环 (Module B):
 * Focuses on live File Explorer window lifecycle — glancing inside open folders,
 * closing clutter with return-pearl feedback or sweeping all clean, plus drag-to-split bonus.
 */
export function OrbShowcaseDemo({ siteDark }: OrbShowcaseDemoProps) {
  const [mode, setMode] = useState<OrbMode>('inspect');
  const [liveCount, setLiveCount] = useState<number>(4);

  const stageRef = useRef<HTMLDivElement | null>(null);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);

  const stateRef = useRef({
    mode: 'inspect' as OrbMode,
    dark: siteDark,
    windows: createInitialWindows(),
    rotVal: 0,
    rotTarget: 0,
    rotVel: 0,
    time: 0,
    orbPulse: 0,
    hoveredKey: null as string | null,
    selectedKey: null as string | null,
    selectionIsHover: false,
    hoveredClearAll: false,
    hoveredEmptyOrb: false,
    mouseX: -999,
    mouseY: -999,
    mouseIn: false,
    dragPointerId: null as number | null,
    draggingKey: null as string | null,
    dragStartX: 0,
    dragStartY: 0,
    dragActive: false,
    dragTargetKey: null as string | null,
    splitResult: null as { left: DemoExplorerWin; right: DemoExplorerWin; alpha: number } | null,
    // Subtle one-shot choreographed preview when switching into close / split mode
    autoCloseTimer: -1,
    autoSplitT: -1,
    returnPearls: [] as ReturnPearl[],
    nodeHits: [] as NodeHit[],
    clearAllRect: null as { x: number; y: number; w: number; h: number } | null,
    whisper: '',
    whisperAlpha: 0,
    userTouched: false,
  });

  useEffect(() => {
    stateRef.current.dark = siteDark;
  }, [siteDark]);

  const resetDrag = () => {
    const s = stateRef.current;
    s.dragPointerId = null;
    s.draggingKey = null;
    s.dragActive = false;
    s.dragTargetKey = null;
  };

  const cancelDrag = (e: React.PointerEvent<HTMLDivElement>) => {
    if (stateRef.current.dragPointerId === e.pointerId) resetDrag();
  };

  const applyMode = (next: OrbMode) => {
    setMode(next);
    const s = stateRef.current;
    s.mode = next;
    s.windows = createInitialWindows();
    setLiveCount(s.windows.length);
    s.rotTarget = 0;
    s.hoveredKey = null;
    s.selectedKey = null;
    s.selectionIsHover = false;
    resetDrag();
    s.splitResult = null;
    s.returnPearls = [];
    s.userTouched = false;
    s.autoCloseTimer = next === 'close' ? 0.65 : -1;
    s.autoSplitT = next === 'split' ? 0 : -1;
    s.whisper = '';
    s.whisperAlpha = 0;
    s.orbPulse = 0.65;
  };

  const showWhisper = (text: string) => {
    const s = stateRef.current;
    s.whisper = text;
    s.whisperAlpha = 1.5;
  };

  const closeWindowByKey = (key: string) => {
    const s = stateRef.current;
    const idx = s.windows.findIndex((w) => w.key === key);
    if (idx < 0) return;
    const win = s.windows[idx];
    const hit = s.nodeHits.find((h) => h.key === key);
    const host = stageRef.current;
    const w = host?.clientWidth || 640;
    const h = host?.clientHeight || 340;
    const cx = w * 0.5;
    const cy = h * 0.625;

    s.returnPearls.push({
      sx: hit ? hit.cx : cx,
      sy: hit ? hit.cy : cy,
      tx: s.windows.length <= 1 ? w - 34 : cx,
      ty: s.windows.length <= 1 ? h - 30 : cy,
      t: 0,
    });

    s.windows = s.windows.filter((item) => item.key !== key);
    setLiveCount(s.windows.length);
    if (s.hoveredKey === key) s.hoveredKey = null;
    if (s.selectedKey === key) {
      s.selectedKey = null;
      s.selectionIsHover = false;
    }
    s.orbPulse = 1.0;
    showWhisper(`已关闭 · ${win.folder}`);
  };

  const clearAllWindows = () => {
    const s = stateRef.current;
    if (s.windows.length === 0) return;
    const host = stageRef.current;
    const w = host?.clientWidth || 640;
    const h = host?.clientHeight || 340;
    const count = s.windows.length;
    for (const hit of s.nodeHits) {
      s.returnPearls.push({
        sx: hit.cx,
        sy: hit.cy,
        tx: w - 34,
        ty: h - 30,
        t: 0,
      });
    }
    s.windows = [];
    setLiveCount(0);
    s.hoveredKey = null;
    s.selectedKey = null;
    s.selectionIsHover = false;
    s.orbPulse = 1.2;
    showWhisper(`已全部关闭 ${count} 个资源管理器`);
  };

  useEffect(() => {
    let rafId = 0;
    let last = performance.now();

    const loop = (now: number) => {
      const dt = Math.min(0.05, Math.max(0.001, (now - last) / 1000));
      last = now;

      const canvas = canvasRef.current;
      const host = stageRef.current;
      if (canvas && host) {
        const w = host.clientWidth || 640;
        const h = host.clientHeight || 340;
        const dpr = Math.min(2, window.devicePixelRatio || 1);
        if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
          canvas.width = Math.round(w * dpr);
          canvas.height = Math.round(h * dpr);
        }
        const ctx = canvas.getContext('2d');
        if (ctx) {
          ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
          stepAndRender(ctx, w, h, dt);
        }
      }
      rafId = requestAnimationFrame(loop);
    };

    const stepAndRender = (ctx: CanvasRenderingContext2D, w: number, h: number, dt: number) => {
      const s = stateRef.current;
      s.time += dt;
      s.orbPulse = Math.max(0, s.orbPulse - dt * 1.9);
      if (s.whisperAlpha > 0) s.whisperAlpha = Math.max(0, s.whisperAlpha - dt * 0.65);

      // Gentle ambient rotation in inspect mode until user takes over
      if (s.mode === 'inspect' && !s.userTouched && !s.mouseIn && s.windows.length > 0) {
        s.rotTarget += dt * 0.16;
      }

      // One-shot crisp close demo in close mode (leaves 3 live windows for visitor to close)
      if (s.mode === 'close' && s.autoCloseTimer > 0 && !s.userTouched && s.windows.length === 4) {
        s.autoCloseTimer -= dt;
        if (s.autoCloseTimer <= 0) {
          s.autoCloseTimer = -1;
          closeWindowByKey('downloads');
        }
      }

      // One-shot choreographed drag-to-split demo in split mode
      if (s.mode === 'split' && s.autoSplitT >= 0 && !s.userTouched && s.windows.length >= 2) {
        s.autoSplitT += dt;
        if (s.autoSplitT >= 1.75) {
          s.autoSplitT = -1;
          s.splitResult = { left: s.windows[0], right: s.windows[1], alpha: 0.05 };
          showWhisper(`左右 50/50 并排 · ${s.windows[0].folder} ⇄ ${s.windows[1].folder}`);
        }
      }

      // Spring step for orbit rotation
      const force = (s.rotTarget - s.rotVal) * 105;
      s.rotVel = (s.rotVel + force * dt) * Math.exp(-15.5 * dt);
      s.rotVal += s.rotVel * dt;

      // Update return pearls
      for (let i = s.returnPearls.length - 1; i >= 0; i--) {
        s.returnPearls[i].t += dt * 2.45;
        if (s.returnPearls[i].t >= 1) {
          s.orbPulse = Math.max(s.orbPulse, 0.95);
          s.returnPearls.splice(i, 1);
        }
      }

      if (s.splitResult) {
        s.splitResult.alpha = Math.min(1, s.splitResult.alpha + dt * 4.5);
      }

      ctx.clearRect(0, 0, w, h);

      const dark = s.dark;
      const accentRgb = dark ? '245, 183, 91' : '180, 105, 20';
      const inkRgb = dark ? '238, 243, 252' : '22, 26, 36';
      const muteRgb = dark ? '154, 168, 190' : '96, 106, 124';
      const ringRgb = dark ? '206, 222, 246' : '52, 62, 82';

      const cx = w * 0.5;
      const cy = h * 0.625;
      const radius = Math.min(w * 0.34, 212);
      const pitch = 0.23;

      // If 50/50 split preview is active, render flush dual Explorer panes inside the stage
      if (s.splitResult) {
        renderSplitPreview(ctx, w, h, s.splitResult, dark, accentRgb, inkRgb, muteRgb);
        renderWhisper(ctx, w, h, s.whisper, s.whisperAlpha, accentRgb);
        return;
      }

      // If all windows have been closed -> calm empty state + quiet bottom-right empty Saturn orb
      if (s.windows.length === 0) {
        s.nodeHits = [];
        s.clearAllRect = null;
        renderEmptyCalmStage(ctx, w, h, dark, inkRgb, muteRgb, accentRgb);
        renderReturnPearls(ctx, s.returnPearls, accentRgb);
        renderCornerMicroOrb(ctx, w - 34, h - 30, 0, s.time, s.orbPulse, s.hoveredEmptyOrb, dark, ringRgb, accentRgb);
        renderWhisper(ctx, w, h, s.whisper, s.whisperAlpha, accentRgb);
        return;
      }

      // 1. Subtle Tyndall light cone rising from center pedestal to floating directory preview
      const coneGrad = ctx.createLinearGradient(cx, cy - 8, cx, 78);
      coneGrad.addColorStop(0, `rgba(${ringRgb}, ${dark ? 0.12 : 0.10})`);
      coneGrad.addColorStop(0.55, `rgba(${ringRgb}, ${dark ? 0.045 : 0.035})`);
      coneGrad.addColorStop(1, `rgba(${ringRgb}, 0)`);
      ctx.save();
      ctx.beginPath();
      ctx.moveTo(cx - 26, cy - 6);
      ctx.lineTo(cx - 118, 86);
      ctx.lineTo(cx + 118, 86);
      ctx.lineTo(cx + 26, cy - 6);
      ctx.closePath();
      ctx.fillStyle = coneGrad;
      ctx.fill();
      ctx.restore();

      // 2. Central concentric Saturn pedestal
      for (const [rx, ry, alpha] of [
        [24, 6.2, dark ? 0.22 : 0.16],
        [39, 10.2, dark ? 0.12 : 0.09],
      ]) {
        ctx.beginPath();
        ctx.ellipse(cx, cy, rx, ry, 0, 0, Math.PI * 2);
        ctx.strokeStyle = `rgba(${ringRgb}, ${alpha})`;
        ctx.lineWidth = 1;
        ctx.stroke();
      }
      ctx.beginPath();
      ctx.arc(cx, cy, 2.3 + s.orbPulse * 1.1, 0, Math.PI * 2);
      ctx.fillStyle = `rgba(${inkRgb}, ${dark ? 0.85 : 0.72})`;
      ctx.fill();

      // 3. 3D tilted elliptical Saturn orbit (depth-modulated back-to-front sheen)
      const segs = 72;
      for (let i = 0; i < segs; i++) {
        const a0 = (i / segs) * Math.PI * 2;
        const a1 = ((i + 1) / segs) * Math.PI * 2;
        const p0 = project3D(a0, radius, pitch, cx, cy);
        const p1 = project3D(a1, radius, pitch, cx, cy);
        const d = (p0.depth + p1.depth) * 0.5;
        ctx.beginPath();
        ctx.moveTo(p0.x, p0.y);
        ctx.lineTo(p1.x, p1.y);
        ctx.strokeStyle = `rgba(${ringRgb}, ${(dark ? 0.07 : 0.08) + d * (dark ? 0.34 : 0.28)})`;
        ctx.lineWidth = 0.75 + d * 1.15;
        ctx.stroke();
      }

      // Secondary inner hairline ring for stereo depth
      ctx.beginPath();
      for (let i = 0; i <= segs; i++) {
        const a = (i / segs) * Math.PI * 2;
        const p = project3D(a, radius * 0.86, pitch, cx, cy);
        if (i === 0) ctx.moveTo(p.x, p.y);
        else ctx.lineTo(p.x, p.y);
      }
      ctx.strokeStyle = `rgba(${ringRgb}, ${dark ? 0.065 : 0.055})`;
      ctx.lineWidth = 0.75;
      ctx.stroke();

      // 4. Compute projected satellite coordinates & resolve frontmost/active window
      const n = s.windows.length;
      const stepAng = (Math.PI * 2) / n;
      const projected = s.windows.map((win, idx) => {
        const ang = BASE_OFFSET + idx * stepAng + s.rotVal;
        const p = project3D(ang, radius, pitch, cx, cy);
        return { win, idx, ang, ...p };
      });

      let frontWin = projected[0].win;
      let bestSin = -2;
      for (const item of projected) {
        const sc = Math.sin(item.ang);
        if (sc > bestSin) {
          bestSin = sc;
          frontWin = item.win;
        }
      }
      const activeWin =
        s.selectionIsHover && s.selectedKey
          ? s.windows.find((item) => item.key === s.selectedKey) || frontWin
          : frontWin;

      // 5. Render floating 3-column directory preview above the orbit
      renderFloatingDirectoryPreview(ctx, w, activeWin, dark, inkRgb, muteRgb);

      // 6. Sort back-to-front and render satellites + hit boxes
      projected.sort((a, b) => a.z - b.z);
      const hits: NodeHit[] = [];

      ctx.font = '500 12.5px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
      for (const item of projected) {
        const isActive = item.win.key === activeWin.key;
        const isHovered = item.win.key === s.hoveredKey;
        const isDragTarget = item.win.key === s.dragTargetKey;
        const isDragged = s.dragActive && item.win.key === s.draggingKey;
        const closeHint = s.mode === 'close' && isHovered;

        const scale = 0.84 + item.depth * 0.24;
        const dotR = (isActive || isDragTarget ? 4.4 : 3.2) * scale;
        const label = item.win.folder;
        const textW = ctx.measureText(label).width;

        // Place label cleanly outside the star
        const onLeft = item.x < cx - 32;
        const onRight = item.x > cx + 32;
        let labelX = item.x;
        let labelY = item.y + (item.y >= cy ? 18 : -14);
        let align: CanvasTextAlign = 'center';
        if (onLeft) {
          labelX = item.x - 13;
          labelY = item.y + 4;
          align = 'right';
        } else if (onRight) {
          labelX = item.x + 13;
          labelY = item.y + 4;
          align = 'left';
        }

        const bx = align === 'center' ? labelX - textW * 0.5 - 10 : align === 'right' ? labelX - textW - 10 : item.x - 14;
        const bw = textW + 26;
        const by = Math.min(item.y, labelY) - 14;
        const bh = Math.abs(labelY - item.y) + 28;
        hits.push({ key: item.win.key, cx: item.x, cy: item.y, x: bx, y: by, w: bw, h: bh, z: item.z });

        if (isDragged) {
          // Dim original slot while dragging
          ctx.beginPath();
          ctx.arc(item.x, item.y, dotR, 0, Math.PI * 2);
          ctx.fillStyle = `rgba(${accentRgb}, 0.28)`;
          ctx.fill();
          continue;
        }

        // Glow halo
        if (isActive || isHovered || isDragTarget) {
          const glowR = isDragTarget ? 22 : isActive ? 18 : 14;
          const halo = ctx.createRadialGradient(item.x, item.y, 0, item.x, item.y, glowR);
          const haloRgb = closeHint ? '234, 108, 92' : accentRgb;
          halo.addColorStop(0, `rgba(${haloRgb}, ${dark ? 0.36 : 0.26})`);
          halo.addColorStop(1, `rgba(${haloRgb}, 0)`);
          ctx.fillStyle = halo;
          ctx.beginPath();
          ctx.arc(item.x, item.y, glowR, 0, Math.PI * 2);
          ctx.fill();
        }

        // Core star dot
        ctx.beginPath();
        ctx.arc(item.x, item.y, dotR, 0, Math.PI * 2);
        if (closeHint) {
          ctx.fillStyle = 'rgba(234, 108, 92, 0.95)';
        } else if (isActive || isDragTarget) {
          ctx.fillStyle = `rgba(${accentRgb}, 0.98)`;
        } else {
          ctx.fillStyle = `rgba(${inkRgb}, ${0.42 + item.depth * 0.50})`;
        }
        ctx.fill();

        // Subtle outer ring on focused or target star
        if (isActive || isDragTarget) {
          ctx.beginPath();
          ctx.arc(item.x, item.y, dotR + 3.8, 0, Math.PI * 2);
          ctx.strokeStyle = `rgba(${closeHint ? '234, 108, 92' : accentRgb}, 0.45)`;
          ctx.lineWidth = 1;
          ctx.stroke();
        }

        // Folder label
        ctx.textAlign = align;
        ctx.font = `${isActive || isHovered ? '600' : '500'} ${isActive ? 13 : 12}px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif`;
        ctx.fillStyle = closeHint
          ? 'rgba(234, 108, 92, 0.96)'
          : `rgba(${inkRgb}, ${isActive || isHovered ? 0.96 : 0.48 + item.depth * 0.36})`;
        ctx.fillText(label, Math.round(labelX), Math.round(labelY));

        // Subtle close cue under hovered satellite in close mode
        if (closeHint) {
          ctx.font = '400 10.5px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
          ctx.fillStyle = 'rgba(234, 108, 92, 0.82)';
          ctx.fillText('点击秒关', Math.round(labelX), Math.round(labelY + 14));
        }
      }
      s.nodeHits = hits;

      // 7. Interactive drag tether (visitor drag OR choreographed auto-split preview)
      if (s.dragActive && s.draggingKey) {
        const src = hits.find((item) => item.key === s.draggingKey);
        const tgt = s.dragTargetKey ? hits.find((item) => item.key === s.dragTargetKey) : null;
        if (src) {
          renderDragTether(
            ctx,
            src.cx,
            src.cy,
            tgt ? tgt.cx : s.mouseX,
            tgt ? tgt.cy : s.mouseY,
            Boolean(tgt),
            accentRgb
          );
        }
      } else if (s.mode === 'split' && s.autoSplitT >= 0 && !s.userTouched && hits.length >= 2) {
        const src = hits.find((item) => item.key === s.windows[0].key);
        const tgt = hits.find((item) => item.key === s.windows[1].key);
        if (src && tgt) {
          const p = Math.min(1, Math.max(0, (s.autoSplitT - 0.35) / 1.05));
          const ease = p * p * (3 - 2 * p);
          const curX = src.cx + (tgt.cx - src.cx) * ease;
          const curY = src.cy + (tgt.cy - src.cy) * ease;
          if (p > 0.02) {
            renderDragTether(ctx, src.cx, src.cy, curX, curY, p > 0.72, accentRgb);
          }
        }
      }

      // 8. Bottom "全部关闭" subtle trigger (always shown in close mode, subtle in inspect)
      const clearY = h - 18;
      ctx.font = '400 11.5px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
      ctx.textAlign = 'center';
      const clearText = '全部关闭';
      const clearW = ctx.measureText(clearText).width + 20;
      s.clearAllRect = { x: cx - clearW * 0.5, y: clearY - 14, w: clearW, h: 22 };
      ctx.fillStyle = s.hoveredClearAll
        ? 'rgba(234, 108, 92, 0.92)'
        : `rgba(${muteRgb}, ${s.mode === 'close' ? 0.82 : 0.45})`;
      ctx.fillText(clearText, Math.round(cx), Math.round(clearY));

      // 9. Bottom-right live micro Saturn orb indicator (shows real-time satellite count!)
      renderCornerMicroOrb(ctx, w - 34, h - 30, s.windows.length, s.time, s.orbPulse, false, dark, ringRgb, accentRgb);

      // 10. Return pearls + whisper feedback
      renderReturnPearls(ctx, s.returnPearls, accentRgb);
      renderWhisper(ctx, w, h, s.whisper, s.whisperAlpha, accentRgb);
    };

    rafId = requestAnimationFrame(loop);

    // 必须用原生 { passive: false } 监听 wheel，否则 React 默认 passive 监听会忽略 preventDefault 导致页面跟着滚动
    const stageEl = stageRef.current;
    const handleNativeWheel = (e: WheelEvent) => {
      const s = stateRef.current;
      if (s.windows.length === 0 || s.splitResult) return;
      e.preventDefault();
      e.stopPropagation();
      s.userTouched = true;
      s.selectionIsHover = false;
      s.selectedKey = null;
      s.hoveredKey = null;
      const notches = Math.max(-1.5, Math.min(1.5, e.deltaY / 120));
      s.rotTarget += notches * 0.32;
    };
    stageEl?.addEventListener('wheel', handleNativeWheel, { passive: false });

    return () => {
      cancelAnimationFrame(rafId);
      stageEl?.removeEventListener('wheel', handleNativeWheel);
    };
  }, []);

  const updateHitAt = (x: number, y: number) => {
    const s = stateRef.current;
    s.mouseX = x;
    s.mouseY = y;
    s.mouseIn = true;

    const host = stageRef.current;
    const w = host?.clientWidth || 640;
    const h = host?.clientHeight || 340;

    s.hoveredEmptyOrb = s.windows.length === 0 && Math.hypot(x - (w - 34), y - (h - 30)) <= 24;

    if (s.draggingKey && !s.dragActive && Math.hypot(x - s.dragStartX, y - s.dragStartY) > 9) {
      s.dragActive = true;
    }

    s.hoveredClearAll = Boolean(
      !s.dragActive &&
        s.clearAllRect &&
        x >= s.clearAllRect.x &&
        x <= s.clearAllRect.x + s.clearAllRect.w &&
        y >= s.clearAllRect.y &&
        y <= s.clearAllRect.y + s.clearAllRect.h
    );

    s.hoveredKey = null;
    s.dragTargetKey = null;

    if (s.hoveredClearAll || s.splitResult) return;

    if (s.dragActive) {
      let bestDist = 52;
      let best: NodeHit | null = null;
      for (const hit of s.nodeHits) {
        if (hit.key === s.draggingKey) continue;
        const inBox = x >= hit.x - 8 && x <= hit.x + hit.w + 8 && y >= hit.y - 8 && y <= hit.y + hit.h + 8;
        const d = Math.hypot(x - hit.cx, y - hit.cy);
        const eff = inBox ? Math.min(d, bestDist - 0.1) : d;
        if ((inBox || d <= 52) && eff < bestDist) {
          bestDist = eff;
          best = hit;
        }
      }
      if (best) s.dragTargetKey = best.key;
      return;
    }

    let bestZ = -Infinity;
    let best: NodeHit | null = null;
    for (const hit of s.nodeHits) {
      if (x >= hit.x && x <= hit.x + hit.w && y >= hit.y && y <= hit.y + hit.h && hit.z >= bestZ) {
        bestZ = hit.z;
        best = hit;
      }
    }
    if (best) {
      s.hoveredKey = best.key;
      s.selectedKey = best.key;
      s.selectionIsHover = true;
    }
  };

  const handlePointerDown = (e: React.PointerEvent<HTMLDivElement>) => {
    const rect = stageRef.current?.getBoundingClientRect();
    if (!rect) return;
    const x = e.clientX - rect.left;
    const y = e.clientY - rect.top;
    const s = stateRef.current;
    if (s.dragPointerId !== null) return;
    s.userTouched = true;
    s.autoCloseTimer = -1;
    s.autoSplitT = -1;

    // Click anywhere on split result resets back to live orbit
    if (s.splitResult) {
      s.splitResult = null;
      s.orbPulse = 0.7;
      return;
    }

    updateHitAt(x, y);

    // Click empty corner orb (or anywhere on calm empty stage) -> reopen demo windows
    if (s.windows.length === 0) {
      s.windows = createInitialWindows();
      setLiveCount(s.windows.length);
      s.orbPulse = 1.0;
      showWhisper('已打开此电脑与工作区窗口');
      return;
    }

    // Middle click anywhere on a satellite -> instant close in ALL modes
    if (e.button === 1 && s.hoveredKey) {
      e.preventDefault();
      closeWindowByKey(s.hoveredKey);
      return;
    }

    if (e.button !== 0) return;

    if (s.hoveredClearAll) {
      clearAllWindows();
      return;
    }

    if (s.hoveredKey) {
      if (s.mode === 'close') {
        closeWindowByKey(s.hoveredKey);
        return;
      }
      s.dragPointerId = e.pointerId;
      s.draggingKey = s.hoveredKey;
      try {
        e.currentTarget.setPointerCapture?.(e.pointerId);
      } catch {
        // Fall back to cancelling on pointer leave if capture is unavailable.
      }
      s.dragStartX = x;
      s.dragStartY = y;
      s.dragActive = false;
    }
  };

  const handlePointerUp = (e: React.PointerEvent<HTMLDivElement>) => {
    const s = stateRef.current;
    if (s.dragPointerId !== e.pointerId || !s.draggingKey) return;

    if (s.dragActive && s.dragTargetKey && s.dragTargetKey !== s.draggingKey) {
      const left = s.windows.find((item) => item.key === s.draggingKey);
      const right = s.windows.find((item) => item.key === s.dragTargetKey);
      if (left && right) {
        s.splitResult = { left, right, alpha: 0.05 };
        showWhisper(`左右 50/50 并排 · ${left.folder} ⇄ ${right.folder}`);
      }
    } else if (!s.dragActive) {
      const clicked = s.windows.find((item) => item.key === s.draggingKey);
      if (clicked) {
        s.selectedKey = clicked.key;
        s.selectionIsHover = true;
        s.orbPulse = 0.75;
        showWhisper(`已前置窗口 · ${clicked.folder}`);
      }
    }

    resetDrag();
    if (e.currentTarget.hasPointerCapture?.(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId);
    }
  };

  const rightHint =
    mode === 'inspect'
      ? `滚轮或悬停透视 · ${liveCount} 窗在场`
      : mode === 'close'
        ? liveCount > 0
          ? `点击星点秒关 · 剩余 ${liveCount} 窗`
          : '0 窗在场'
        : '按住任意星点拖到另一颗松手';

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex flex-wrap items-center gap-1.5">
          {MODES.map((m) => {
            const on = mode === m.id;
            return (
              <button
                key={m.id}
                type="button"
                onClick={() => applyMode(m.id)}
                className={`cursor-pointer rounded-full px-3.5 py-1 text-[12px] transition-colors ${
                  on
                    ? 'bg-[var(--btn-bg)] font-medium text-[var(--btn-text)]'
                    : 'text-[var(--text-secondary)] hover:text-[var(--text-primary)]'
                }`}
              >
                {m.label}
              </button>
            );
          })}
        </div>
        <span className="text-[12px] text-[var(--text-secondary)]">{rightHint}</span>
      </div>

      <div
        ref={stageRef}
        onPointerMove={(e) => {
          const pointerId = stateRef.current.dragPointerId;
          if (pointerId !== null && pointerId !== e.pointerId) return;
          const rect = stageRef.current?.getBoundingClientRect();
          if (rect) updateHitAt(e.clientX - rect.left, e.clientY - rect.top);
        }}
        onPointerLeave={(e) => {
          if (!e.currentTarget.hasPointerCapture?.(e.pointerId)) cancelDrag(e);
          const s = stateRef.current;
          s.mouseIn = false;
          s.hoveredKey = null;
          s.hoveredClearAll = false;
          s.hoveredEmptyOrb = false;
        }}
        onPointerDown={handlePointerDown}
        onPointerUp={handlePointerUp}
        onPointerCancel={cancelDrag}
        onLostPointerCapture={cancelDrag}
        className="relative h-[340px] w-full overflow-hidden rounded-[20px] border hairline select-none cursor-pointer"
        style={{
          background: siteDark
            ? 'radial-gradient(68% 68% at 50% 62%, rgba(255, 255, 255, 0.048) 0%, transparent 72%), #060709'
            : 'radial-gradient(68% 68% at 50% 62%, rgba(255, 255, 255, 0.96) 0%, transparent 72%), #EFEFED',
        }}
      >
        <canvas ref={canvasRef} className="absolute inset-0 h-full w-full" />
      </div>
    </div>
  );
}

function renderFloatingDirectoryPreview(
  ctx: CanvasRenderingContext2D,
  w: number,
  win: DemoExplorerWin,
  dark: boolean,
  inkRgb: string,
  muteRgb: string
) {
  const cx = w * 0.5;
  const crumbY = 34;

  // Breadcrumb line: parents muted, current folder bold
  const parentStr = win.parents.length > 0 ? `${win.parents.join(' › ')} › ` : '';
  ctx.font = '400 11.5px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
  const pw = ctx.measureText(parentStr).width;
  ctx.font = '600 11.5px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
  const cw = ctx.measureText(win.folder).width;
  const startX = cx - (pw + cw) * 0.5;

  ctx.textAlign = 'left';
  if (parentStr) {
    ctx.font = '400 11.5px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
    ctx.fillStyle = `rgba(${muteRgb}, ${dark ? 0.72 : 0.78})`;
    ctx.fillText(parentStr, Math.round(startX), crumbY);
  }
  ctx.font = '600 11.5px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
  ctx.fillStyle = `rgba(${inkRgb}, ${dark ? 0.94 : 0.92})`;
  ctx.fillText(win.folder, Math.round(startX + pw), crumbY);

  // Subtle divider line
  ctx.beginPath();
  ctx.moveTo(cx - 120, crumbY + 10);
  ctx.lineTo(cx + 120, crumbY + 10);
  ctx.strokeStyle = `rgba(${inkRgb}, ${dark ? 0.08 : 0.07})`;
  ctx.lineWidth = 1;
  ctx.stroke();

  // 3-column × 2-row floating directory entries
  const cols = 3;
  const colW = Math.min(132, Math.max(96, (w - 80) / 3.4));
  const gridLeft = cx - (cols * colW) * 0.5;
  const rowTop = crumbY + 28;
  const rowGap = 21;

  ctx.font = '400 11px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
  win.entries.slice(0, 6).forEach((entry, idx) => {
    const col = idx % cols;
    const row = Math.floor(idx / cols);
    const ex = Math.round(gridLeft + col * colW);
    const ey = Math.round(rowTop + row * rowGap);

    // Minimal folder / file vector icon
    ctx.strokeStyle = entry.isDir
      ? `rgba(${inkRgb}, ${dark ? 0.68 : 0.65})`
      : `rgba(${muteRgb}, ${dark ? 0.55 : 0.60})`;
    ctx.lineWidth = 1;
    if (entry.isDir) {
      ctx.beginPath();
      ctx.roundRect(ex, ey - 8, 10, 8, 1.5);
      ctx.stroke();
    } else {
      ctx.beginPath();
      ctx.roundRect(ex + 1, ey - 9, 8, 9, 1);
      ctx.stroke();
    }

    ctx.fillStyle = entry.isDir
      ? `rgba(${inkRgb}, ${dark ? 0.86 : 0.84})`
      : `rgba(${muteRgb}, ${dark ? 0.78 : 0.80})`;
    ctx.fillText(entry.name, ex + 15, ey);
  });
}

function renderDragTether(
  ctx: CanvasRenderingContext2D,
  x1: number,
  y1: number,
  x2: number,
  y2: number,
  locked: boolean,
  accentRgb: string
) {
  ctx.save();
  ctx.beginPath();
  ctx.moveTo(x1, y1);
  ctx.quadraticCurveTo((x1 + x2) * 0.5, Math.min(y1, y2) - 26, x2, y2);
  ctx.strokeStyle = `rgba(${accentRgb}, ${locked ? 0.92 : 0.58})`;
  ctx.lineWidth = locked ? 1.8 : 1.25;
  ctx.setLineDash(locked ? [] : [4, 4]);
  ctx.stroke();
  ctx.setLineDash([]);

  ctx.beginPath();
  ctx.arc(x2, y2, locked ? 6 : 4.5, 0, Math.PI * 2);
  ctx.fillStyle = `rgba(${accentRgb}, 0.95)`;
  ctx.fill();

  if (locked) {
    ctx.font = '500 11.5px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
    ctx.textAlign = 'center';
    ctx.fillStyle = `rgba(${accentRgb}, 0.98)`;
    ctx.fillText('松手左右 50/50 并排', Math.round(x2), Math.round(y2 - 16));
  }
  ctx.restore();
}

function renderCornerMicroOrb(
  ctx: CanvasRenderingContext2D,
  cx: number,
  cy: number,
  count: number,
  time: number,
  pulse: number,
  hoveredEmpty: boolean,
  dark: boolean,
  ringRgb: string,
  accentRgb: string
) {
  const hasOpen = count > 0;
  const presence = hasOpen ? 1.0 : hoveredEmpty ? 0.82 : 0.52;
  const rx = (hasOpen ? 13 : 11.5) + pulse * 4;
  const ry = (hasOpen ? 6.2 : 5.5) + pulse * 2;

  ctx.save();
  ctx.translate(cx, cy);
  ctx.rotate((-25.2 * Math.PI) / 180);

  ctx.beginPath();
  ctx.ellipse(0, 0, rx, ry, 0, 0, Math.PI * 2);
  ctx.strokeStyle = `rgba(${ringRgb}, ${(dark ? 0.58 : 0.52) * presence})`;
  ctx.lineWidth = 1.15;
  ctx.stroke();

  ctx.beginPath();
  ctx.arc(0, 0, 2.2, 0, Math.PI * 2);
  ctx.fillStyle = `rgba(${ringRgb}, ${(dark ? 0.85 : 0.75) * presence})`;
  ctx.fill();

  for (let i = 0; i < count; i++) {
    const a = time * 0.7 + (i * Math.PI * 2) / count;
    const sx = Math.cos(a) * rx;
    const sy = Math.sin(a) * ry;
    ctx.beginPath();
    ctx.arc(sx, sy, 2.0, 0, Math.PI * 2);
    ctx.fillStyle = `rgba(${accentRgb}, 0.95)`;
    ctx.fill();
  }

  ctx.restore();
}

function renderReturnPearls(ctx: CanvasRenderingContext2D, pearls: ReturnPearl[], accentRgb: string) {
  for (const p of pearls) {
    const t = Math.min(1, p.t);
    const ease = t * t * (3 - 2 * t);
    const mx = (p.sx + p.tx) * 0.5;
    const my = Math.min(p.sy, p.ty) - 42;
    const x = (1 - ease) * (1 - ease) * p.sx + 2 * (1 - ease) * ease * mx + ease * ease * p.tx;
    const y = (1 - ease) * (1 - ease) * p.sy + 2 * (1 - ease) * ease * my + ease * ease * p.ty;
    const alpha = Math.sin(t * Math.PI);
    ctx.beginPath();
    ctx.arc(x, y, 4.2 * (1 - t * 0.45), 0, Math.PI * 2);
    ctx.fillStyle = `rgba(${accentRgb}, ${alpha * 0.95})`;
    ctx.fill();
  }
}

function renderEmptyCalmStage(
  ctx: CanvasRenderingContext2D,
  w: number,
  h: number,
  _dark: boolean,
  _inkRgb: string,
  _muteRgb: string,
  accentRgb: string
) {
  ctx.textAlign = 'center';
  ctx.font = '400 12.5px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
  ctx.fillStyle = `rgba(${accentRgb}, 0.85)`;
  ctx.fillText('点击任意处重开演示窗口', Math.round(w * 0.5), Math.round(h * 0.52));
}

function renderSplitPreview(
  ctx: CanvasRenderingContext2D,
  w: number,
  h: number,
  split: { left: DemoExplorerWin; right: DemoExplorerWin; alpha: number },
  dark: boolean,
  accentRgb: string,
  inkRgb: string,
  muteRgb: string
) {
  const pad = 26;
  const gap = 8;
  const paneW = (w - pad * 2 - gap) * 0.5;
  const paneH = h - 78;
  const topY = 24;

  ctx.save();
  ctx.globalAlpha = split.alpha;

  [
    { win: split.left, x: pad },
    { win: split.right, x: pad + paneW + gap },
  ].forEach(({ win, x }) => {
    ctx.beginPath();
    ctx.roundRect(x, topY, paneW, paneH, 10);
    ctx.fillStyle = dark ? 'rgba(20, 24, 34, 0.92)' : 'rgba(255, 255, 255, 0.92)';
    ctx.fill();
    ctx.strokeStyle = dark ? 'rgba(255, 255, 255, 0.12)' : 'rgba(15, 23, 42, 0.10)';
    ctx.lineWidth = 1;
    ctx.stroke();

    // Window header bar
    ctx.beginPath();
    ctx.moveTo(x, topY + 32);
    ctx.lineTo(x + paneW, topY + 32);
    ctx.strokeStyle = dark ? 'rgba(255, 255, 255, 0.07)' : 'rgba(15, 23, 42, 0.06)';
    ctx.stroke();

    ctx.textAlign = 'left';
    ctx.font = '600 12px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
    ctx.fillStyle = `rgba(${inkRgb}, 0.92)`;
    ctx.fillText(win.folder, Math.round(x + 14), Math.round(topY + 20));

    ctx.font = '400 11px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
    win.entries.slice(0, 6).forEach((entry, idx) => {
      const ey = topY + 54 + idx * 24;
      ctx.fillStyle = entry.isDir ? `rgba(${inkRgb}, 0.84)` : `rgba(${muteRgb}, 0.78)`;
      ctx.fillText(`${entry.isDir ? '▸ ' : '· '}${entry.name}`, Math.round(x + 16), Math.round(ey));
    });
  });

  // Reset hint at bottom
  ctx.textAlign = 'center';
  ctx.font = '400 11.5px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
  ctx.fillStyle = `rgba(${accentRgb}, 0.85)`;
  ctx.fillText('点击任意处返回星环继续体验', Math.round(w * 0.5), Math.round(h - 18));

  ctx.restore();
}

function renderWhisper(
  ctx: CanvasRenderingContext2D,
  _w: number,
  h: number,
  text: string,
  alpha: number,
  accentRgb: string
) {
  if (!text || alpha <= 0.02) return;
  ctx.save();
  ctx.textAlign = 'left';
  ctx.font = '500 11.5px "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif';
  ctx.fillStyle = `rgba(${accentRgb}, ${Math.min(1, alpha) * 0.92})`;
  ctx.fillText(text, 20, Math.round(h - 18));
  ctx.restore();
}

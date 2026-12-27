import { filterNodesByQuery, joinSegments, parseWaveQuery } from './demoData';
import {
  lerpColor,
  lerpPalette,
  MOON_SILVER_DARK,
  MOON_SILVER_LIGHT,
  toCss,
  withAlpha,
  withAlphaFactor,
} from './palettes';
import { SEGMENT_COUNT } from './refraction';
import type { AdaptiveBackdrop, DockEdge, PathBranch, RGBA, WaveConfirmResult, WaveNode, WavePalette } from './types';

const VISIBLE_SLOTS = 6;
const SIDE_TOP_SAFE_ZONE = 68;
const SIDE_BOTTOM_SAFE_ZONE = 42;
const EDGE_WAKE_BAND_PX = 8;
const EDGE_WAKE_DWELL_SEC = 0.025;

const PRIME_PERIODS = [3.1, 4.4, 5.7, 3.8, 4.9];
const PRIME_OFFSETS = [0.12, 0.56, 0.84, 0.35, 0.72];
const SEG_GRADIENT_STOPS = [0, 0.10, 0.23, 0.36, 0.50, 0.64, 0.77, 0.90, 1];

const UI_FONT_FAMILY = '"Segoe UI Variable", "Segoe UI", "PingFang SC", "Microsoft YaHei UI", system-ui, sans-serif';

class Spring {
  val: number;
  vel = 0;
  target: number;

  constructor(initial = 0) {
    this.val = initial;
    this.target = initial;
  }

  step(stiffness: number, damping: number, dt: number): void {
    const force = (this.target - this.val) * stiffness;
    this.vel = (this.vel + force * dt) * Math.exp(-damping * dt);
    this.val += this.vel * dt;
  }
}

interface Ripple {
  origin: number;
  radius: number;
  speed: number;
  strength: number;
  alpha: number;
}

interface NodeVisual {
  x: number;
  y: number;
  alpha: number;
}

interface LayoutEntry {
  node: WaveNode;
  index: number;
  x: number;
  y: number;
  edgeFade: number;
}

interface HitRect {
  x: number;
  y: number;
  w: number;
  h: number;
  targetPath: string;
  label: string;
  kind: 'branch' | 'crumb';
  branchIndex: number;
}

interface Pt {
  x: number;
  y: number;
}

function easeOutCubic(x: number): number {
  const c = Math.max(0, Math.min(1, x));
  return 1 - Math.pow(1 - c, 3);
}

function cubicPoint(p0: Pt, p1: Pt, p2: Pt, p3: Pt, u: number): Pt {
  const m = 1 - u;
  return {
    x: m * m * m * p0.x + 3 * m * m * u * p1.x + 3 * m * u * u * p2.x + u * u * u * p3.x,
    y: m * m * m * p0.y + 3 * m * m * u * p1.y + 3 * m * u * u * p2.y + u * u * u * p3.y,
  };
}

function samplePolyline(pts: Pt[], u: number): Pt {
  const idxF = Math.max(0, Math.min(1, u)) * (pts.length - 1);
  const i0 = Math.floor(idxF);
  const i1 = Math.min(pts.length - 1, i0 + 1);
  const f = idxF - i0;
  return {
    x: pts[i0].x + (pts[i1].x - pts[i0].x) * f,
    y: pts[i0].y + (pts[i1].y - pts[i0].y) * f,
  };
}

function makeFont(weight: number, size: number): string {
  return `${weight} ${size}px ${UI_FONT_FAMILY}`;
}

export class FluidWaveEngine {
  dock: DockEdge = 'right';
  isDarkTheme = true;
  /** Multiplier for adaptive refraction color transition speed (set >1 in fast scenic demos) */
  refractionSpeed = 1.0;

  private allNodes: WaveNode[] = [];
  private visibleNodes: WaveNode[] = [];
  private visuals = new Map<string, NodeVisual>();
  private ripples: Ripple[] = [];
  private activeHitRects: HitRect[] = [];
  private lastLayout: LayoutEntry[] = [];

  private expandSpring = new Spring(0);
  private crestSpring = new Spring(260);
  private crestAmpSpring = new Spring(0);
  private scrollSpring = new Spring(0);

  private useAdaptiveGradient = false;
  private adaptiveInitialized = false;
  private curSeg0: RGBA[] = [];
  private tgtSeg0: RGBA[] = [];
  private curSeg1: RGBA[] = [];
  private tgtSeg1: RGBA[] = [];
  private curGlow: RGBA[] = [];
  private tgtGlow: RGBA[] = [];

  private mouseX = -999;
  private mouseY = -999;
  private mouseInside = false;
  private draggingFile = false;
  private mouseButtonDown = false;
  private edgeDwellSeconds = 0;
  private dragDropVerb = '移动';

  private activeKey: string | null = null;
  private forcedActiveKey: string | null = null;
  private branchOpenAnim = 0;
  private hoveredHit: HitRect | null = null;
  private commandAnchorPath: string | null = null;
  private whisperText = '';
  private whisperAlpha = 0;

  searchQuery = '';
  isSelectAllActive = false;

  private time = 0;
  private lastW = 960;
  private lastH = 540;
  private darkFactor = 1;

  // Reusable measurement helper (created lazily on canvas render)
  private measureCtx: CanvasRenderingContext2D | null = null;

  get isExpanded(): boolean {
    return this.expandSpring.val > 0.25;
  }

  get wantsPointerCursor(): boolean {
    return this.hoveredHit !== null || this.activeKey !== null;
  }

  get isClearPreviewActive(): boolean {
    return this.isSelectAllActive || (this.searchQuery.length > 0 && parseWaveQuery(this.searchQuery).builtInClear);
  }

  get currentActiveKey(): string | null {
    return this.activeKey;
  }

  reset(initialDark = true): void {
    this.time = 0;
    this.isDarkTheme = initialDark;
    this.darkFactor = initialDark ? 1 : 0;
    this.expandSpring = new Spring(0);
    this.crestSpring = new Spring(this.lastH * 0.5);
    this.crestAmpSpring = new Spring(0);
    this.scrollSpring = new Spring(0);
    this.ripples = [];
    this.activeHitRects = [];
    this.visuals.clear();
    this.activeKey = null;
    this.forcedActiveKey = null;
    this.branchOpenAnim = 0;
    this.hoveredHit = null;
    this.searchQuery = '';
    this.isSelectAllActive = false;
    this.commandAnchorPath = null;
    this.whisperText = '';
    this.whisperAlpha = 0;
    this.edgeDwellSeconds = 0;
    this.mouseInside = false;
    this.draggingFile = false;
    this.dragDropVerb = '移动';
    this.adaptiveInitialized = false;
  }

  setNodes(nodes: WaveNode[]): void {
    this.allNodes = nodes;
    this.applyFilter();
  }

  getNodes(): WaveNode[] {
    return this.allNodes;
  }

  private applyFilter(): void {
    this.visibleNodes = filterNodesByQuery(this.allNodes, this.searchQuery);
    const maxScroll = Math.max(0, this.visibleNodes.length - VISIBLE_SLOTS);
    this.scrollSpring.target = Math.max(0, Math.min(maxScroll, this.scrollSpring.target));
    this.hoveredHit = null;
    this.activeHitRects = [];
    if (this.activeKey && !this.visibleNodes.some((n) => n.key === this.activeKey)) {
      this.activeKey = null;
      this.branchOpenAnim = 0;
    }
  }

  setAdaptiveBackdrop(backdrop: AdaptiveBackdrop | null): void {
    if (!backdrop || backdrop.seg0.length !== SEGMENT_COUNT) {
      this.useAdaptiveGradient = false;
      return;
    }
    this.useAdaptiveGradient = true;
    this.tgtSeg0 = backdrop.seg0.map((c) => ({ ...c }));
    this.tgtSeg1 = backdrop.seg1.map((c) => ({ ...c }));
    this.tgtGlow = backdrop.glow.map((c) => ({ ...c }));
    if (!this.adaptiveInitialized) {
      this.curSeg0 = this.tgtSeg0.map((c) => ({ ...c }));
      this.curSeg1 = this.tgtSeg1.map((c) => ({ ...c }));
      this.curGlow = this.tgtGlow.map((c) => ({ ...c }));
      this.adaptiveInitialized = true;
    }
  }

  setDragDropVerb(verb: string): void {
    this.dragDropVerb = verb.trim() || '移动';
  }

  updatePointer(x: number, y: number, inside: boolean, draggingFile = false, mouseButtonDown = false): void {
    this.mouseX = x;
    this.mouseY = y;
    this.mouseInside = inside;
    this.draggingFile = draggingFile;
    this.mouseButtonDown = mouseButtonDown;
  }

  forceExpand(expanded: boolean): void {
    this.expandSpring.target = expanded ? 1 : 0;
    if (!expanded) {
      this.activeKey = null;
      this.forcedActiveKey = null;
      this.branchOpenAnim = 0;
      this.isSelectAllActive = false;
    }
  }

  forceActiveNode(key: string | null): void {
    this.forcedActiveKey = key;
    if (key && key !== this.activeKey) {
      this.activeKey = key;
      this.branchOpenAnim = 0;
    }
  }

  setSearchQuery(query: string): void {
    this.isSelectAllActive = false;
    if (!this.searchQuery && query) {
      this.commandAnchorPath = this.resolveCopyTarget();
    }
    this.searchQuery = query;
    if (!query) this.commandAnchorPath = null;
    this.applyFilter();
  }

  appendSearchChar(ch: string): void {
    this.isSelectAllActive = false;
    if (!this.searchQuery) {
      this.commandAnchorPath = this.resolveCopyTarget();
    }
    this.searchQuery += ch;
    this.activeKey = null;
    this.branchOpenAnim = 0;
    this.scrollSpring.target = 0;
    this.applyFilter();
  }

  backspaceSearch(): void {
    if (this.searchQuery.length > 0) {
      this.searchQuery = this.searchQuery.slice(0, -1);
      if (!this.searchQuery) this.commandAnchorPath = null;
      this.applyFilter();
    }
  }

  clearSearch(): void {
    if (this.isSelectAllActive) {
      this.isSelectAllActive = false;
      return;
    }
    this.searchQuery = '';
    this.commandAnchorPath = null;
    this.activeKey = null;
    this.branchOpenAnim = 0;
    this.expandSpring.target = 0;
    this.edgeDwellSeconds = 0;
    this.applyFilter();
  }

  toggleSelectAllForClear(): void {
    if (!this.isExpanded || this.searchQuery.length > 0) return;
    const hasNonFavorite = this.allNodes.some((n) => !n.isFavorite);
    if (!hasNonFavorite) {
      this.isSelectAllActive = false;
      this.showWhisper('当前没有可清空的非收藏历史');
      return;
    }
    this.isSelectAllActive = !this.isSelectAllActive;
    if (this.isSelectAllActive) {
      this.activeKey = null;
      this.hoveredHit = null;
      this.branchOpenAnim = 0;
    }
  }

  handleWheel(deltaY: number): void {
    if (this.expandSpring.val < 0.2 || this.visibleNodes.length <= VISIBLE_SLOTS) return;
    this.isSelectAllActive = false;
    const step = deltaY > 0 ? 1 : -1;
    const maxScroll = Math.max(0, this.visibleNodes.length - VISIBLE_SLOTS);
    this.scrollSpring.target = Math.max(0, Math.min(maxScroll, this.scrollSpring.target + step));
    this.activeKey = null;
    this.branchOpenAnim = 0;
  }

  handleLeftClick(keepExpanded = false): string | null {
    const ratio = this.dock === 'bottom'
      ? this.mouseX / Math.max(1, this.lastW)
      : this.mouseY / Math.max(1, this.lastH);

    if (this.hoveredHit) {
      const path = this.hoveredHit.targetPath;
      this.triggerRipple(ratio, 1.35);
      if (!keepExpanded) {
        this.showWhisper(`→ ${path}`);
        this.clearInteractionAfterJump();
      }
      return path;
    }

    if (this.activeKey) {
      const node = this.visibleNodes.find((n) => n.key === this.activeKey);
      if (node) {
        this.triggerRipple(ratio, 1.35);
        if (!keepExpanded) {
          this.showWhisper(`→ ${node.rootPath}`);
          this.clearInteractionAfterJump();
        }
        return node.rootPath;
      }
    }
    return null;
  }

  handleRightClick(): WaveNode | null {
    if (!this.activeKey) return null;
    const idx = this.allNodes.findIndex((n) => n.key === this.activeKey);
    if (idx < 0) return null;
    const next = this.allNodes.map((n, i) => (i === idx ? { ...n, isFavorite: !n.isFavorite } : n));
    // Keep favorites anchored at top
    next.sort((a, b) => Number(b.isFavorite) - Number(a.isFavorite));
    this.setNodes(next);
    const ratio = this.dock === 'bottom'
      ? this.mouseX / Math.max(1, this.lastW)
      : this.mouseY / Math.max(1, this.lastH);
    this.triggerRipple(ratio, 0.85);
    const updated = next.find((n) => n.key === this.activeKey) ?? null;
    if (updated) {
      this.showWhisper(updated.isFavorite ? `★ 已收藏 ${updated.label}` : `已取消收藏 ${updated.label}`);
    }
    return updated;
  }

  resolveCopyTarget(): string | null {
    if (this.hoveredHit?.targetPath) return this.hoveredHit.targetPath;
    if (this.activeKey) {
      const node = this.visibleNodes.find((n) => n.key === this.activeKey);
      if (node) return node.rootPath;
    }
    return null;
  }

  handleDeleteKey(): string | null {
    if (this.isSelectAllActive) {
      const kept = this.allNodes.filter((n) => n.isFavorite);
      const removed = this.allNodes.length - kept.length;
      this.isSelectAllActive = false;
      this.setNodes(kept);
      this.triggerRipple(0.5, 1.15);
      this.showWhisper(`已清空 ${removed} 条非收藏历史（★ 收藏已保留）`);
      return 'cleared';
    }

    if (this.hoveredHit?.kind === 'crumb') {
      this.showWhisper('上游面包屑受保护 · 禁止误删');
      return null;
    }

    if (this.hoveredHit?.kind === 'branch' && this.activeKey) {
      const targetPath = this.hoveredHit.targetPath;
      const label = this.hoveredHit.label;
      const next = this.allNodes.map((n) => {
        if (n.key !== this.activeKey) return n;
        const remaining = n.branches.filter(
          (br) => br.fullPath !== targetPath && !br.fullPath.startsWith(`${targetPath}\\`),
        );
        return { ...n, branches: remaining };
      });
      this.setNodes(next);
      this.triggerRipple(0.5, 0.9);
      this.showWhisper(`已移除支脉 ${label}`);
      return targetPath;
    }

    if (this.activeKey) {
      const target = this.allNodes.find((n) => n.key === this.activeKey);
      if (!target) return null;
      this.setNodes(this.allNodes.filter((n) => n.key !== this.activeKey));
      this.triggerRipple(0.5, 0.95);
      this.showWhisper(`已移除 ${target.label}`);
      return target.rootPath;
    }

    return null;
  }

  handleFileDrop(fileName: string): string | null {
    const ratio = this.dock === 'bottom'
      ? this.mouseX / Math.max(1, this.lastW)
      : this.mouseY / Math.max(1, this.lastH);

    const activeNode = this.activeKey
      ? this.visibleNodes.find((n) => n.key === this.activeKey)
      : null;

    let dest: string | null = null;
    let destLabel = '';
    if (this.hoveredHit?.targetPath) {
      dest = this.hoveredHit.targetPath;
      destLabel = this.hoveredHit.label;
    } else if (activeNode) {
      dest = activeNode.rootPath;
      destLabel = activeNode.label;
    }

    if (dest) {
      this.triggerRipple(ratio, 1.6);
      this.showWhisper(`已${this.dragDropVerb} ${fileName} → ${destLabel}`);
      this.clearInteractionAfterJump();
    }
    return dest;
  }

  confirmSearchSelection(): WaveConfirmResult | null {
    const parsed = parseWaveQuery(this.searchQuery);
    if (parsed.builtInClear) {
      const kept = this.allNodes.filter((n) => n.isFavorite);
      const removed = this.allNodes.length - kept.length;
      this.setNodes(kept);
      this.triggerRipple(0.5, 1.15);
      this.showWhisper(`已清空 ${removed} 条非收藏历史（★ 收藏已保留）`);
      this.clearInteractionAfterJump();
      return { path: null, shellCommand: null, builtInClear: true };
    }

    let path: string | null = null;
    if (parsed.shellCommand && parsed.useHoveredAnchor && this.commandAnchorPath) {
      path = this.commandAnchorPath;
    } else if (this.hoveredHit?.targetPath) {
      path = this.hoveredHit.targetPath;
    } else {
      const node = this.visibleNodes.find((n) => n.key === this.activeKey) ?? this.visibleNodes[0];
      if (node) {
        if (parsed.filterQuery && node.branches.length > 0) {
          path = node.branches[0].fullPath;
        } else {
          path = node.rootPath;
        }
      }
    }

    if (!path) return null;
    this.triggerRipple(0.5, 1.3);
    if (parsed.shellCommand) {
      const admin = parsed.shellCommand.runAsAdmin ? '管理员 ' : '';
      this.showWhisper(`${admin}${parsed.shellCommand.displayName} → ${path}`);
    } else {
      this.showWhisper(`→ ${path}`);
    }
    this.clearInteractionAfterJump();
    return { path, shellCommand: parsed.shellCommand, builtInClear: false };
  }

  triggerRipple(originRatio = 0.5, strength = 1.0): void {
    this.ripples.push({
      origin: Math.max(0.05, Math.min(0.95, originRatio)),
      radius: 0,
      speed: 0.95,
      strength,
      alpha: 1,
    });
  }

  showWhisper(message: string): void {
    this.whisperText = message;
    this.whisperAlpha = 1.9;
  }

  clearWhisper(): void {
    this.whisperText = '';
    this.whisperAlpha = 0;
  }

  private clearInteractionAfterJump(): void {
    this.isSelectAllActive = false;
    this.searchQuery = '';
    this.commandAnchorPath = null;
    this.activeKey = null;
    this.forcedActiveKey = null;
    this.branchOpenAnim = 0;
    this.expandSpring.target = 0;
    this.edgeDwellSeconds = 0;
    this.applyFilter();
  }

  isPointInteractive(x: number, y: number, width: number, height: number): boolean {
    if (x < 0 || y < 0 || x > width || y > height) return false;

    if (this.expandSpring.val < 0.08 && !this.searchQuery) {
      if (!this.draggingFile) return false;
      if (this.dock === 'right') return x >= width - 26 && y >= SIDE_TOP_SAFE_ZONE && y <= height - SIDE_BOTTOM_SAFE_ZONE;
      if (this.dock === 'left') return x <= 26 && y >= SIDE_TOP_SAFE_ZONE && y <= height - SIDE_BOTTOM_SAFE_ZONE;
      return y >= height - 26;
    }

    if (this.activeKey && this.activeHitRects.length > 0) {
      let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
      for (const hr of this.activeHitRects) {
        minX = Math.min(minX, hr.x - 56);
        maxX = Math.max(maxX, hr.x + hr.w + 56);
        minY = Math.min(minY, hr.y - 32);
        maxY = Math.max(maxY, hr.y + hr.h + 32);
      }
      if (this.dock === 'right') maxX = width;
      else if (this.dock === 'left') minX = 0;
      else maxY = height;

      if (x >= minX && x <= maxX && y >= minY && y <= maxY) return true;
    }

    if (this.dock === 'right') return x >= width - 195;
    if (this.dock === 'left') return x <= 195;
    return y >= height - 145;
  }

  step(dt: number, width: number, height: number): void {
    const safeDt = Math.max(0.001, Math.min(0.05, dt));
    this.time += safeDt;
    this.lastW = width;
    this.lastH = height;

    const targetDark = this.isDarkTheme ? 1 : 0;
    this.darkFactor += (targetDark - this.darkFactor) * (1 - Math.exp(-6.0 * safeDt));

    if (this.useAdaptiveGradient && this.adaptiveInitialized) {
      const cLerp = 1 - Math.exp(-4.8 * this.refractionSpeed * safeDt);
      for (let i = 0; i < SEGMENT_COUNT; i++) {
        this.curSeg0[i] = lerpColor(this.curSeg0[i], this.tgtSeg0[i], cLerp);
        this.curSeg1[i] = lerpColor(this.curSeg1[i], this.tgtSeg1[i], cLerp);
        this.curGlow[i] = lerpColor(this.curGlow[i], this.tgtGlow[i], cLerp);
      }
    }

    this.expandSpring.step(120, 14, safeDt);
    this.crestSpring.step(155, 16, safeDt);
    this.crestAmpSpring.step(110, 13, safeDt);
    this.scrollSpring.step(150, 17, safeDt);

    this.lastLayout = this.computeNodeLayout(width, height);
    this.updateInteraction(this.lastLayout, width, height, safeDt);

    for (let i = this.ripples.length - 1; i >= 0; i--) {
      const r = this.ripples[i];
      r.radius += r.speed * safeDt;
      r.alpha -= 0.72 * safeDt;
      if (r.alpha <= 0) this.ripples.splice(i, 1);
    }

    if (this.whisperAlpha > 0) {
      this.whisperAlpha = Math.max(0, this.whisperAlpha - safeDt * 0.72);
    }
  }

  private computeNodeLayout(width: number, height: number): LayoutEntry[] {
    const count = this.visibleNodes.length;
    if (count === 0) return [];
    const shown = Math.min(count, VISIBLE_SLOTS);
    const list: LayoutEntry[] = [];

    if (this.dock === 'bottom') {
      const slotGap = Math.min(138, (width - 180) / Math.max(1, shown - 1));
      const totalSpan = (shown - 1) * slotGap;
      const leftAnchor = shown === 1 ? width * 0.5 : (width - totalSpan) * 0.5;
      const baseY = height - 56;
      for (let i = 0; i < count; i++) {
        const relSlot = i - this.scrollSpring.val;
        const x = shown === 1 ? width * 0.5 : leftAnchor + relSlot * slotGap;
        list.push({ node: this.visibleNodes[i], index: i, x, y: baseY, edgeFade: this.computeEdgeFade(relSlot) });
      }
    } else {
      const hasSearchBanner = this.searchQuery.length > 0 || this.isSelectAllActive;
      const topReserve = hasSearchBanner ? 96 : 64;
      const availH = Math.max(110, height - topReserve - 54);
      const slotGap = Math.min(62, availH / Math.max(1, shown - 1));
      const totalSpan = (shown - 1) * slotGap;
      const centerOffset = topReserve + availH * 0.5;
      const topAnchor = shown === 1 ? centerOffset : Math.max(topReserve + 12, centerOffset - totalSpan * 0.5);
      const baseX = this.dock === 'right' ? width - 58 : 58;
      for (let i = 0; i < count; i++) {
        const relSlot = i - this.scrollSpring.val;
        const y = shown === 1 ? centerOffset : topAnchor + relSlot * slotGap;
        list.push({ node: this.visibleNodes[i], index: i, x: baseX, y, edgeFade: this.computeEdgeFade(relSlot) });
      }
    }
    return list;
  }

  private computeEdgeFade(relSlot: number): number {
    if (relSlot < 0) return Math.max(0, 1 + relSlot * 1.35);
    if (relSlot > VISIBLE_SLOTS - 1) return Math.max(0, 1 - (relSlot - (VISIBLE_SLOTS - 1)) * 1.35);
    return 1;
  }

  private updateInteraction(layout: LayoutEntry[], width: number, height: number, dt: number): void {
    const hasOpenBranch = this.activeKey !== null && this.expandSpring.val > 0.2;
    const isExpanded = this.expandSpring.val > 0.12;
    let shouldStayOpen = false;

    if (this.searchQuery.length > 0 || this.isSelectAllActive || this.forcedActiveKey !== null) {
      shouldStayOpen = true;
    } else if (isExpanded) {
      if (this.mouseInside || this.draggingFile) {
        shouldStayOpen = this.isPointInteractive(this.mouseX, this.mouseY, width, height);
      }
      if (!shouldStayOpen) this.edgeDwellSeconds = 0;
    } else {
      let atPhysicalEdge = false;
      const wakeBand = this.draggingFile ? 26 : EDGE_WAKE_BAND_PX;
      if (this.mouseInside && (!this.mouseButtonDown || this.draggingFile)) {
        if (this.dock === 'right') {
          atPhysicalEdge = this.mouseX >= width - wakeBand && this.mouseX <= width + 2 &&
            this.mouseY >= SIDE_TOP_SAFE_ZONE && this.mouseY <= height - SIDE_BOTTOM_SAFE_ZONE;
        } else if (this.dock === 'left') {
          atPhysicalEdge = this.mouseX <= wakeBand && this.mouseX >= -2 &&
            this.mouseY >= SIDE_TOP_SAFE_ZONE && this.mouseY <= height - SIDE_BOTTOM_SAFE_ZONE;
        } else {
          atPhysicalEdge = this.mouseY >= height - wakeBand && this.mouseY <= height + 2 &&
            this.mouseX >= width * 0.1 && this.mouseX <= width * 0.9;
        }
      }
      if (atPhysicalEdge) {
        this.edgeDwellSeconds += dt;
        if (this.draggingFile || this.edgeDwellSeconds >= EDGE_WAKE_DWELL_SEC) {
          shouldStayOpen = true;
        }
      } else {
        this.edgeDwellSeconds = 0;
      }
    }

    this.expandSpring.target = shouldStayOpen ? 1 : 0;

    this.hoveredHit = null;
    let insideBranchCorridor = false;
    const activeEntry = layout.find((l) => l.node.key === this.activeKey && l.edgeFade > 0.25) ?? null;

    if (hasOpenBranch && shouldStayOpen && activeEntry) {
      for (const hr of this.activeHitRects) {
        if (this.mouseX >= hr.x && this.mouseX <= hr.x + hr.w && this.mouseY >= hr.y && this.mouseY <= hr.y + hr.h) {
          this.hoveredHit = hr;
          insideBranchCorridor = true;
          break;
        }
      }

      if (!insideBranchCorridor && this.activeHitRects.length > 0) {
        const vis = this.getVisual(activeEntry.node.key, activeEntry.x, activeEntry.y);
        const labelW = this.measureText(makeFont(500, 13), activeEntry.node.label);
        const onBranchSide = this.dock === 'right'
          ? this.mouseX < vis.x - labelW - 6
          : this.dock === 'left'
            ? this.mouseX > vis.x + labelW + 6
            : this.mouseY < vis.y - 16;

        if (onBranchSide) {
          let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
          for (const hr of this.activeHitRects) {
            minX = Math.min(minX, hr.x - 48);
            maxX = Math.max(maxX, hr.x + hr.w + 48);
            minY = Math.min(minY, hr.y - 26);
            maxY = Math.max(maxY, hr.y + hr.h + 26);
          }
          if (this.dock === 'bottom') maxY = Math.max(maxY, vis.y - 12);
          else if (this.dock === 'right') maxX = Math.max(maxX, vis.x - labelW - 4);
          else minX = Math.min(minX, vis.x + labelW + 4);

          if (this.mouseX >= minX && this.mouseX <= maxX && this.mouseY >= minY && this.mouseY <= maxY) {
            insideBranchCorridor = true;
          }
        }
      }
    }

    if (this.forcedActiveKey) {
      if (this.activeKey !== this.forcedActiveKey) {
        this.activeKey = this.forcedActiveKey;
        this.branchOpenAnim = 0;
      }
    } else if (!insideBranchCorridor) {
      let bestKey: string | null = null;
      let bestDist = this.dock === 'bottom' ? 72 : 34;

      if (this.expandSpring.val > 0.15 && shouldStayOpen && !this.isSelectAllActive) {
        for (const entry of layout) {
          if (entry.edgeFade < 0.35) continue;
          const lw = this.measureText(makeFont(500, 13), entry.node.label);
          if (this.dock === 'bottom') {
            const dx = this.mouseX - entry.x;
            const dy = this.mouseY - entry.y;
            const d = Math.hypot(dx, dy);
            if (d < bestDist && this.mouseY > height - 135) {
              bestDist = d;
              bestKey = entry.node.key;
            }
          } else {
            const inMainCol = this.dock === 'right'
              ? (this.mouseX >= entry.x - lw - 24 && this.mouseX <= width)
              : (this.mouseX >= 0 && this.mouseX <= entry.x + lw + 24);
            const dy = Math.abs(this.mouseY - entry.y);
            if (inMainCol && dy < bestDist) {
              bestDist = dy;
              bestKey = entry.node.key;
            }
          }
        }
      }

      if (bestKey !== this.activeKey) {
        this.activeKey = bestKey;
        this.branchOpenAnim = 0;
      }
    }

    if (!shouldStayOpen) {
      this.isSelectAllActive = false;
      this.activeKey = null;
      this.branchOpenAnim = 0;
    }

    if (this.activeKey) {
      this.branchOpenAnim = Math.min(1, this.branchOpenAnim + dt * 6.5);
      const ae = layout.find((l) => l.node.key === this.activeKey);
      if (ae) {
        this.crestSpring.target = this.dock === 'bottom' ? ae.x : ae.y;
        this.crestAmpSpring.target = 1.0;
      }
    } else if (shouldStayOpen) {
      this.crestSpring.target = this.dock === 'bottom'
        ? Math.max(40, Math.min(width - 40, this.mouseX))
        : Math.max(40, Math.min(height - 40, this.mouseY));
      this.crestAmpSpring.target = 0.5;
    } else {
      this.crestAmpSpring.target = 0;
    }
  }

  render(ctx: CanvasRenderingContext2D, width: number, height: number): void {
    this.measureCtx = ctx;
    ctx.clearRect(0, 0, width, height);
    if (width < 20 || height < 20) return;

    const pal = lerpPalette(MOON_SILVER_LIGHT, MOON_SILVER_DARK, this.darkFactor);
    const exp = Math.max(0, Math.min(1.15, this.expandSpring.val));

    if (exp > 0.01) this.drawAmbientAura(ctx, pal, exp, width, height);
    this.drawFluidWaves(ctx, pal, exp, width, height);

    this.activeHitRects = [];
    if (exp > 0.04) {
      this.drawMainNodes(ctx, this.lastLayout, pal, exp, width, height);
      this.drawScrollHint(ctx, pal, exp, width, height);

      if (this.activeKey && this.branchOpenAnim > 0.05) {
        const activeEntry = this.lastLayout.find((l) => l.node.key === this.activeKey);
        if (activeEntry && activeEntry.edgeFade > 0.2) {
          this.drawSubBranchesOrBreadcrumbs(
            ctx,
            activeEntry,
            pal,
            exp * easeOutCubic(this.branchOpenAnim),
            width,
            height,
          );
        }
      }
    }

    if (this.searchQuery.length > 0 && exp > 0.1) {
      this.drawFloatingSearch(ctx, pal, exp, width, height);
    } else if (this.isSelectAllActive && exp > 0.1) {
      this.drawSelectAllBanner(ctx, exp, width, height);
    }
    if (this.whisperAlpha > 0.01) {
      this.drawWhisper(ctx, pal, width, height);
    }
  }

  private drawAmbientAura(ctx: CanvasRenderingContext2D, pal: WavePalette, exp: number, width: number, height: number): void {
    const f = Math.min(1, exp);
    ctx.save();
    if (this.dock === 'bottom') {
      const band = Math.min(height, 210);
      const grad = ctx.createLinearGradient(0, height - band, 0, height);
      grad.addColorStop(0, toCss(withAlpha(pal.auraBase, 0)));
      grad.addColorStop(0.48, toCss(withAlpha(pal.auraBase, 108 * f)));
      grad.addColorStop(1, toCss(withAlpha(pal.auraBase, 186 * f)));
      ctx.fillStyle = grad;
      ctx.fillRect(0, height - band, width, band);
    } else {
      const cx = this.dock === 'right' ? width + 20 : -20;
      const cy = height * 0.54;
      const rx = Math.min(width, 390);
      const ry = Math.max(210, height * 0.48);

      ctx.translate(cx, cy);
      ctx.scale(1, ry / rx);
      const grad = ctx.createRadialGradient(0, 0, 0, 0, 0, rx);
      grad.addColorStop(0, toCss(withAlpha(pal.auraBase, 185 * f)));
      grad.addColorStop(0.42, toCss(withAlpha(pal.auraBase, 132 * f)));
      grad.addColorStop(0.74, toCss(withAlpha(pal.auraBase, 48 * f)));
      grad.addColorStop(1, toCss(withAlpha(pal.auraBase, 0)));
      ctx.fillStyle = grad;
      ctx.beginPath();
      ctx.arc(0, 0, rx, 0, Math.PI * 2);
      ctx.fill();
    }
    ctx.restore();
  }

  private waveDisplacement(localU: number, globalPosPx: number, layerIdx: number, exp: number): number {
    const speed = 0.9 + layerIdx * 0.25;
    const freq1 = 2.6 + layerIdx * 0.72;
    const freq2 = 5.0 - layerIdx * 0.35;
    const breathAmp = (8.5 - layerIdx * 1.9) * (1 - 0.35 * exp);

    let y = Math.sin(localU * Math.PI * freq1 + this.time * speed + layerIdx * 1.4) * breathAmp
      + Math.sin(localU * Math.PI * freq2 - this.time * speed * 0.72 + layerIdx) * (breathAmp * 0.45);

    const edgeEnv = Math.pow(Math.max(0, Math.sin(localU * Math.PI)), 0.75);
    y *= edgeEnv;

    const dist = (globalPosPx - this.crestSpring.val) / (92 + layerIdx * 24);
    y += Math.exp(-dist * dist)
      * this.crestAmpSpring.val
      * (18 - layerIdx * 4.2)
      * (0.4 + 0.6 * exp)
      * Math.pow(Math.max(0, Math.sin(localU * Math.PI)), 0.4);

    for (const r of this.ripples) {
      const d = Math.abs(localU - r.origin) - r.radius;
      y += Math.exp(-(d * d) / 0.0024) * Math.sin(d * 50) * r.strength * r.alpha * (14 - layerIdx * 3) * edgeEnv;
    }

    return y;
  }

  private createWaveSegmentGradient(
    ctx: CanvasRenderingContext2D,
    x0: number,
    y0: number,
    x1: number,
    y1: number,
    layer: number,
    pal: WavePalette,
  ): CanvasGradient {
    const grad = ctx.createLinearGradient(x0, y0, x1, y1);
    if (this.useAdaptiveGradient && this.adaptiveInitialized) {
      const src = layer === 0 ? this.curSeg0 : this.curSeg1;
      const alphaScale = layer === 2 ? 0.5 : 1.0;
      grad.addColorStop(SEG_GRADIENT_STOPS[0], toCss(withAlpha(src[0], 0)));
      for (let i = 0; i < SEGMENT_COUNT; i++) {
        const col = alphaScale < 0.99 ? withAlphaFactor(src[i], alphaScale) : src[i];
        grad.addColorStop(SEG_GRADIENT_STOPS[i + 1], toCss(col));
      }
      grad.addColorStop(SEG_GRADIENT_STOPS[8], toCss(withAlpha(src[SEGMENT_COUNT - 1], 0)));
      return grad;
    }
    const c = layer === 0 ? pal.line0 : layer === 1 ? pal.line1 : pal.line2;
    grad.addColorStop(0, toCss(withAlpha(c, 0)));
    grad.addColorStop(0.14, toCss(c));
    grad.addColorStop(0.86, toCss(c));
    grad.addColorStop(1, toCss(withAlpha(c, 0)));
    return grad;
  }

  private createWaveGlowGradient(
    ctx: CanvasRenderingContext2D,
    x0: number,
    y0: number,
    x1: number,
    y1: number,
    pal: WavePalette,
  ): CanvasGradient {
    const grad = ctx.createLinearGradient(x0, y0, x1, y1);
    if (this.useAdaptiveGradient && this.adaptiveInitialized) {
      grad.addColorStop(SEG_GRADIENT_STOPS[0], toCss(withAlpha(this.curGlow[0], 0)));
      for (let i = 0; i < SEGMENT_COUNT; i++) {
        grad.addColorStop(SEG_GRADIENT_STOPS[i + 1], toCss(this.curGlow[i]));
      }
      grad.addColorStop(SEG_GRADIENT_STOPS[8], toCss(withAlpha(this.curGlow[SEGMENT_COUNT - 1], 0)));
      return grad;
    }
    grad.addColorStop(0, toCss(withAlpha(pal.glow, 0)));
    grad.addColorStop(0.14, toCss(pal.glow));
    grad.addColorStop(0.86, toCss(pal.glow));
    grad.addColorStop(1, toCss(withAlpha(pal.glow, 0)));
    return grad;
  }

  private drawFluidWaves(ctx: CanvasRenderingContext2D, pal: WavePalette, exp: number, width: number, height: number): void {
    const steps = 116;
    const axisLen = this.dock === 'bottom' ? width : height;
    const spanFraction = 0.78 + 0.12 * Math.max(0, Math.min(1, exp));
    const spanPx = axisLen * spanFraction;
    let startPx: number;
    let endPx: number;

    if (this.dock === 'bottom') {
      startPx = (axisLen - spanPx) * 0.5;
      endPx = startPx + spanPx;
    } else {
      const topGuard = SIDE_TOP_SAFE_ZONE * (1 - 0.55 * Math.max(0, Math.min(1, exp)));
      const botGuard = SIDE_BOTTOM_SAFE_ZONE * (1 - 0.55 * Math.max(0, Math.min(1, exp)));
      startPx = Math.max(topGuard, (height - spanPx) * 0.5 + 8);
      endPx = Math.min(height - botGuard, startPx + spanPx);
      if (endPx - startPx < 120) {
        startPx = 0;
        endPx = height;
      }
    }

    const actualSpan = Math.max(1, endPx - startPx);
    const gx0 = this.dock === 'bottom' ? startPx : 0;
    const gy0 = this.dock === 'bottom' ? 0 : startPx;
    const gx1 = this.dock === 'bottom' ? endPx : 0;
    const gy1 = this.dock === 'bottom' ? 0 : endPx;

    ctx.save();
    ctx.lineCap = 'round';
    ctx.lineJoin = 'round';

    for (let layer = 2; layer >= 0; layer--) {
      const baseInward = this.dock === 'bottom' ? 18 : 13;
      const inward = baseInward + exp * 15 + layer * 2.8;
      const pts: Pt[] = [];

      for (let i = 0; i <= steps; i++) {
        const localU = i / steps;
        const posPx = startPx + localU * actualSpan;
        const disp = this.waveDisplacement(localU, posPx, layer, exp);
        if (this.dock === 'bottom') {
          pts.push({ x: posPx, y: height - inward - disp });
        } else if (this.dock === 'right') {
          pts.push({ x: width - inward - disp, y: posPx });
        } else {
          pts.push({ x: inward + disp, y: posPx });
        }
      }

      const tracePath = () => {
        ctx.beginPath();
        ctx.moveTo(pts[0].x, pts[0].y);
        for (let i = 1; i < pts.length; i++) ctx.lineTo(pts[i].x, pts[i].y);
      };

      // Crisp restrained silk halo on primary wave (no muddy grey edge band)
      if (layer === 0) {
        ctx.save();
        ctx.filter = 'blur(2.2px)';
        tracePath();
        const glowGrad = this.createWaveGlowGradient(ctx, gx0, gy0, gx1, gy1, pal);
        ctx.globalAlpha = 0.46;
        ctx.strokeStyle = glowGrad;
        ctx.lineWidth = 2.6;
        ctx.stroke();
        ctx.restore();
      }

      // Razor-sharp harmonic liquid silver strand
      tracePath();
      ctx.strokeStyle = this.createWaveSegmentGradient(ctx, gx0, gy0, gx1, gy1, layer, pal);
      ctx.lineWidth = layer === 0 ? 1.45 + exp * 0.25 : layer === 1 ? 0.95 : 0.68;
      ctx.stroke();

      // Whisper-faint atmospheric edge taper (converged so screen border stays crystal clear)
      if (layer === 0) {
        const fogCol = this.useAdaptiveGradient && this.adaptiveInitialized
          ? withAlphaFactor(this.curSeg1[3], 0.13)
          : withAlphaFactor(pal.line2, 0.26);

        tracePath();
        if (this.dock === 'bottom') {
          ctx.lineTo(endPx, height);
          ctx.lineTo(startPx, height);
          ctx.closePath();
          const fillGrad = ctx.createLinearGradient(0, height - inward - 12, 0, height);
          fillGrad.addColorStop(0, toCss(fogCol));
          fillGrad.addColorStop(1, toCss(withAlpha(fogCol, 0)));
          ctx.fillStyle = fillGrad;
          ctx.fill();
        } else if (this.dock === 'right') {
          ctx.lineTo(width, endPx);
          ctx.lineTo(width, startPx);
          ctx.closePath();
          const fillGrad = ctx.createLinearGradient(width - inward - 12, 0, width, 0);
          fillGrad.addColorStop(0, toCss(fogCol));
          fillGrad.addColorStop(1, toCss(withAlpha(fogCol, 0)));
          ctx.fillStyle = fillGrad;
          ctx.fill();
        } else {
          ctx.lineTo(0, endPx);
          ctx.lineTo(0, startPx);
          ctx.closePath();
          const fillGrad = ctx.createLinearGradient(inward + 12, 0, 0, 0);
          fillGrad.addColorStop(0, toCss(fogCol));
          fillGrad.addColorStop(1, toCss(withAlpha(fogCol, 0)));
          ctx.fillStyle = fillGrad;
          ctx.fill();
        }
      }
    }
    ctx.restore();
  }

  private drawMainNodes(ctx: CanvasRenderingContext2D, layout: LayoutEntry[], pal: WavePalette, exp: number, width: number, height: number): void {
    if (layout.length === 0) {
      const c = withAlphaFactor(pal.muted, Math.min(1, exp));
      if (this.dock === 'bottom') {
        this.drawTextAligned(ctx, '没有匹配的路径 — 按 Esc 清空', width * 0.5, height - 56, makeFont(400, 13), c, 'center');
      } else if (this.dock === 'right') {
        this.drawTextAligned(ctx, '无匹配路径', width - 58, height * 0.5, makeFont(400, 13), c, 'right');
      } else {
        this.drawTextAligned(ctx, '无匹配路径', 58, height * 0.5, makeFont(400, 13), c, 'left');
      }
      return;
    }

    const lerp = 0.24;
    for (const entry of layout) {
      if (entry.edgeFade <= 0.02) continue;

      const isActive = entry.node.key === this.activeKey;
      const targetX = this.dock === 'right'
        ? entry.x - (isActive ? 10 : 0)
        : this.dock === 'left'
          ? entry.x + (isActive ? 10 : 0)
          : entry.x;
      const targetY = this.dock === 'bottom' ? entry.y - (isActive ? 10 : 0) : entry.y;

      const vis = this.getVisual(entry.node.key, targetX, targetY + (this.dock === 'bottom' ? 14 : 0));
      vis.x += (targetX - vis.x) * lerp;
      vis.y += (targetY - vis.y) * lerp;

      const dimOthers = this.activeKey !== null && !isActive ? 0.36 : 1.0;
      const targetAlpha = Math.min(1, exp) * entry.edgeFade * dimOthers;
      vis.alpha += (targetAlpha - vis.alpha) * lerp;
      const alpha = Math.max(0, Math.min(1, vis.alpha));

      const dotBaseX = this.dock === 'right' ? vis.x + 15 : this.dock === 'left' ? vis.x - 15 : vis.x;
      const dotBaseY = this.dock === 'bottom' ? vis.y + 17 : vis.y;

      const isSelectedForClear = this.isClearPreviewActive && !entry.node.isFavorite;
      const selectPulse = isSelectedForClear ? 0.68 + 0.32 * Math.sin(this.time * 4.8) : 1;
      const selectTint: RGBA = this.darkFactor > 0.5
        ? { r: 244, g: 134, b: 112, a: 255 }
        : { r: 198, g: 72, b: 54, a: 255 };

      const isCluster = entry.node.branches.length > 0;
      const dotCount = isCluster ? Math.min(3, entry.node.branches.length) : 1;
      const baseDotCol = isSelectedForClear ? selectTint : entry.node.isFavorite ? pal.favorite : pal.accent;
      const dotColor = withAlphaFactor(baseDotCol, alpha * selectPulse);

      ctx.fillStyle = toCss(dotColor);
      for (let d = 0; d < dotCount; d++) {
        const spread = (d - (dotCount - 1) * 0.5) * 6.8;
        const dx = this.dock === 'bottom' ? dotBaseX + spread : dotBaseX;
        const dy = this.dock === 'bottom' ? dotBaseY : dotBaseY + spread;
        ctx.beginPath();
        ctx.arc(dx, dy, isActive ? 2.7 : 1.9, 0, Math.PI * 2);
        ctx.fill();
      }

      const font = makeFont(isActive || isSelectedForClear ? 500 : 400, 13);
      const baseTextCol = isSelectedForClear ? selectTint : isActive ? pal.accent : pal.muted;
      const textColor = withAlphaFactor(baseTextCol, alpha * selectPulse);
      const align = this.dock === 'right' ? 'right' : this.dock === 'left' ? 'left' : 'center';
      this.drawTextAligned(ctx, entry.node.label, vis.x, vis.y, font, textColor, align);

      if (isCluster && this.dock === 'bottom') {
        const w = this.measureText(font, entry.node.label);
        this.drawTextAligned(
          ctx,
          `·${entry.node.branches.length}`,
          vis.x + w * 0.5 + 4,
          vis.y - 1,
          makeFont(400, 11.5),
          withAlphaFactor(pal.muted, alpha),
          'left',
        );
      }
    }
  }

  private drawSubBranchesOrBreadcrumbs(
    ctx: CanvasRenderingContext2D,
    entry: LayoutEntry,
    pal: WavePalette,
    alpha: number,
    width: number,
    height: number,
  ): void {
    const node = entry.node;
    const vis = this.getVisual(node.key, entry.x, entry.y);
    const a = Math.max(0, Math.min(1, alpha));
    const isCluster = node.branches.length > 0;

    if (this.dock === 'bottom') {
      const anchorX = Math.max(120, Math.min(width - 120, vis.x));
      const alignLeftSide = anchorX > width * 0.62;
      const baseY = vis.y - 14;

      if (isCluster) {
        const count = node.branches.length;
        const rootY = baseY - 26;
        const dir = alignLeftSide ? -1 : 1;
        this.drawClickableSegments(ctx, node.rootParts, anchorX, rootY - count * 26 - 10, pal, a, 'center', true, width);

        const tips: Pt[] = [];
        const hoveredBi = this.hoveredHit?.kind === 'branch' ? this.hoveredHit.branchIndex : -1;
        for (let bi = 0; bi < count; bi++) {
          const by = rootY - bi * 26;
          const slideY = by + (1 - a) * 8;
          const tipX = anchorX + dir * (22 + (bi % 2) * 8);
          tips.push({ x: tipX, y: slideY });
          this.drawBranchRow(ctx, node.rootParts, node.branches[bi], tipX, slideY, pal, a, bi, alignLeftSide, true, width);
        }
        this.drawSilkFilaments(ctx, { x: anchorX, y: baseY + 2 }, tips, hoveredBi, a, pal, 'bottom');
      } else {
        const parentParts = node.rootParts.length > 1 ? node.rootParts.slice(0, -1) : [];
        if (parentParts.length > 0) {
          this.drawClickableSegments(ctx, parentParts, anchorX, baseY - 14 + (1 - a) * 8, pal, a, 'center', false, width);
        }
      }
    } else if (this.dock === 'right') {
      const labelW = this.measureText(makeFont(500, 13), node.label);
      const stemStartX = vis.x - labelW - 12;
      const rightEdgeX = stemStartX - 74;
      const minBranchY = this.searchQuery.length > 0 ? 116 : 92;
      const anchorY = Math.max(minBranchY, Math.min(height - 64, vis.y));

      if (isCluster) {
        const count = node.branches.length;
        const rowGap = 29;
        const startY = anchorY - ((count - 1) * rowGap) * 0.5;
        this.drawClickableSegments(ctx, node.rootParts, rightEdgeX + (1 - a) * 8, startY - 25, pal, a, 'right', true, width);

        const tips: Pt[] = [];
        const hoveredBi = this.hoveredHit?.kind === 'branch' ? this.hoveredHit.branchIndex : -1;
        for (let bi = 0; bi < count; bi++) {
          const by = startY + bi * rowGap;
          const normOffset = count > 1 ? (bi / (count - 1)) * 2 - 1 : 0;
          const arcOffset = (1 - normOffset * normOffset) * 14;
          const bx = rightEdgeX - arcOffset + (1 - a) * 10;
          tips.push({ x: bx + 10, y: by });
          this.drawBranchRow(ctx, node.rootParts, node.branches[bi], bx + 10, by, pal, a, bi, true, false, width);
        }
        this.drawSilkFilaments(ctx, { x: stemStartX, y: vis.y }, tips, hoveredBi, a, pal, 'right');
      } else {
        const parentParts = node.rootParts.length > 1 ? node.rootParts.slice(0, -1) : [];
        if (parentParts.length > 0) {
          this.drawClickableSegments(ctx, parentParts, stemStartX - 10 + (1 - a) * 8, vis.y, pal, a, 'right', false, width, true, false);
        }
      }
    } else {
      const labelW = this.measureText(makeFont(500, 13), node.label);
      const stemStartX = vis.x + labelW + 12;
      const leftEdgeX = stemStartX + 74;
      const anchorY = Math.max(92, Math.min(height - 64, vis.y));

      if (isCluster) {
        const count = node.branches.length;
        const rowGap = 29;
        const startY = anchorY - ((count - 1) * rowGap) * 0.5;
        this.drawClickableSegments(ctx, node.rootParts, leftEdgeX - (1 - a) * 8, startY - 25, pal, a, 'left', true, width);

        const tips: Pt[] = [];
        const hoveredBi = this.hoveredHit?.kind === 'branch' ? this.hoveredHit.branchIndex : -1;
        for (let bi = 0; bi < count; bi++) {
          const by = startY + bi * rowGap;
          const normOffset = count > 1 ? (bi / (count - 1)) * 2 - 1 : 0;
          const arcOffset = (1 - normOffset * normOffset) * 14;
          const bx = leftEdgeX + arcOffset - (1 - a) * 10;
          tips.push({ x: bx - 10, y: by });
          this.drawBranchRow(ctx, node.rootParts, node.branches[bi], bx - 10, by, pal, a, bi, false, false, width);
        }
        this.drawSilkFilaments(ctx, { x: stemStartX, y: vis.y }, tips, hoveredBi, a, pal, 'left');
      } else {
        const parentParts = node.rootParts.length > 1 ? node.rootParts.slice(0, -1) : [];
        if (parentParts.length > 0) {
          this.drawClickableSegments(ctx, parentParts, stemStartX + 10 - (1 - a) * 8, vis.y, pal, a, 'left', false, width, false, true);
        }
      }
    }

    // Drag-drop WYSIWYG prompt (mirrors real PathPilot crisp positioning above the active row)
    if (this.draggingFile) {
      const destLabel = this.hoveredHit?.label ?? node.label;
      const dropText = `松手${this.dragDropVerb} → ${destLabel}`;
      const dx = this.dock === 'right'
        ? Math.max(150, vis.x - 16)
        : this.dock === 'left'
          ? Math.min(width - 150, vis.x + 16)
          : Math.max(150, Math.min(width - 150, vis.x));
      const dy = this.dock === 'bottom' ? Math.max(28, vis.y - 54) : Math.max(30, vis.y - 68);
      const dAlign = this.dock === 'right' ? 'right' : this.dock === 'left' ? 'left' : 'center';
      this.drawTextAligned(ctx, dropText, dx, dy, makeFont(500, 12.5), withAlphaFactor(pal.favorite, a), dAlign);
    }
  }

  private drawSilkFilaments(
    ctx: CanvasRenderingContext2D,
    rootPt: Pt,
    tips: Pt[],
    hoveredBi: number,
    grow: number,
    pal: WavePalette,
    axis: DockEdge,
  ): void {
    if (tips.length === 0) return;
    const sharedBreeze = Math.sin(this.time * 0.9) * 2.2;

    ctx.save();
    ctx.lineCap = 'round';

    for (let bi = 0; bi < tips.length; bi++) {
      const tip = tips[bi];
      const isHov = bi === hoveredBi;
      const dx = tip.x - rootPt.x;
      const dy = tip.y - rootPt.y;
      const localSway = Math.sin(this.time * (1.15 + bi * 0.22) + bi * 1.9) * 2.0;
      const mergeRatio = 0.38 + (bi % 3) * 0.065;

      let p1: Pt;
      let p2: Pt;
      if (axis === 'right' || axis === 'left') {
        p1 = { x: rootPt.x + dx * mergeRatio, y: rootPt.y + sharedBreeze * 0.45 };
        const hoverPull = isHov ? Math.max(-3, Math.min(3, (this.mouseY - tip.y) * 0.1)) : 0;
        p2 = { x: tip.x - dx * 0.32, y: tip.y + localSway + hoverPull };
      } else {
        p1 = { x: rootPt.x + sharedBreeze * 0.45, y: rootPt.y + dy * mergeRatio };
        p2 = { x: tip.x - dx * 0.35 + localSway, y: tip.y };
      }

      const steps = 28;
      const pts: Pt[] = [];
      for (let i = 0; i <= steps; i++) pts.push(cubicPoint(rootPt, p1, p2, tip, i / steps));

      const branchGrow = Math.max(0, Math.min(1, grow * 1.22 - bi * 0.08));
      if (branchGrow <= 0.02) continue;

      const maxIdx = Math.max(1, Math.floor(branchGrow * steps));
      ctx.beginPath();
      ctx.moveTo(pts[0].x, pts[0].y);
      for (let i = 1; i <= maxIdx; i++) ctx.lineTo(pts[i].x, pts[i].y);

      const grad = ctx.createLinearGradient(rootPt.x, rootPt.y, tip.x, tip.y);
      if (isHov) {
        grad.addColorStop(0, toCss(withAlphaFactor(pal.stem, grow)));
        grad.addColorStop(0.45, toCss(withAlphaFactor(pal.sub, grow)));
        grad.addColorStop(1, toCss(withAlphaFactor(pal.accent, grow)));
      } else {
        grad.addColorStop(0, toCss(withAlpha(pal.stem, 0)));
        grad.addColorStop(0.18, toCss(withAlphaFactor(pal.stem, grow)));
        grad.addColorStop(0.85, toCss(withAlphaFactor(pal.stem, grow)));
        grad.addColorStop(1, toCss(withAlphaFactor(pal.sub, grow * 0.85)));
      }

      ctx.strokeStyle = grad;
      ctx.lineWidth = isHov ? 1.05 : 0.8;
      ctx.stroke();

      ctx.fillStyle = toCss(withAlphaFactor(isHov ? pal.accent : pal.stem, grow));
      ctx.beginPath();
      ctx.arc(pts[maxIdx].x, pts[maxIdx].y, isHov ? 1.9 : 1.2, 0, Math.PI * 2);
      ctx.fill();

      if (branchGrow > 0.85) {
        const period = isHov ? 1.5 : PRIME_PERIODS[bi % PRIME_PERIODS.length];
        const offset = PRIME_OFFSETS[bi % PRIME_OFFSETS.length];
        const cycle = (this.time / period + offset) % 1;
        const activeRatio = isHov ? 0.9 : 0.52;
        if (cycle < activeRatio) {
          this.drawFlowPulse(
            ctx,
            pts,
            cycle / activeRatio,
            isHov ? 0.25 : 0.16,
            isHov ? pal.accent : pal.sub,
            isHov ? 1.3 : 0.9,
            (isHov ? 0.95 : 0.62) * grow,
          );
        }
      }
    }
    ctx.restore();
  }

  private drawFlowPulse(
    ctx: CanvasRenderingContext2D,
    pts: Pt[],
    headU: number,
    tailLen: number,
    color: RGBA,
    width: number,
    alphaBoost: number,
  ): void {
    const segs = 12;
    const startU = Math.max(0, headU - tailLen);
    if (headU <= 0.01 || startU >= 0.99) return;
    const edgeEnv = Math.sin(Math.max(0, Math.min(1, headU)) * Math.PI);

    for (let i = 0; i < segs; i++) {
      const u0 = startU + (headU - startU) * (i / segs);
      const u1 = startU + (headU - startU) * ((i + 1) / segs);
      const a = samplePolyline(pts, u0);
      const b = samplePolyline(pts, u1);
      const progress = (i + 1) / segs;
      ctx.strokeStyle = toCss(withAlphaFactor(color, Math.pow(progress, 1.8) * 0.85 * edgeEnv * alphaBoost));
      ctx.lineWidth = width * (0.55 + progress * 0.75);
      ctx.beginPath();
      ctx.moveTo(a.x, a.y);
      ctx.lineTo(b.x, b.y);
      ctx.stroke();
    }

    if (headU > 0.03 && headU < 0.98) {
      const head = samplePolyline(pts, headU);
      ctx.fillStyle = toCss(withAlphaFactor(color, 0.9 * edgeEnv * alphaBoost));
      ctx.beginPath();
      ctx.arc(head.x, head.y, width * 1.05, 0, Math.PI * 2);
      ctx.fill();
    }
  }

  private drawBranchRow(
    ctx: CanvasRenderingContext2D,
    rootParts: string[],
    br: PathBranch,
    anchorX: number,
    y: number,
    pal: WavePalette,
    alpha: number,
    bi: number,
    alignRight: boolean,
    showTime: boolean,
    _canvasWidth: number,
  ): void {
    const font = makeFont(400, 12);
    const sep = ' / ';
    const sepW = this.measureText(font, sep);
    const count = br.relativeParts.length;
    const widths = br.relativeParts.map((s) => this.measureText(font, s));
    const totalW = widths.reduce((acc, v) => acc + v, 0) + Math.max(0, count - 1) * sepW;

    let cursorX = alignRight ? Math.max(18, anchorX - 10 - totalW) : anchorX + 10;

    if (showTime && alignRight) {
      this.drawTextAligned(ctx, br.timeLabel, cursorX - 10, y, makeFont(400, 11.5), withAlphaFactor(pal.muted, alpha * 0.55), 'right');
    }

    for (let si = 0; si < count; si++) {
      if (si > 0) {
        this.drawTextAligned(ctx, sep, cursorX, y, font, withAlphaFactor(pal.muted, alpha), 'left');
        cursorX += sepW;
      }

      const rawSeg = br.relativeParts[si];
      const targetPath = br.isRootSelf
        ? br.fullPath
        : joinSegments([...rootParts, ...br.relativeParts.slice(0, si + 1)]);
      const textW = widths[si];
      this.activeHitRects.push({
        x: cursorX - 3,
        y: y - 11,
        w: textW + 6,
        h: 22,
        targetPath,
        label: rawSeg,
        kind: 'branch',
        branchIndex: bi,
      });

      const isSegHov = this.hoveredHit?.kind === 'branch' &&
        this.hoveredHit.branchIndex === bi &&
        this.hoveredHit.targetPath === targetPath;
      const color = withAlphaFactor(isSegHov ? pal.accent : pal.sub, alpha);
      this.drawTextAligned(ctx, rawSeg, cursorX, y, font, color, 'left');

      if (isSegHov) {
        ctx.strokeStyle = toCss(color);
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.moveTo(cursorX, y + 8.5);
        ctx.lineTo(cursorX + textW, y + 8.5);
        ctx.stroke();
      }
      cursorX += textW;
    }

    if (showTime && !alignRight) {
      this.drawTextAligned(ctx, br.timeLabel, cursorX + 10, y, makeFont(400, 11.5), withAlphaFactor(pal.muted, alpha * 0.55), 'left');
    }
  }

  private drawClickableSegments(
    ctx: CanvasRenderingContext2D,
    parts: string[],
    anchorX: number,
    y: number,
    pal: WavePalette,
    alpha: number,
    align: 'left' | 'right' | 'center',
    isSubtleHeader: boolean,
    width: number,
    trailingSep = false,
    leadingSep = false,
  ): void {
    const font = makeFont(400, 11.5);
    const sep = ' › ';
    const sepW = this.measureText(font, sep);
    const widths = parts.map((p) => this.measureText(font, p));
    const totalW = widths.reduce((acc, w) => acc + w, 0)
      + Math.max(0, parts.length - 1) * sepW
      + (trailingSep ? sepW : 0)
      + (leadingSep ? sepW : 0);

    let cursorX: number;
    if (align === 'right') cursorX = Math.max(18, anchorX - totalW);
    else if (align === 'left') cursorX = anchorX;
    else cursorX = Math.max(48, Math.min(width - totalW - 48, anchorX - totalW * 0.5));

    if (leadingSep) {
      this.drawTextAligned(ctx, sep, cursorX, y, font, withAlphaFactor(pal.muted, alpha), 'left');
      cursorX += sepW;
    }

    for (let i = 0; i < parts.length; i++) {
      if (i > 0) {
        this.drawTextAligned(ctx, sep, cursorX, y, font, withAlphaFactor(pal.muted, alpha), 'left');
        cursorX += sepW;
      }

      const targetPath = joinSegments(parts, i + 1);
      const w = widths[i];
      this.activeHitRects.push({
        x: cursorX - 2,
        y: y - 10,
        w: w + 4,
        h: 20,
        targetPath,
        label: parts[i],
        kind: 'crumb',
        branchIndex: -1,
      });

      const isHov = this.hoveredHit?.kind === 'crumb' && this.hoveredHit.targetPath === targetPath;
      const baseCol = isHov
        ? pal.accent
        : i === parts.length - 1 && !isSubtleHeader && !trailingSep && !leadingSep
          ? pal.sub
          : pal.muted;
      const color = withAlphaFactor(baseCol, alpha);
      this.drawTextAligned(ctx, parts[i], cursorX, y, font, color, 'left');

      if (isHov) {
        ctx.strokeStyle = toCss(color);
        ctx.lineWidth = 1;
        ctx.beginPath();
        ctx.moveTo(cursorX, y + 7.5);
        ctx.lineTo(cursorX + w, y + 7.5);
        ctx.stroke();
      }
      cursorX += w;
    }

    if (trailingSep) {
      this.drawTextAligned(ctx, sep, cursorX, y, font, withAlphaFactor(pal.muted, alpha), 'left');
    }
  }

  private drawScrollHint(ctx: CanvasRenderingContext2D, pal: WavePalette, exp: number, width: number, height: number): void {
    if (this.visibleNodes.length <= VISIBLE_SLOTS) return;
    const maxScroll = this.visibleNodes.length - VISIBLE_SLOTS;
    const canPrev = this.scrollSpring.val > 0.08;
    const canNext = this.scrollSpring.val < maxScroll - 0.08;
    const col = withAlphaFactor(pal.muted, Math.min(1, exp) * 0.55);
    const font = makeFont(400, 12);

    if (this.dock === 'bottom') {
      const y = height - 56;
      if (canPrev) this.drawTextAligned(ctx, '‹', 24, y, font, col, 'left');
      if (canNext) this.drawTextAligned(ctx, '›', width - 24, y, font, col, 'right');
    } else {
      const x = this.dock === 'right' ? width - 58 : 58;
      const align = this.dock === 'right' ? 'right' : 'left';
      if (canPrev) this.drawTextAligned(ctx, '˄', x, 30, font, col, align);
      if (canNext) this.drawTextAligned(ctx, '˅', x, height - 28, font, col, align);
    }
  }

  private drawFloatingSearch(ctx: CanvasRenderingContext2D, pal: WavePalette, exp: number, width: number, height: number): void {
    const showCaret = Math.floor(this.time * 2.2) % 2 === 0;
    const a = Math.min(1, exp);
    const isCompact = height < 420;
    const x = this.dock === 'right'
      ? (isCompact ? Math.max(170, width * 0.44) : width - 210)
      : this.dock === 'left'
        ? (isCompact ? Math.min(width - 170, width * 0.56) : 210)
        : width * 0.5;
    const y = this.dock === 'bottom' ? height - 128 : (isCompact ? 34 : 52);

    const font = makeFont(500, 14);
    const text = `/${this.searchQuery}`;
    const textW = this.measureText(font, text);
    const accentCol = withAlphaFactor(pal.accent, a);

    // Fixed center-aligned text + independent right-side 1.4px caret (zero horizontal jitter)
    this.drawTextAligned(ctx, text, x, y, font, accentCol, 'center');
    if (showCaret) {
      const caretX = x + textW * 0.5 + 3;
      ctx.strokeStyle = toCss(accentCol);
      ctx.lineWidth = 1.4;
      ctx.beginPath();
      ctx.moveTo(caretX, y - 8);
      ctx.lineTo(caretX, y + 6.5);
      ctx.stroke();
    }

    const parsed = parseWaveQuery(this.searchQuery);
    if (parsed.builtInClear) {
      const tint: RGBA = this.darkFactor > 0.5
        ? { r: 244, g: 134, b: 112, a: 255 }
        : { r: 198, g: 72, b: 54, a: 255 };
      this.drawTextAligned(
        ctx,
        'Enter 清空高亮的非收藏历史（保留 ★ 收藏）',
        x,
        y + 20,
        makeFont(400, 11.5),
        withAlphaFactor(tint, a * 0.95),
        'center',
      );
    } else if (parsed.shellCommand) {
      const target = parsed.useHoveredAnchor && this.commandAnchorPath
        ? this.commandAnchorPath
        : (this.visibleNodes[0]?.branches[0]?.fullPath ?? this.visibleNodes[0]?.rootPath ?? '');
      const cleanSegs = target.replace(/[\\/]+$/, '').split(/[\\/]/);
      const targetName = cleanSegs[cleanSegs.length - 1] || target;
      const adminText = parsed.shellCommand.runAsAdmin ? '管理员 ' : '';
      const hint = targetName
        ? `Enter ${adminText}启动 ${parsed.shellCommand.displayName} → ${targetName}`
        : `Enter ${adminText}启动 ${parsed.shellCommand.displayName}`;
      this.drawTextAligned(ctx, hint, x, y + 20, makeFont(400, 11.5), withAlphaFactor(pal.favorite, a * 0.95), 'center');
    }
  }

  private drawSelectAllBanner(ctx: CanvasRenderingContext2D, exp: number, width: number, height: number): void {
    const a = Math.min(1, exp);
    const x = this.dock === 'right' ? width - 210 : this.dock === 'left' ? 210 : width * 0.5;
    const y = this.dock === 'bottom' ? height - 126 : 38;
    const tint: RGBA = this.darkFactor > 0.5
      ? { r: 244, g: 134, b: 112, a: 255 }
      : { r: 198, g: 72, b: 54, a: 255 };
    this.drawTextAligned(
      ctx,
      '已选中全部非收藏历史 · 按 Delete 清空 / Esc 取消',
      x,
      y,
      makeFont(400, 11.5),
      withAlphaFactor(tint, a * 0.95),
      'center',
    );
  }

  private drawWhisper(ctx: CanvasRenderingContext2D, pal: WavePalette, width: number, height: number): void {
    const a = Math.min(1, this.whisperAlpha);
    const x = this.dock === 'right' ? width - 210 : this.dock === 'left' ? 210 : width * 0.5;
    const y = this.dock === 'bottom' ? 28 : height - 34;
    this.drawTextAligned(ctx, this.whisperText, x, y, makeFont(400, 12), withAlphaFactor(pal.accent, a), 'center');
  }

  private getVisual(key: string, initX: number, initY: number): NodeVisual {
    let vis = this.visuals.get(key);
    if (!vis) {
      vis = { x: initX, y: initY, alpha: 0 };
      this.visuals.set(key, vis);
    }
    return vis;
  }

  private measureText(font: string, text: string): number {
    if (!this.measureCtx) return text.length * 7;
    this.measureCtx.font = font;
    return this.measureCtx.measureText(text).width;
  }

  private drawTextAligned(
    ctx: CanvasRenderingContext2D,
    text: string,
    x: number,
    y: number,
    font: string,
    color: RGBA,
    align: 'left' | 'right' | 'center',
  ): void {
    ctx.font = font;
    ctx.fillStyle = toCss(color);
    ctx.textAlign = align;
    ctx.textBaseline = 'middle';
    ctx.fillText(text, x, y);
  }
}

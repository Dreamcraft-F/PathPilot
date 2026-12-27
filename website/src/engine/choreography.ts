import { createInitialDemoNodes } from './demoData';
import type { FluidWaveEngine } from './fluidWaveEngine';
import { buildAdaptiveBackdrop } from './refraction';
import type { DockEdge } from './types';

export interface CinemaAct {
  id: string;
  label: string;
  shortLabel: string;
  startSec: number;
  endSec: number;
  caption: string;
}

export const TOTAL_DURATION_SEC = 66;

/** Unified poetic 4-character act titles across all 6 chapters */
export const CINEMA_ACTS: CinemaAct[] = [
  {
    id: 'refraction',
    label: '01',
    shortLabel: '随光而变',
    startSec: 0,
    endSec: 13,
    caption: '随光而变',
  },
  {
    id: 'cluster',
    label: '02',
    shortLabel: '汇丝成脉',
    startSec: 13,
    endSec: 26,
    caption: '新路径，汇丝成脉',
  },
  {
    id: 'search',
    label: '03',
    shortLabel: '念起即达',
    startSec: 26,
    endSec: 35,
    caption: '念起即达',
  },
  {
    id: 'command',
    label: '04',
    shortLabel: '令行清净',
    startSec: 35,
    endSec: 48,
    caption: '令出即达',
  },
  {
    id: 'archive',
    label: '05',
    shortLabel: '轻落归位',
    startSec: 48,
    endSec: 58,
    caption: '轻落归位',
  },
  {
    id: 'dock',
    label: '06',
    shortLabel: '随处安放',
    startSec: 58,
    endSec: 66,
    caption: '随处安放',
  },
];

export type BackdropSceneMode = 'obsidian' | 'scenic-gallery' | 'light-surface';

export interface ScenicLayerState {
  /**
   * Unified atmospheric color journey (zero harsh black/white jarring cuts!):
   * 0: Aurora Cyan-Teal (极光青蓝)
   * 1: Sunset Warm Amber-Rose (暮色暖金)
   * 2: Forest Emerald Mist (森境墨绿)
   * 3: Bright Daylight Sky (晴空晨白)
   * 4: Midnight Indigo Silk (午夜青墨 — Act 2 汇丝成脉)
   * 5: Deep Dusk Slate-Violet (暮蓝星雾 — Act 3 念起即达)
   * 6: Warm Obsidian Amber-Mist (暖炭微光 — Act 4 令行清净)
   * 7: Soft Dawn Mist-Sage (柔雾晨光 — Act 5 轻落归位，柔和衔接且极清透)
   * 8: Velvet Obsidian Night (曜石丝绒 — Act 6 随处安放)
   */
  indexA: number;
  indexB: number;
  mix: number;
}

export interface DirectorFrameOverlay {
  timeSec: number;
  act: CinemaAct;
  captionText: string;
  actFade: number;
  cursorX: number;
  cursorY: number;
  cursorVisible: boolean;
  cursorClicking: boolean;
  backdropMode: BackdropSceneMode;
  scenic: ScenicLayerState;
  scrollbarThumbFrac: number;
  scrollbarActive: boolean;
  cameraScale: number;
  cameraFocusX: number;
  cameraFocusY: number;
  dock: DockEdge;
  /** Act 2: animated ingestion pill + glowing silk guide filament into 作品集 */
  ingestionCardAlpha: number;
  ingestionBeamProgress: number;
  ingestionImpactAlpha: number;
  /** Act 4: luminous guide beam from edge node -> centered frosted terminal */
  terminalBeamProgress: number;
  terminalModalAlpha: number;
  terminalPath: string;
  /** Act 5: sleek non-overlapping file orb/badge matching real-app clarity */
  draggingFileLabel: string | null;
  draggingCondensed: boolean;
  ctrlKeyActive: boolean;
  /** Act 6: ultra-minimal [ 左 | 底 | 右 ] floating pill switcher (zero heavy tray dialog) */
  showDockPill: boolean;
  dockPillSelected: DockEdge;
  introLogoAlpha: number;
  outroCardAlpha: number;
}

/** 7-stop vertical RGB samples for all 9 cohesive atmospheres */
const SCENIC_SAMPLES: Array<Array<[number, number, number]>> = [
  // 0: Aurora Cyan-Teal
  [
    [10, 48, 76],
    [18, 96, 128],
    [32, 162, 184],
    [74, 214, 212],
    [28, 124, 148],
    [14, 58, 86],
    [8, 26, 44],
  ],
  // 1: Sunset Warm Amber-Rose
  [
    [54, 22, 58],
    [138, 48, 74],
    [224, 102, 68],
    [250, 178, 92],
    [238, 138, 78],
    [116, 44, 62],
    [34, 16, 36],
  ],
  // 2: Forest Emerald Mist
  [
    [12, 42, 34],
    [22, 82, 62],
    [42, 138, 98],
    [88, 186, 136],
    [34, 102, 76],
    [16, 56, 42],
    [10, 26, 22],
  ],
  // 3: Bright Daylight Porcelain Sky (produces deep crisp ink wave!)
  [
    [234, 240, 248],
    [244, 246, 250],
    [248, 248, 246],
    [247, 245, 240],
    [240, 238, 232],
    [232, 230, 226],
    [226, 226, 224],
  ],
  // 4: Midnight Indigo Silk (Act 2 — smooth continuation from Act 1)
  [
    [14, 24, 38],
    [18, 34, 52],
    [24, 48, 68],
    [22, 44, 64],
    [18, 34, 52],
    [14, 24, 38],
    [10, 16, 26],
  ],
  // 5: Deep Dusk Slate-Violet (Act 3 — serene twilight glow)
  [
    [22, 20, 36],
    [30, 28, 50],
    [38, 36, 62],
    [34, 32, 56],
    [26, 24, 44],
    [18, 18, 32],
    [14, 14, 24],
  ],
  // 6: Warm Obsidian Amber-Mist (Act 4 — complements amber terminal & coral clear)
  [
    [24, 20, 22],
    [34, 26, 26],
    [44, 32, 28],
    [38, 28, 26],
    [28, 22, 22],
    [20, 16, 18],
    [14, 12, 14],
  ],
  // 7: Soft Dusk Twilight Slate-Teal (Act 5 — silky dark-cohesive transition from Act 4 -> Act 6, zero blinding white cut!)
  [
    [14, 20, 32],
    [20, 30, 46],
    [26, 40, 62],
    [24, 36, 56],
    [18, 28, 44],
    [14, 20, 32],
    [10, 14, 24],
  ],
  // 8: Velvet Obsidian Night (Act 6 — calm ceremonial finish)
  [
    [14, 16, 22],
    [18, 22, 30],
    [22, 28, 38],
    [20, 25, 34],
    [16, 20, 28],
    [12, 15, 22],
    [10, 12, 18],
  ],
];

function clamp01(v: number): number {
  return Math.max(0, Math.min(1, v));
}

function smooth(v: number): number {
  const t = clamp01(v);
  return t * t * (3 - 2 * t);
}

function lerp(a: number, b: number, t: number): number {
  return a + (b - a) * t;
}

function seg(t: number, start: number, end: number): number {
  return smooth((t - start) / Math.max(0.0001, end - start));
}

function blendSampleArrays(
  a: Array<[number, number, number]>,
  b: Array<[number, number, number]>,
  mix: number,
): Array<[number, number, number]> {
  return a.map((rgbA, i) => {
    const rgbB = b[i] ?? rgbA;
    return [
      Math.round(lerp(rgbA[0], rgbB[0], mix)),
      Math.round(lerp(rgbA[1], rgbB[1], mix)),
      Math.round(lerp(rgbA[2], rgbB[2], mix)),
    ];
  });
}

export function getActAtTime(t: number): CinemaAct {
  for (const act of CINEMA_ACTS) {
    if (t >= act.startSec && t < act.endSec) return act;
  }
  return CINEMA_ACTS[CINEMA_ACTS.length - 1];
}

/**
 * 66-second cohesive atmospheric choreography director:
 * - Continuous scenic cross-fades across all 6 acts (never jarring pure-black/white cuts).
 * - Expressive prismatic wave color shifts in Act 1 so every backdrop color change is unmistakable.
 * - Left -> Bottom -> Right natural dock progression in Act 6 with minimal 3-pill switcher.
 */
export class ChoreographyDirector {
  private firedEvents = new Set<string>();

  reset(engine: FluidWaveEngine): void {
    this.firedEvents.clear();
    engine.reset(true);
    engine.refractionSpeed = 1.8;
    engine.dock = 'right';
    engine.setNodes(createInitialDemoNodes(false));
  }

  private once(key: string, condition: boolean, fn: () => void): void {
    if (condition && !this.firedEvents.has(key)) {
      this.firedEvents.add(key);
      fn();
    }
  }

  applyAndStep(engine: FluidWaveEngine, t: number, dt: number, width: number, height: number): DirectorFrameOverlay {
    const act = getActAtTime(t);

    let captionText = act.caption;
    const fadeIn = seg(t, act.startSec + 0.25, act.startSec + 0.85);
    const fadeOut = 1 - seg(t, act.endSec - 0.65, act.endSec - 0.08);
    let actFade = clamp01(Math.min(fadeIn, fadeOut));

    let cursorX = 0.62;
    let cursorY = 0.52;
    let cursorVisible = false;
    let cursorClicking = false;
    let backdropMode: BackdropSceneMode = 'scenic-gallery';
    let scenic: ScenicLayerState = { indexA: 4, indexB: 4, mix: 0 };
    let scrollbarThumbFrac = 0.16;
    let scrollbarActive = false;
    let cameraScale = 1;
    let cameraFocusX = 0.92;
    let cameraFocusY = 0.48;
    let dock: DockEdge = 'right';

    let ingestionCardAlpha = 0;
    let ingestionBeamProgress = 0;
    let ingestionImpactAlpha = 0;

    let terminalBeamProgress = 0;
    let terminalModalAlpha = 0;
    const terminalPath = 'D:\\工作区\\作品集';

    let draggingFileLabel: string | null = null;
    let draggingCondensed = false;
    let ctrlKeyActive = false;

    let showDockPill = false;
    let dockPillSelected: DockEdge = 'left';
    let introLogoAlpha = 0;
    let outroCardAlpha = 0;

    let pointerInside = false;
    let dragging = false;
    let expressiveRefraction = false;

    engine.refractionSpeed = 2.0;

    // =========================================================================
    // ACT 1 (0..13s): 随光而变 — Vivid Expressive Prismatic Refraction
    // =========================================================================
    if (t < 13) {
      if (engine.searchQuery) engine.setSearchQuery('');
      engine.forceExpand(false);
      engine.forceActiveNode(null);

      if (t < 2.6) {
        backdropMode = 'obsidian';
        introLogoAlpha = t < 0.65 ? seg(t, 0.1, 0.65) : t > 2.0 ? 1 - seg(t, 2.0, 2.55) : 1;
        actFade = 0;
        engine.isDarkTheme = true;
        engine.setAdaptiveBackdrop(null);
      } else {
        backdropMode = 'scenic-gallery';
        expressiveRefraction = true;
        engine.refractionSpeed = 4.2; // crisp vivid color shift for demo!
        actFade = clamp01(Math.min(seg(t, 2.9, 3.5), 1 - seg(t, 12.2, 12.85)));

        cameraScale = t < 4.0 ? lerp(1.0, 1.14, seg(t, 2.7, 4.0)) : t > 11.8 ? lerp(1.14, 1.08, seg(t, 11.8, 13.0)) : 1.14;
        cameraFocusX = 0.96;
        cameraFocusY = 0.42;

        // Smooth vibrant color sequence ending cleanly in Midnight Indigo (4) for seamless Act 2 handoff!
        const sTime = t - 2.6; // 0..10.4s
        if (sTime < 2.1) {
          scenic = { indexA: 8, indexB: 0, mix: seg(sTime, 0, 0.7) }; // Velvet -> Aurora Cyan
        } else if (sTime < 4.3) {
          scenic = { indexA: 0, indexB: 1, mix: seg(sTime, 2.1, 2.8) }; // Aurora -> Sunset Gold
        } else if (sTime < 6.4) {
          scenic = { indexA: 1, indexB: 3, mix: seg(sTime, 4.3, 5.0) }; // Sunset -> Bright Daylight (dramatic deep ink wave!)
        } else if (sTime < 8.5) {
          scenic = { indexA: 3, indexB: 2, mix: seg(sTime, 6.4, 7.1) }; // Daylight -> Emerald Mist
        } else {
          scenic = { indexA: 2, indexB: 4, mix: seg(sTime, 8.5, 9.9) }; // Emerald -> Midnight Indigo (Act 2 base!)
        }

        cursorVisible = t >= 4.0 && t < 12.4;
        pointerInside = cursorVisible;
        if (t < 6.1) {
          const p = seg(t, 4.0, 6.1);
          cursorX = lerp(0.84, 0.98, p);
          cursorY = lerp(0.18, 0.04, p);
        } else if (t < 6.9) {
          const p = seg(t, 6.1, 6.9);
          cursorX = lerp(0.98, 0.993, p);
          cursorY = lerp(0.04, 0.24, p);
        } else if (t < 10.5) {
          const p = seg(t, 6.9, 10.5);
          cursorX = 0.993;
          cursorY = lerp(0.24, 0.54, p);
          scrollbarThumbFrac = lerp(0.16, 0.54, p);
          scrollbarActive = true;
          cursorClicking = true;
        } else {
          const p = seg(t, 10.5, 12.4);
          cursorX = lerp(0.993, 0.86, p);
          cursorY = lerp(0.54, 0.44, p);
          scrollbarThumbFrac = 0.54;
        }
      }
    }

    // =========================================================================
    // ACT 2 (13..26s): 汇丝成脉 — Soft Midnight Indigo -> Live Silk Ingestion
    // =========================================================================
    else if (t < 26) {
      backdropMode = 'scenic-gallery';
      scenic = t > 24.4
        ? { indexA: 4, indexB: 5, mix: seg(t, 24.4, 26.0) } // Smooth crossfade into Act 3 twilight
        : { indexA: 4, indexB: 4, mix: 0 };

      if (engine.searchQuery) engine.setSearchQuery('');
      cameraScale = 1.08;
      cameraFocusX = 0.88;
      cameraFocusY = 0.44;

      this.once('act2-init', t >= 13.0, () => {
        engine.setNodes(createInitialDemoNodes(false));
      });

      engine.forceExpand(true);

      if (t >= 14.0 && t < 18.8) {
        ingestionCardAlpha = clamp01(Math.min(seg(t, 14.0, 14.7), 1 - seg(t, 17.9, 18.7)));
      }
      if (t >= 15.8 && t < 18.6) {
        ingestionBeamProgress = seg(t, 15.8, 18.0);
      }
      this.once('act2-ingest', t >= 18.0, () => {
        engine.setNodes(createInitialDemoNodes(true));
        engine.triggerRipple(0.24, 1.35);
      });
      if (t >= 17.95 && t < 19.3) {
        ingestionImpactAlpha = 1 - seg(t, 18.05, 19.3);
      }

      if (t >= 18.5 && t < 24.4) {
        engine.forceActiveNode('portfolio');
        cursorVisible = true;
        pointerInside = true;

        if (t < 20.5) {
          const p = seg(t, 18.7, 20.5);
          cursorX = lerp(0.86, 0.905, p);
          cursorY = lerp(0.42, 0.25, p);
        } else if (t < 23.0) {
          const p = seg(t, 20.5, 22.2);
          cursorX = lerp(0.905, 0.77, p);
          cursorY = lerp(0.25, 0.305, p);
        } else {
          cursorX = 0.77;
          cursorY = 0.305;
          cursorClicking = t >= 23.2 && t <= 23.55;
          this.once('act2-click', t >= 23.3, () => {
            engine.triggerRipple(0.26, 1.4);
            engine.showWhisper('→ D:\\工作区\\作品集\\终版交付');
            engine.forceActiveNode(null);
            engine.forceExpand(false);
          });
        }
      } else if (t >= 24.4) {
        engine.forceActiveNode(null);
        engine.forceExpand(false);
      }
    }

    // =========================================================================
    // ACT 3 (26..35s): 念起即达 — Deep Dusk Violet Atmosphere + Pure Pinyin Search
    // =========================================================================
    else if (t < 35) {
      backdropMode = 'scenic-gallery';
      scenic = t > 33.4
        ? { indexA: 5, indexB: 6, mix: seg(t, 33.4, 35.0) } // Smooth crossfade into Act 4 warm amber-mist
        : { indexA: 5, indexB: 5, mix: 0 };

      cameraScale = 1.06;
      cameraFocusX = 0.9;
      cameraFocusY = 0.44;

      this.once('act3-ensure-nodes', t >= 26.0, () => {
        engine.setNodes(createInitialDemoNodes(true));
      });

      const queryTarget = 'zpj';
      if (t >= 26.4 && t < 32.1) {
        engine.forceExpand(true);
        let q = '';
        if (t >= 27.2) {
          const chars = Math.min(3, Math.floor((t - 27.2) / 0.34) + 1);
          q = queryTarget.slice(0, chars);
        }
        if (engine.searchQuery !== q) engine.setSearchQuery(q);
        if (t >= 29.0) engine.forceActiveNode('portfolio');
        else engine.forceActiveNode(null);
      }

      this.once('act3-confirm', t >= 32.2, () => {
        engine.confirmSearchSelection();
      });
    }

    // =========================================================================
    // ACT 4 (35..48s): 令行清净 — Warm Obsidian Mist -> Terminal Beam + Coral Clear
    // =========================================================================
    else if (t < 48) {
      backdropMode = 'scenic-gallery';
      scenic = t > 46.6
        ? { indexA: 6, indexB: 7, mix: seg(t, 46.6, 48.0) } // Gentle dawn rise into Act 5!
        : { indexA: 6, indexB: 6, mix: 0 };

      cameraScale = 1.0;

      if (t < 42.0) {
        captionText = '令出即达';
        actFade = clamp01(Math.min(seg(t, 35.2, 35.8), 1 - seg(t, 41.3, 41.9)));
      } else {
        captionText = '一键清净';
        actFade = clamp01(Math.min(seg(t, 42.2, 42.8), 1 - seg(t, 47.0, 47.75)));
      }

      if (t < 41.9) {
        if (t < 38.0) {
          engine.forceExpand(true);
          engine.forceActiveNode('portfolio');
          cursorVisible = true;
          pointerInside = true;
          cursorX = 0.915;
          cursorY = 0.255;

          const cmdTarget = 'pwsh!';
          if (t >= 35.8) {
            const chars = Math.min(5, Math.floor((t - 35.8) / 0.24) + 1);
            const q = cmdTarget.slice(0, chars);
            if (engine.searchQuery !== q) engine.setSearchQuery(q);
          }
        }

        this.once('act4-launch-term', t >= 38.05, () => {
          engine.confirmSearchSelection();
        });

        if (t >= 38.05 && t < 39.2) {
          terminalBeamProgress = seg(t, 38.05, 38.75);
        }
        if (t >= 38.35 && t < 41.75) {
          terminalModalAlpha = clamp01(Math.min(seg(t, 38.35, 38.85), 1 - seg(t, 41.0, 41.7)));
        }
      } else {
        this.once('act4-reset-for-clear', t >= 41.9, () => {
          engine.setNodes(createInitialDemoNodes(true));
          engine.setSearchQuery('');
        });

        if (t < 46.3) {
          engine.forceExpand(true);
          engine.forceActiveNode(null);
          if (t >= 42.7) {
            const clearStr = 'clear';
            const chars = Math.min(5, Math.floor((t - 42.7) / 0.16) + 1);
            const q = clearStr.slice(0, chars);
            if (engine.searchQuery !== q) engine.setSearchQuery(q);
          }
        }

        this.once('act4-exec-clear', t >= 46.35, () => {
          engine.confirmSearchSelection();
        });
      }
    }

    // =========================================================================
    // ACT 5 (48..58s): 轻落归位 — Soft Dawn Mist + Real-App-Pure Drag-Drop Clarity
    // =========================================================================
    else if (t < 58) {
      backdropMode = 'scenic-gallery';
      scenic = t > 56.5
        ? { indexA: 7, indexB: 8, mix: seg(t, 56.5, 58.0) } // Smooth twilight descent into Act 6
        : { indexA: 7, indexB: 7, mix: 0 };

      expressiveRefraction = true;
      cameraScale = 1.05;
      cameraFocusX = 0.9;
      cameraFocusY = 0.34;

      this.once('act5-init', t >= 48.0, () => {
        engine.setNodes(createInitialDemoNodes(true));
        engine.setSearchQuery('');
        engine.clearWhisper();
      });

      cursorVisible = t >= 48.3 && t < 57.5;
      pointerInside = cursorVisible;

      if (t < 55.4) {
        dragging = t >= 48.4;
        draggingFileLabel = dragging ? '年度汇报.pdf' : null;

        if (t < 50.4) {
          const p = seg(t, 48.4, 50.4);
          cursorX = lerp(0.36, 0.915, p);
          cursorY = lerp(0.46, 0.255, p);
          if (p > 0.55) {
            engine.forceExpand(true);
            engine.forceActiveNode('portfolio');
          }
        } else {
          // Hover cleanly on 作品集; file indicator shrinks into whisper-light orb so scene matches real app purity!
          cursorX = 0.915;
          cursorY = 0.255;
          draggingCondensed = true;
          engine.forceExpand(true);
          engine.forceActiveNode('portfolio');

          if (t >= 52.8) {
            engine.setDragDropVerb('复制');
            ctrlKeyActive = true;
          } else {
            engine.setDragDropVerb('移动');
            ctrlKeyActive = false;
          }
        }
      } else {
        cursorX = 0.915;
        cursorY = 0.255;
        this.once('act5-drop', t >= 55.4, () => {
          engine.handleFileDrop('年度汇报.pdf');
        });
      }
    }

    // =========================================================================
    // ACT 6 (58..66s): 随处安放 — Ordered Left -> Bottom -> Right + Minimal Pill
    // =========================================================================
    else {
      backdropMode = t < 64.3 ? 'scenic-gallery' : 'obsidian';
      scenic = { indexA: 8, indexB: 8, mix: 0 };
      cameraScale = 1.0;

      if (engine.searchQuery) engine.setSearchQuery('');
      engine.forceActiveNode(null);
      engine.forceExpand(false);

      showDockPill = t >= 58.2 && t < 64.0;
      // Natural ordered sequence: Left -> Bottom -> Right (loops seamlessly back into Act 1 Right edge!)
      if (t < 60.2) {
        dockPillSelected = 'left';
        dock = 'left';
      } else if (t < 62.2) {
        dockPillSelected = 'bottom';
        dock = 'bottom';
      } else {
        dockPillSelected = 'right';
        dock = 'right';
      }

      if (engine.dock !== dock) {
        engine.dock = dock;
        engine.triggerRipple(0.5, 0.95);
      }

      if (t >= 64.2) {
        outroCardAlpha = seg(t, 64.2, 65.3);
      }
    }

    // Apply cohesive adaptive backdrop refraction for all scenic frames
    if (backdropMode === 'scenic-gallery') {
      const blended = blendSampleArrays(
        SCENIC_SAMPLES[scenic.indexA],
        SCENIC_SAMPLES[scenic.indexB],
        scenic.mix,
      );
      const adaptive = buildAdaptiveBackdrop(blended, expressiveRefraction);
      engine.setAdaptiveBackdrop(adaptive);
      engine.isDarkTheme = adaptive.averageLuminance < 0.56;
    }

    engine.updatePointer(cursorX * width, cursorY * height, pointerInside, dragging, scrollbarActive);
    engine.step(dt, width, height);

    return {
      timeSec: t,
      act,
      captionText,
      actFade,
      cursorX,
      cursorY,
      cursorVisible,
      cursorClicking,
      backdropMode,
      scenic,
      scrollbarThumbFrac,
      scrollbarActive,
      cameraScale,
      cameraFocusX,
      cameraFocusY,
      dock,
      ingestionCardAlpha,
      ingestionBeamProgress,
      ingestionImpactAlpha,
      terminalBeamProgress,
      terminalModalAlpha,
      terminalPath,
      draggingFileLabel,
      draggingCondensed,
      ctrlKeyActive,
      showDockPill,
      dockPillSelected,
      introLogoAlpha,
      outroCardAlpha,
    };
  }
}

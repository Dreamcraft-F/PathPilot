import { useCallback, useEffect, useRef, useState } from 'react';
import { GripVertical, MousePointerClick, Pause, Play, RotateCcw } from 'lucide-react';
import {
  CINEMA_ACTS,
  ChoreographyDirector,
  TOTAL_DURATION_SEC,
  type BackdropSceneMode,
  type DirectorFrameOverlay,
} from '../engine/choreography';
import { createInitialDemoNodes } from '../engine/demoData';
import { FluidWaveEngine } from '../engine/fluidWaveEngine';
import { buildAdaptiveBackdrop } from '../engine/refraction';
import type { DockEdge } from '../engine/types';
import {
  CinemaTypographyLayer,
  CinemaWorldPropsLayer,
  VirtualDesktopBackdrop,
} from './VirtualDesktopScene';

type StageMode = 'cinema' | 'interactive';
type InteractiveBackdrop = 'scenic-gallery' | 'light-surface';

const INTERACTIVE_BACKDROPS: Array<{ id: InteractiveBackdrop; label: string }> = [
  { id: 'scenic-gallery', label: '深色' },
  { id: 'light-surface', label: '浅色' },
];

interface HeroTheaterProps {
  siteDark: boolean;
  /** Incremented ONLY when entering demo via 4.5s auto-scroll or clicking "观看演示/演示" */
  restartSignal?: number;
}

export function HeroTheater({ siteDark, restartSignal = 0 }: HeroTheaterProps) {
  const containerRef = useRef<HTMLDivElement | null>(null);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);

  const engineRef = useRef<FluidWaveEngine | null>(null);
  const directorRef = useRef<ChoreographyDirector | null>(null);

  const [mode, setMode] = useState<StageMode>('cinema');
  const [isPlaying, setIsPlaying] = useState(true);
  const [cinemaTime, setCinemaTime] = useState(0);
  const [overlay, setOverlay] = useState<DirectorFrameOverlay | null>(null);

  const [dock, setDock] = useState<DockEdge>('right');
  const [backdrop, setBackdrop] = useState<InteractiveBackdrop>(() =>
    siteDark ? 'scenic-gallery' : 'light-surface',
  );
  const [draggingSample, setDraggingSample] = useState(false);
  const [dragPos, setDragPos] = useState<{ x: number; y: number } | null>(null);
  const [ctrlHeld, setCtrlHeld] = useState(false);

  const timeRef = useRef(0);
  const modeRef = useRef<StageMode>(mode);
  const playingRef = useRef(isPlaying);
  const draggingSampleRef = useRef(draggingSample);
  modeRef.current = mode;
  playingRef.current = isPlaying;
  draggingSampleRef.current = draggingSample;

  const applyInteractiveBackdrop = useCallback((engine: FluidWaveEngine, bd: InteractiveBackdrop) => {
    engine.refractionSpeed = 2.0;
    if (bd === 'scenic-gallery') {
      engine.isDarkTheme = true;
      engine.setAdaptiveBackdrop(buildAdaptiveBackdrop(Array(7).fill([20, 38, 58]), true));
    } else {
      engine.isDarkTheme = false;
      engine.setAdaptiveBackdrop(buildAdaptiveBackdrop(Array(7).fill([244, 244, 242]), true));
    }
  }, []);

  useEffect(() => {
    const synced: InteractiveBackdrop = siteDark ? 'scenic-gallery' : 'light-surface';
    setBackdrop(synced);
    if (modeRef.current === 'interactive' && engineRef.current) {
      applyInteractiveBackdrop(engineRef.current, synced);
    }
  }, [siteDark, applyInteractiveBackdrop]);

  const seekCinemaTo = useCallback((targetSec: number) => {
    const engine = engineRef.current;
    const director = directorRef.current;
    const container = containerRef.current;
    if (!engine || !director || !container) return;

    const w = container.clientWidth || 960;
    const h = container.clientHeight || 540;
    director.reset(engine);
    const stepDt = 1 / 30;
    let t = 0;
    let lastOv: DirectorFrameOverlay | null = null;
    while (t < targetSec) {
      const dt = Math.min(stepDt, targetSec - t);
      t += dt;
      lastOv = director.applyAndStep(engine, t, dt, w, h);
    }
    if (!lastOv) {
      lastOv = director.applyAndStep(engine, 0, 1 / 60, w, h);
    }
    timeRef.current = targetSec;
    setCinemaTime(targetSec);
    setOverlay(lastOv);
  }, []);

  // Restart from 0s ONLY when restartSignal increments (4.5s auto-scroll or explicit "观看演示" click)
  const lastRestartRef = useRef(restartSignal);
  useEffect(() => {
    if (restartSignal > lastRestartRef.current) {
      lastRestartRef.current = restartSignal;
      setMode('cinema');
      setIsPlaying(true);
      seekCinemaTo(0);
    }
  }, [restartSignal, seekCinemaTo]);

  const enterInteractive = useCallback(() => {
    const engine = engineRef.current;
    if (!engine) return;
    const initialBd: InteractiveBackdrop = siteDark ? 'scenic-gallery' : 'light-surface';
    setBackdrop(initialBd);
    setMode('interactive');
    engine.reset(initialBd !== 'light-surface');
    engine.dock = dock;
    engine.setNodes(createInitialDemoNodes(true));
    applyInteractiveBackdrop(engine, initialBd);
    engine.forceExpand(true);
    engine.triggerRipple(0.5, 0.9);
  }, [applyInteractiveBackdrop, dock, siteDark]);

  const enterCinema = useCallback(() => {
    setMode('cinema');
    setIsPlaying(true);
    seekCinemaTo(0);
  }, [seekCinemaTo]);

  useEffect(() => {
    const engine = new FluidWaveEngine();
    const director = new ChoreographyDirector();
    engineRef.current = engine;
    directorRef.current = director;
    director.reset(engine);

    let rafId = 0;
    let lastTs = performance.now();
    let uiTickAcc = 0;

    const frame = (now: number) => {
      const dt = Math.min(0.05, Math.max(0.001, (now - lastTs) / 1000));
      lastTs = now;

      const canvas = canvasRef.current;
      const container = containerRef.current;
      if (canvas && container) {
        const w = container.clientWidth || 960;
        const h = container.clientHeight || 540;
        const dpr = Math.min(2, window.devicePixelRatio || 1);
        const targetW = Math.round(w * dpr);
        const targetH = Math.round(h * dpr);
        if (canvas.width !== targetW || canvas.height !== targetH) {
          canvas.width = targetW;
          canvas.height = targetH;
        }
        const ctx = canvas.getContext('2d');
        if (ctx) {
          ctx.setTransform(dpr, 0, 0, dpr, 0, 0);

          if (modeRef.current === 'cinema') {
            if (playingRef.current) {
              timeRef.current += dt;
              if (timeRef.current >= TOTAL_DURATION_SEC) {
                timeRef.current = 0;
                director.reset(engine);
              }
            }
            const stepDt = playingRef.current ? dt : 0.001;
            const ov = director.applyAndStep(engine, timeRef.current, stepDt, w, h);
            engine.render(ctx, w, h);

            uiTickAcc += dt;
            if (uiTickAcc >= 0.032) {
              uiTickAcc = 0;
              setCinemaTime(timeRef.current);
              setOverlay(ov);
            }
          } else {
            engine.step(dt, w, h);
            engine.render(ctx, w, h);
          }
        }
      }
      rafId = requestAnimationFrame(frame);
    };

    rafId = requestAnimationFrame(frame);
    return () => cancelAnimationFrame(rafId);
  }, []);

  useEffect(() => {
    const engine = engineRef.current;
    if (!engine || mode !== 'interactive') return;
    engine.dock = dock;
    engine.triggerRipple(0.5, 0.8);
  }, [dock, mode]);

  useEffect(() => {
    const engine = engineRef.current;
    if (!engine || mode !== 'interactive') return;
    applyInteractiveBackdrop(engine, backdrop);
  }, [backdrop, mode, applyInteractiveBackdrop]);

  useEffect(() => {
    if (mode !== 'interactive') return;

    const onKeyDown = (e: KeyboardEvent) => {
      const engine = engineRef.current;
      if (!engine) return;

      if (e.key === 'Control') {
        setCtrlHeld(true);
        engine.setDragDropVerb('复制');
        return;
      }
      if (e.key === 'Shift') {
        engine.setDragDropVerb('移动');
        return;
      }

      if (!engine.isExpanded && !engine.searchQuery) return;

      if (e.ctrlKey && e.key.toLowerCase() === 'a') {
        e.preventDefault();
        engine.toggleSelectAllForClear();
        return;
      }

      if (e.ctrlKey && e.key.toLowerCase() === 'c') {
        const target = engine.resolveCopyTarget();
        if (target) {
          e.preventDefault();
          navigator.clipboard?.writeText(target).catch(() => {});
          engine.showWhisper(`已复制 ${target}`);
        }
        return;
      }

      if (e.key === 'Escape') {
        e.preventDefault();
        engine.clearSearch();
        return;
      }

      if (e.key === 'Backspace') {
        if (engine.searchQuery.length > 0) {
          e.preventDefault();
          engine.backspaceSearch();
        }
        return;
      }

      if (e.key === 'Delete') {
        e.preventDefault();
        engine.handleDeleteKey();
        return;
      }

      if (e.key === 'Enter' && (engine.searchQuery.length > 0 || engine.currentActiveKey)) {
        e.preventDefault();
        engine.confirmSearchSelection();
        return;
      }

      if (!e.ctrlKey && !e.altKey && !e.metaKey && e.key.length === 1 && /[\w\s/>!.-]/.test(e.key)) {
        if (e.key === ' ' && !engine.searchQuery) return;
        e.preventDefault();
        engine.appendSearchChar(e.key);
      }
    };

    const onKeyUp = (e: KeyboardEvent) => {
      if (e.key === 'Control') {
        setCtrlHeld(false);
        engineRef.current?.setDragDropVerb('移动');
      }
    };

    window.addEventListener('keydown', onKeyDown);
    window.addEventListener('keyup', onKeyUp);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
      window.removeEventListener('keyup', onKeyUp);
    };
  }, [mode]);

  const handlePointerMove = (e: React.PointerEvent<HTMLDivElement>) => {
    if (mode !== 'interactive') return;
    const container = containerRef.current;
    const engine = engineRef.current;
    if (!container || !engine) return;
    const rect = container.getBoundingClientRect();
    const x = e.clientX - rect.left;
    const y = e.clientY - rect.top;
    if (draggingSampleRef.current) {
      setDragPos({ x, y });
    }
    engine.updatePointer(x, y, true, draggingSampleRef.current, e.buttons === 1);
  };

  const handlePointerLeave = () => {
    if (mode !== 'interactive') return;
    engineRef.current?.updatePointer(-999, -999, false, false, false);
    if (draggingSampleRef.current) {
      setDraggingSample(false);
      setDragPos(null);
    }
  };

  const handlePointerUp = () => {
    if (mode !== 'interactive' || !draggingSampleRef.current) return;
    const engine = engineRef.current;
    setDraggingSample(false);
    setDragPos(null);
    engine?.handleFileDrop('年度汇报.pdf');
  };

  const handleCanvasClick = (e: React.MouseEvent<HTMLDivElement>) => {
    if (mode !== 'interactive' || draggingSampleRef.current) return;
    const engine = engineRef.current;
    if (!engine) return;
    if (e.button === 1) {
      e.preventDefault();
      const target = engine.resolveCopyTarget();
      if (target) {
        navigator.clipboard?.writeText(target).catch(() => {});
        engine.showWhisper(`已复制 ${target}`);
      }
      return;
    }
    if (e.button === 0) {
      engine.handleLeftClick();
    }
  };

  const handleContextMenu = (e: React.MouseEvent<HTMLDivElement>) => {
    if (mode !== 'interactive') return;
    e.preventDefault();
    engineRef.current?.handleRightClick();
  };

  const handleWheel = (e: React.WheelEvent<HTMLDivElement>) => {
    if (mode !== 'interactive') return;
    if (engineRef.current?.isExpanded) {
      engineRef.current.handleWheel(e.deltaY);
    }
  };

  const triggerQuickCommand = (cmd: string) => {
    const engine = engineRef.current;
    if (!engine) return;
    if (mode !== 'interactive') enterInteractive();
    setTimeout(() => {
      const eng = engineRef.current;
      if (!eng) return;
      eng.forceExpand(true);
      eng.setSearchQuery(cmd);
    }, 30);
  };

  const resetPlayground = () => {
    const engine = engineRef.current;
    if (!engine) return;
    engine.reset(backdrop !== 'light-surface');
    engine.dock = dock;
    engine.setNodes(createInitialDemoNodes(true));
    applyInteractiveBackdrop(engine, backdrop);
    engine.forceExpand(true);
  };

  const activeBackdropMode: BackdropSceneMode =
    mode === 'cinema' ? (overlay?.backdropMode ?? 'obsidian') : backdrop;

  const cameraStyle =
    mode === 'cinema' && overlay && overlay.cameraScale > 1.001
      ? {
          transform: `scale(${overlay.cameraScale.toFixed(4)})`,
          transformOrigin: `${overlay.cameraFocusX * 100}% ${overlay.cameraFocusY * 100}%`,
        }
      : undefined;

  const interactiveIsLight = mode === 'interactive' && backdrop === 'light-surface';

  return (
    <div className="mx-auto w-full">
      {/* Main 16:9 Stage Viewport */}
      <div
        ref={containerRef}
        onPointerMove={handlePointerMove}
        onPointerLeave={handlePointerLeave}
        onPointerUp={handlePointerUp}
        onMouseDown={handleCanvasClick}
        onContextMenu={handleContextMenu}
        onWheel={handleWheel}
        className="relative aspect-[16/9] w-full overflow-hidden rounded-[22px] border transition-shadow duration-300"
        style={{
          backgroundColor: interactiveIsLight ? '#F4F3F0' : '#080B12',
          borderColor: siteDark ? 'rgba(255,255,255,0.1)' : 'rgba(0,0,0,0.09)',
          boxShadow: siteDark
            ? '0 36px 100px -36px rgba(0, 0, 0, 0.92)'
            : '0 28px 72px -28px rgba(0, 0, 0, 0.16)',
        }}
      >
        <div className="absolute inset-0 will-change-transform" style={cameraStyle}>
          <VirtualDesktopBackdrop
            mode={activeBackdropMode}
            scenic={mode === 'cinema' ? overlay?.scenic : { indexA: 4, indexB: 4, mix: 0 }}
            scrollbarThumbFrac={mode === 'cinema' ? (overlay?.scrollbarThumbFrac ?? 0.16) : 0.16}
            scrollbarActive={mode === 'cinema' ? Boolean(overlay?.scrollbarActive) : false}
          />
          <canvas ref={canvasRef} className="absolute inset-0 h-full w-full" />
          {mode === 'cinema' && overlay && <CinemaWorldPropsLayer overlay={overlay} />}
        </div>

        {mode === 'cinema' && overlay && <CinemaTypographyLayer overlay={overlay} />}

        {/* Interactive mode draggable sample file chip */}
        {mode === 'interactive' && (
          <div className="pointer-events-none absolute left-7 bottom-7 z-10 flex items-center gap-2">
            <button
              type="button"
              onPointerDown={(e) => {
                e.stopPropagation();
                setDraggingSample(true);
                const rect = containerRef.current?.getBoundingClientRect();
                if (rect) setDragPos({ x: e.clientX - rect.left, y: e.clientY - rect.top });
              }}
              className="pointer-events-auto inline-flex cursor-grab items-center gap-1.5 whitespace-nowrap rounded-full border px-3.5 py-1.5 text-[12px] shadow-md backdrop-blur-md active:cursor-grabbing"
              style={{
                backgroundColor: interactiveIsLight ? 'rgba(255,255,255,0.9)' : 'rgba(18,24,38,0.86)',
                borderColor: interactiveIsLight ? 'rgba(0,0,0,0.12)' : 'rgba(255,255,255,0.14)',
                color: interactiveIsLight ? '#1D1D1F' : '#F5F5F7',
              }}
            >
              <GripVertical className="h-3.5 w-3.5 opacity-50" />
              <span>年度汇报.pdf</span>
              <span className="text-[11px] opacity-55">拖向边缘</span>
            </button>
          </div>
        )}

        {mode === 'interactive' && draggingSample && dragPos && (
          <div
            className="pointer-events-none absolute z-20 inline-flex items-center gap-2 whitespace-nowrap text-[12px]"
            style={{
              left: dragPos.x,
              top: dragPos.y,
              transform: 'translate(-105%, 38%)',
              color: interactiveIsLight ? '#1D1D1F' : '#F5F5F7',
              textShadow: interactiveIsLight ? '0 1px 8px rgba(255,255,255,0.85)' : '0 2px 12px rgba(0,0,0,0.85)',
            }}
          >
            <span className="h-1.5 w-1.5 rounded-full bg-[#F5B942]" />
            <span>年度汇报.pdf</span>
            {ctrlHeld && <span className="font-mono text-[10.5px] text-[#F5B942]">Ctrl</span>}
          </div>
        )}
      </div>

      {/* Ultra-Minimal Segmented Timeline & Mode Toggle */}
      <div className="mt-5 flex flex-col gap-4 sm:flex-row sm:items-center sm:justify-between">
        {mode === 'cinema' ? (
          <div className="grid flex-1 grid-cols-6 gap-3 sm:max-w-[760px]">
            {CINEMA_ACTS.map((act) => {
              const duration = Math.max(0.01, act.endSec - act.startSec);
              const progress =
                cinemaTime >= act.endSec
                  ? 1
                  : cinemaTime <= act.startSec
                    ? 0
                    : (cinemaTime - act.startSec) / duration;
              const isCurrent = overlay?.act.id === act.id;
              return (
                <button
                  key={act.id}
                  type="button"
                  onClick={() => seekCinemaTo(act.startSec + 0.05)}
                  className="group flex cursor-pointer flex-col items-start gap-2 py-1 text-left"
                >
                  <div className="h-[2px] w-full overflow-hidden rounded-full bg-[var(--border-hairline)]">
                    <div
                      className="h-full transition-[width] duration-75"
                      style={{
                        width: `${(progress * 100).toFixed(1)}%`,
                        backgroundColor: 'var(--text-primary)',
                        opacity: isCurrent ? 0.95 : 0.35,
                      }}
                    />
                  </div>
                  <span
                    className={`text-[12px] transition-colors ${
                      isCurrent
                        ? 'font-medium text-[var(--text-primary)]'
                        : 'text-[var(--text-secondary)] group-hover:text-[var(--text-primary)]'
                    }`}
                  >
                    {act.shortLabel}
                  </span>
                </button>
              );
            })}
          </div>
        ) : (
          <div className="flex flex-wrap items-center gap-2.5 text-[12px]">
            <div
              className="inline-flex items-center rounded-full border hairline p-0.5"
              style={{ background: 'var(--bg-subtle)' }}
            >
              {(['left', 'bottom', 'right'] as DockEdge[]).map((edge) => (
                <button
                  key={edge}
                  type="button"
                  onClick={() => setDock(edge)}
                  className={`cursor-pointer rounded-full px-3 py-0.5 transition-colors ${
                    dock === edge
                      ? 'bg-[var(--btn-bg)] font-medium text-[var(--btn-text)]'
                      : 'text-[var(--text-secondary)] hover:text-[var(--text-primary)]'
                  }`}
                >
                  {edge === 'left' ? '左' : edge === 'bottom' ? '底' : '右'}
                </button>
              ))}
            </div>
            <div
              className="inline-flex items-center rounded-full border hairline p-0.5"
              style={{ background: 'var(--bg-subtle)' }}
            >
              {INTERACTIVE_BACKDROPS.map((b) => (
                <button
                  key={b.id}
                  type="button"
                  onClick={() => setBackdrop(b.id)}
                  className={`cursor-pointer rounded-full px-3 py-0.5 transition-colors ${
                    backdrop === b.id
                      ? 'bg-[var(--btn-bg)] font-medium text-[var(--btn-text)]'
                      : 'text-[var(--text-secondary)] hover:text-[var(--text-primary)]'
                  }`}
                >
                  {b.label}
                </button>
              ))}
            </div>
            <div className="hidden items-center gap-1.5 sm:flex">
              {['zpj', 'pwsh!', 'clear'].map((cmd) => (
                <button
                  key={cmd}
                  type="button"
                  onClick={() => triggerQuickCommand(cmd)}
                  className="kbd-chip cursor-pointer transition-colors hover:border-[var(--text-primary)]"
                >
                  /{cmd}
                </button>
              ))}
            </div>
            <button
              type="button"
              onClick={resetPlayground}
              className="inline-flex cursor-pointer items-center gap-1 px-2 py-1 text-[12px] text-[var(--text-secondary)] transition-colors hover:text-[var(--text-primary)]"
            >
              <RotateCcw className="h-3 w-3" />
              重置
            </button>
          </div>
        )}

        <div className="flex items-center gap-2.5 self-end sm:self-auto">
          {mode === 'cinema' && (
            <button
              type="button"
              onClick={() => setIsPlaying((p) => !p)}
              aria-label={isPlaying ? '暂停演示' : '继续演示'}
              className="inline-flex h-8 w-8 cursor-pointer items-center justify-center rounded-full border hairline text-[var(--text-secondary)] transition-colors hover:border-[var(--border-strong)] hover:text-[var(--text-primary)]"
            >
              {isPlaying ? <Pause className="h-3.5 w-3.5" /> : <Play className="h-3.5 w-3.5" />}
            </button>
          )}

          <div
            className="inline-flex items-center rounded-full border hairline p-0.5"
            style={{ background: 'var(--bg-subtle)' }}
          >
            <button
              type="button"
              onClick={enterCinema}
              className={`cursor-pointer rounded-full px-3.5 py-1 text-[12px] font-medium transition-colors ${
                mode === 'cinema'
                  ? 'bg-[var(--btn-bg)] text-[var(--btn-text)]'
                  : 'text-[var(--text-secondary)] hover:text-[var(--text-primary)]'
              }`}
            >
              演示
            </button>
            <button
              type="button"
              onClick={enterInteractive}
              className={`inline-flex cursor-pointer items-center gap-1 rounded-full px-3.5 py-1 text-[12px] font-medium transition-colors ${
                mode === 'interactive'
                  ? 'bg-[var(--btn-bg)] text-[var(--btn-text)]'
                  : 'text-[var(--text-secondary)] hover:text-[var(--text-primary)]'
              }`}
            >
              <MousePointerClick className="h-3 w-3" strokeWidth={1.8} />
              亲自试玩
            </button>
          </div>
        </div>
      </div>
    </div>
  );
}

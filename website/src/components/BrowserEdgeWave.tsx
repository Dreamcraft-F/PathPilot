import { useEffect, useRef, useState } from 'react';
import { FluidWaveEngine } from '../engine/fluidWaveEngine';
import { buildAdaptiveBackdrop } from '../engine/refraction';
import type { WaveNode } from '../engine/types';

interface BrowserEdgeWaveProps {
  isDark: boolean;
  onSelectAnchor: (anchorId: string) => void;
}

/** Synced 1:1 with the current flagship page sections */
const NAV_NODES: WaveNode[] = [
  { key: 'theater', label: '演示', rootPath: 'theater', rootParts: ['演示'], isFavorite: true, branches: [] },
  { key: 'refraction', label: '随光而变', rootPath: 'refraction', rootParts: ['随光而变'], isFavorite: false, branches: [] },
  { key: 'cluster', label: '汇丝成脉', rootPath: 'cluster', rootParts: ['汇丝成脉'], isFavorite: false, branches: [] },
  { key: 'keyboard', label: '手不离键', rootPath: 'keyboard', rootParts: ['手不离键'], isFavorite: false, branches: [] },
  { key: 'guide', label: '使用指南', rootPath: 'guide', rootParts: ['使用指南'], isFavorite: false, branches: [] },
  { key: 'download', label: '下载', rootPath: 'download', rootParts: ['下载'], isFavorite: false, branches: [] },
];

const PANEL_WIDTH = 210;

/**
 * Real PathPilot living wave on the browser's right edge:
 * - Synced to all 6 flagship chapters with expressive dark/light refraction.
 * - Supports continuous clicking (keepExpanded = true) so users can hop across
 *   chapters seamlessly without leaving and re-entering the wave!
 */
export function BrowserEdgeWave({ isDark, onSelectAnchor }: BrowserEdgeWaveProps) {
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const engineRef = useRef<FluidWaveEngine | null>(null);

  const [visible, setVisible] = useState(true);
  const [interactive, setInteractive] = useState(false);

  const visibleRef = useRef(visible);
  visibleRef.current = visible;

  useEffect(() => {
    const checkVisibility = () => {
      const wideEnough = window.innerWidth >= 1024;
      const stageEl = document.getElementById('stage');
      let stageOccupying = false;
      if (stageEl) {
        const rect = stageEl.getBoundingClientRect();
        stageOccupying = rect.top < window.innerHeight * 0.45 && rect.bottom > window.innerHeight * 0.55;
      }
      const next = wideEnough && !stageOccupying;
      setVisible((prev) => {
        if (!prev && next && engineRef.current) {
          engineRef.current.triggerRipple(0.5, 0.7);
        }
        return next;
      });
      if (!next && engineRef.current) {
        engineRef.current.updatePointer(-999, -999, false, false, false);
        setInteractive(false);
      }
    };
    checkVisibility();
    window.addEventListener('scroll', checkVisibility, { passive: true });
    window.addEventListener('resize', checkVisibility);
    return () => {
      window.removeEventListener('scroll', checkVisibility);
      window.removeEventListener('resize', checkVisibility);
    };
  }, []);

  useEffect(() => {
    const engine = engineRef.current;
    if (!engine) return;
    engine.isDarkTheme = isDark;
    const rgb: [number, number, number] = isDark ? [6, 7, 10] : [248, 248, 246];
    engine.setAdaptiveBackdrop(buildAdaptiveBackdrop(Array(7).fill(rgb), true));
  }, [isDark]);

  useEffect(() => {
    const engine = new FluidWaveEngine();
    engine.dock = 'right';
    engine.isDarkTheme = isDark;
    engine.refractionSpeed = 2.8;
    engine.setNodes(NAV_NODES);
    const rgb: [number, number, number] = isDark ? [6, 7, 10] : [248, 248, 246];
    engine.setAdaptiveBackdrop(buildAdaptiveBackdrop(Array(7).fill(rgb), true));
    engineRef.current = engine;

    const onMouseMove = (e: MouseEvent) => {
      if (!visibleRef.current) return;
      const clientW = document.documentElement.clientWidth;
      const clientH = window.innerHeight;
      const localX = e.clientX - (clientW - PANEL_WIDTH);
      const localY = e.clientY;
      const overScrollbar = e.clientX >= clientW - 2;
      const insidePanel =
        !overScrollbar && localX >= 0 && localX <= PANEL_WIDTH && localY >= 0 && localY <= clientH;

      const effectiveX =
        !engine.isExpanded && insidePanel && localX >= PANEL_WIDTH - 20 ? PANEL_WIDTH - 2 : localX;

      engine.updatePointer(effectiveX, localY, insidePanel, false, e.buttons !== 0);
    };

    const onMouseLeave = () => {
      engine.updatePointer(-999, -999, false, false, false);
    };

    window.addEventListener('mousemove', onMouseMove, { passive: true });
    document.addEventListener('mouseleave', onMouseLeave);

    let rafId = 0;
    let lastTs = performance.now();
    let prevInteractive = false;

    const frame = (now: number) => {
      const dt = Math.min(0.05, Math.max(0.001, (now - lastTs) / 1000));
      lastTs = now;

      const canvas = canvasRef.current;
      if (canvas && visibleRef.current) {
        const w = PANEL_WIDTH;
        const h = window.innerHeight;
        const dpr = Math.min(2, window.devicePixelRatio || 1);
        if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
          canvas.width = Math.round(w * dpr);
          canvas.height = Math.round(h * dpr);
        }
        const ctx = canvas.getContext('2d');
        if (ctx) {
          ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
          engine.step(dt, w, h);
          engine.render(ctx, w, h);

          const shouldCapture = engine.isExpanded;
          if (shouldCapture !== prevInteractive) {
            prevInteractive = shouldCapture;
            setInteractive(shouldCapture);
          }
        }
      }
      rafId = requestAnimationFrame(frame);
    };

    rafId = requestAnimationFrame(frame);
    return () => {
      cancelAnimationFrame(rafId);
      window.removeEventListener('mousemove', onMouseMove);
      document.removeEventListener('mouseleave', onMouseLeave);
    };
  }, []);

  const handleClick = () => {
    const engine = engineRef.current;
    if (!engine || !engine.isExpanded) return;
    // keepExpanded = true: allows seamless consecutive clicks without leaving & re-entering the wave!
    const anchor = engine.handleLeftClick(true);
    if (anchor) {
      onSelectAnchor(anchor);
    }
  };

  return (
    <div
      onClick={handleClick}
      aria-hidden="true"
      className="fixed top-0 right-0 z-30 hidden h-screen lg:block transition-opacity duration-500"
      style={{
        width: PANEL_WIDTH,
        opacity: visible ? 1 : 0,
        pointerEvents: visible && interactive ? 'auto' : 'none',
        cursor: interactive ? 'pointer' : 'default',
      }}
    >
      <canvas ref={canvasRef} className="h-full w-full" />
    </div>
  );
}

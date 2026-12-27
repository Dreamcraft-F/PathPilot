import { useEffect, useRef, useState } from 'react';
import { flushSync } from 'react-dom';
import {
  CINEMA_ACTS,
  ChoreographyDirector,
  TOTAL_DURATION_SEC,
  type DirectorFrameOverlay,
} from '../engine/choreography';
import { FluidWaveEngine } from '../engine/fluidWaveEngine';
import {
  CinemaTypographyLayer,
  CinemaWorldPropsLayer,
  VirtualDesktopBackdrop,
} from '../components/VirtualDesktopScene';

declare global {
  interface Window {
    __CINEMA_READY?: boolean;
    __CINEMA_DURATION?: number;
    __renderFrame?: (frameIndex: number, fps: number) => void;
    __resetCinema?: () => void;
  }
}

export function CinemaPage() {
  const params = new URLSearchParams(window.location.search);
  const isRenderMode = params.get('render') === '1';
  const showDebugScrubber = !isRenderMode;

  const hostRef = useRef<HTMLDivElement | null>(null);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const engineRef = useRef<FluidWaveEngine | null>(null);
  const directorRef = useRef<ChoreographyDirector | null>(null);

  const [overlay, setOverlay] = useState<DirectorFrameOverlay | null>(null);
  const [timeSec, setTimeSec] = useState(0);
  const [playing, setPlaying] = useState(!isRenderMode);
  const playingRef = useRef(playing);
  const timeRef = useRef(0);
  playingRef.current = playing;

  useEffect(() => {
    const engine = new FluidWaveEngine();
    const director = new ChoreographyDirector();
    engineRef.current = engine;
    directorRef.current = director;
    director.reset(engine);

    const paintFrame = (t: number, dt: number) => {
      const host = hostRef.current;
      const canvas = canvasRef.current;
      if (!host || !canvas) return;
      const w = host.clientWidth || 1280;
      const h = host.clientHeight || 720;
      const dpr = Math.min(2, window.devicePixelRatio || 1);
      if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
        canvas.width = Math.round(w * dpr);
        canvas.height = Math.round(h * dpr);
      }
      const ctx = canvas.getContext('2d');
      if (!ctx) return;
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      const ov = director.applyAndStep(engine, t, dt, w, h);
      engine.render(ctx, w, h);
      return ov;
    };

    if (isRenderMode) {
      let lastFrameIdx = -1;
      window.__CINEMA_DURATION = TOTAL_DURATION_SEC;
      window.__resetCinema = () => {
        director.reset(engine);
        lastFrameIdx = -1;
      };
      window.__renderFrame = (frameIndex: number, fps: number) => {
        const dt = 1 / fps;
        if (frameIndex <= lastFrameIdx) {
          director.reset(engine);
          for (let i = 0; i < frameIndex; i++) {
            paintFrame(i * dt, dt);
          }
        }
        const t = frameIndex * dt;
        const ov = paintFrame(t, dt);
        lastFrameIdx = frameIndex;
        if (ov) {
          flushSync(() => {
            setOverlay(ov);
            setTimeSec(t);
          });
        }
      };
      const firstOv = paintFrame(0, 1 / 60);
      if (firstOv) setOverlay(firstOv);
      window.__CINEMA_READY = true;
      return () => {
        delete window.__CINEMA_READY;
        delete window.__renderFrame;
        delete window.__resetCinema;
      };
    }

    let rafId = 0;
    let lastTs = performance.now();
    const loop = (now: number) => {
      const dt = Math.min(0.05, Math.max(0.001, (now - lastTs) / 1000));
      lastTs = now;
      if (playingRef.current) {
        timeRef.current += dt;
        if (timeRef.current >= TOTAL_DURATION_SEC) {
          timeRef.current = 0;
          director.reset(engine);
        }
      }
      const ov = paintFrame(timeRef.current, playingRef.current ? dt : 0.001);
      if (ov) {
        setOverlay(ov);
        setTimeSec(timeRef.current);
      }
      rafId = requestAnimationFrame(loop);
    };
    rafId = requestAnimationFrame(loop);
    return () => cancelAnimationFrame(rafId);
  }, [isRenderMode]);

  const seekTo = (targetSec: number) => {
    const engine = engineRef.current;
    const director = directorRef.current;
    const host = hostRef.current;
    if (!engine || !director || !host) return;
    const w = host.clientWidth || 1280;
    const h = host.clientHeight || 720;
    director.reset(engine);
    const stepDt = 1 / 30;
    let t = 0;
    let ov: DirectorFrameOverlay | null = null;
    while (t < targetSec) {
      const dt = Math.min(stepDt, targetSec - t);
      t += dt;
      ov = director.applyAndStep(engine, t, dt, w, h);
    }
    timeRef.current = targetSec;
    setTimeSec(targetSec);
    if (ov) setOverlay(ov);
  };

  const cameraStyle =
    overlay && overlay.cameraScale > 1.001
      ? {
          transform: `scale(${overlay.cameraScale.toFixed(4)})`,
          transformOrigin: `${overlay.cameraFocusX * 100}% ${overlay.cameraFocusY * 100}%`,
        }
      : undefined;

  return (
    <div className="flex h-screen w-screen flex-col items-center justify-center overflow-hidden bg-black">
      <div
        ref={hostRef}
        className={
          isRenderMode
            ? 'relative h-full w-full overflow-hidden bg-black'
            : 'relative aspect-[16/9] w-full max-w-[1280px] overflow-hidden border border-white/10 bg-black'
        }
      >
        <div className="absolute inset-0 will-change-transform" style={cameraStyle}>
          <VirtualDesktopBackdrop
            mode={overlay?.backdropMode ?? 'obsidian'}
            scenic={overlay?.scenic}
            scrollbarThumbFrac={overlay?.scrollbarThumbFrac ?? 0.16}
            scrollbarActive={Boolean(overlay?.scrollbarActive)}
          />
          <canvas ref={canvasRef} className="absolute inset-0 h-full w-full" />
          {overlay && <CinemaWorldPropsLayer overlay={overlay} />}
        </div>

        {overlay && <CinemaTypographyLayer overlay={overlay} />}
      </div>

      {showDebugScrubber && (
        <div className="mt-4 flex w-full max-w-[1280px] flex-wrap items-center gap-3 px-4 text-xs text-[#86868B]">
          <button
            type="button"
            onClick={() => setPlaying((p) => !p)}
            className="cursor-pointer rounded-full border border-white/15 px-3.5 py-1 text-[#F5F5F7] hover:bg-white/10"
          >
            {playing ? '暂停' : '播放'}
          </button>
          <input
            type="range"
            min={0}
            max={TOTAL_DURATION_SEC}
            step={0.1}
            value={timeSec}
            onChange={(e) => {
              setPlaying(false);
              seekTo(Number(e.target.value));
            }}
            className="flex-1 accent-[#F5F5F7]"
          />
          <span className="font-mono text-[11px]">
            {timeSec.toFixed(1)}s / {TOTAL_DURATION_SEC}s
          </span>
          <div className="flex gap-1">
            {CINEMA_ACTS.map((a) => (
              <button
                key={a.id}
                type="button"
                onClick={() => seekTo(a.startSec + 0.05)}
                className="cursor-pointer rounded-full border border-white/10 px-2.5 py-0.5 text-[11px] hover:text-[#F5F5F7]"
              >
                {a.shortLabel}
              </button>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}

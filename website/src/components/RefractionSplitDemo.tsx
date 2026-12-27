import { useEffect, useMemo, useRef, useState } from 'react';
import { FluidWaveEngine } from '../engine/fluidWaveEngine';
import { buildAdaptiveBackdrop, computeRefractedColors } from '../engine/refraction';
import { toCss } from '../engine/palettes';

interface SplitPreset {
  id: string;
  label: string;
  topRgb: [number, number, number];
  topGradient: string;
  bottomRgb: [number, number, number];
  bottomGradient: string;
  defaultSplit: number;
}

/** High-contrast color & light/dark pairings with expressive refraction so every drag shift is unmistakably vivid */
const PRESETS: SplitPreset[] = [
  {
    id: 'aurora-daylight',
    label: '极光 / 晨白',
    topRgb: [28, 152, 178],
    topGradient:
      'radial-gradient(85% 80% at 78% 42%, rgba(74, 218, 216, 0.7) 0%, rgba(22, 118, 142, 0.42) 50%, transparent 78%), linear-gradient(155deg, #081C2C 0%, #145A74 56%, #0B2E40 100%)',
    bottomRgb: [244, 244, 242],
    bottomGradient:
      'radial-gradient(95% 85% at 70% 80%, rgba(255,255,255,0.95) 0%, transparent 68%), linear-gradient(160deg, #F7F7F5 0%, #EAE9E4 100%)',
    defaultSplit: 0.48,
  },
  {
    id: 'sunset-daylight',
    label: '暮霞 / 晴空',
    topRgb: [236, 134, 78],
    topGradient:
      'radial-gradient(90% 85% at 78% 45%, rgba(252, 184, 98, 0.82) 0%, rgba(212, 94, 70, 0.46) 48%, transparent 78%), linear-gradient(155deg, #321632 0%, #B44850 52%, #E48F52 100%)',
    bottomRgb: [238, 243, 250],
    bottomGradient:
      'radial-gradient(90% 80% at 68% 82%, rgba(255,255,255,0.94) 0%, transparent 68%), linear-gradient(160deg, #EDF2F8 0%, #E2E8F2 100%)',
    defaultSplit: 0.5,
  },
  {
    id: 'daylight-emerald',
    label: '晨白 / 森境',
    topRgb: [246, 246, 244],
    topGradient:
      'radial-gradient(90% 80% at 22% 15%, rgba(255,255,255,0.95) 0%, transparent 65%), linear-gradient(160deg, #F8F8F6 0%, #ECEBE6 100%)',
    bottomRgb: [38, 126, 92],
    bottomGradient:
      'radial-gradient(85% 80% at 78% 58%, rgba(92, 194, 146, 0.64) 0%, rgba(28, 102, 76, 0.4) 48%, transparent 78%), linear-gradient(155deg, #0A221B 0%, #1E664E 58%, #0D2D23 100%)',
    defaultSplit: 0.46,
  },
];

export function RefractionSplitDemo() {
  const [presetIdx, setPresetIdx] = useState(0);
  const [splitY, setSplitY] = useState(PRESETS[0].defaultSplit);
  const [dragging, setDragging] = useState(false);

  const stageRef = useRef<HTMLDivElement | null>(null);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const engineRef = useRef<FluidWaveEngine | null>(null);

  const preset = PRESETS[presetIdx];

  const segmentMetrics = useMemo(() => {
    const samples: Array<[number, number, number]> = [];
    const dots: Array<{ yPct: number; refractedCss: string }> = [];
    for (let i = 0; i < 7; i++) {
      const yFrac = 0.12 + (0.76 * i) / 6;
      const rgb = yFrac < splitY ? preset.topRgb : preset.bottomRgb;
      samples.push(rgb);
      const { c0 } = computeRefractedColors(rgb[0], rgb[1], rgb[2], true);
      dots.push({
        yPct: yFrac * 100,
        refractedCss: toCss(c0),
      });
    }
    return { adaptive: buildAdaptiveBackdrop(samples, true), dots };
  }, [preset, splitY]);

  useEffect(() => {
    const engine = new FluidWaveEngine();
    engine.dock = 'right';
    engine.isDarkTheme = true;
    engine.refractionSpeed = 4.2;
    engineRef.current = engine;

    let rafId = 0;
    let last = performance.now();

    const loop = (now: number) => {
      const dt = Math.min(0.05, Math.max(0.001, (now - last) / 1000));
      last = now;
      const canvas = canvasRef.current;
      const host = stageRef.current;
      if (canvas && host) {
        const w = host.clientWidth || 520;
        const h = host.clientHeight || 340;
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
        }
      }
      rafId = requestAnimationFrame(loop);
    };

    rafId = requestAnimationFrame(loop);
    return () => cancelAnimationFrame(rafId);
  }, []);

  useEffect(() => {
    const engine = engineRef.current;
    if (!engine) return;
    engine.setAdaptiveBackdrop(segmentMetrics.adaptive);
    engine.isDarkTheme = segmentMetrics.adaptive.averageLuminance < 0.56;
  }, [segmentMetrics]);

  const updateSplitFromClientY = (clientY: number) => {
    const host = stageRef.current;
    if (!host) return;
    const rect = host.getBoundingClientRect();
    const frac = Math.max(0.14, Math.min(0.86, (clientY - rect.top) / rect.height));
    setSplitY(frac);
  };

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-1.5">
          {PRESETS.map((p, idx) => (
            <button
              key={p.id}
              type="button"
              onClick={() => {
                setPresetIdx(idx);
                setSplitY(p.defaultSplit);
              }}
              className={`cursor-pointer rounded-full px-3.5 py-1 text-[12px] transition-colors ${
                idx === presetIdx
                  ? 'bg-[var(--btn-bg)] font-medium text-[var(--btn-text)]'
                  : 'text-[var(--text-secondary)] hover:text-[var(--text-primary)]'
              }`}
            >
              {p.label}
            </button>
          ))}
        </div>
        <span className="text-[12px] text-[var(--text-secondary)]">上下拖动</span>
      </div>

      <div
        ref={stageRef}
        onPointerDown={(e) => {
          setDragging(true);
          (e.currentTarget as HTMLDivElement).setPointerCapture(e.pointerId);
          updateSplitFromClientY(e.clientY);
        }}
        onPointerMove={(e) => {
          if (dragging) updateSplitFromClientY(e.clientY);
        }}
        onPointerUp={() => setDragging(false)}
        className="relative h-[340px] w-full cursor-ns-resize overflow-hidden rounded-[20px] border hairline select-none"
      >
        <div className="absolute inset-0" style={{ background: preset.bottomGradient }} />

        <div
          className="absolute inset-x-0 top-0 overflow-hidden"
          style={{
            height: `${splitY * 100}%`,
            background: preset.topGradient,
            boxShadow: '0 16px 40px -12px rgba(0,0,0,0.34)',
          }}
        />

        {/* 7 delicate prism sample dots mirroring the live refracted wave hue */}
        <div className="pointer-events-none absolute inset-y-0 right-[42px] w-3">
          {segmentMetrics.dots.map((d, i) => (
            <span
              key={i}
              className="absolute right-0 h-[4px] w-[4px] rounded-full transition-colors duration-150"
              style={{
                top: `${d.yPct}%`,
                transform: 'translateY(-50%)',
                backgroundColor: d.refractedCss,
              }}
            />
          ))}
        </div>

        <div
          className="pointer-events-none absolute inset-x-0 z-10 flex items-center"
          style={{ top: `${splitY * 100}%`, transform: 'translateY(-50%)' }}
        >
          <div className="h-[1px] flex-1 bg-white/35" />
          <div className="mx-3 flex h-5 w-9 items-center justify-center rounded-full border border-white/35 bg-black/32 shadow-md backdrop-blur-md">
            <div className="flex flex-col gap-[2px]">
              <span className="h-[1px] w-3.5 bg-white/90" />
              <span className="h-[1px] w-3.5 bg-white/90" />
            </div>
          </div>
          <div className="h-[1px] w-20 bg-white/35" />
        </div>

        <canvas ref={canvasRef} className="pointer-events-none absolute inset-0 h-full w-full" />
      </div>
    </div>
  );
}

import { useEffect, useRef, useState } from 'react';
import { createInitialDemoNodes } from '../engine/demoData';
import { FluidWaveEngine } from '../engine/fluidWaveEngine';
import { buildAdaptiveBackdrop } from '../engine/refraction';

type CommandPreset = 'zpj' | 'pwsh!' | 'clear';

const COMMANDS: Array<{ id: CommandPreset; label: string }> = [
  { id: 'zpj', label: '拼音直搜' },
  { id: 'pwsh!', label: '原地终端' },
  { id: 'clear', label: '守护清理' },
];

interface KeyboardShowcaseDemoProps {
  siteDark: boolean;
}

/**
 * Interactive Exhibit 3 — 手不离键:
 * Pure monochrome flagship studio canvas + guaranteed zero text overlap across all 3 command modes.
 */
export function KeyboardShowcaseDemo({ siteDark }: KeyboardShowcaseDemoProps) {
  const [activeCmd, setActiveCmd] = useState<CommandPreset>('zpj');
  const stageRef = useRef<HTMLDivElement | null>(null);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const engineRef = useRef<FluidWaveEngine | null>(null);

  const applyPreset = (engine: FluidWaveEngine, cmd: CommandPreset) => {
    // Use 4 clean nodes in this compact 340px card so spacing stays airy and crystal clear
    engine.setNodes(createInitialDemoNodes(true).slice(0, 4));
    engine.forceExpand(true);
    if (cmd === 'pwsh!') {
      engine.setSearchQuery('');
      engine.forceActiveNode('portfolio');
      engine.setSearchQuery('pwsh!');
      // Keep main node cleanly highlighted without crowding compact top bar
      engine.forceActiveNode(null);
    } else if (cmd === 'zpj') {
      engine.forceActiveNode(null);
      engine.setSearchQuery('zpj');
      engine.forceActiveNode('portfolio');
    } else {
      engine.forceActiveNode(null);
      engine.setSearchQuery('clear');
    }
    engine.triggerRipple(0.45, 0.9);
  };

  useEffect(() => {
    const engine = new FluidWaveEngine();
    engine.dock = 'right';
    engine.isDarkTheme = siteDark;
    const rgb: [number, number, number] = siteDark ? [8, 9, 12] : [247, 247, 245];
    engine.setAdaptiveBackdrop(buildAdaptiveBackdrop(Array(7).fill(rgb), true));
    engineRef.current = engine;
    applyPreset(engine, 'zpj');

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
    engine.isDarkTheme = siteDark;
    const rgb: [number, number, number] = siteDark ? [8, 9, 12] : [247, 247, 245];
    engine.setAdaptiveBackdrop(buildAdaptiveBackdrop(Array(7).fill(rgb), true));
  }, [siteDark]);

  const handleSelect = (cmd: CommandPreset) => {
    setActiveCmd(cmd);
    if (engineRef.current) {
      applyPreset(engineRef.current, cmd);
    }
  };

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex flex-wrap items-center gap-1.5">
          {COMMANDS.map((c) => {
            const on = activeCmd === c.id;
            return (
              <button
                key={c.id}
                type="button"
                onClick={() => handleSelect(c.id)}
                className={`cursor-pointer rounded-full px-3.5 py-1 text-[12px] transition-colors ${
                  on
                    ? 'bg-[var(--btn-bg)] font-medium text-[var(--btn-text)]'
                    : 'text-[var(--text-secondary)] hover:text-[var(--text-primary)]'
                }`}
              >
                {c.label}
              </button>
            );
          })}
        </div>
        <span className="font-mono text-[11.5px] text-[var(--text-secondary)]">/{activeCmd}</span>
      </div>

      <div
        ref={stageRef}
        className="relative h-[340px] w-full overflow-hidden rounded-[20px] border hairline select-none"
        style={{
          background: siteDark
            ? 'radial-gradient(75% 75% at 84% 48%, rgba(255, 255, 255, 0.055) 0%, transparent 66%), #060709'
            : 'radial-gradient(75% 75% at 84% 48%, rgba(255, 255, 255, 0.95) 0%, transparent 66%), #F4F4F2',
        }}
      >
        <canvas ref={canvasRef} className="absolute inset-0 h-full w-full" />
      </div>
    </div>
  );
}

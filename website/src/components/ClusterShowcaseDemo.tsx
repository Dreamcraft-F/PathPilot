import { useEffect, useRef, useState } from 'react';
import { FluidWaveEngine } from '../engine/fluidWaveEngine';
import { buildAdaptiveBackdrop } from '../engine/refraction';
import type { PathBranch, WaveNode } from '../engine/types';

const OPTIONAL_BRANCHES: PathBranch[] = [
  { id: 'ex-1', fullPath: 'D:\\工作区\\作品集\\视觉稿', relativeParts: ['视觉稿'], timeLabel: '2m' },
  { id: 'ex-2', fullPath: 'D:\\工作区\\作品集\\交互原型', relativeParts: ['交互原型'], timeLabel: '9m' },
  { id: 'ex-3', fullPath: 'D:\\工作区\\作品集\\终版交付', relativeParts: ['终版交付'], timeLabel: '刚刚' },
];

function buildClusterNodes(activeIds: string[]): WaveNode[] {
  const branches = OPTIONAL_BRANCHES.filter((b) => activeIds.includes(b.id));
  return [
    {
      key: 'portfolio',
      label: '作品集',
      rootPath: 'D:\\工作区\\作品集',
      rootParts: ['D:', '工作区', '作品集'],
      isFavorite: true,
      branches,
    },
    {
      key: 'docs',
      label: '项目文档',
      rootPath: 'D:\\工作区\\项目文档',
      rootParts: ['D:', '工作区', '项目文档'],
      isFavorite: false,
      branches: [],
    },
    {
      key: 'notes',
      label: '会议纪要',
      rootPath: 'D:\\工作区\\会议纪要',
      rootParts: ['D:', '工作区', '会议纪要'],
      isFavorite: false,
      branches: [],
    },
  ];
}

interface ClusterShowcaseDemoProps {
  siteDark: boolean;
}

/**
 * Interactive Exhibit 2 — 汇丝成脉:
 * Pure monochrome flagship studio canvas matching the page theme (zero muddy tinted cards).
 */
export function ClusterShowcaseDemo({ siteDark }: ClusterShowcaseDemoProps) {
  const [activeIds, setActiveIds] = useState<string[]>(['ex-1', 'ex-2']);
  const [beamProgress, setBeamProgress] = useState<number>(0);

  const stageRef = useRef<HTMLDivElement | null>(null);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const engineRef = useRef<FluidWaveEngine | null>(null);
  const beamAnimRef = useRef<number>(0);

  useEffect(() => {
    const engine = new FluidWaveEngine();
    engine.dock = 'right';
    engine.isDarkTheme = siteDark;
    const rgb: [number, number, number] = siteDark ? [8, 9, 12] : [247, 247, 245];
    engine.setAdaptiveBackdrop(buildAdaptiveBackdrop(Array(7).fill(rgb), true));
    engine.setNodes(buildClusterNodes(['ex-1', 'ex-2']));
    engine.forceExpand(true);
    engine.forceActiveNode('portfolio');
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
    return () => {
      cancelAnimationFrame(rafId);
      cancelAnimationFrame(beamAnimRef.current);
    };
  }, []);

  useEffect(() => {
    const engine = engineRef.current;
    if (!engine) return;
    engine.isDarkTheme = siteDark;
    const rgb: [number, number, number] = siteDark ? [8, 9, 12] : [247, 247, 245];
    engine.setAdaptiveBackdrop(buildAdaptiveBackdrop(Array(7).fill(rgb), true));
  }, [siteDark]);

  const toggleBranch = (id: string) => {
    const exists = activeIds.includes(id);
    const next = exists ? activeIds.filter((x) => x !== id) : [...activeIds, id];
    setActiveIds(next);

    if (!exists) {
      cancelAnimationFrame(beamAnimRef.current);
      const start = performance.now();
      const duration = 560;
      const stepBeam = (now: number) => {
        const p = Math.min(1, (now - start) / duration);
        const eased = p * p * (3 - 2 * p);
        setBeamProgress(eased);
        if (p < 1) {
          beamAnimRef.current = requestAnimationFrame(stepBeam);
        } else {
          setBeamProgress(0);
          const eng = engineRef.current;
          if (eng) {
            eng.setNodes(buildClusterNodes(next));
            eng.forceExpand(true);
            eng.forceActiveNode('portfolio');
            eng.triggerRipple(0.32, 1.25);
          }
        }
      };
      beamAnimRef.current = requestAnimationFrame(stepBeam);
    } else {
      const eng = engineRef.current;
      if (eng) {
        eng.setNodes(buildClusterNodes(next));
        eng.forceExpand(true);
        eng.forceActiveNode('portfolio');
        eng.triggerRipple(0.32, 0.85);
      }
    }
  };

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex flex-wrap items-center gap-1.5">
          {OPTIONAL_BRANCHES.map((br) => {
            const on = activeIds.includes(br.id);
            return (
              <button
                key={br.id}
                type="button"
                onClick={() => toggleBranch(br.id)}
                className={`cursor-pointer rounded-full px-3.5 py-1 text-[12px] transition-colors ${
                  on
                    ? 'bg-[var(--btn-bg)] font-medium text-[var(--btn-text)]'
                    : 'border hairline text-[var(--text-secondary)] hover:text-[var(--text-primary)]'
                }`}
              >
                {on ? '✓ ' : '+ '}
                {br.relativeParts[0]}
              </button>
            );
          })}
        </div>
        <span className="text-[12px] text-[var(--text-secondary)]">点击收录或移出</span>
      </div>

      <div
        ref={stageRef}
        onPointerMove={(e) => {
          const rect = stageRef.current?.getBoundingClientRect();
          if (rect && engineRef.current) {
            engineRef.current.updatePointer(e.clientX - rect.left, e.clientY - rect.top, true);
          }
        }}
        onPointerLeave={() => {
          engineRef.current?.updatePointer(-999, -999, false);
        }}
        className="relative h-[340px] w-full overflow-hidden rounded-[20px] border hairline select-none"
        style={{
          background: siteDark
            ? 'radial-gradient(75% 75% at 84% 44%, rgba(255, 255, 255, 0.055) 0%, transparent 66%), #060709'
            : 'radial-gradient(75% 75% at 84% 44%, rgba(255, 255, 255, 0.95) 0%, transparent 66%), #EFEFED',
        }}
      >
        <canvas ref={canvasRef} className="absolute inset-0 h-full w-full" />

        {beamProgress > 0.01 && (
          <svg
            className="pointer-events-none absolute inset-0 h-full w-full"
            viewBox="0 0 560 340"
            preserveAspectRatio="none"
          >
            <path
              d="M 70 230 C 210 130, 340 120, 505 112"
              fill="none"
              stroke={siteDark ? 'rgba(245, 185, 66, 0.9)' : 'rgba(201, 122, 0, 0.9)'}
              strokeWidth="2"
              strokeLinecap="round"
              pathLength={1}
              strokeDasharray={`${beamProgress} 1`}
            />
          </svg>
        )}
      </div>
    </div>
  );
}

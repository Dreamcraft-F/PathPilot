import type { BackdropSceneMode, DirectorFrameOverlay, ScenicLayerState } from '../engine/choreography';
import type { DockEdge } from '../engine/types';
import { BrandLogo } from './BrandLogo';

interface VirtualDesktopBackdropProps {
  mode: BackdropSceneMode;
  scenic?: ScenicLayerState;
  scrollbarThumbFrac?: number;
  scrollbarActive?: boolean;
}

/** 9 cohesive atmospheric light-fields spanning the entire 66s film (zero harsh jarring black/white cuts) */
const SCENIC_GRADIENTS = [
  // 0: Aurora Cyan-Teal
  'radial-gradient(85% 70% at 76% 42%, rgba(72, 214, 212, 0.62) 0%, rgba(26, 124, 148, 0.36) 40%, transparent 74%), radial-gradient(70% 80% at 22% 72%, rgba(20, 88, 118, 0.58) 0%, transparent 68%), linear-gradient(155deg, #081828 0%, #10465E 48%, #081A2A 100%)',
  // 1: Sunset Warm Amber-Rose
  'radial-gradient(85% 68% at 78% 48%, rgba(252, 180, 96, 0.76) 0%, rgba(220, 98, 70, 0.46) 42%, transparent 74%), radial-gradient(75% 75% at 24% 25%, rgba(134, 48, 78, 0.64) 0%, transparent 66%), linear-gradient(160deg, #2B1330 0%, #AC404C 44%, #E08A50 74%, #261424 100%)',
  // 2: Forest Emerald Mist
  'radial-gradient(82% 72% at 76% 46%, rgba(96, 192, 142, 0.60) 0%, rgba(34, 112, 84, 0.38) 44%, transparent 74%), radial-gradient(65% 75% at 22% 70%, rgba(20, 76, 58, 0.56) 0%, transparent 66%), linear-gradient(155deg, #0A201A 0%, #1E5D49 48%, #0B1E19 100%)',
  // 3: Bright Daylight Porcelain Sky
  'radial-gradient(90% 75% at 72% 30%, rgba(255, 255, 255, 0.94) 0%, rgba(236, 241, 248, 0.52) 48%, transparent 78%), linear-gradient(180deg, #E2EAF4 0%, #F6F6F4 48%, #E6E5E0 100%)',
  // 4: Midnight Indigo Silk (Act 2)
  'radial-gradient(82% 74% at 76% 44%, rgba(56, 112, 162, 0.24) 0%, rgba(24, 52, 82, 0.16) 45%, transparent 76%), radial-gradient(68% 72% at 18% 74%, rgba(32, 62, 98, 0.22) 0%, transparent 66%), linear-gradient(155deg, #0A111C 0%, #122134 52%, #0B121D 100%)',
  // 5: Deep Dusk Slate-Violet (Act 3)
  'radial-gradient(80% 72% at 78% 46%, rgba(112, 96, 178, 0.24) 0%, rgba(56, 48, 96, 0.16) 46%, transparent 76%), radial-gradient(65% 70% at 20% 28%, rgba(72, 58, 120, 0.20) 0%, transparent 66%), linear-gradient(155deg, #100E1B 0%, #1C192E 52%, #110F1C 100%)',
  // 6: Warm Obsidian Amber-Mist (Act 4)
  'radial-gradient(82% 70% at 78% 48%, rgba(176, 112, 68, 0.22) 0%, rgba(92, 56, 42, 0.14) 46%, transparent 76%), radial-gradient(65% 70% at 22% 72%, rgba(120, 72, 52, 0.18) 0%, transparent 66%), linear-gradient(155deg, #130F12 0%, #22191A 52%, #120E10 100%)',
  // 7: Soft Dusk Twilight Slate-Teal (Act 5 — cohesive silky dark tone bridging Act 4 & Act 6 cleanly!)
  'radial-gradient(84% 72% at 76% 42%, rgba(88, 134, 178, 0.24) 0%, rgba(36, 58, 92, 0.16) 46%, transparent 76%), radial-gradient(66% 70% at 20% 72%, rgba(44, 68, 104, 0.20) 0%, transparent 66%), linear-gradient(155deg, #0C111B 0%, #152133 52%, #0B1018 100%)',
  // 8: Velvet Obsidian Night (Act 6)
  'radial-gradient(78% 72% at 50% 60%, rgba(78, 96, 132, 0.20) 0%, rgba(30, 38, 56, 0.14) 48%, transparent 76%), linear-gradient(160deg, #0B0D13 0%, #131823 54%, #0A0C11 100%)',
];

function isLightScenic(s?: ScenicLayerState): boolean {
  if (!s) return false;
  const lightIdx = (idx: number) => idx === 3;
  if (lightIdx(s.indexA) && s.mix < 0.5) return true;
  if (lightIdx(s.indexB) && s.mix >= 0.5) return true;
  return false;
}

export function VirtualDesktopBackdrop({
  mode,
  scenic,
  scrollbarThumbFrac = 0.16,
  scrollbarActive = false,
}: VirtualDesktopBackdropProps) {
  if (mode === 'obsidian') {
    return (
      <div
        className="absolute inset-0 overflow-hidden select-none"
        style={{
          background:
            'radial-gradient(75% 70% at 78% 48%, rgba(255, 255, 255, 0.045) 0%, transparent 65%), #050507',
        }}
      />
    );
  }

  if (mode === 'light-surface') {
    return (
      <div
        className="absolute inset-0 overflow-hidden select-none"
        style={{ background: SCENIC_GRADIENTS[3] }}
      />
    );
  }

  const s = scenic ?? { indexA: 4, indexB: 4, mix: 0 };
  const lightChrome = isLightScenic(s);

  return (
    <div className="absolute inset-0 overflow-hidden select-none bg-[#090B10]">
      <div
        className="absolute inset-0"
        style={{ background: SCENIC_GRADIENTS[s.indexA] ?? SCENIC_GRADIENTS[4] }}
      />
      {s.mix > 0.001 && (
        <div
          className="absolute inset-0"
          style={{
            background: SCENIC_GRADIENTS[s.indexB] ?? SCENIC_GRADIENTS[4],
            opacity: s.mix,
          }}
        />
      )}

      {/* Subtle scrollbar & top-right glyph only visible when active in Act 1 refraction pass-through */}
      {(s.indexA <= 3 || s.indexB <= 3) && (
        <>
          <div className="pointer-events-none absolute inset-x-0 top-0 flex h-10 items-center justify-end px-5">
            <div
              className="flex items-center gap-4 transition-colors duration-300"
              style={{ color: lightChrome ? 'rgba(29,29,31,0.36)' : 'rgba(255,255,255,0.36)' }}
            >
              <span className="inline-block h-[1px] w-2.5 bg-current" />
              <span className="inline-block h-2.5 w-2.5 border border-current" />
              <span className="relative inline-block h-2.5 w-2.5">
                <span className="absolute left-0 top-1/2 h-[1px] w-full rotate-45 bg-current" />
                <span className="absolute left-0 top-1/2 h-[1px] w-full -rotate-45 bg-current" />
              </span>
            </div>
          </div>

          <div
            className="pointer-events-none absolute right-[4px] top-12 bottom-4 w-[4px] rounded-full"
            style={{ backgroundColor: lightChrome ? 'rgba(0,0,0,0.08)' : 'rgba(255,255,255,0.08)' }}
          >
            <div
              className="w-full rounded-full transition-colors duration-150"
              style={{
                height: '22%',
                marginTop: `${scrollbarThumbFrac * 240}%`,
                backgroundColor: lightChrome
                  ? scrollbarActive ? 'rgba(29,29,31,0.55)' : 'rgba(29,29,31,0.22)'
                  : scrollbarActive ? 'rgba(255,255,255,0.58)' : 'rgba(255,255,255,0.24)',
              }}
            />
          </div>
        </>
      )}
    </div>
  );
}

/**
 * Animated visual-guidance overlays & world props inside Camera Rig.
 */
export function CinemaWorldPropsLayer({ overlay }: { overlay: DirectorFrameOverlay }) {
  const overLight =
    overlay.backdropMode === 'light-surface' ||
    (overlay.backdropMode === 'scenic-gallery' && isLightScenic(overlay.scenic));

  return (
    <div className="pointer-events-none absolute inset-0 overflow-hidden select-none">
      {/* ACT 2: Frameless ambient ingestion signal — ZERO rounded box/border, pure floating typography + glowing origin orb */}
      {overlay.ingestionCardAlpha > 0.01 && (
        <div
          className="absolute left-[14%] top-[36%] flex items-center gap-3.5"
          style={{
            opacity: overlay.ingestionCardAlpha,
            transform: `translateY(${(1 - overlay.ingestionCardAlpha) * 8}px)`,
          }}
        >
          <span className="relative flex h-3 w-3 items-center justify-center">
            <span className="absolute h-6 w-6 rounded-full bg-[#F5B942]/20 blur-[4px]" />
            <span className="h-2 w-2 rounded-full bg-[#F5B942] shadow-[0_0_12px_#F5B942]" />
          </span>
          <div>
            <div className="text-[11px] tracking-[0.06em] text-[#F5F5F7]/45">新访问目录</div>
            <div className="mt-0.5 text-[14.5px] font-medium tracking-[-0.01em] text-[#F5F5F7]">
              作品集 / 终版交付
            </div>
          </div>
        </div>
      )}

      {overlay.ingestionBeamProgress > 0.01 && overlay.ingestionBeamProgress < 0.999 && (
        <svg
          className="absolute inset-0 h-full w-full"
          viewBox="0 0 1000 562.5"
          preserveAspectRatio="none"
        >
          <defs>
            <linearGradient id="ingestSilk" x1="0%" y1="0%" x2="100%" y2="0%">
              <stop offset="0%" stopColor="rgba(245, 185, 66, 0)" />
              <stop offset="55%" stopColor="rgba(245, 245, 247, 0.78)" />
              <stop offset="100%" stopColor="rgba(245, 185, 66, 0.98)" />
            </linearGradient>
          </defs>
          <path
            d="M 320 218 C 520 148, 720 156, 938 142"
            fill="none"
            stroke="url(#ingestSilk)"
            strokeWidth="2.2"
            strokeLinecap="round"
            pathLength={1}
            strokeDasharray={`${overlay.ingestionBeamProgress} 1`}
          />
          {(() => {
            const u = overlay.ingestionBeamProgress;
            const m = 1 - u;
            const bx = m * m * m * 320 + 3 * m * m * u * 520 + 3 * m * u * u * 720 + u * u * u * 938;
            const by = m * m * m * 218 + 3 * m * m * u * 148 + 3 * m * u * u * 156 + u * u * u * 142;
            return (
              <g>
                <circle cx={bx} cy={by} r="10" fill="rgba(245, 185, 66, 0.26)" />
                <circle cx={bx} cy={by} r="3.6" fill="#F5F5F7" />
              </g>
            );
          })()}
        </svg>
      )}

      {overlay.ingestionImpactAlpha > 0.01 && (
        <div
          className="absolute rounded-full border border-[#F5B942]/70"
          style={{
            right: '4.5%',
            top: '25.2%',
            width: `${20 + (1 - overlay.ingestionImpactAlpha) * 64}px`,
            height: `${20 + (1 - overlay.ingestionImpactAlpha) * 64}px`,
            transform: 'translate(50%, -50%)',
            opacity: overlay.ingestionImpactAlpha,
          }}
        />
      )}

      {/* ACT 4: Luminous Guide Beam -> Centered Frosted Terminal */}
      {overlay.terminalBeamProgress > 0.01 && overlay.terminalBeamProgress < 0.99 && (
        <svg
          className="absolute inset-0 h-full w-full"
          viewBox="0 0 1000 562.5"
          preserveAspectRatio="none"
        >
          <path
            d="M 935 145 C 760 150, 620 200, 495 245"
            fill="none"
            stroke="rgba(245, 185, 66, 0.8)"
            strokeWidth="2"
            strokeLinecap="round"
            pathLength={1}
            strokeDasharray={`${overlay.terminalBeamProgress} 1`}
            opacity={1 - overlay.terminalBeamProgress * 0.5}
          />
        </svg>
      )}

      {overlay.terminalModalAlpha > 0.01 && (
        <div
          className="absolute left-1/2 top-[45%] w-[460px] max-w-[80%] overflow-hidden rounded-2xl border border-white/[0.14] bg-[#141114]/90 shadow-[0_32px_90px_-20px_rgba(0,0,0,0.9)] backdrop-blur-2xl"
          style={{
            opacity: overlay.terminalModalAlpha,
            transform: `translate(-50%, -50%) scale(${0.93 + overlay.terminalModalAlpha * 0.07})`,
          }}
        >
          <div className="flex items-center justify-between border-b border-white/[0.08] px-4 py-2.5 text-[11.5px]">
            <div className="flex items-center gap-2 text-[#F5F5F7]/85">
              <span className="h-2 w-2 rounded-full bg-[#F5B942]" />
              <span>PowerShell 7</span>
              <span className="rounded bg-[#F5B942]/15 px-1.5 py-0.5 text-[10px] text-[#F5B942]">
                管理员
              </span>
            </div>
            <div className="flex items-center gap-2.5 text-white/30">
              <span className="inline-block h-[1px] w-2 bg-current" />
              <span className="inline-block h-2 w-2 border border-current" />
              <span>×</span>
            </div>
          </div>
          <div className="px-5 py-6 font-mono text-[13px] leading-relaxed text-[#F5F5F7]">
            <span className="text-[#86868B]">PS </span>
            <span>{overlay.terminalPath}&gt;</span>
            <span className="ml-1.5 inline-block h-3.5 w-[7px] translate-y-[2px] bg-[#F5B942]" />
          </div>
        </div>
      )}

      {/* ACT 5: Frameless floating file filament — ZERO rounded pill/box, pure luminous dot + floating text */}
      {overlay.draggingFileLabel && (
        <div
          className="absolute inline-flex items-center gap-2 whitespace-nowrap transition-all duration-300"
          style={{
            left: `${overlay.cursorX * 100}%`,
            top: `${overlay.cursorY * 100}%`,
            transform: overlay.draggingCondensed
              ? 'translate(-105%, 82px)'
              : 'translate(-105%, 56px)',
            color: overLight ? '#1D1D1F' : '#F5F5F7',
            fontSize: overlay.draggingCondensed ? '11.5px' : '12.5px',
            textShadow: overLight ? '0 1px 8px rgba(255,255,255,0.85)' : '0 2px 12px rgba(0,0,0,0.85)',
          }}
        >
          <span className="relative flex h-2.5 w-2.5 shrink-0 items-center justify-center">
            <span className="absolute h-4 w-4 rounded-full bg-[#F5B942]/30 blur-[3px]" />
            <span className="h-1.5 w-1.5 rounded-full bg-[#F5B942]" />
          </span>
          <span className="font-medium tracking-[-0.01em] opacity-90">{overlay.draggingFileLabel}</span>
          {overlay.ctrlKeyActive && (
            <span className="ml-1 font-mono text-[10.5px] font-medium text-[#F5B942]">
              Ctrl
            </span>
          )}
        </div>
      )}

      {/* ACT 6: Pure Minimal [ 左 | 底 | 右 ] Dock Pill Switcher (NO heavy full tray box!) */}
      {overlay.showDockPill && <MinimalDockPillSwitch selected={overlay.dockPillSelected} />}

      {/* Precision synthetic cursor */}
      {overlay.cursorVisible && (
        <div
          className="absolute"
          style={{
            left: `${overlay.cursorX * 100}%`,
            top: `${overlay.cursorY * 100}%`,
            transform: `translate(-2px, -2px) scale(${overlay.cursorClicking ? 0.88 : 1})`,
          }}
        >
          <svg width="19" height="19" viewBox="0 0 20 20" fill="none">
            <path
              d="M3 2.5L15.2 10.1L9.6 11.4L7.2 16.8L3 2.5Z"
              fill={overLight ? '#1D1D1F' : '#F5F5F7'}
              stroke={overLight ? '#FFFFFF' : '#050507'}
              strokeWidth="1.35"
              strokeLinejoin="round"
            />
          </svg>
        </div>
      )}
    </div>
  );
}

/**
 * Apple / Xiaomi-style restrained 1.0x Cinema Typography Layer:
 * ONE crisp poetic title line per act.
 */
export function CinemaTypographyLayer({
  overlay,
  showCaptions = true,
}: {
  overlay: DirectorFrameOverlay;
  showCaptions?: boolean;
}) {
  const captionOverLight =
    overlay.backdropMode === 'light-surface' ||
    (overlay.backdropMode === 'scenic-gallery' && isLightScenic(overlay.scenic));

  return (
    <div className="pointer-events-none absolute inset-0 overflow-hidden select-none">
      {overlay.introLogoAlpha > 0.01 && (
        <div
          className="absolute inset-0 flex flex-col items-center justify-center"
          style={{ opacity: overlay.introLogoAlpha }}
        >
          <BrandLogo size={48} className="text-[#F5F5F7]" />
          <div className="mt-4 text-[26px] font-medium tracking-[-0.03em] text-[#F5F5F7]">
            PathPilot
          </div>
        </div>
      )}

      {overlay.outroCardAlpha > 0.01 && (
        <div
          className="absolute inset-0 flex flex-col items-center justify-center bg-black/86 backdrop-blur-sm"
          style={{ opacity: overlay.outroCardAlpha }}
        >
          <BrandLogo size={42} className="text-[#F5F5F7]" />
          <div className="mt-4 text-[26px] font-medium tracking-[-0.03em] text-[#F5F5F7]">
            PathPilot
          </div>
        </div>
      )}

      {showCaptions &&
        overlay.introLogoAlpha < 0.05 &&
        overlay.outroCardAlpha < 0.05 &&
        overlay.actFade > 0.01 && (
          <div
            className="absolute left-9 bottom-10"
            style={{
              opacity: overlay.actFade,
              transform: `translateY(${(1 - overlay.actFade) * 6}px)`,
            }}
          >
            <div
              className="text-[22px] font-medium tracking-[-0.025em] transition-colors duration-300"
              style={{
                color: captionOverLight ? '#1D1D1F' : '#F5F5F7',
              }}
            >
              {overlay.captionText}
            </div>
          </div>
        )}
    </div>
  );
}

/** Pure, iconic [ 左 | 底 | 右 ] switcher pill centered gently in Act 6 (replaces clunky 4-row tray box) */
function MinimalDockPillSwitch({ selected }: { selected: DockEdge }) {
  const opts: Array<{ id: DockEdge; label: string }> = [
    { id: 'left', label: '左' },
    { id: 'bottom', label: '底' },
    { id: 'right', label: '右' },
  ];
  return (
    <div className="absolute left-1/2 top-[48%] -translate-x-1/2 -translate-y-1/2">
      <div className="inline-flex items-center gap-1 rounded-full border border-white/[0.14] bg-[#12151E]/82 p-1.5 shadow-[0_24px_60px_-16px_rgba(0,0,0,0.85)] backdrop-blur-2xl">
        {opts.map((opt) => {
          const active = selected === opt.id;
          return (
            <span
              key={opt.id}
              className="rounded-full px-5 py-1.5 text-[13px] font-medium transition-all duration-300"
              style={{
                backgroundColor: active ? '#F5F5F7' : 'transparent',
                color: active ? '#0A0C11' : 'rgba(245, 245, 247, 0.5)',
              }}
            >
              {opt.label}
            </span>
          );
        })}
      </div>
    </div>
  );
}

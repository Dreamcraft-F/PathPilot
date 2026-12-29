import { useEffect } from 'react';
import { ArrowDown, ArrowRight, Download } from 'lucide-react';
import { ClusterShowcaseDemo } from '../components/ClusterShowcaseDemo';
import { HeroTheater } from '../components/HeroTheater';
import { KeyboardShowcaseDemo } from '../components/KeyboardShowcaseDemo';
import { OrbShowcaseDemo } from '../components/OrbShowcaseDemo';
import { RefractionSplitDemo } from '../components/RefractionSplitDemo';

const DOWNLOAD_URL =
  'https://github.com/Dreamcraft-F/PathPilot/releases/latest/download/PathPilot-win-x64.zip';

// Module-level guard: auto-scroll into stage happens AT MOST once per initial arrival.
// If the user scrolls manually, clicks download, or returns from below/guide, it NEVER hijacks scroll.
let autoScrollConsumed = false;

interface HomePageProps {
  siteDark: boolean;
  onOpenGuide: () => void;
  stageRestartSignal: number;
  onRequestRestartStage: () => void;
}

export function HomePage({
  siteDark,
  onOpenGuide,
  stageRestartSignal,
  onRequestRestartStage,
}: HomePageProps) {
  useEffect(() => {
    if (autoScrollConsumed || window.scrollY > 36) {
      autoScrollConsumed = true;
      return;
    }

    let timerId: number | null = null;

    const cancelAutoScroll = () => {
      autoScrollConsumed = true;
      if (timerId !== null) {
        window.clearTimeout(timerId);
        timerId = null;
      }
    };

    const onScroll = () => {
      if (window.scrollY > 24) cancelAutoScroll();
    };

    window.addEventListener('wheel', cancelAutoScroll, { passive: true, once: true });
    window.addEventListener('touchstart', cancelAutoScroll, { passive: true, once: true });
    window.addEventListener('pointerdown', cancelAutoScroll, { passive: true, once: true });
    window.addEventListener('keydown', cancelAutoScroll, { passive: true, once: true });
    window.addEventListener('scroll', onScroll, { passive: true });

    timerId = window.setTimeout(() => {
      if (!autoScrollConsumed && window.scrollY <= 24) {
        autoScrollConsumed = true;
        onRequestRestartStage();
        document.getElementById('stage')?.scrollIntoView({ behavior: 'smooth' });
      }
    }, 4500);

    return () => {
      if (timerId !== null) window.clearTimeout(timerId);
      window.removeEventListener('wheel', cancelAutoScroll);
      window.removeEventListener('touchstart', cancelAutoScroll);
      window.removeEventListener('pointerdown', cancelAutoScroll);
      window.removeEventListener('keydown', cancelAutoScroll);
      window.removeEventListener('scroll', onScroll);
    };
  }, [onRequestRestartStage]);

  const handleWatchDemo = () => {
    autoScrollConsumed = true;
    onRequestRestartStage();
    document.getElementById('stage')?.scrollIntoView({ behavior: 'smooth' });
  };

  return (
    <main className="relative overflow-x-clip">
      {/* ====================================================================
          CHAPTER 0: FLAGSHIP FULL-BREATH HERO
          Instantly explains what PathPilot does while preserving generous negative space.
         ==================================================================== */}
      <section className="relative flex min-h-[calc(100vh-52px)] flex-col items-center justify-center px-8 py-24 text-center">
        <div
          aria-hidden="true"
          className="pointer-events-none absolute inset-x-0 top-0 h-[520px]"
          style={{
            background: siteDark
              ? 'radial-gradient(55% 60% at 50% 25%, rgba(255, 255, 255, 0.055) 0%, transparent 72%)'
              : 'radial-gradient(55% 60% at 50% 25%, rgba(0, 0, 0, 0.03) 0%, transparent 72%)',
          }}
        />

        <div className="relative mx-auto max-w-[820px]">
          <div className="text-[14px] font-medium tracking-[0.14em] text-[var(--text-secondary)]">
            PathPilot
          </div>

          <h1 className="mt-4 text-[38px] font-semibold leading-[1.14] tracking-[-0.038em] text-[var(--text-primary)] sm:text-[58px]">
            无感记录路径，融于屏幕边缘
          </h1>

          <p className="mt-6 text-[17px] leading-[1.6] text-[var(--text-secondary)] sm:text-[20px]">
            Windows 桌面隐形路径导航。无窗口，不抢焦点，一触即达。
          </p>

          <div className="mt-11 flex flex-wrap items-center justify-center gap-5">
            <a
              href={DOWNLOAD_URL}
              onClick={() => {
                autoScrollConsumed = true;
              }}
              className="inline-flex items-center gap-2 rounded-full px-7 py-3.5 text-[14.5px] font-medium transition-opacity hover:opacity-88"
              style={{
                backgroundColor: 'var(--btn-bg)',
                color: 'var(--btn-text)',
              }}
            >
              <Download className="h-4 w-4" strokeWidth={1.9} />
              <span>免费下载</span>
            </a>

            <button
              type="button"
              onClick={handleWatchDemo}
              className="inline-flex cursor-pointer items-center gap-1.5 px-3 py-3 text-[14.5px] text-[var(--text-secondary)] transition-colors hover:text-[var(--text-primary)]"
            >
              <span>观看演示</span>
              <ArrowDown className="h-4 w-4 opacity-70" />
            </button>
          </div>
        </div>
      </section>

      {/* ====================================================================
          CHAPTER 1: DEDICATED CINEMA STAGE & INTERACTIVE PLAYGROUND
         ==================================================================== */}
      <section
        id="stage"
        className="scroll-mt-14 py-16 sm:py-24"
        style={{ backgroundColor: 'var(--bg-surface)' }}
      >
        <div className="mx-auto max-w-[1120px] px-8">
          <HeroTheater siteDark={siteDark} restartSignal={stageRestartSignal} />
        </div>
      </section>

      {/* ====================================================================
          EXHIBIT 1: 随光而变 — Vivid Expressive Prismatic Refraction
         ==================================================================== */}
      <section id="refraction" className="scroll-mt-16 py-28 sm:py-36">
        <div className="mx-auto grid max-w-[1120px] items-center gap-14 px-8 lg:grid-cols-12">
          <div className="lg:col-span-4">
            <h2 className="text-[32px] font-semibold leading-[1.18] tracking-[-0.03em] text-[var(--text-primary)] sm:text-[42px]">
              随光而变
            </h2>
            <p className="mt-5 text-[16px] leading-[1.7] text-[var(--text-secondary)]">
              实时折射屏幕边缘的每一寸色彩，休眠时完全隐于无形。
            </p>
          </div>

          <div className="lg:col-span-8">
            <RefractionSplitDemo />
          </div>
        </div>
      </section>

      {/* ====================================================================
          EXHIBIT 2: 汇丝成脉 — Live C¹ Filament Ingestion Exhibit (Alternating Left Visual)
         ==================================================================== */}
      <section
        id="cluster"
        className="scroll-mt-16 py-28 sm:py-36"
        style={{ backgroundColor: 'var(--bg-surface)' }}
      >
        <div className="mx-auto grid max-w-[1120px] items-center gap-14 px-8 lg:grid-cols-12">
          <div className="order-2 lg:order-1 lg:col-span-8">
            <ClusterShowcaseDemo siteDark={siteDark} />
          </div>

          <div className="order-1 lg:order-2 lg:col-span-4">
            <h2 className="text-[32px] font-semibold leading-[1.18] tracking-[-0.03em] text-[var(--text-primary)] sm:text-[42px]">
              汇丝成脉
            </h2>
            <p className="mt-5 text-[16px] leading-[1.7] text-[var(--text-secondary)]">
              路过不刷屏，同工作区目录自动收敛为流动光丝。
            </p>
          </div>
        </div>
      </section>

      {/* ====================================================================
          EXHIBIT 3: 手不离键 — Instant Search, Inline Terminal & Favorite-Safe Clear
         ==================================================================== */}
      <section id="keyboard" className="scroll-mt-16 py-28 sm:py-36">
        <div className="mx-auto grid max-w-[1120px] items-center gap-14 px-8 lg:grid-cols-12">
          <div className="lg:col-span-4">
            <h2 className="text-[32px] font-semibold leading-[1.18] tracking-[-0.03em] text-[var(--text-primary)] sm:text-[42px]">
              手不离键
            </h2>
            <p className="mt-5 text-[16px] leading-[1.7] text-[var(--text-secondary)]">
              拼音直搜、原地起终端，一键清净且守护收藏。
            </p>
          </div>

          <div className="lg:col-span-8">
            <KeyboardShowcaseDemo siteDark={siteDark} />
          </div>
        </div>
      </section>

      {/* ====================================================================
          EXHIBIT 4: 在场星环 — Live Explorer Lifecycle, Instant Close & Sweep Clean
         ==================================================================== */}
      <section
        id="orb"
        className="scroll-mt-16 py-28 sm:py-36"
        style={{ backgroundColor: 'var(--bg-surface)' }}
      >
        <div className="mx-auto grid max-w-[1120px] items-center gap-14 px-8 lg:grid-cols-12">
          <div className="order-2 lg:order-1 lg:col-span-8">
            <OrbShowcaseDemo siteDark={siteDark} />
          </div>

          <div className="order-1 lg:order-2 lg:col-span-4">
            <h2 className="text-[32px] font-semibold leading-[1.18] tracking-[-0.03em] text-[var(--text-primary)] sm:text-[42px]">
              在场星环
            </h2>
            <p className="mt-5 text-[16px] leading-[1.7] text-[var(--text-secondary)]">
              透视桌面已开资源管理器，一触精准秒关，亦支持双星并排。
            </p>
          </div>
        </div>
      </section>

      {/* ====================================================================
          CHAPTER 4: MONUMENTAL NUMBERS + THREE QUIET PILLARS
         ==================================================================== */}
      <section id="gestures" className="scroll-mt-16 py-28 sm:py-36">
        <div className="mx-auto max-w-[1120px] px-8">
          <div className="grid gap-12 sm:grid-cols-3">
            <div>
              <div
                className="text-[44px] font-semibold leading-none tracking-[-0.03em] sm:text-[56px]"
                style={{ color: 'var(--accent-gold)' }}
              >
                5.84<span className="ml-1 text-[22px] font-normal sm:text-[26px]">MB</span>
              </div>
              <div className="mt-3 text-[15px] text-[var(--text-secondary)]">绿色便携</div>
            </div>

            <div>
              <div
                className="text-[44px] font-semibold leading-none tracking-[-0.03em] sm:text-[56px]"
                style={{ color: 'var(--accent-gold)' }}
              >
                ~40<span className="ml-1 text-[22px] font-normal sm:text-[26px]">MB</span>
              </div>
              <div className="mt-3 text-[15px] text-[var(--text-secondary)]">常驻内存</div>
            </div>

            <div>
              <div
                className="text-[44px] font-semibold leading-none tracking-[-0.03em] sm:text-[56px]"
                style={{ color: 'var(--accent-gold)' }}
              >
                0<span className="ml-1.5 text-[22px] font-normal sm:text-[26px]">延迟</span>
              </div>
              <div className="mt-3 text-[15px] text-[var(--text-secondary)]">开机就绪</div>
            </div>
          </div>

          <div className="my-20 h-[1px] w-full" style={{ background: 'var(--border-hairline)' }} />

          <div className="grid gap-12 sm:grid-cols-3">
            <div>
              <h3 className="text-[20px] font-medium tracking-[-0.02em] text-[var(--text-primary)]">
                光波记忆
              </h3>
              <p className="mt-3 text-[15px] leading-[1.7] text-[var(--text-secondary)]">
                同工作区路径收敛为流动丝脉，三边停靠轻拖归档。
              </p>
            </div>

            <div>
              <h3 className="text-[20px] font-medium tracking-[-0.02em] text-[var(--text-primary)]">
                在场星环
              </h3>
              <p className="mt-3 text-[15px] leading-[1.7] text-[var(--text-secondary)]">
                3D 星环透视已开资源管理器，一触秒关清场，亦可双星并排。
              </p>
            </div>

            <div>
              <h3 className="text-[20px] font-medium tracking-[-0.02em] text-[var(--text-primary)]">
                按需组装
              </h3>
              <p className="mt-3 text-[15px] leading-[1.7] text-[var(--text-secondary)]">
                光波与星环独立开关，拼音盲打与原地终端不离键盘。
              </p>
            </div>
          </div>
        </div>
      </section>

      {/* ====================================================================
          CHAPTER 5: PURE MINIMALIST DOWNLOAD FINALE
         ==================================================================== */}
      <section
        id="download"
        className="scroll-mt-16 py-32 sm:py-44"
        style={{ backgroundColor: 'var(--bg-surface)' }}
      >
        <div className="mx-auto max-w-[680px] px-8 text-center">
          <h2 className="text-[36px] font-semibold leading-[1.15] tracking-[-0.035em] text-[var(--text-primary)] sm:text-[50px]">
            解压即用，不留痕迹。
          </h2>

          <p className="mt-5 text-[16px] text-[var(--text-secondary)] sm:text-[18px]">
            适用于 Windows 11，随时一键卸载还原。
          </p>

          <div className="mt-10 flex flex-col items-center gap-5">
            <a
              href={DOWNLOAD_URL}
              className="inline-flex items-center gap-2.5 rounded-full px-8 py-3.5 text-[15px] font-medium transition-opacity hover:opacity-88"
              style={{
                backgroundColor: 'var(--btn-bg)',
                color: 'var(--btn-text)',
              }}
            >
              <Download className="h-4 w-4" strokeWidth={1.9} />
              <span>下载 Windows 版</span>
            </a>

            <button
              type="button"
              onClick={onOpenGuide}
              className="inline-flex cursor-pointer items-center gap-1.5 text-[14px] text-[var(--text-secondary)] transition-colors hover:text-[var(--text-primary)]"
            >
              <span>查看完整使用指南</span>
              <ArrowRight className="h-3.5 w-3.5" />
            </button>
          </div>
        </div>
      </section>
    </main>
  );
}

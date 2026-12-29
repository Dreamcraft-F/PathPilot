import { useEffect, useState } from 'react';
import { Moon, Sun } from 'lucide-react';
import { BrandLogo } from './components/BrandLogo';
import { BrowserEdgeWave } from './components/BrowserEdgeWave';
import { CinemaPage } from './pages/CinemaPage';
import { GuidePage } from './pages/GuidePage';
import { HomePage } from './pages/HomePage';

type RouteView = 'home' | 'guide' | 'cinema';

function isGuideHash(hash: string) {
  return hash === '#/guide' || hash.startsWith('#/guide/');
}

function resolveRoute(): RouteView {
  const path = window.location.pathname.replace(/\/+$/, '') || '/';
  const hash = window.location.hash.replace(/\/+$/, '');
  if (hash === '#/cinema' || path.endsWith('/cinema')) return 'cinema';
  if (isGuideHash(hash) || path.endsWith('/guide')) return 'guide';
  return 'home';
}

export function App() {
  const [route, setRoute] = useState<RouteView>(() => resolveRoute());
  const [isDark, setIsDark] = useState(true);
  // Incremented ONLY on initial auto-scroll into stage OR explicit "演示 / 观看演示" button clicks
  const [stageRestartSignal, setStageRestartSignal] = useState(0);

  useEffect(() => {
    const html = document.documentElement;
    if (isDark) {
      html.classList.add('dark');
      html.classList.remove('light');
    } else {
      html.classList.add('light');
      html.classList.remove('dark');
    }
  }, [isDark]);

  useEffect(() => {
    const onPop = () => setRoute(resolveRoute());
    window.addEventListener('popstate', onPop);
    window.addEventListener('hashchange', onPop);
    return () => {
      window.removeEventListener('popstate', onPop);
      window.removeEventListener('hashchange', onPop);
    };
  }, []);

  const navigate = (next: RouteView, sectionId?: string, restartStage = false) => {
    // Use hash routing when deployed under a subpath (e.g. GitHub Pages /PathPilot/) so refresh never 404s
    const isSubpathHost =
      window.location.pathname !== '/' &&
      window.location.pathname !== '/guide' &&
      window.location.pathname !== '/cinema';
    if (isSubpathHost) {
      const targetHash = next === 'home' ? '' : `#/${next}`;
      if (window.location.hash !== targetHash) {
        window.history.pushState({}, '', `${window.location.pathname}${targetHash}`);
      }
    } else {
      const targetPath = next === 'home' ? '/' : `/${next}`;
      if (window.location.pathname !== targetPath || window.location.hash) {
        window.history.pushState({}, '', targetPath);
      }
    }
    setRoute(next);
    if (restartStage) {
      setStageRestartSignal((n) => n + 1);
    }
    // Back/Forward may restore a guide section before this navigation's deferred scroll runs.
    const destination = window.location.href;
    if (sectionId) {
      setTimeout(() => {
        if (window.location.href !== destination) return;
        document.getElementById(sectionId)?.scrollIntoView({ behavior: 'smooth' });
      }, 40);
    } else {
      requestAnimationFrame(() => {
        if (window.location.href !== destination) return;
        window.scrollTo({ top: 0, left: 0, behavior: 'instant' as ScrollBehavior });
        document.documentElement.scrollTop = 0;
      });
    }
  };

  const handleEdgeAnchor = (anchorId: string) => {
    if (anchorId === 'guide') {
      navigate('guide');
      return;
    }
    if (anchorId === 'theater') {
      navigate('home', 'stage', true);
      return;
    }
    navigate('home', anchorId);
  };

  if (route === 'cinema') {
    return <CinemaPage />;
  }

  return (
    <div className="min-h-screen" style={{ backgroundColor: 'var(--bg-canvas)', color: 'var(--text-primary)' }}>
      {/* Apple/Xiaomi-grade Quiet 52px Navigation */}
      <header
        className="sticky top-0 z-40 border-b hairline backdrop-blur-2xl"
        style={{
          backgroundColor: isDark ? 'rgba(0, 0, 0, 0.78)' : 'rgba(255, 255, 255, 0.84)',
        }}
      >
        <div className="mx-auto flex h-[52px] max-w-[1120px] items-center justify-between px-8">
          <button
            type="button"
            onClick={() => navigate('home')}
            className="flex cursor-pointer items-center gap-2.5 text-[var(--text-primary)]"
          >
            <BrandLogo size={20} />
            <span className="text-[14.5px] font-medium tracking-[-0.015em]">PathPilot</span>
          </button>

          <nav className="flex items-center gap-6">
            <button
              type="button"
              onClick={() => navigate('home', 'stage', true)}
              className="hidden cursor-pointer text-[13px] text-[var(--text-secondary)] transition-colors hover:text-[var(--text-primary)] sm:inline-block"
            >
              演示
            </button>
            <button
              type="button"
              onClick={() => navigate('home', 'refraction')}
              className="hidden cursor-pointer text-[13px] text-[var(--text-secondary)] transition-colors hover:text-[var(--text-primary)] sm:inline-block"
            >
              特性
            </button>
            <button
              type="button"
              onClick={() => navigate('guide')}
              className={`cursor-pointer text-[13px] transition-colors ${
                route === 'guide'
                  ? 'font-medium text-[var(--text-primary)]'
                  : 'text-[var(--text-secondary)] hover:text-[var(--text-primary)]'
              }`}
            >
              使用指南
            </button>
            <button
              type="button"
              onClick={() => navigate('home', 'download')}
              className="cursor-pointer text-[13px] text-[var(--text-secondary)] transition-colors hover:text-[var(--text-primary)]"
            >
              下载
            </button>

            <button
              type="button"
              onClick={() => setIsDark((d) => !d)}
              aria-label={isDark ? '切换至浅色模式' : '切换至深色模式'}
              title={isDark ? '切换至浅色模式' : '切换至深色模式'}
              className="inline-flex h-7 w-7 cursor-pointer items-center justify-center rounded-full text-[var(--text-secondary)] transition-colors hover:bg-[var(--bg-subtle)] hover:text-[var(--text-primary)]"
            >
              {isDark ? <Sun className="h-3.5 w-3.5" strokeWidth={1.75} /> : <Moon className="h-3.5 w-3.5" strokeWidth={1.75} />}
            </button>
          </nav>
        </div>
      </header>

      {route === 'home' && <BrowserEdgeWave isDark={isDark} onSelectAnchor={handleEdgeAnchor} />}

      {route === 'guide' ? (
        <GuidePage onBackHome={() => navigate('home')} hashRoute={isGuideHash(window.location.hash)} />
      ) : (
        <HomePage
          siteDark={isDark}
          onOpenGuide={() => navigate('guide')}
          stageRestartSignal={stageRestartSignal}
          onRequestRestartStage={() => setStageRestartSignal((n) => n + 1)}
        />
      )}

      <footer className="border-t hairline">
        <div className="mx-auto flex max-w-[1120px] flex-wrap items-center justify-between gap-4 px-8 py-9 text-[12.5px] text-[var(--text-secondary)]">
          <div className="flex items-center gap-2.5">
            <BrandLogo size={15} />
            <span>PathPilot</span>
          </div>
          <div className="flex items-center gap-7">
            <button
              type="button"
              onClick={() => navigate('guide')}
              className="cursor-pointer transition-colors hover:text-[var(--text-primary)]"
            >
              使用指南
            </button>
            <a
              href="https://github.com/Dreamcraft-F/PathPilot"
              target="_blank"
              rel="noreferrer"
              className="transition-colors hover:text-[var(--text-primary)]"
            >
              GitHub
            </a>
          </div>
        </div>
      </footer>
    </div>
  );
}

export default App;

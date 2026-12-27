export type DockEdge = 'right' | 'left' | 'bottom';

export interface RGBA {
  r: number;
  g: number;
  b: number;
  a: number; // 0..255 matching SkiaSharp SKColor
}

export interface WavePalette {
  line0: RGBA;
  line1: RGBA;
  line2: RGBA;
  glow: RGBA;
  accent: RGBA;
  sub: RGBA;
  muted: RGBA;
  stem: RGBA;
  favorite: RGBA;
  auraBase: RGBA;
}

export interface PathBranch {
  id: string;
  fullPath: string;
  relativeParts: string[];
  timeLabel: string;
  isRootSelf?: boolean;
}

export interface WaveNode {
  key: string;
  label: string;
  rootPath: string;
  rootParts: string[];
  isFavorite: boolean;
  isMissing?: boolean;
  branches: PathBranch[];
}

export interface AdaptiveBackdrop {
  seg0: RGBA[];
  seg1: RGBA[];
  glow: RGBA[];
  averageLuminance: number;
}

export interface ParsedShellCommand {
  kind: 'wt' | 'pwsh' | 'powershell' | 'cmd';
  displayName: string;
  runAsAdmin: boolean;
}

export interface ParsedWaveQuery {
  filterQuery: string;
  shellCommand: ParsedShellCommand | null;
  useHoveredAnchor: boolean;
  builtInClear: boolean;
}

export interface WaveConfirmResult {
  path: string | null;
  shellCommand: ParsedShellCommand | null;
  builtInClear: boolean;
}

import type { RGBA, WavePalette } from './types';

export const MOON_SILVER_DARK: WavePalette = {
  line0:    { r: 244, g: 247, b: 252, a: 205 },
  line1:    { r: 203, g: 213, b: 225, a: 96 },
  line2:    { r: 148, g: 163, b: 184, a: 48 },
  glow:     { r: 226, g: 232, b: 240, a: 86 },
  accent:   { r: 248, g: 250, b: 252, a: 255 },
  sub:      { r: 226, g: 232, b: 240, a: 198 },
  muted:    { r: 203, g: 213, b: 225, a: 138 },
  stem:     { r: 226, g: 232, b: 240, a: 72 },
  favorite: { r: 251, g: 191, b: 36,  a: 255 },
  auraBase: { r: 9,   g: 10,  b: 13,  a: 255 },
};

export const MOON_SILVER_LIGHT: WavePalette = {
  line0:    { r: 71,  g: 85,  b: 105, a: 152 },
  line1:    { r: 100, g: 116, b: 139, a: 76 },
  line2:    { r: 148, g: 163, b: 184, a: 38 },
  glow:     { r: 100, g: 116, b: 139, a: 34 },
  accent:   { r: 15,  g: 23,  b: 42,  a: 255 },
  sub:      { r: 30,  g: 41,  b: 59,  a: 204 },
  muted:    { r: 71,  g: 85,  b: 105, a: 146 },
  stem:     { r: 51,  g: 65,  b: 85,  a: 62 },
  favorite: { r: 217, g: 119, b: 6,   a: 255 },
  auraBase: { r: 248, g: 248, b: 246, a: 255 },
};

export function lerpColor(a: RGBA, b: RGBA, t: number): RGBA {
  return {
    r: a.r + (b.r - a.r) * t,
    g: a.g + (b.g - a.g) * t,
    b: a.b + (b.b - a.b) * t,
    a: a.a + (b.a - a.a) * t,
  };
}

export function lerpPalette(light: WavePalette, dark: WavePalette, t: number): WavePalette {
  const k = Math.max(0, Math.min(1, t));
  if (k <= 0.001) return light;
  if (k >= 0.999) return dark;
  return {
    line0: lerpColor(light.line0, dark.line0, k),
    line1: lerpColor(light.line1, dark.line1, k),
    line2: lerpColor(light.line2, dark.line2, k),
    glow: lerpColor(light.glow, dark.glow, k),
    accent: lerpColor(light.accent, dark.accent, k),
    sub: lerpColor(light.sub, dark.sub, k),
    muted: lerpColor(light.muted, dark.muted, k),
    stem: lerpColor(light.stem, dark.stem, k),
    favorite: lerpColor(light.favorite, dark.favorite, k),
    auraBase: lerpColor(light.auraBase, dark.auraBase, k),
  };
}

export function withAlpha(c: RGBA, alpha255: number): RGBA {
  return { r: c.r, g: c.g, b: c.b, a: Math.max(0, Math.min(255, alpha255)) };
}

export function withAlphaFactor(c: RGBA, factor: number): RGBA {
  return { r: c.r, g: c.g, b: c.b, a: Math.max(0, Math.min(255, c.a * factor)) };
}

export function toCss(c: RGBA): string {
  return `rgba(${Math.round(c.r)}, ${Math.round(c.g)}, ${Math.round(c.b)}, ${(c.a / 255).toFixed(4)})`;
}

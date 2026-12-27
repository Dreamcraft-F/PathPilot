import type { AdaptiveBackdrop, RGBA } from './types';

export const SEGMENT_COUNT = 7;

function smoothStep(edge0: number, edge1: number, x: number): number {
  const t = Math.max(0, Math.min(1, (x - edge0) / (edge1 - edge0)));
  return t * t * (3 - 2 * t);
}

function rgbToHsl(r: number, g: number, b: number): [number, number, number] {
  const max = Math.max(r, g, b);
  const min = Math.min(r, g, b);
  const l = (max + min) * 0.5;
  const d = max - min;
  if (d < 0.0001) return [0, 0, l];
  const s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
  let h = 0;
  if (max === r) h = ((g - b) / d + (g < b ? 6 : 0)) / 6;
  else if (max === g) h = ((b - r) / d + 2) / 6;
  else h = ((r - g) / d + 4) / 6;
  return [h, s, l];
}

function hueToRgb(p: number, q: number, t: number): number {
  let tt = t;
  if (tt < 0) tt += 1;
  if (tt > 1) tt -= 1;
  if (tt < 1 / 6) return p + (q - p) * 6 * tt;
  if (tt < 0.5) return q;
  if (tt < 2 / 3) return p + (q - p) * (2 / 3 - tt) * 6;
  return p;
}

function hslToRgb(h: number, s: number, l: number): [number, number, number] {
  if (s < 0.0001) {
    const v = Math.max(0, Math.min(255, Math.round(l * 255)));
    return [v, v, v];
  }
  const q = l < 0.5 ? l * (1 + s) : l + s - l * s;
  const p = 2 * l - q;
  return [
    Math.max(0, Math.min(255, Math.round(hueToRgb(p, q, h + 1 / 3) * 255))),
    Math.max(0, Math.min(255, Math.round(hueToRgb(p, q, h) * 255))),
    Math.max(0, Math.min(255, Math.round(hueToRgb(p, q, h - 1 / 3) * 255))),
  ];
}

/**
 * Showcase-calibrated 7-segment optical refraction:
 * Preserves the exact hue-refracting + opposing-lightness spirit of BackdropLuminanceSampler.cs,
 * while opening up chroma & dark-on-light contrast so the visual difference across bright, dark,
 * warm, and cool backdrops is unmistakably vivid and crystalline on screen.
 */
export function computeRefractedColors(r: number, g: number, b: number, expressive = false): {
  c0: RGBA;
  c1: RGBA;
  cg: RGBA;
  lum: number;
} {
  const lum = (0.299 * r + 0.587 * g + 0.114 * b) / 255;
  let [h, s] = rgbToHsl(r / 255, g / 255, b / 255);

  if (expressive) {
    // Expressive showcase mode: rich luminous tint over dark/colored surfaces, crisp deep ink over bright surfaces
    let refractedS: number;
    if (lum > 0.74 && s < 0.14) {
      // Bright porcelain/white -> deep slate-ink strand for unmistakable contrast
      h = 216 / 360;
      refractedS = 0.28;
    } else if (lum < 0.2 && s < 0.12) {
      // Pure obsidian -> crisp cool moon-silver
      h = 214 / 360;
      refractedS = 0.18;
    } else {
      // Vivid colored scene -> harmonize hue with refined jewel-like saturation
      refractedS = Math.min(Math.max(s * 0.85, 0.48), 0.78);
    }

    const darkWeight = 1 - smoothStep(0.46, 0.68, lum);
    // Over dark/colored scenes: bright luminous glass (L ~ 0.78..0.88)
    // Over bright daylight scenes: deep crisp ink (L ~ 0.22..0.28)
    const darkL = 0.76 + (1 - Math.max(0, Math.min(1, lum))) * 0.14;
    const lightL = 0.28 - Math.max(0, Math.min(0.28, lum - 0.7)) * 0.22;
    const refractedL = lightL + (darkL - lightL) * darkWeight;

    const alpha0 = Math.round(215 + 35 * darkWeight);
    const alpha1 = Math.round(115 + 35 * darkWeight);
    const alphaG = Math.round(62 + 88 * darkWeight);

    const [rr, gg, bb] = hslToRgb(h, refractedS, refractedL);
    return {
      c0: { r: rr, g: gg, b: bb, a: alpha0 },
      c1: { r: rr, g: gg, b: bb, a: alpha1 },
      cg: { r: rr, g: gg, b: bb, a: alphaG },
      lum,
    };
  }

  // Standard restrained real-app calibration
  let refractedS: number;
  if (lum > 0.78 && s < 0.1) {
    h = 210 / 360;
    refractedS = 0.26;
  } else if (lum < 0.25 && s < 0.1) {
    h = 212 / 360;
    refractedS = 0.16;
  } else {
    refractedS = Math.min(s * 0.62, 0.3);
  }

  const darkWeight = 1 - smoothStep(0.48, 0.7, lum);
  const darkL = 0.9 + (1 - Math.max(0, Math.min(1, lum))) * 0.07;
  const lightL = 0.36 - Math.max(0, Math.min(0.26, lum - 0.68)) * 0.18;
  const refractedL = lightL + (darkL - lightL) * darkWeight;

  const alpha0 = Math.round(190 + 48 * darkWeight);
  const alpha1 = Math.round(92 + 36 * darkWeight);
  const alphaG = Math.round(48 + 68 * darkWeight);

  const [rr, gg, bb] = hslToRgb(h, refractedS, refractedL);
  return {
    c0: { r: rr, g: gg, b: bb, a: alpha0 },
    c1: { r: rr, g: gg, b: bb, a: alpha1 },
    cg: { r: rr, g: gg, b: bb, a: alphaG },
    lum,
  };
}

function smoothColors(arr: RGBA[]): RGBA[] {
  return arr.map((_, i) => {
    const prev = arr[Math.max(0, i - 1)];
    const curr = arr[i];
    const next = arr[Math.min(arr.length - 1, i + 1)];
    return {
      r: Math.round((prev.r + curr.r * 2 + next.r) / 4),
      g: Math.round((prev.g + curr.g * 2 + next.g) / 4),
      b: Math.round((prev.b + curr.b * 2 + next.b) / 4),
      a: Math.round((prev.a + curr.a * 2 + next.a) / 4),
    };
  });
}

export function buildAdaptiveBackdrop(
  samplesRgb: Array<[number, number, number]>,
  expressive = false,
): AdaptiveBackdrop {
  const seg0: RGBA[] = [];
  const seg1: RGBA[] = [];
  const glow: RGBA[] = [];
  let lumSum = 0;

  for (let i = 0; i < SEGMENT_COUNT; i++) {
    const sample = samplesRgb[Math.min(i, samplesRgb.length - 1)] ?? [24, 28, 36];
    const { c0, c1, cg, lum } = computeRefractedColors(sample[0], sample[1], sample[2], expressive);
    seg0.push(c0);
    seg1.push(c1);
    glow.push(cg);
    lumSum += lum;
  }

  return {
    seg0: smoothColors(seg0),
    seg1: smoothColors(seg1),
    glow: smoothColors(glow),
    averageLuminance: lumSum / SEGMENT_COUNT,
  };
}

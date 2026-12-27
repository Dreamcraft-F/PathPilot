#!/usr/bin/env node
/**
 * High-speed deterministic code-driven demo video renderer for PathPilot.
 * Uses the exact same `/cinema?render=1` stage + Playwright virtual clock + parallel tabs + ffmpeg-static.
 *
 * Usage:
 *   npm run render:preview   -> 1280x720 @ 30fps (fast preview)
 *   npm run render:final     -> 1920x1080 @ 60fps (production master MP4)
 */

import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import ffmpegPath from 'ffmpeg-static';
import { chromium } from 'playwright';
import { createServer } from 'vite';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const rootDir = path.resolve(__dirname, '..');

const PRESETS = {
  preview: { cssW: 1280, cssH: 720, dpr: 1, fps: 30, crf: 21, x264Preset: 'veryfast', suffix: '720p30-preview' },
  final: { cssW: 1280, cssH: 720, dpr: 1.5, fps: 60, crf: 16, x264Preset: 'medium', suffix: '1080p60-master' },
};

function parseArgs() {
  const args = Object.fromEntries(
    process.argv.slice(2).map((a) => {
      const [k, v] = a.replace(/^--/, '').split('=');
      return [k, v ?? 'true'];
    }),
  );
  const presetName = args.preset === 'final' ? 'final' : 'preview';
  return {
    presetName,
    preset: PRESETS[presetName],
    startSec: args.start ? Number(args.start) : 0,
    endSec: args.end ? Number(args.end) : null,
    workers: args.workers ? Math.max(1, Number(args.workers)) : Math.min(4, Math.max(1, Math.floor(os.cpus().length / 4))),
    alsoWebm: args.webm === 'true',
  };
}

async function launchBrowser() {
  for (const channel of ['msedge', 'chrome', undefined]) {
    try {
      return await chromium.launch({ headless: true, ...(channel ? { channel } : {}) });
    } catch {
      // try next installed Chromium channel
    }
  }
  throw new Error('No Chromium/Edge/Chrome browser available. Run "npx playwright install chromium".');
}

async function renderSegment({ browser, url, preset, startFrame, endFrame, outPath, onProgress }) {
  const context = await browser.newContext({
    viewport: { width: preset.cssW, height: preset.cssH },
    deviceScaleFactor: preset.dpr,
  });
  const page = await context.newPage();

  const ffmpegArgs = [
    '-y',
    '-loglevel', 'error',
    '-f', 'image2pipe',
    '-vcodec', 'mjpeg',
    '-r', String(preset.fps),
    '-i', '-',
    '-c:v', 'libx264',
    '-pix_fmt', 'yuv420p',
    '-preset', preset.x264Preset,
    '-crf', String(preset.crf),
    '-movflags', '+faststart',
    outPath,
  ];

  const ffmpeg = spawn(ffmpegPath, ffmpegArgs, { stdio: ['pipe', 'ignore', 'inherit'] });
  const ffmpegDone = new Promise((resolve, reject) => {
    ffmpeg.on('close', (code) => (code === 0 ? resolve() : reject(new Error(`ffmpeg exited with code ${code}`))));
    ffmpeg.on('error', reject);
  });

  try {
    await page.goto(url, { waitUntil: 'networkidle' });
    await page.waitForFunction(() => window.__CINEMA_READY === true, { timeout: 20000 });

    for (let f = startFrame; f < endFrame; f++) {
      await page.evaluate(
        ([idx, fps]) => {
          window.__renderFrame(idx, fps);
        },
        [f, preset.fps],
      );
      const jpgBuffer = await page.screenshot({ type: 'jpeg', quality: 98 });
      const ok = ffmpeg.stdin.write(jpgBuffer);
      if (!ok) {
        await new Promise((r) => ffmpeg.stdin.once('drain', r));
      }
      onProgress();
    }

    ffmpeg.stdin.end();
    await ffmpegDone;
  } finally {
    await context.close();
  }
}

async function run() {
  const { presetName, preset, startSec, endSec, workers, alsoWebm } = parseArgs();

  if (!ffmpegPath || !fs.existsSync(ffmpegPath)) {
    throw new Error(
      `ffmpeg-static binary not found at "${ffmpegPath}". Run "node node_modules/ffmpeg-static/install.js" first.`,
    );
  }

  const outDir = path.join(rootDir, 'renders');
  fs.mkdirSync(outDir, { recursive: true });
  const mp4Path = path.join(outDir, `pathpilot-demo-${preset.suffix}.mp4`);

  const outW = Math.round(preset.cssW * preset.dpr);
  const outH = Math.round(preset.cssH * preset.dpr);
  console.log(`[cinema] Starting Vite server for ${presetName} (${outW}x${outH} @ ${preset.fps}fps, ${workers} workers)...`);

  const server = await createServer({
    root: rootDir,
    server: { host: '127.0.0.1', port: 4179, strictPort: false },
    logLevel: 'error',
  });
  await server.listen();
  const address = server.httpServer?.address();
  const port = typeof address === 'object' && address ? address.port : 4179;
  const url = `http://127.0.0.1:${port}/cinema?render=1`;

  const browser = await launchBrowser();

  try {
    // Probe duration quickly
    const probePage = await browser.newPage({ viewport: { width: preset.cssW, height: preset.cssH } });
    await probePage.goto(url, { waitUntil: 'networkidle' });
    await probePage.waitForFunction(() => window.__CINEMA_READY === true, { timeout: 15000 });
    const duration = await probePage.evaluate(() => window.__CINEMA_DURATION || 66);
    await probePage.close();

    const actualEnd = endSec !== null ? Math.min(duration, endSec) : duration;
    const startFrame = Math.max(0, Math.floor(startSec * preset.fps));
    const endFrame = Math.max(startFrame + 1, Math.floor(actualEnd * preset.fps));
    const totalFrames = endFrame - startFrame;

    const effectiveWorkers = totalFrames < 180 ? 1 : workers;
    console.log(`[cinema] Rendering frames ${startFrame}..${endFrame - 1} (${totalFrames} frames across ${effectiveWorkers} workers) -> ${mp4Path}`);

    const t0 = Date.now();
    let doneCount = 0;
    const reportProgress = () => {
      doneCount++;
      if (doneCount % Math.max(1, preset.fps) === 0 || doneCount === totalFrames) {
        const pct = ((doneCount / totalFrames) * 100).toFixed(1);
        const elapsed = ((Date.now() - t0) / 1000).toFixed(1);
        const fpsEff = (doneCount / Math.max(0.1, (Date.now() - t0) / 1000)).toFixed(1);
        process.stdout.write(`\r[cinema] ${doneCount}/${totalFrames} frames (${pct}%) · ${elapsed}s (${fpsEff} fps)`);
      }
    };

    if (effectiveWorkers === 1) {
      await renderSegment({ browser, url, preset, startFrame, endFrame, outPath: mp4Path, onProgress: reportProgress });
    } else {
      const tmpParts = [];
      const chunkSize = Math.ceil(totalFrames / effectiveWorkers);
      const tasks = [];

      for (let i = 0; i < effectiveWorkers; i++) {
        const s = startFrame + i * chunkSize;
        const e = Math.min(endFrame, s + chunkSize);
        if (s >= e) continue;
        const partPath = path.join(outDir, `.part-${presetName}-${i}.mp4`);
        tmpParts.push(partPath);
        tasks.push(
          renderSegment({ browser, url, preset, startFrame: s, endFrame: e, outPath: partPath, onProgress: reportProgress }),
        );
      }

      await Promise.all(tasks);
      process.stdout.write('\n');

      const concatListPath = path.join(outDir, `.concat-${presetName}.txt`);
      const listContent = tmpParts.map((p) => `file '${p.replace(/\\/g, '/').replace(/'/g, "'\\''")}'`).join('\n');
      fs.writeFileSync(concatListPath, listContent, 'utf8');

      console.log('[cinema] Concatenating segments losslessly...');
      await new Promise((resolve, reject) => {
        const proc = spawn(
          ffmpegPath,
          ['-y', '-loglevel', 'error', '-f', 'concat', '-safe', '0', '-i', concatListPath, '-c', 'copy', '-movflags', '+faststart', mp4Path],
          { stdio: 'inherit' },
        );
        proc.on('close', (c) => (c === 0 ? resolve() : reject(new Error(`concat failed with code ${c}`))));
        proc.on('error', reject);
      });

      fs.rmSync(concatListPath, { force: true });
      for (const p of tmpParts) fs.rmSync(p, { force: true });
    }

    const totalSec = ((Date.now() - t0) / 1000).toFixed(1);
    const sizeMb = (fs.statSync(mp4Path).size / (1024 * 1024)).toFixed(2);
    console.log(`\n[cinema] Done in ${totalSec}s: ${mp4Path} (${sizeMb} MB)`);

    if (alsoWebm) {
      const webmPath = mp4Path.replace(/\.mp4$/, '.webm');
      console.log(`[cinema] Transcoding WebM -> ${webmPath}`);
      await new Promise((resolve, reject) => {
        const proc = spawn(
          ffmpegPath,
          ['-y', '-loglevel', 'error', '-i', mp4Path, '-c:v', 'libvpx-vp9', '-crf', '26', '-b:v', '0', webmPath],
          { stdio: 'inherit' },
        );
        proc.on('close', (c) => (c === 0 ? resolve() : reject(new Error(`webm transcode failed: ${c}`))));
      });
    }
  } finally {
    await browser.close();
    await server.close();
  }
}

run().catch((err) => {
  console.error('\n[cinema] Render failed:', err);
  process.exit(1);
});

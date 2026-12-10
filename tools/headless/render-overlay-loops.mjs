// Renders a seamless 3-second loop of every built-in overlay for the Overlays page's moving previews (round 13).
// Uses the real Web/*.js over the gallery's navy-to-violet backdrop (same as render-overlays.mjs), with a cursor that
// glides along a closed curve so cursor overlays show how they react. The last frames crossfade into the first and
// the cursor path repeats exactly once per loop, so the loop has no visible jump.
//   node tools/headless/render-overlay-loops.mjs src/Wavelit.App/Assets/Overlays/Loops [width height] [style ...]
// Writes <outDir>/<style>.jpg: the frames stacked top to bottom (FRAMES x height tall), played at FPS by the app's
// LoopingThumbnail. A JPEG strip is about a third of the size of a GIF of the same loop (measured 2026-12-09:
// 1.5 MB vs 4.2 MB for all overlays; GIF's 256 colours band on glows and grain) and shows no banding.
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from './cdp.mjs';

export const FPS = 12, FRAMES = 36, FADE = 8;

const here = path.dirname(fileURLToPath(import.meta.url));
const [outDir, w = '320', h = '200', ...only] = process.argv.slice(2);
if (!outDir) { console.error('usage: render-overlay-loops.mjs <outDir> [width height] [style ...]'); process.exit(2); }
mkdirSync(outDir, { recursive: true });
const width = Number(w), height = Number(h);

const page = await open(path.join(here, 'harness.html'), { width, height });
try {
  const styles = only.length ? only : (await page.evaluate('window.WavelitInteractive.styles'));
  for (const style of styles) {
    if (style === 'off') continue;
    const data = await page.evaluate(`(() => {
      const W = ${width}, H = ${height}, style = ${JSON.stringify(style)};
      const FPS = ${FPS}, FRAMES = ${FRAMES}, FADE = ${FADE}, T0 = 23.7;
      let now = 0;   // seconds into the loop, set before every render
      // The cursor: a slow closed curve with exactly one turn per loop (period FRAMES / FPS).
      const at = (t) => {
        const a = (t / (FRAMES / FPS)) * Math.PI * 2;
        return [W * (0.5 + 0.26 * Math.sin(a)), H * (0.5 + 0.2 * Math.sin(2 * a))];
      };
      const trail = new Float32Array(64);
      window.WavelitPointer = {
        isActive: () => false,
        sample: (k, ch) => {
          const [cx, cy] = at(now);
          for (let i = 0; i < 16; i++) {
            const [px, py] = at(now - i * 0.035);
            trail[i * 4] = px * k;
            trail[i * 4 + 1] = (ch - py) * k;
            trail[i * 4 + 2] = i * 0.035;
            trail[i * 4 + 3] = i < 12 ? 0.75 : (16 - i) / 4 * 0.75;
          }
          return { pointer: [cx * k, (ch - cy) * k, 1, 0.5], click: [0, 0, 1e4, 0], trail, mouse: [cx * k, (ch - cy) * k, 0, 0] };
        },
      };
      const spectrum = new Float32Array(64).fill(0.55), peaks = new Float32Array(64).fill(0.7);
      window.WavelitAudio = { sample: () => ({ audio: [0.6, 0.5, 0.4, 0.55], beat: [0.5, 0.2, 120, 10], spectrum, peaks, centroid: 0.45, presence: 1, music: [0, 1, 0.5, 1] }), isActive: () => true };
      const host = document.createElement('div');
      host.style.cssText = 'position:absolute;left:0;top:0;width:' + W + 'px;height:' + H + 'px';
      document.body.appendChild(host);
      const view = () => ({ canvas: { width: W, height: H }, viewport: { x: 0, y: 0, width: W, height: H }, focus: { x: W / 2, y: H / 2, size: Math.min(W, H) } });
      const layer = window.WavelitInteractive.create(
        { style, amount: 0.5, size: 0.5, speed: 0.5, response: 'gentle', opacity: 1, color: 'auto' },
        host, () => 0, () => ({ fps: 60, scale: 1 }), view, () => ({ width: W, height: H }));
      const out = document.createElement('canvas');
      out.width = W; out.height = H;
      const ctx = out.getContext('2d');
      const backdrop = () => {
        const g = ctx.createLinearGradient(0, 0, W, H);
        g.addColorStop(0, 'rgb(27,31,60)');
        g.addColorStop(0.5, 'rgb(40,34,78)');
        g.addColorStop(1, 'rgb(60,41,73)');
        ctx.fillStyle = g;
        ctx.fillRect(0, 0, W, H);
      };
      // Render FRAMES + FADE frames: R[j] at time T0 + j / FPS.
      const rendered = [];
      for (let j = 0; j < FRAMES + FADE; j++) {
        now = j / FPS;
        backdrop();
        if (layer) {
          layer.runtime.time = T0 + now;
          layer.runtime.render(1 / FPS);
          ctx.drawImage(layer.runtime.canvas, 0, 0, W, H);
        }
        const c = document.createElement('canvas');
        c.width = W; c.height = H;
        c.getContext('2d').drawImage(out, 0, 0);
        rendered.push(c);
      }
      // Output k = R[k + FADE]; the last FADE frames blend towards R[k - (FRAMES - FADE)], one loop earlier, so
      // frame FRAMES-1 is almost R[FADE-1] and the next frame (k = 0) is R[FADE].
      const strip = document.createElement('canvas');
      strip.width = W; strip.height = H * FRAMES;
      const sctx = strip.getContext('2d');
      for (let k = 0; k < FRAMES; k++) {
        const a = k >= FRAMES - FADE ? (k - (FRAMES - FADE) + 1) / (FADE + 1) : 0;
        ctx.globalAlpha = 1;
        ctx.drawImage(rendered[k + FADE], 0, 0);
        if (a > 0) { ctx.globalAlpha = a; ctx.drawImage(rendered[k - (FRAMES - FADE)], 0, 0); ctx.globalAlpha = 1; }
        sctx.drawImage(out, 0, k * H);
      }
      if (layer) layer.dispose();
      host.remove();
      return strip.toDataURL('image/jpeg', 0.82);
    })()`);
    const file = path.join(outDir, style + '.jpg');
    writeFileSync(file, Buffer.from(data.split(',')[1], 'base64'));
    console.log('wrote', file);
  }
} finally {
  await page.close();
}

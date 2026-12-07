// Renders overlays with the real Web/*.js over the gallery's navy-to-violet backdrop and saves them as JPEGs.
// Used for the Overlays page thumbnails (320x200) and for side-by-side reviews at a larger size.
//   node tools/headless/render-overlays.mjs <outDir> [width height] [style ...]
// With no styles it renders every built-in overlay. A cursor with a short trail sits right of centre, as in the
// existing thumbnails; music is a steady demo signal so audio overlays have something to show.
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from './cdp.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const [outDir, w = '320', h = '200', ...only] = process.argv.slice(2);
if (!outDir) { console.error('usage: render-overlays.mjs <outDir> [width height] [style ...]'); process.exit(2); }
const width = Number(w), height = Number(h);
mkdirSync(outDir, { recursive: true });

const page = await open(path.join(here, 'harness.html'), { width, height });
try {
  const styles = only.length ? only : (await page.evaluate('window.WavelitInteractive.styles'));
  for (const style of styles) {
    const data = await page.evaluate(`(() => {
      const W = ${width}, H = ${height}, style = ${JSON.stringify(style)};
      const trail = new Float32Array(64);
      // Pointer stub: canvas units are window pixels here (k = 1 unless the layer renders smaller).
      window.WavelitPointer = {
        isActive: () => false,
        sample: (k, ch) => {
          const cx = W * 0.62, cy = H * 0.45;
          for (let i = 0; i < 16; i++) {
            trail[i * 4] = (cx - i * W * 0.018) * k;
            trail[i * 4 + 1] = (ch - (cy + Math.sin(i * 0.5) * H * 0.03)) * k;
            trail[i * 4 + 2] = i * 0.07;
            trail[i * 4 + 3] = i < 12 ? 0.7 : 0;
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
      const g = ctx.createLinearGradient(0, 0, W, H);
      g.addColorStop(0, 'rgb(27,31,60)');
      g.addColorStop(0.5, 'rgb(40,34,78)');
      g.addColorStop(1, 'rgb(60,41,73)');
      ctx.fillStyle = g;
      ctx.fillRect(0, 0, W, H);
      if (layer) {
        layer.runtime.time = 23.7;
        layer.runtime.render(1 / 60);
        ctx.drawImage(layer.runtime.canvas, 0, 0, W, H);
        layer.dispose();
      }
      host.remove();
      return out.toDataURL('image/jpeg', 0.9);
    })()`);
    const file = path.join(outDir, style + '.jpg');
    writeFileSync(file, Buffer.from(data.split(',')[1], 'base64'));
    console.log('wrote', file);
  }
} finally {
  await page.close();
}

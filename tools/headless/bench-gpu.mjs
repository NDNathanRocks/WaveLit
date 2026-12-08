// Real GPU cost on this PC's graphics card (headless Chrome, ANGLE D3D11): milliseconds of GPU time per frame for
// built-in wallpapers and overlays at a given render size, measured by pipelining many frames and syncing once.
//   node tools/headless/bench-gpu.mjs [--size 1440x810] [--frames 240] [--interact other-interact.js] item ...
// item = a built-in key (moonlake, aurora, ...) or overlay:<style> (overlay:fireflies). The cursor sits on the
// canvas with a moving trail and music plays, so every code path runs (the worst case).
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from './cdp.mjs';
import { loadBuiltIns } from './builtins.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const args = process.argv.slice(2);
const opt = (name, fallback) => { const i = args.indexOf(name); return i >= 0 ? args.splice(i, 2)[1] : fallback; };
const [W, H] = opt('--size', '1440x810').split('x').map(Number);
const FRAMES = Number(opt('--frames', '240'));
const alt = opt('--interact', null);
const items = args.length ? args : ['moonlake', 'overlay:fireflies'];
const { source } = loadBuiltIns();

const page = await open(path.join(here, 'harness.html'), { width: 320, height: 200, gpu: true });
try {
  const renderer = await page.evaluate(`(() => { const gl = document.createElement('canvas').getContext('webgl2');
    const d = gl.getExtension('WEBGL_debug_renderer_info'); return d ? gl.getParameter(d.UNMASKED_RENDERER_WEBGL) : gl.getParameter(gl.RENDERER); })()`);
  console.log(`GPU: ${renderer}\nsize ${W}x${H}, ${FRAMES} frames each\n`);
  if (alt) await page.evaluate(`(() => { ${readFileSync(alt, 'utf8')}; return true; })()`);
  for (const item of items) {
    const isOverlay = item.startsWith('overlay:');
    const code = isOverlay ? null : source(item);
    const ms = await page.evaluate(`(() => {
      const W = ${W}, H = ${H};
      const trail = new Float32Array(64);
      let tick = 0;
      window.WavelitPointer = { isActive: () => true, sample: () => {
        tick++;
        for (let i = 0; i < 16; i++) { trail[i * 4] = W * (0.3 + 0.02 * i) + tick; trail[i * 4 + 1] = H * 0.5; trail[i * 4 + 2] = i * 0.08; trail[i * 4 + 3] = 0.8; }
        return { pointer: [W * 0.55 + tick, H * 0.5, 1, 0.6], click: [W * 0.5, H * 0.5, 0.4, 1], trail, mouse: [W * 0.5, H * 0.5, 0, 0] };
      } };
      const sp = new Float32Array(64).fill(0.6);
      window.WavelitAudio = { sample: () => ({ audio: [0.6, 0.5, 0.4, 0.55], beat: [0.5, 0.2, 120, 10], spectrum: sp, peaks: sp, centroid: 0.5, presence: 1, music: [3, 1.5, 0.5, 1] }), isActive: () => true };
      const view = () => ({ canvas: { width: W, height: H }, viewport: { x: 0, y: 0, width: W, height: H }, focus: { x: W / 2, y: H / 2, size: Math.min(W, H) } });
      const opts = () => ({ fps: 60, scale: 1 });
      const px = () => ({ width: W, height: H });
      let rt, cleanup;
      if (${isOverlay}) {
        const host = document.createElement('div');
        document.body.appendChild(host);
        const layer = WavelitInteractive.create({ style: ${JSON.stringify(item.slice(8))}, amount: 0.55, size: 0.6, response: 'gentle', music: true },
          host, () => 0, opts, view, px);
        rt = layer.runtime;
        cleanup = () => { layer.dispose(); host.remove(); };
      } else {
        const c = document.createElement('canvas');
        rt = new WavelitShaderRuntime(c, { name: 'bench', passes: [{ type: 'image', code: ${JSON.stringify(code)}, inputs: [] }] }, opts, px, view, () => 0);
        cleanup = () => rt.dispose();
      }
      // Overlays are capped at 0.75 of the window in the app; here the size given is the size rendered.
      rt.canvas.width = W; rt.canvas.height = H;
      const gl = rt.gl, out = new Uint8Array(4);
      const sync = () => gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, out);
      for (let f = 0; f < 20; f++) { rt.time = f / 60; rt.render(1 / 60); }
      sync();
      let best = Infinity;
      for (let run = 0; run < 3; run++) {
        const t0 = performance.now();
        for (let f = 0; f < ${FRAMES}; f++) { rt.time = 10 + f / 60; rt.render(1 / 60); if (f % 30 === 29) gl.flush(); }
        sync();
        best = Math.min(best, (performance.now() - t0) / ${FRAMES});
      }
      cleanup();
      return Math.round(best * 1000) / 1000;
    })()`);
    console.log(`${item.padEnd(24)} ${ms.toFixed(3)} ms/frame`);
  }
} finally {
  await page.close();
}

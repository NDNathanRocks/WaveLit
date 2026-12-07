// Relative cost of every overlay: renders each at 640x360 in headless Chrome (SwiftShader, so CPU-bound; only the
// ratios mean anything) with the cursor busy, and prints ms per frame. With a second interact.js (for example an
// older version from git) it prints both side by side.
//   node tools/headless/bench-overlays.mjs [old-interact.js]
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from './cdp.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const versions = [['now', null]];
if (process.argv[2]) versions.push(['old', readFileSync(process.argv[2], 'utf8')]);
const W = 640, H = 360, FRAMES = 12;

const page = await open(path.join(here, 'harness.html'), { width: W, height: H });
const results = {};
try {
  const current = await page.evaluate('(() => { const i = window.WavelitInteractive; window.__now = i; return true; })()');
  for (const [label, source] of versions) {
    await page.evaluate(source ? `(() => { ${source}; return true; })()` : 'window.WavelitInteractive = window.__now, true');
    const styles = await page.evaluate('window.WavelitInteractive.styles');
    for (const style of styles) {
      const ms = await page.evaluate(`(() => {
        const W = ${W}, H = ${H};
        const trail = new Float32Array(64);
        for (let i = 0; i < 16; i++) { trail[i * 4] = W * (0.3 + 0.02 * i); trail[i * 4 + 1] = H * 0.5; trail[i * 4 + 2] = i * 0.08; trail[i * 4 + 3] = 0.8; }
        window.WavelitPointer = { isActive: () => false, sample: () => ({ pointer: [W * 0.55, H * 0.5, 1, 0.6], click: [W * 0.5, H * 0.5, 0.4, 1], trail, mouse: [0, 0, 0, 0] }) };
        const sp = new Float32Array(64).fill(0.6);
        window.WavelitAudio = { sample: () => ({ audio: [0.6, 0.5, 0.4, 0.55], beat: [0.5, 0.2, 120, 10], spectrum: sp, peaks: sp, centroid: 0.5, presence: 1, music: [3, 1.5, 0.5, 1] }), isActive: () => true };
        const host = document.createElement('div');
        document.body.appendChild(host);
        const view = () => ({ canvas: { width: W, height: H }, viewport: { x: 0, y: 0, width: W, height: H }, focus: { x: W / 2, y: H / 2, size: H } });
        const layer = window.WavelitInteractive.create({ style: ${JSON.stringify(style)}, amount: 0.6, response: 'gentle', music: true },
          host, () => 0, () => ({ fps: 60, scale: 1 }), view, () => ({ width: W, height: H }));
        // The runtime is not exposed by older versions: find it through the canvas the layer added.
        const rt = layer.runtime || null;
        if (!rt) { layer.dispose(); host.remove(); return null; }
        const gl = rt.gl, px = new Uint8Array(4);
        rt.time = 5; rt.render(1 / 60); gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, px);   // warm-up
        let ms = Infinity;   // best of three runs: SwiftShader shares the CPU with everything else
        for (let run = 0; run < 3; run++) {
          const t0 = performance.now();
          for (let f = 0; f < ${FRAMES}; f++) { rt.time = 5 + f / 60; rt.render(1 / 60); gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, px); }
          ms = Math.min(ms, (performance.now() - t0) / ${FRAMES});
        }
        layer.dispose(); host.remove();
        return Math.round(ms * 10) / 10;
      })()`);
      (results[style] ||= {})[label] = ms;
    }
  }
} finally {
  await page.close();
}
console.log('style'.padEnd(15), versions.map(v => v[0].padStart(8)).join(''), versions.length > 1 ? '   ratio' : '');
for (const [style, r] of Object.entries(results)) {
  const ratio = r.old ? (r.now / r.old).toFixed(2) + 'x' : '';
  console.log(style.padEnd(15), versions.map(v => String(r[v[0]] ?? '-').padStart(8)).join(''), ratio.padStart(8));
}

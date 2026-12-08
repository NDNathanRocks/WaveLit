// Does the cursor trail glide? Sweeps the cursor steadily for 1.5 s with the real pointer.js and, every frame, looks
// for trail points that vanished while still visible (strength x the overlays' 1.4 s envelope). Each one is a pop: a
// ripple, wake or push that disappears at once. With a second pointer.js (for example from git) it compares both.
//   node tools/headless/check-trail.mjs [old-pointer.js]
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from './cdp.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const versions = [['now', null]];
if (process.argv[2]) versions.push(['old', readFileSync(process.argv[2], 'utf8')]);
const page = await open(path.join(here, 'harness.html'), { width: 320, height: 200 });
let failed = false;
try {
  await page.evaluate('window.__nowPointer = window.WavelitPointer, true');
  for (const [label, source] of versions) {
    await page.evaluate(source ? `(() => { ${source}; return true; })()` : 'window.WavelitPointer = window.__nowPointer, true');
    const r = await page.evaluate(`(async () => {
      const P = window.WavelitPointer;
      P.reset();
      const env = (a) => { const s = (e0, e1, v) => { const t = Math.min(1, Math.max(0, (v - e0) / (e1 - e0))); return t * t * (3 - 2 * t); };
        return s(0, 0.15, a) * (1 - s(0.15, 1.4, a)); };
      const frame = () => new Promise(r => requestAnimationFrame(r));
      let x = 100, prev = new Map(), pops = 0, worst = 0, frames = 0, nextMsg = 0;
      const start = performance.now();
      while (performance.now() - start < 1500) {
        const now = await frame();
        if (now >= nextMsg) { x += 14; P.update({ x, y: 300, over: true, down: false }); nextMsg = now + 16; }   // ~60 messages/s
        const s = P.sample(1, 600);
        const seen = new Map();
        for (let i = 0; i < 16; i++) {
          const w = s.trail[i * 4 + 3];
          if (w <= 0) continue;
          seen.set(s.trail[i * 4].toFixed(3), w * env(s.trail[i * 4 + 2]));
        }
        for (const [key, v] of prev) if (!seen.has(key) && v > 0.05) { pops++; worst = Math.max(worst, v); }
        prev = seen;
        frames++;
      }
      return { frames, pops, worst: Math.round(worst * 100) / 100 };
    })()`);
    console.log(`${label.padEnd(4)} ${r.frames} frames: ${r.pops} trail points vanished while visible (strongest ${r.worst})`);
    if (label === 'now' && r.pops > 0) failed = true;
  }
} finally {
  await page.close();
}
console.log(failed ? 'FAIL the trail pops' : 'ok   the trail fades out smoothly');
process.exit(failed ? 1 : 0);

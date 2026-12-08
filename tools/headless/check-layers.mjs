// Overlay layers with the real host.js: several overlays stack in order over the wallpaper, changing one layer
// rebuilds only that layer, a broken layer is dropped on its own (the rest keep drawing), and every layer renders on
// the same refreshes as the wallpaper.
//   node tools/headless/check-layers.mjs
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from './cdp.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const page = await open(path.join(here, 'host-harness.html'), { width: 400, height: 300, gpu: true });
let failures = 0;
const report = (ok, what, detail) => {
  if (!ok) failures++;
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}${detail !== undefined ? ' ' + JSON.stringify(detail) : ''}`);
};
try {
  const r = await page.evaluate(`(async () => {
    const wait = (ms) => new Promise(r => setTimeout(r, ms));
    const names = () => [...document.querySelectorAll('canvas.overlay')].map(c => c.dataset.layerName || '?');
    const R = WavelitShaderRuntime.prototype, render = R.render;
    let refresh = 0, drawn = new Map();
    const count = () => { refresh++; requestAnimationFrame(count); };
    requestAnimationFrame(count);
    R.render = function (dt) { this.canvas.dataset.layerName = this.program.name; drawn.set(refresh, (drawn.get(refresh) || 0) + 1); return render.call(this, dt); };
    const code = 'void mainImage(out vec4 o, in vec2 f) { o = vec4(f / iResolution.xy, 0.5, 1.0); }';
    const opts = (overlays) => __send({ type: 'options', options: { fps: 30, scale: 0.5, overlays } });
    opts([{ style: 'fireflies' }, { style: 'snowfall' }, { style: 'aurora' }]);
    __send({ type: 'resize', width: 400, height: 300 });
    __send({ type: 'shader', id: 1, program: { name: 'w', passes: [{ type: 'image', code, inputs: [] }] } });
    await wait(800);
    const order = names();
    const canvases = [...document.querySelectorAll('canvas.overlay')];
    // Change only the middle layer.
    opts([{ style: 'fireflies' }, { style: 'petals' }, { style: 'aurora' }]);
    await wait(500);
    const after = [...document.querySelectorAll('canvas.overlay')];
    const kept = after[0] === canvases[0] && after[2] === canvases[2] && after[1] !== canvases[1];
    const order2 = names();
    // A broken Studio layer in the middle: dropped, the others stay.
    __posted.length = 0;
    opts([{ style: 'fireflies' }, { style: 'custom-bad', code: 'void mainImage(out vec4 o, in vec2 f) { o = nope; }' }, { style: 'aurora' }]);
    await wait(500);
    const broken = { names: names(), errors: __posted.filter(m => m.type === 'overlayError').length };
    // Phase: with 2 layers and the wallpaper at 30 fps, frames land on ~50% of refreshes.
    opts([{ style: 'fireflies' }, { style: 'aurora' }]);
    await wait(600);
    drawn = new Map();
    const from = refresh;
    await wait(1500);
    let withDraw = 0;
    for (let f = from; f < refresh; f++) if (drawn.get(f)) withDraw++;
    // Off: no overlay canvases left.
    opts([]);
    await wait(200);
    return { order, kept, order2, broken, share: withDraw / Math.max(1, refresh - from), leftAfterOff: document.querySelectorAll('canvas.overlay').length };
  })()`);
  report(r.order.join() === 'overlay-fireflies,overlay-snowfall,overlay-aurora', 'three layers stack in order', r.order);
  report(r.kept && r.order2.join() === 'overlay-fireflies,overlay-petals,overlay-aurora', 'changing one layer rebuilds only that layer', r.order2);
  report(r.broken.names.join() === 'overlay-fireflies,overlay-aurora' && r.broken.errors === 1, 'a broken layer is dropped on its own', r.broken);
  report(r.share < 0.6, 'layers render on the same refreshes as the wallpaper', Math.round(r.share * 100) + '%');
  report(r.leftAfterOff === 0, 'turning overlays off removes every layer', r.leftAfterOff);
} finally {
  await page.close();
}
console.log(failures ? `${failures} failure(s)` : 'overlay layers ok');
process.exit(failures ? 1 : 0);

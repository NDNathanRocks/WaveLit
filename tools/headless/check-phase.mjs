// Do the wallpaper shader and the overlay render on the same display refreshes? If not, the page presents a new
// frame on every refresh (and Windows recomposites the desktop each time) instead of once per rendered frame.
// Uses the real host.js: loads a shader, then changes the overlay a while later (as the Overlays page does).
// Then the smart frame rate: a calm scene with a calm overlay drops to every 2nd refresh when nothing interacts, goes
// back to every refresh while the cursor moves, and calms down again afterwards; a scene not marked calm never does.
//   node tools/headless/check-phase.mjs
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from './cdp.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const page = await open(path.join(here, 'host-harness.html'), { width: 400, height: 300, gpu: true });
let failed = false;
try {
  const r = await page.evaluate(`(async () => {
    const wait = (ms) => new Promise(r => setTimeout(r, ms));
    // Count every display refresh, and on which of them anything rendered.
    const R = WavelitShaderRuntime.prototype, render = R.render;
    let refresh = 0, drawn = new Map();
    const count = (t) => { refresh++; requestAnimationFrame(count); };
    requestAnimationFrame(count);
    R.render = function (dt) { drawn.set(refresh, (drawn.get(refresh) || 0) + 1); return render.call(this, dt); };
    const code = 'void mainImage(out vec4 o, in vec2 f) { o = vec4(f / iResolution.xy, 0.5 + 0.5 * sin(iTime), 1.0); }';
    // 30 fps target: the runtime draws every 2nd refresh at 60 Hz (the same as 60 fps at 120-144 Hz).
    __send({ type: 'options', options: { fps: 30, scale: 0.5, interactive: { style: 'fireflies' } } });
    __send({ type: 'resize', width: 400, height: 300 });
    __send({ type: 'shader', id: 1, program: { name: 'w', passes: [{ type: 'image', code, inputs: [] }] } });
    await wait(1000);
    // The overlay changes later (a different colour = a new overlay layer), as when the user adjusts it.
    for (const [i, color] of ['#ffffff', '#ffeecc', '#ccddff'].entries()) {
      await wait(317 + i * 50);
      __send({ type: 'options', options: { fps: 30, scale: 0.5, interactive: { style: 'fireflies', color } } });
    }
    await wait(300);
    drawn = new Map();
    const from = refresh;
    await wait(2000);
    const span = refresh - from;
    let withDraw = 0, both = 0;
    for (let f = from; f < refresh; f++) { const n = drawn.get(f) || 0; if (n) withDraw++; if (n >= 2) both++; }
    return { refreshes: span, refreshesWithADraw: withDraw, refreshesWithBoth: both };
  })()`);
  const ratio = r.refreshesWithADraw / r.refreshes;
  failed = ratio > 0.6;
  console.log(JSON.stringify(r));
  console.log(failed
    ? `FAIL wallpaper and overlay are out of step: something renders on ${Math.round(ratio * 100)}% of refreshes (expected ~50%)`
    : `ok   wallpaper and overlay render on the same refreshes (${Math.round(ratio * 100)}% of refreshes have a frame)`);

  const smart = await page.evaluate(`(async () => {
    const wait = (ms) => new Promise(r => setTimeout(r, ms));
    const R = WavelitShaderRuntime.prototype;
    let refresh = 0, drawn = new Set();
    const count = () => { refresh++; requestAnimationFrame(count); };
    requestAnimationFrame(count);
    const render = R.render;
    R.render = function (dt) { drawn.add(refresh); return render.call(this, dt); };
    const share = async (ms, during) => {
      drawn = new Set();
      const from = refresh, until = performance.now() + ms;
      while (performance.now() < until) { if (during) during(); await wait(16); }
      let n = 0;
      for (let f = from; f < refresh; f++) if (drawn.has(f)) n++;
      return Math.round(100 * n / Math.max(1, refresh - from));
    };
    const code = 'void mainImage(out vec4 o, in vec2 f) { o = vec4(f / iResolution.xy, 0.5 + 0.5 * sin(iTime), 1.0); }';
    const load = (id, calm) => __send({ type: 'shader', id, program: { name: 'w', calm, passes: [{ type: 'image', code, inputs: [] }] } });
    __send({ type: 'options', options: { fps: 60, scale: 0.5, interactive: { style: 'fireflies', response: 'gentle' } } });
    load(10, true);
    await wait(2500);
    const idle = await share(1000);
    let x = 50;
    const moving = await share(1000, () => { x = 50 + (x + 7) % 300; __send({ type: 'pointer', x, y: 100, over: true, down: false }); });
    await wait(5000);   // 2.5 s for the cursor to settle, 1.5 s of quiet before calming down
    const after = await share(1000);
    load(11, false);
    await wait(2500);
    const notCalm = await share(1000);
    return { idle, moving, after, notCalm };
  })()`);
  const smartOk = smart.idle <= 60 && smart.moving >= 90 && smart.after <= 60 && smart.notCalm >= 90;
  console.log(JSON.stringify(smart));
  console.log(smartOk
    ? `ok   smart frame rate: calm ${smart.idle}% of refreshes, ${smart.moving}% while the cursor moves, ${smart.after}% after, ${smart.notCalm}% for a scene not marked calm`
    : `FAIL smart frame rate (expected calm ~50%, moving ~100%, after ~50%, not calm ~100%)`);
  failed = failed || !smartOk;
} finally {
  await page.close();
}
process.exit(failed ? 1 : 0);

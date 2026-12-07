// Behaviour of the wallpaper page itself (round 10 fixes), with the real Web/*.js in headless Chrome:
//  - a shader keeps running after a GPU reset (WebGL context lost, then restored)
//  - a message that fails to apply (not a load) never blanks the wallpaper; a failed load still clears it
//  - a new wallpaper starts with no click or trail left over from the previous one
//   node tools/headless/check-runtime.mjs
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from './cdp.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const page = await open(path.join(here, 'host-harness.html'));
let failures = 0;
const report = (ok, name, detail) => {
  if (!ok) failures++;
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${detail ? ' ' + JSON.stringify(detail) : ''}`);
};

const SHADER = 'void mainImage(out vec4 o, in vec2 f) { o = vec4(f.x / iResolution.x, 0.4, 0.2, 1.0); }';

try {
  const loss = await page.evaluate(`(async () => {
    const wait = (ms) => new Promise(r => setTimeout(r, ms));
    const c = document.createElement('canvas');
    document.body.appendChild(c);
    const view = () => ({ canvas: { width: 64, height: 64 }, viewport: { x: 0, y: 0, width: 64, height: 64 }, focus: { x: 32, y: 32, size: 64 } });
    const rt = new WavelitShaderRuntime(c, { name: 't', passes: [{ type: 'image', code: ${JSON.stringify(SHADER)}, inputs: [] }] },
      () => ({ fps: 60, scale: 1 }), () => ({ width: 64, height: 64 }), view, () => performance.now() / 1000);
    rt.start();
    await wait(400);
    const before = rt.rendered.length;
    const ext = rt.gl.getExtension('WEBGL_lose_context');
    ext.loseContext();
    await wait(200);
    const haltedWhileLost = !rt.running;
    const countWhileLost = rt.rendered.length;
    ext.restoreContext();
    await wait(600);
    const after = rt.rendered.length;
    rt.render(0);
    const px = new Uint8Array(4);
    rt.gl.readPixels(60, 30, 1, 1, rt.gl.RGBA, rt.gl.UNSIGNED_BYTE, px);
    const result = { before, haltedWhileLost, countWhileLost, after, running: rt.running, red: px[0] };
    rt.dispose();
    c.remove();
    return result;
  })()`);
  report(loss.before > 5, 'shader renders before the GPU reset', loss);
  report(loss.haltedWhileLost, 'loop halts while the context is lost');
  report(loss.running && loss.after > loss.countWhileLost + 5, 'loop resumes after the context is restored', { after: loss.after, lost: loss.countWhileLost });
  report(loss.red > 200, 'restored context draws the shader', { red: loss.red });

  const isolation = await page.evaluate(`(async () => {
    const wait = (ms) => new Promise(r => setTimeout(r, ms));
    const program = { name: 'x', passes: [{ type: 'image', code: ${JSON.stringify(SHADER)}, inputs: [] }] };
    __send({ type: 'resize', width: 64, height: 64 });
    __send({ type: 'shader', id: 1, program });
    await wait(100);
    const loaded = !!document.querySelector('#stage canvas');
    const real = WavelitAudio.update;
    WavelitAudio.update = () => { throw new Error('boom'); };
    __send({ type: 'audio', b: [] });
    WavelitAudio.update = real;
    const kept = !!document.querySelector('#stage canvas');
    const warned = __posted.some(m => m.type === 'warning' && /audio: boom/.test(m.message));
    const errorPosted = __posted.some(m => m.type === 'error');
    __send({ type: 'video', id: 2, src: 'http://not-allowed' });
    const cleared = !document.querySelector('#stage canvas') && __posted.some(m => m.type === 'error' && m.id === 2);
    return { loaded, kept, warned, errorPosted, cleared };
  })()`);
  report(isolation.loaded, 'shader wallpaper loads through host.js');
  report(isolation.kept && isolation.warned && !isolation.errorPosted, 'a failing audio frame keeps the wallpaper and posts a warning', isolation);
  report(isolation.cleared, 'a failing load still clears and reports an error');

  const reset = await page.evaluate(`(async () => {
    const wait = (ms) => new Promise(r => setTimeout(r, ms));
    const program = { name: 'y', passes: [{ type: 'image', code: ${JSON.stringify(SHADER)}, inputs: [] }] };
    __send({ type: 'shader', id: 3, program });
    __send({ type: 'pointer', x: 10, y: 10, over: true, down: false });
    await wait(50);
    __send({ type: 'pointer', x: 30, y: 10, over: true, down: true });
    await wait(50);
    const before = WavelitPointer.sample(1, 64).click[3];
    __send({ type: 'shader', id: 4, program });
    const s = WavelitPointer.sample(1, 64);
    return { before, after: s.click[3], trail: Array.from(s.trail).some(v => v !== 0) };
  })()`);
  report(reset.before === 1 && reset.after === 0 && !reset.trail, 'a new wallpaper forgets the previous click and trail', reset);
} finally {
  await page.close();
}
console.log(failures ? `${failures} failure(s)` : 'runtime behaviour ok');
process.exit(failures ? 1 : 0);

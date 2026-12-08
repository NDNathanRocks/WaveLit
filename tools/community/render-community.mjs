// Renders a preview for every setup in community/index.json with the real host page (wallpaper, overlay layers and
// widgets, on the RTX via ANGLE D3D11), as 1280x720 JPEGs in community/previews/.
//   node tools/community/render-community.mjs [community-dir] [id ...]
import { readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from '../headless/cdp.mjs';
import { loadBuiltIns } from '../headless/builtins.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const [dir = path.join(here, '..', '..', 'community'), ...only] = process.argv.slice(2);
const index = JSON.parse(readFileSync(path.join(dir, 'index.json'), 'utf8'));
const { source } = loadBuiltIns();
const W = 1280, H = 720;

for (const entry of index.setups) {
  if (only.length && !only.includes(entry.id)) continue;
  const setup = JSON.parse(readFileSync(path.join(dir, entry.file), 'utf8'));
  const code = setup.wallpaper && setup.wallpaper.shaderId ? source(setup.wallpaper.shaderId) : null;
  if (!code) { console.log(`skip ${entry.id} (no built-in shader)`); continue; }
  const page = await open(path.join(here, '..', 'headless', 'host-harness.html'), { width: W, height: H, gpu: true });
  try {
    await page.evaluate(`(async () => {
      const wait = (ms) => new Promise(r => setTimeout(r, ms));
      const setup = ${JSON.stringify(setup)};
      const area = { x: 0, y: 0, width: ${W}, height: ${H} };
      const items = (setup.widgets && setup.widgets.on ? setup.widgets.items : []).map(w => Object.assign({}, w, { area }));
      __send({ type: 'options', options: { fps: 60, scale: 1, overlays: setup.overlays || [], widgets: { items } } });
      __send({ type: 'resize', width: ${W}, height: ${H} });
      __send({ type: 'shader', id: 1, program: { name: 'w', passes: [{ type: 'image', code: ${JSON.stringify(code)}, inputs: [] }] } });
      await wait(600);
      // Sample live values so the cards look as they do on a real desktop.
      __send({ type: 'widgetData', data: {
        focus: { phase: 'focus', running: true, endsAt: Date.now() + 1094000, remaining: 0, length: 1500, today: 2 },
        weather: { temp: 4, symbol: 'partlycloudy_night', hi: 7, lo: -1, place: 'Oslo' },
        music: { title: 'Night Drive', artist: 'Wavelit Radio', playing: true },
      } });
      // A cursor on the desktop for a moment, so cursor overlays show what they do.
      for (let i = 0; i < 40; i++) { __send({ type: 'pointer', x: ${W} * (0.55 + i * 0.004), y: ${H} * (0.55 - i * 0.002), over: true, down: false }); await wait(16); }
      await wait(2500);
      return true;
    })()`);
    const shot = await page.send('Page.captureScreenshot', { format: 'jpeg', quality: 86 });
    writeFileSync(path.join(dir, 'previews', entry.id + '.jpg'), Buffer.from(shot.result.data, 'base64'));
    console.log(`wrote previews/${entry.id}.jpg`);
  } finally {
    await page.close();
  }
}

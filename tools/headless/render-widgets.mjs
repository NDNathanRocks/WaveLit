// Renders one picture per widget kind with the real host.js and widgets.js, for the "Add widget" gallery on the
// Widgets page (Assets/Widgets/<kind>.png). Each widget sits centred on a soft navy-to-violet backdrop, with sample
// live data for the cards (timer, weather, now playing).
//   node tools/headless/render-widgets.mjs [outDir] [kind ...]
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from './cdp.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const [outDir = path.join(here, '..', '..', 'src', 'Wavelit.App', 'Assets', 'Widgets'), ...only] = process.argv.slice(2);
const W = 360, H = 225;
mkdirSync(outDir, { recursive: true });

// Sizes are tuned so each widget fills its tile without touching the edges.
const KINDS = {
  clock: { size: 15, weight: 200, format: '24' },
  date: { size: 8, weight: 400, format: 'long' },
  greeting: { size: 8, weight: 400, text: 'Alex' },
  title: { size: 9, weight: 600, text: 'Stay curious', font: 'display' },
  divider: { size: 16 },
  note: { size: 6.4, align: 'left', x: 0.27, effect: 'none', text: 'Today\n[x] Morning run\n[ ] Plan the week\n[ ] Call Sam' },
  timer: { size: 6.4, align: 'left', x: 0.25, effect: 'none', format: 'classic' },
  weather: { size: 6.4, align: 'left', x: 0.28, effect: 'none', format: 'c' },
  music: { size: 6.4, align: 'left', x: 0.2, effect: 'none' },
};

const page = await open(path.join(here, 'host-harness.html'), { width: W, height: H });
try {
  await page.send('Emulation.setDeviceMetricsOverride', { width: W, height: H, deviceScaleFactor: 2, mobile: false });
  const kinds = only.length ? only : Object.keys(KINDS);
  for (const kind of kinds) {
    const k = KINDS[kind];
    await page.evaluate(`(async () => {
      const wait = (ms) => new Promise(r => setTimeout(r, ms));
      const area = { x: 0, y: 0, width: ${W}, height: ${H} };
      const k = ${JSON.stringify(k)};
      const item = { id: 'p', kind: ${JSON.stringify(kind)}, x: k.x ?? 0.5, y: 0.5, align: k.align ?? 'center', font: k.font ?? 'segoe',
        weight: k.weight ?? 400, size: k.size, color: '#FFFFFF', opacity: 0.95, effect: k.effect ?? 'shadow', format: k.format ?? '', text: k.text ?? null, area };
      const code = 'void mainImage(out vec4 o, in vec2 f) { vec2 u = f / iResolution.xy; vec3 a = vec3(0.106,0.122,0.235), b = vec3(0.157,0.133,0.306), c = vec3(0.235,0.161,0.286); float t = (u.x + 1.0 - u.y) * 0.5; o = vec4(t < 0.5 ? mix(a, b, t * 2.0) : mix(b, c, t * 2.0 - 1.0), 1.0); }';
      __send({ type: 'options', options: { fps: 30, scale: 1, clickBursts: false, widgets: { items: [item] } } });
      __send({ type: 'resize', width: ${W}, height: ${H} });
      __send({ type: 'shader', id: 1, program: { name: 'bg', passes: [{ type: 'image', code, inputs: [] }] } });
      const now = Date.now();
      __send({ type: 'widgetData', data: {
        focus: { phase: 'focus', running: true, endsAt: now + 1122000, remaining: 0, length: 1500, today: 2 },
        weather: { temp: 21.2, symbol: 'partlycloudy_day', hi: 24, lo: 14, place: 'Lisbon' },
        music: { title: 'Golden Hour', artist: 'Lumen Drive', playing: true },
      } });
      await wait(500);
      return true;
    })()`);
    const shot = await page.send('Page.captureScreenshot', { format: 'png', captureBeyondViewport: false });
    const file = path.join(outDir, kind + '.png');
    writeFileSync(file, Buffer.from(shot.result.data, 'base64'));
    console.log('wrote', file);
  }
} finally {
  await page.close();
}

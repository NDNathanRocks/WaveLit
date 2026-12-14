// Renders one picture per widget kind with the real host.js and widgets.js, for the "Add widget" gallery on the
// Widgets page (Assets/Widgets/<kind>.png). Each widget sits centred on a soft navy-to-violet backdrop, with sample
// live data for the cards (timer, weather, now playing).
// Also the clock types (clock-analog, clock-words: the Clock widget's type picker) and, with --sets <sets.json> from
// tools/headless/dump-widget-sets.cs, a picture of each ready-made set (set-<id>.png) for the gallery.
//   node tools/headless/render-widgets.mjs [outDir] [kind ...]
//   dotnet run tools/headless/dump-widget-sets.cs -- sets.json; node tools/headless/render-widgets.mjs --sets sets.json
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from './cdp.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const argv = process.argv.slice(2);
const setsAt = argv.indexOf('--sets');
const setsFile = setsAt >= 0 ? argv.splice(setsAt, 2)[1] : null;
const [outDir = path.join(here, '..', '..', 'src', 'Wavelit.App', 'Assets', 'Widgets'), ...only] = argv;
const W = 360, H = 225;
mkdirSync(outDir, { recursive: true });

// Sizes are tuned so each widget fills its tile without touching the edges.
const KINDS = {
  clock: { size: 15, weight: 200, format: '24' },
  'clock-analog': { kind: 'clock', size: 15, weight: 300, format: 'analog-ms' },
  'clock-words': { kind: 'clock', size: 7.5, weight: 300, format: 'words' },
  date: { size: 8, weight: 400, format: 'long' },
  greeting: { size: 8, weight: 400, text: 'Alex' },
  title: { size: 9, weight: 600, text: 'Stay curious', font: 'display' },
  divider: { size: 16 },
  note: { size: 6.4, align: 'left', x: 0.27, effect: 'none', text: 'Today\n[x] Morning run\n[ ] Plan the week\n[ ] Call Sam' },
  timer: { size: 6.4, align: 'left', x: 0.25, effect: 'none', format: 'classic' },
  weather: { size: 6.4, align: 'left', x: 0.28, effect: 'none', format: 'c' },
  music: { size: 6.4, align: 'left', x: 0.2, effect: 'none' },
  calendar: { size: 4.6, align: 'left', x: 0.27, effect: 'none', format: 'mon' },
  countdown: { size: 6.4, align: 'left', x: 0.27, effect: 'none', format: '2027-07-24', text: 'Summer holiday' },
  worldclock: { size: 5.6, align: 'left', x: 0.2, effect: 'none', format: '24', text: 'America/New_York,Europe/London,Asia/Tokyo' },
  battery: { size: 6.4, align: 'left', x: 0.27, effect: 'none' },
};

const page = await open(path.join(here, 'host-harness.html'), { width: W, height: H });
try {
  await page.send('Emulation.setDeviceMetricsOverride', { width: W, height: H, deviceScaleFactor: 2, mobile: false });
  const shoot = async (name, items) => {
    await page.evaluate(`(async () => {
      const wait = (ms) => new Promise(r => setTimeout(r, ms));
      const area = { x: 0, y: 0, width: ${W}, height: ${H} };
      const items = ${JSON.stringify(items)}.map(i => Object.assign({}, i, { area }));
      const code = 'void mainImage(out vec4 o, in vec2 f) { vec2 u = f / iResolution.xy; vec3 a = vec3(0.106,0.122,0.235), b = vec3(0.157,0.133,0.306), c = vec3(0.235,0.161,0.286); float t = (u.x + 1.0 - u.y) * 0.5; o = vec4(t < 0.5 ? mix(a, b, t * 2.0) : mix(b, c, t * 2.0 - 1.0), 1.0); }';
      __send({ type: 'options', options: { fps: 30, scale: 1, clickBursts: false, widgets: { items } } });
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
    const file = path.join(outDir, name + '.png');
    writeFileSync(file, Buffer.from(shot.result.data, 'base64'));
    console.log('wrote', file);
  };
  if (setsFile) {
    const sets = JSON.parse(readFileSync(setsFile, 'utf8'));
    for (const [id, items] of Object.entries(sets)) {
      if (only.length && !only.includes(id)) continue;
      await shoot('set-' + id, items.map(i => Object.assign({}, i, { text: i.kind === 'greeting' ? 'Alex' : i.text })));
    }
  } else {
    for (const name of only.length ? only : Object.keys(KINDS)) {
      const k = KINDS[name];
      await shoot(name, [{ id: 'p', kind: k.kind ?? name, x: k.x ?? 0.5, y: 0.5, align: k.align ?? 'center', font: k.font ?? 'segoe',
        weight: k.weight ?? 400, size: k.size, color: '#FFFFFF', opacity: 0.95, effect: k.effect ?? 'shadow', format: k.format ?? '', text: k.text ?? null }]);
    }
  }
} finally {
  await page.close();
}

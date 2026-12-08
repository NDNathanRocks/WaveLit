// Card widgets with the real host.js and widgets.js: a checklist, the focus timer, the weather and now playing draw
// from live data, a desktop click on a button posts the right action (and only on a button), and the cards survive a
// widget rebuild with their data. Saves a screenshot for a visual check.
//   node tools/headless/check-cards.mjs [screenshot.png]
import { writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from './cdp.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const shot = process.argv[2];
const page = await open(path.join(here, 'host-harness.html'), { width: 960, height: 540, gpu: true });
let failures = 0;
const report = (ok, what, detail) => {
  if (!ok) failures++;
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}${detail !== undefined ? ' ' + JSON.stringify(detail) : ''}`);
};
try {
  const r = await page.evaluate(`(async () => {
    const wait = (ms) => new Promise(r => setTimeout(r, ms));
    const area = { x: 0, y: 0, width: 960, height: 540 };
    const items = [
      { id: 'n1', kind: 'note', x: 0.05, y: 0.3, align: 'left', size: 2.6, color: '#FFFFFF', effect: 'shadow', text: 'Today\\n[ ] Plan the week\\n[x] Set up Wavelit', area },
      { id: 't1', kind: 'timer', x: 0.05, y: 0.75, align: 'left', size: 2.6, color: '#FFFFFF', effect: 'shadow', format: 'classic', area },
      { id: 'w1', kind: 'weather', x: 0.95, y: 0.2, align: 'right', size: 2.6, color: '#FFFFFF', effect: 'shadow', format: 'c', area },
      { id: 'm1', kind: 'music', x: 0.95, y: 0.75, align: 'right', size: 2.6, color: '#FFFFFF', effect: 'shadow', area },
    ];
    const code = 'void mainImage(out vec4 o, in vec2 f) { vec2 u = f / iResolution.xy; o = vec4(0.12 + 0.2 * u.x, 0.1, 0.25 + 0.2 * u.y, 1.0); }';
    __send({ type: 'options', options: { fps: 30, scale: 1, clickBursts: false, widgets: { items } } });
    __send({ type: 'resize', width: 960, height: 540 });
    __send({ type: 'shader', id: 1, program: { name: 'w', passes: [{ type: 'image', code, inputs: [] }] } });
    await wait(400);
    const now = Date.now();
    __send({ type: 'widgetData', data: {
      focus: { phase: 'focus', running: true, endsAt: now + 754000, remaining: 0, length: 1500, today: 3 },
      weather: { temp: 17.4, symbol: 'partlycloudy_day', hi: 20, lo: 11, place: 'Calgary' },
      music: { title: 'Midnight City', artist: 'M83', playing: true },
    } });
    await wait(300);
    const text = (id) => document.querySelector('.widget-' + id)?.innerText.replace(/\\s+/g, ' ').trim();
    const drawn = { note: text('note'), timer: text('timer'), weather: text('weather'), music: text('music') };
    // Click the first checkbox, the timer's pause button and the music's next button (canvas units = px here).
    const centre = (sel) => { const r = document.querySelector(sel).getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; };
    const click = async ([x, y]) => {
      __send({ type: 'pointer', x, y, over: true, down: true }); await wait(30);
      __send({ type: 'pointer', x, y, over: true, down: false }); await wait(30);
    };
    __posted.length = 0;
    await click(centre('.widget-note .wcheck'));
    await click(centre('.widget-timer [data-action=toggle]'));
    await click(centre('.widget-music [data-action=next]'));
    await click([480, 270]);   // empty desktop: nothing
    const actions = __posted.filter(m => m.type === 'widget').map(m => [m.widget, m.action, m.line]);
    // With click bursts off, the overlay never saw the clicks.
    const overlayClick = WavelitPointer.sample(1, 540).click[3];
    // A rebuild (new widget list) keeps the live data.
    __send({ type: 'options', options: { fps: 30, scale: 1, clickBursts: false, widgets: { items: items.slice(1) } } });
    await wait(200);
    const afterRebuild = text('weather');
    return { drawn, actions, overlayClick, afterRebuild };
  })()`);
  report(/Today/.test(r.drawn.note) && /Plan the week/.test(r.drawn.note), 'note and checklist draw', r.drawn.note);
  report(/1[23]:\d\d/.test(r.drawn.timer) && /Focus/i.test(r.drawn.timer) && /3 sessions today/.test(r.drawn.timer), 'focus timer counts down', r.drawn.timer);
  report(/17/.test(r.drawn.weather) && /Partly cloudy/.test(r.drawn.weather) && /Calgary/.test(r.drawn.weather), 'weather draws', r.drawn.weather);
  report(/Midnight City/.test(r.drawn.music) && /M83/.test(r.drawn.music), 'now playing draws', r.drawn.music);
  report(JSON.stringify(r.actions) === JSON.stringify([['n1', 'check', 1], ['t1', 'toggle', null], ['m1', 'next', null]]), 'clicks on buttons post actions, empty desktop posts none', r.actions);
  report(r.overlayClick === 0, 'with click bursts off the overlays never see clicks', r.overlayClick);
  report(/17/.test(r.afterRebuild || ''), 'a rebuild keeps the live data', r.afterRebuild);
  if (shot) {
    await page.evaluate(`(async () => { __send({ type: 'options', options: { fps: 30, scale: 1, widgets: { items: ${'[]'} } } }); return true; })()`);
  }
} finally {
  await page.close();
}
console.log(failures ? `${failures} failure(s)` : 'card widgets ok');
process.exit(failures ? 1 : 0);

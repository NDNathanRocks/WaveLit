'use strict';

// Desktop widgets (plan §22.2): a clock, date, title, greeting or divider drawn over the wallpaper, under the
// desktop icons, Rainmeter-style. Wavelit sends the widgets for this window with the rectangle of the monitor
// each belongs to (physical pixels within this window), so Extend slices each draw only their own display's
// widgets and nothing is ever cut by a bezel. Text is data: always set with textContent.
//
// Ticking: one timer aligned to the next second (if any widget shows seconds) or minute. It keeps running while
// the wallpaper is frozen (paused), stops with the page when it's suspended, and catches up on resume.
//
// Also used by the Desktop editor (desk.js): render(list, container, k, opts) with opts.editing adds data-ids.
//
// Motion (optional, opts.motion = { follow, pulse } with opts.getView): widgets lean a little towards the cursor
// (reading the spring-smoothed WavelitPointer, so it glides) and swell softly on the beat (WavelitAudio). Both act
// through one transform on each element and stay small: at most about 1% of the monitor's short side, and a 3%
// swell, so nothing ever reads as jumping. The loop runs only while the cursor or music is active.
(function () {
  const LEAN = 0.012;          // of the short side, at full presence and a cursor on the far edge
  const PULSE = 0.03;          // scale swell on a full beat
  const IDLE_CHECK_MS = 250;
  const MIN_FRAME_MS = 15;      // ~60 updates a second at most, even on a 144 Hz display (the motion is slow)
  // Must match WidgetFonts.All in Wavelit.Core (a test checks the ids).
  const FONTS = {
    segoe: "'Segoe UI Variable Display', 'Segoe UI Variable', 'Segoe UI', sans-serif",
    bahnschrift: "Bahnschrift, 'Segoe UI', sans-serif",
    sitka: "'Sitka Display', 'Sitka Text', Georgia, serif",
    georgia: "Georgia, 'Sitka Text', serif",
    constantia: 'Constantia, Georgia, serif',
    gabriola: "Gabriola, 'Segoe Script', cursive",
    ink: "'Ink Free', 'Segoe Print', cursive",
    mono: "Consolas, 'Cascadia Mono', monospace",
  };
  const KINDS = ['clock', 'date', 'title', 'greeting', 'divider', 'note', 'timer', 'weather', 'music'];
  const clamp = (v, lo, hi, d) => (Number.isFinite(Number(v)) ? Math.min(hi, Math.max(lo, Number(v))) : d);
  const hex = (c) => (typeof c === 'string' && /^#[0-9a-f]{6}$/i.test(c) ? c : '#FFFFFF');
  const pad = (n) => String(n).padStart(2, '0');

  function clockText(format, d) {
    const h24 = d.getHours(), m = pad(d.getMinutes()), s = pad(d.getSeconds());
    const h12 = h24 % 12 || 12;
    switch (format) {
      case '24s': return `${pad(h24)}:${m}:${s}`;
      case '12': return `${h12}:${m}`;
      case '12s': return `${h12}:${m}:${s}`;
      case 'stack': return `${pad(h24)}\n${m}`;
      default: return `${pad(h24)}:${m}`;
    }
  }

  const fmt = (opts) => new Intl.DateTimeFormat(undefined, opts);
  function dateText(format, d) {
    switch (format) {
      case 'short': return fmt({ day: 'numeric', month: 'short', year: 'numeric' }).format(d);
      case 'compact': return fmt({ weekday: 'short', day: 'numeric' }).format(d);
      case 'iso': return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
      case 'weekday': return fmt({ weekday: 'long' }).format(d);
      default: return fmt({ weekday: 'long', day: 'numeric', month: 'long' }).format(d);
    }
  }

  function greetingText(name, d) {
    const h = d.getHours();
    const part = h < 5 ? 'Good night' : h < 12 ? 'Good morning' : h < 18 ? 'Good afternoon' : h < 22 ? 'Good evening' : 'Good night';
    const who = typeof name === 'string' ? name.trim() : '';
    return who ? `${part}, ${who}` : part;
  }

  // ---------------------------------------------------------------- card widgets (round 11)
  // A note or checklist, the focus timer, the weather and what's playing: drawn as a quiet translucent card in the
  // widget's own font and colour. Live values arrive from Wavelit as data (setData); everything is set with
  // textContent, never HTML. Buttons carry data-action; Wavelit hit-tests desktop clicks against them (click()).
  const CARD_KINDS = ['note', 'timer', 'weather', 'music'];
  const ICON_FONT = "'Segoe Fluent Icons', 'Segoe MDL2 Assets'";
  const GLYPH = { play: '\uE768', pause: '\uE769', next: '\uE893', prev: '\uE892', reset: '\uE72C', skip: '\uE893' };
  // Weather icons: a few simple shapes drawn as inline SVG (crisp at any size, no icon font needed), keyed by the MET
  // Norway symbol code without its _day/_night/_polartwilight suffix.
  const SVG = 'http://www.w3.org/2000/svg';
  const SUN = 'M12 7a5 5 0 1 0 0 10a5 5 0 1 0 0-10M12 1v3M12 20v3M1 12h3M20 12h3M4.2 4.2l2.1 2.1M17.7 17.7l2.1 2.1M4.2 19.8l2.1-2.1M17.7 6.3l2.1-2.1';
  const MOON = 'M20 14.5A8.5 8.5 0 1 1 9.5 4a7 7 0 0 0 10.5 10.5z';
  const CLOUD = 'M7 18h10a4 4 0 0 0 .6-7.95A6 6 0 0 0 6.2 11.1A3.5 3.5 0 0 0 7 18z';
  const SMALL_CLOUD = 'M10 20h8a3.2 3.2 0 0 0 .5-6.36A4.8 4.8 0 0 0 9.4 14.4A2.8 2.8 0 0 0 10 20z';
  const RAIN = 'M8 20l-1 2.5M12 20l-1 2.5M16 20l-1 2.5';
  const SNOW = 'M8 21h.01M12 22h.01M16 21h.01M10 19.5h.01M14 19.5h.01';
  const BOLT = 'M13 15l-3 5h3l-2 4';
  const FOG = 'M4 15h16M6 18.5h12M8 22h8';
  function weatherIcon(key, night) {
    const svg = document.createElementNS(SVG, 'svg');
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('class', 'wsvg');
    const add = (d, extra) => {
      const p = document.createElementNS(SVG, 'path');
      p.setAttribute('d', d);
      p.setAttribute('fill', 'none');
      p.setAttribute('stroke', 'currentColor');
      p.setAttribute('stroke-width', '1.6');
      p.setAttribute('stroke-linecap', 'round');
      p.setAttribute('stroke-linejoin', 'round');
      if (extra) p.setAttribute('transform', extra);
      svg.appendChild(p);
    };
    const shiny = night ? MOON : SUN;
    if (key === 'clearsky') add(shiny);
    else if (key === 'fair' || key === 'partlycloudy') { add(shiny, 'translate(-3 -3) scale(0.75)'); add(SMALL_CLOUD); }
    else if (key === 'fog') { add(CLOUD, 'translate(0 -5)'); add(FOG); }
    else {
      add(CLOUD, 'translate(0 -3)');
      if (key === 'thunder') add(BOLT);
      else if (key.includes('snow')) add(SNOW);
      else if (key.includes('rain') || key.includes('sleet')) add(RAIN);
    }
    return svg;
  }
  const WEATHER_TEXT = {
    clearsky: 'Clear', fair: 'Mostly clear', partlycloudy: 'Partly cloudy', cloudy: 'Cloudy', fog: 'Fog',
    lightrain: 'Light rain', rain: 'Rain', heavyrain: 'Heavy rain', lightrainshowers: 'Light showers', rainshowers: 'Showers',
    heavyrainshowers: 'Heavy showers', lightsleet: 'Light sleet', sleet: 'Sleet', heavysleet: 'Heavy sleet', sleetshowers: 'Sleet showers',
    lightsnow: 'Light snow', snow: 'Snow', heavysnow: 'Heavy snow', lightsnowshowers: 'Snow showers', snowshowers: 'Snow showers',
    heavysnowshowers: 'Heavy snow showers',
  };
  const PHASE_TEXT = { focus: 'Focus', break: 'Short break', long: 'Long break' };

  function weatherKey(symbol) {
    const base = typeof symbol === 'string' ? symbol.replace(/_(day|night|polartwilight)$/, '') : '';
    return base.includes('thunder') ? 'thunder' : base;
  }

  function node(tag, cls, text) {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text !== undefined) e.textContent = text;
    return e;
  }

  function iconButton(action, glyph, label) {
    const b = node('span', 'wbtn', glyph);
    b.dataset.action = action;
    b.style.fontFamily = ICON_FONT;
    b.setAttribute('aria-label', label);
    return b;
  }

  function mmss(seconds) {
    const s = Math.max(0, Math.round(seconds));
    return `${pad(Math.floor(s / 60))}:${pad(s % 60)}`;
  }

  // Sample values for the Desktop editor's preview, so a new card never looks empty there.
  const SAMPLE = {
    focus: { phase: 'focus', running: false, remaining: 1500, length: 1500, today: 2 },
    weather: { temp: 18, symbol: 'partlycloudy_day', hi: 21, lo: 12, place: 'Your city' },
    music: { title: 'Song title', artist: 'Artist', playing: true },
  };

  // Builds or refreshes a card's contents. Returns nothing; only touches the DOM when a value changed.
  function drawCard(el, w, data) {
    const d = data || {};
    if (w.kind === 'note') {
      const text = typeof w.text === 'string' ? w.text.slice(0, 1000) : '';
      if (el.dataset.drawn === text) return;
      el.dataset.drawn = text;
      el.replaceChildren();
      const lines = text.split('\n').slice(0, 14);
      lines.forEach((line, i) => {
        const m = /^\s*\[( |x|X)\]\s?(.*)$/.exec(line);
        if (m) {
          const row = node('div', 'wrow wcheck' + (m[1] !== ' ' ? ' done' : ''));
          const box = node('span', 'wbox', m[1] !== ' ' ? '\uE73E' : '');
          box.style.fontFamily = ICON_FONT;
          row.dataset.action = 'check';
          row.dataset.line = String(i);
          row.append(box, node('span', 'wtext', m[2]));
          el.appendChild(row);
        } else if (line.trim()) {
          el.appendChild(node('div', i === 0 ? 'whead' : 'wrow', line));
        }
      });
      if (!el.childNodes.length) el.appendChild(node('div', 'wmuted', 'Write a note in Wavelit'));
      return;
    }
    if (w.kind === 'timer') {
      const f = d.focus || SAMPLE.focus;
      const left = f.running && f.endsAt ? (f.endsAt - Date.now()) / 1000 : f.remaining;
      const key = [f.phase, f.running, f.today].join('|');
      if (el.dataset.drawn !== key) {
        el.dataset.drawn = key;
        el.replaceChildren();
        el.appendChild(node('div', 'wlabel', PHASE_TEXT[f.phase] || 'Focus'));
        el.appendChild(node('div', 'wbig wtime', ''));
        const bar = node('div', 'wbar');
        bar.appendChild(node('div', 'wfill'));
        el.appendChild(bar);
        const row = node('div', 'wcontrols');
        row.append(iconButton('toggle', f.running ? GLYPH.pause : GLYPH.play, f.running ? 'Pause' : 'Start'),
          iconButton('skip', GLYPH.skip, 'Skip'), iconButton('reset', GLYPH.reset, 'Reset'));
        el.appendChild(row);
        el.appendChild(node('div', 'wmuted', f.today ? `${f.today} session${f.today === 1 ? '' : 's'} today` : 'Ready when you are'));
      }
      const t = el.querySelector('.wtime');
      const txt = mmss(left);
      if (t && t.textContent !== txt) t.textContent = txt;
      const fill = el.querySelector('.wfill');
      if (fill) fill.style.width = (f.length > 0 ? Math.min(100, Math.max(0, 100 * (1 - left / f.length))) : 0).toFixed(2) + '%';
      return;
    }
    if (w.kind === 'weather') {
      const x = d.weather;
      const f = w.format === 'f';
      const deg = (c) => (Number.isFinite(c) ? Math.round(f ? c * 9 / 5 + 32 : c) + '\u00B0' : '\u2013');
      const key = x ? [x.temp, x.symbol, x.hi, x.lo, x.place, w.format].join('|') : 'none';
      if (el.dataset.drawn === key) return;
      el.dataset.drawn = key;
      el.replaceChildren();
      if (!x) {
        el.appendChild(node('div', 'wmuted', 'Pick your city in Wavelit'));
        return;
      }
      const top = node('div', 'wweather');
      top.append(weatherIcon(weatherKey(x.symbol), /_night$/.test(x.symbol || '')), node('span', 'wbig', deg(x.temp)));
      el.appendChild(top);
      el.appendChild(node('div', 'wrow', WEATHER_TEXT[weatherKey(x.symbol).replace('thunder', '')] || (weatherKey(x.symbol) === 'thunder' ? 'Thunder' : '')));
      el.appendChild(node('div', 'wmuted', `H ${deg(x.hi)}  L ${deg(x.lo)}  \u00B7  ${typeof x.place === 'string' ? x.place.slice(0, 40) : ''}`));
      return;
    }
    if (w.kind === 'music') {
      const x = d.music;
      const key = x ? [x.title, x.artist, x.playing, x.art ? x.art.length : 0].join('|') : 'none';
      if (el.dataset.drawn === key) return;
      el.dataset.drawn = key;
      el.replaceChildren();
      const row = node('div', 'wmusic');
      const art = node('div', 'wart');
      // Album art arrives as a small data: image made by Wavelit (never a remote URL).
      if (x && typeof x.art === 'string' && x.art.startsWith('data:image/')) {
        const img = document.createElement('img');
        img.src = x.art;
        img.alt = '';
        art.appendChild(img);
      } else {
        const g = node('span', 'wicon', '\uE8D6');
        g.style.fontFamily = ICON_FONT;
        art.appendChild(g);
      }
      const info = node('div', 'winfo');
      info.append(node('div', 'whead', x && x.title ? String(x.title).slice(0, 80) : 'Nothing playing'),
        node('div', 'wmuted', x && x.artist ? String(x.artist).slice(0, 80) : 'Play music in any app'));
      row.append(art, info);
      el.appendChild(row);
      if (x) {
        const controls = node('div', 'wcontrols');
        controls.append(iconButton('prev', GLYPH.prev, 'Previous'), iconButton('playpause', x.playing ? GLYPH.pause : GLYPH.play, x.playing ? 'Pause' : 'Play'),
          iconButton('next', GLYPH.next, 'Next'));
        el.appendChild(controls);
      }
    }
  }

  function textOf(w, d) {
    switch (w.kind) {
      case 'clock': return clockText(w.format, d);
      case 'date': return dateText(w.format, d);
      case 'greeting': return greetingText(w.text, d);
      case 'title': return typeof w.text === 'string' ? w.text.slice(0, 80) : '';
      default: return '';
    }
  }

  // Applies one widget's look to its element. k = physical px per CSS px.
  function style(el, w, k) {
    const a = w.area;
    const short = Math.min(a.width, a.height);
    const size = clamp(w.size, 0.6, 40, 6) / 100 * short / k;          // CSS px
    const color = hex(w.color);
    el.style.left = ((a.x + clamp(w.x, 0, 1, 0.5) * a.width) / k) + 'px';
    el.style.top = ((a.y + clamp(w.y, 0, 1, 0.4) * a.height) / k) + 'px';
    const align = w.align === 'left' || w.align === 'right' ? w.align : 'center';
    // The alignment shift is the base transform; motion (lean, pulse) appends to it each frame.
    el.dataset.base = `translate(${align === 'left' ? '0' : align === 'right' ? '-100%' : '-50%'}, -50%)`;
    el.style.transform = el.dataset.base;
    el.style.transformOrigin = align === 'left' ? 'left center' : align === 'right' ? 'right center' : 'center center';
    el.style.textAlign = align;
    el.style.opacity = String(clamp(w.opacity, 0.1, 1, 0.92));
    if (CARD_KINDS.includes(w.kind)) {
      // Cards: the text size sets the scale; "shadow" and "glow" draw the glass card, "none" leaves bare text.
      el.style.fontFamily = FONTS[w.font] || FONTS.segoe;
      el.style.fontWeight = String(clamp(w.weight, 100, 900, 400));
      el.style.fontStyle = w.italic ? 'italic' : 'normal';
      el.style.fontSize = size + 'px';
      el.style.color = color;
      el.style.textAlign = 'left';
      el.classList.add('widget-card');
      if (w.effect === 'none') el.classList.add('bare');
      if (w.effect === 'glow') el.style.textShadow = `0 0 ${size * 0.5}px ${color}88`;
      return;
    }
    if (w.kind === 'divider') {
      el.style.width = (clamp(w.size, 0.6, 40, 6) / 100 * a.width / k) + 'px';
      el.style.height = Math.max(1, short / 900 / k) + 'px';
      el.style.background = color;
      el.style.boxShadow = w.effect === 'glow' ? `0 0 ${size * 0.02 + 6}px ${color}` : w.effect === 'shadow' ? '0 1px 6px rgba(0,0,0,0.35)' : 'none';
      return;
    }
    el.style.fontFamily = FONTS[w.font] || FONTS.segoe;
    el.style.fontWeight = String(clamp(w.weight, 100, 900, 300));
    el.style.fontStyle = w.italic ? 'italic' : 'normal';
    el.style.fontSize = size + 'px';
    el.style.lineHeight = w.format === 'stack' ? '0.86' : '1.05';
    el.style.letterSpacing = clamp(w.spacing, -0.1, 1, 0) + 'em';
    el.style.textTransform = w.upper ? 'uppercase' : 'none';
    el.style.color = color;
    // Soft shadow: readable on any wallpaper without looking like a sticker. Glow: neon in the text's own colour.
    el.style.textShadow = w.effect === 'glow'
      ? `0 0 ${size * 0.06}px ${color}, 0 0 ${size * 0.22}px ${color}99, 0 0 ${size * 0.5}px ${color}55`
      : w.effect === 'shadow'
        ? `0 ${Math.max(1, size * 0.02)}px ${Math.max(2, size * 0.08)}px rgba(0,0,0,0.35), 0 0 ${size * 0.4}px rgba(0,0,0,0.18)`
        : 'none';
  }

  /**
   * Renders widgets into container. list: widgets with area = {x, y, width, height} in physical px within the
   * container; k = physical px per CSS px. Returns a handle with update(), dispose() and the elements by id.
   */
  function render(list, container, k, opts) {
    const layer = document.createElement('div');
    layer.className = 'widgets';
    container.appendChild(layer);
    const items = [];
    for (const w of Array.isArray(list) ? list.slice(0, 12) : []) {
      if (!w || !KINDS.includes(w.kind) || !w.area || !(w.area.width > 0 && w.area.height > 0)) continue;
      const el = document.createElement('div');
      el.className = 'widget widget-' + w.kind;
      if (opts && opts.editing && typeof w.id === 'string') el.dataset.id = w.id;
      style(el, w, k > 0 ? k : 1);
      layer.appendChild(el);
      items.push({ w, el });
    }
    let timer = 0;
    // Live values for the cards (focus timer, weather, music); the editor shows samples instead.
    let data = opts && opts.editing ? SAMPLE : (opts && opts.data) || {};
    // Seconds ticking: a clock with seconds, or a focus timer (its countdown).
    const seconds = items.some(i => i.w.kind === 'clock' && /s$/.test(i.w.format || '') || i.w.kind === 'timer');
    const update = () => {
      const d = new Date();
      for (const { w, el } of items) {
        if (w.kind === 'divider') continue;
        if (CARD_KINDS.includes(w.kind)) { drawCard(el, w, data); continue; }
        const t = textOf(w, d);
        if (el.textContent !== t) el.textContent = t;
      }
    };
    // A click on the desktop at CSS px (x, y) of this window: the action under it, or null.
    // A forgiving target (desktop clicks are casual): a few px around each button, and the nearest button wins
    // where the margins of neighbours overlap.
    const hit = (x, y) => {
      let best = null, bestDist = Infinity;
      for (const { w, el } of items) {
        if (!CARD_KINDS.includes(w.kind)) continue;
        for (const b of el.querySelectorAll('[data-action]')) {
          const r = b.getBoundingClientRect();
          const pad2 = Math.max(4, r.height * 0.25);
          if (x < r.left - pad2 || x > r.right + pad2 || y < r.top - pad2 || y > r.bottom + pad2) continue;
          const dx = Math.max(r.left - x, 0, x - r.right), dy = Math.max(r.top - y, 0, y - r.bottom);
          const dist = dx * dx + dy * dy;
          if (dist < bestDist) {
            bestDist = dist;
            best = { id: w.id, action: b.dataset.action, line: b.dataset.line !== undefined ? Number(b.dataset.line) : undefined };
          }
        }
      }
      return best;
    };
    const schedule = () => {
      const now = Date.now();
      const step = seconds ? 1000 : 60000;
      timer = setTimeout(() => { update(); schedule(); }, step - (now % step) + 15);
    };
    update();
    if (items.length && !(opts && opts.static)) schedule();
    // A suspended page skips timers; catch up the moment it's visible again.
    const onVisible = () => { if (document.visibilityState === 'visible') update(); };
    document.addEventListener('visibilitychange', onVisible);

    // ---- motion: lean towards the cursor, pulse with the music
    const motion = opts && opts.motion && (opts.motion.follow || opts.motion.pulse) && typeof opts.getView === 'function' ? opts.motion : null;
    let raf = 0, idle = 0, paused = false, lastPulse = 0, lastDrawn = 0;
    const centre = (w) => ({ x: (w.area.x + clamp(w.x, 0, 1, 0.5) * w.area.width) / k, y: (w.area.y + clamp(w.y, 0, 1, 0.4) * w.area.height) / k });
    const rest = () => { for (const { el } of items) if (el.style.transform !== el.dataset.base) el.style.transform = el.dataset.base; };
    const active = () => (motion.follow && window.WavelitPointer && window.WavelitPointer.isActive())
      || (motion.pulse && window.WavelitAudio && window.WavelitAudio.isActive());
    function frame(now) {
      raf = 0;
      if (paused || !motion) return;
      // Drawn on the page's frame clock, on the same refreshes as the wallpaper (an extra frame in between would make
      // the whole page present again); without it, at most ~66 times a second.
      const clock = window.WavelitFrameClock;
      if (now && (clock ? !clock.due(now, 60) : now - lastDrawn < MIN_FRAME_MS)) { raf = requestAnimationFrame(frame); return; }
      lastDrawn = now || 0;
      if (!active()) { rest(); idle = setTimeout(() => { idle = 0; if (!paused) frame(); }, IDLE_CHECK_MS); return; }
      // Moving widgets keep the page at full rate.
      if (clock && now) clock.wake(now, 300);
      const v = opts.getView();
      let cursor = null;
      if (motion.follow && window.WavelitPointer) {
        // The pointer comes in canvas units (k px per unit, y flipped by sample); map it into this window's CSS px.
        const s = window.WavelitPointer.sample(1, v.canvas.height);
        if (s.pointer[2] > 0.001) cursor = { x: (s.pointer[0] - v.viewport.x) / k, y: (v.canvas.height - s.pointer[1] - v.viewport.y) / k, p: s.pointer[2] };
      }
      let pulse = 0;
      if (motion.pulse && window.WavelitAudio) {
        pulse = window.WavelitAudio.sample().beat[0];   // already eased by presence (audio.js)
      }
      lastPulse = pulse;
      for (const { w, el } of items) {
        const short = Math.min(w.area.width, w.area.height) / k;
        let dx = 0, dy = 0;
        if (cursor) {
          const c = centre(w);
          // Lean a fraction of the way towards the cursor, with a soft falloff so far-off cursors barely count.
          const rx = (cursor.x - c.x) / short, ry = (cursor.y - c.y) / short;
          const dist = Math.hypot(rx, ry);
          const fall = Math.exp(-dist * dist * 0.8);
          dx = Math.max(-1, Math.min(1, rx)) * LEAN * short * cursor.p * (0.35 + 0.65 * fall);
          dy = Math.max(-1, Math.min(1, ry)) * LEAN * short * cursor.p * (0.35 + 0.65 * fall);
        }
        const scale = 1 + PULSE * pulse;
        el.style.transform = `${el.dataset.base} translate(${dx.toFixed(2)}px, ${dy.toFixed(2)}px) scale(${scale.toFixed(4)})`;
      }
      raf = requestAnimationFrame(frame);
    }
    const start = () => { if (motion && !raf && !idle && !paused) raf = requestAnimationFrame(frame); };
    const stop = () => { if (raf) cancelAnimationFrame(raf); raf = 0; clearTimeout(idle); idle = 0; };
    start();

    return {
      layer,
      elements: new Map(items.map(i => [i.w.id, i.el])),
      update,
      /** New live values for the cards ({ focus, weather, music }); merged, then drawn. */
      setData(next) {
        if (!next || typeof next !== 'object' || (opts && opts.editing)) return;
        data = Object.assign({}, data, next);
        update();
      },
      hit,
      /** Freezes motion (the wallpaper is paused); the clock keeps ticking. */
      pause() { paused = true; stop(); rest(); },
      resume() { paused = false; start(); },
      dispose() {
        clearTimeout(timer);
        stop();
        document.removeEventListener('visibilitychange', onVisible);
        layer.remove();
      },
    };
  }

  window.WavelitWidgets = { render, fonts: Object.keys(FONTS), textOf };
})();

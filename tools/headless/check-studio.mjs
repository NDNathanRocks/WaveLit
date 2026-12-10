// The Studio lab on Wavelit's own content (round 14), in headless Chrome with the real Web/*.js:
//   - every wl* building block compiles, alone and all together;
//   - every built-in shader and overlay passes the look checks (not too bright, no flashing, not covering, moving),
//     so the thresholds in LabLook (ShaderStudio.cs) never reject the app's own good work;
//   - known-bad samples are caught.
//   node tools/headless/check-studio.mjs
import { spawn } from 'node:child_process';
import { readFileSync, existsSync, mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { loadBuiltIns } from './builtins.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const chrome = ['C:/Program Files/Google/Chrome/Application/chrome.exe', 'C:/Program Files (x86)/Google/Chrome/Application/chrome.exe'].find(existsSync);
if (!chrome) { console.error('Chrome not found'); process.exit(2); }

// The limits, read from ShaderStudio.cs so this never drifts.
const cs = readFileSync(path.join(here, '../../src/Wavelit.Core/Create/Shaders/ShaderStudio.cs'), 'utf8');
const lim = Object.fromEntries([...cs.match(/public const double (MaxBright[^;]*);/)[1].matchAll(/(\w+) = ([\d.]+)/g)].map(m => [m[1], Number(m[2])]));
const problem = (kind, l) => {
  if (!l) return 'no look';
  if (l.flash > lim.MaxFlash) return `flash ${l.flash.toFixed(3)}`;
  if (kind === 'wallpaper' && (l.bright > lim.MaxBright || l.whiteShare > lim.MaxWhiteShare)) return `bright ${l.bright.toFixed(2)} white ${l.whiteShare.toFixed(2)}`;
  if (kind === 'overlay' && l.cover > lim.MaxCover) return `cover ${l.cover.toFixed(2)}`;
  if (kind === 'wallpaper' && l.motion < lim.MinMotion) return `motion ${l.motion}`;
  return null;
};

const port = 9300 + Math.floor(Math.random() * 500);
const profile = mkdtempSync(path.join(tmpdir(), 'wavelit-headless-'));
const proc = spawn(chrome, ['--headless=new', `--remote-debugging-port=${port}`, `--user-data-dir=${profile}`,
  '--use-angle=swiftshader', '--enable-unsafe-swiftshader', '--allow-file-access-from-files', '--disable-web-security',
  '--no-first-run', '--disable-gpu-watchdog', 'about:blank'], { stdio: 'ignore' });
const sleep = (ms) => new Promise(r => setTimeout(r, ms));
let failures = 0;
const say = (bad, text) => { if (bad) failures++; console.log(`${bad ? 'FAIL' : 'ok  '} ${text}`); };
try {
  let list;
  for (let i = 0; i < 50 && !list; i++) { try { list = await (await fetch(`http://127.0.0.1:${port}/json`)).json(); } catch { await sleep(200); } }
  const ws = new WebSocket(list.find(t => t.type === 'page').webSocketDebuggerUrl);
  await new Promise((res, rej) => { ws.onopen = res; ws.onerror = rej; });
  let id = 0; const pending = new Map();
  ws.onmessage = (e) => { const m = JSON.parse(e.data); if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); } };
  const send = (method, params) => new Promise(res => { const n = ++id; pending.set(n, res); ws.send(JSON.stringify({ id: n, method, params })); });
  const evaluate = async (expression) => {
    const r = await send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
    if (r.result.exceptionDetails) throw new Error(JSON.stringify(r.result.exceptionDetails).slice(0, 400));
    return r.result.result.value;
  };
  await send('Runtime.enable');
  await send('Page.navigate', { url: pathToFileURL(path.join(here, 'studio-harness.html')).href });
  for (let i = 0; i < 50 && !(await evaluate('window.__posted.some(m => m.type === "ready")')); i++) await sleep(100);
  const check = (kind, code) => evaluate(`window.__check(${JSON.stringify(kind)}, ${JSON.stringify(code)})`);

  // Building blocks.
  const runtimeJs = readFileSync(path.join(here, '../../src/Wavelit.App/Web/shader-runtime.js'), 'utf8');
  const names = [...runtimeJs.matchAll(/\{ name: '(wl\w+)'/g)].map(m => m[1]);
  const uses = {
    wlHash: 'float v = wlHash(fragCoord);', wlHash2: 'float v = wlHash2(fragCoord).x;', wlNoise: 'float v = wlNoise(wlSpace(fragCoord) * 4.0 + iTime);',
    wlFbm: 'float v = wlFbm(wlSpace(fragCoord) * 3.0 + iTime * 0.1, 4);', wlPalette: 'float v = wlPalette(iTime * 0.1, vec3(0.5), vec3(0.5), vec3(1.0), vec3(0.0, 0.33, 0.67)).g;',
    wlTonemap: 'float v = wlTonemap(vec3(2.0, 0.5, 0.1) * (0.5 + 0.5 * sin(iTime))).r;', wlGrain: 'float v = wlGrain(vec3(0.2 + 0.1 * sin(iTime)), fragCoord).r;',
    wlGlow: 'float v = wlGlow(length(wlSpace(fragCoord) - 0.2 * vec2(sin(iTime), 0.0)), 0.05);', wlStars: 'float v = wlStars(wlSpace(fragCoord), 40.0);',
    wlSpace: 'float v = fract(wlSpace(fragCoord).x + iTime * 0.1);', wlRot: 'float v = fract((wlRot(iTime * 0.1) * wlSpace(fragCoord)).x);',
  };
  for (const n of names) {
    if (!uses[n]) { say(true, `block ${n} has no use in this check`); continue; }
    const r = await check('wallpaper', `void mainImage(out vec4 o, in vec2 fragCoord) { ${uses[n]} o = vec4(vec3(v * 0.4), 1.0); }`);
    say(!r || !r.ok, `block ${n} compiles${r && !r.ok ? ': ' + r.error : ''}`);
  }
  const all = `void mainImage(out vec4 o, in vec2 fragCoord) { float s = 0.0;\n${Object.values(uses).map((u, i) => u.replace('float v', 'float v' + i) + ` s += v${i};`).join('\n')}\n o = vec4(vec3(fract(s) * 0.4), 1.0); }`;
  const rAll = await check('wallpaper', all);
  say(!rAll || !rAll.ok, `all blocks together${rAll && !rAll.ok ? ': ' + rAll.error : ''}`);
  const own = await check('wallpaper', 'float wlHash(vec2 p) { return fract(sin(dot(p, vec2(12.9, 78.2))) * 43758.5); }\nvoid mainImage(out vec4 o, in vec2 f) { o = vec4(vec3(wlHash(f) * 0.3 + 0.1 * sin(iTime)), 1.0); }');
  say(!own || !own.ok, 'a shader that defines its own wlHash still compiles');
  const line = await check('wallpaper', 'void mainImage(out vec4 o, in vec2 f) {\n  float x = wlNoise(f);\n  o = vec4(oops);\n}');
  say(!line || line.ok || !/\b3\b/.test(line.error), `compile errors point at the user's line (${line && line.error ? line.error.split('\n')[0].slice(0, 80) : '?'})`);

  // Built-in wallpapers and overlays pass the look checks.
  const { defs, source } = loadBuiltIns();
  for (const key of Object.keys(defs)) {
    const r = await check('wallpaper', source(key));
    const p = r && r.ok ? problem('wallpaper', r.look) : (r ? r.error : 'no answer');
    say(!!p, `built-in ${key}${p ? ': ' + p : ''} ${r && r.look ? JSON.stringify(Object.fromEntries(Object.entries(r.look).map(([k, v]) => [k, +v.toFixed(3)]))) : ''}`);
  }
  const styles = await evaluate('window.WavelitInteractive.styles');
  for (const s of styles) {
    const code = await evaluate(`window.WavelitInteractive.code(${JSON.stringify(s)}).slice(window.WavelitInteractive.common.length)`);
    const r = await check('overlay', code);
    const p = r && r.ok ? problem('overlay', r.look) : (r ? r.error : 'no answer');
    say(!!p, `overlay ${s}${p ? ': ' + p : ''} ${r && r.look ? `cover=${r.look.cover.toFixed(3)} flash=${r.look.flash.toFixed(3)} motion=${r.look.motion} ms=${r.frameMs.toFixed(0)}` : ''}`);
  }

  // The overlay example in the AI prompt compiles, draws and passes (it's what the model copies).
  const promptCs = readFileSync(path.join(here, '../../src/Wavelit.Core/Create/Shaders/ShaderPrompt.cs'), 'utf8').replace(/\r\n/g, '\n');
  const ex = /private const string OverlayExample = """\n([\s\S]*?)\n([ \t]*)""";/.exec(promptCs);
  if (!ex) say(true, 'overlay example not found in ShaderPrompt.cs');
  else {
    const code = ex[1].split('\n').map(l => l.slice(Math.min(ex[2].length, l.length - l.trimStart().length))).join('\n');
    const r = await check('overlay', code);
    const p = r && r.ok ? (problem('overlay', r.look) || (r.blank ? 'blank' : null)) : (r ? r.error : 'no answer');
    say(!!p, `the prompt's overlay example${p ? ': ' + p : ''}${r && r.ok ? ` (${r.frameMs.toFixed(2)} ms at 1080p on SwiftShader, cover=${r.look.cover.toFixed(3)})` : ''}`);
  }

  // Known-bad samples are caught.
  const bad = [
    ['wallpaper', 'flashing', 'void mainImage(out vec4 o, in vec2 f) { o = vec4(vec3(step(0.5, fract(iTime * 7.0)) * 0.5), 1.0); }'],
    ['wallpaper', 'white', 'void mainImage(out vec4 o, in vec2 f) { o = vec4(vec3(0.97 + 0.02 * sin(iTime + f.x * 0.01)), 1.0); }'],
    ['wallpaper', 'frozen', 'void mainImage(out vec4 o, in vec2 f) { o = vec4(f.x / iResolution.x * 0.4, 0.1, 0.2, 1.0); }'],
    ['overlay', 'covering', 'void mainImage(out vec4 o, in vec2 f) { o = ilOut(vec3(0.5), 0.9 + 0.05 * sin(iTime)); }'],
  ];
  for (const [kind, name, code] of bad) {
    const r = await check(kind, code);
    const p = r && r.ok ? problem(kind, r.look) : null;
    say(!p, `bad sample "${name}" is caught${p ? ' (' + p + ')' : r && !r.ok ? ' ERROR ' + r.error : ''}`);
  }
} finally {
  proc.kill();
  await sleep(300);
  try { rmSync(profile, { recursive: true, force: true }); } catch { /* still locked */ }
}
console.log(failures ? `${failures} problem(s)` : 'studio lab ok');
process.exit(failures ? 1 : 0);

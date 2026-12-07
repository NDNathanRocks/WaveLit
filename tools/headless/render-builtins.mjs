// Renders built-in shaders (GLSL read straight from BuiltInShaders.cs) with the real runtime, for the gallery
// thumbnails in Assets/BuiltIn (480x307).
//   node tools/headless/render-builtins.mjs <outDir> <key> [key ...] [--time 12.5] [--size 480x307]
//   node tools/headless/render-builtins.mjs <outDir> --file my.glsl [--with Noise,PointerHelpers]   (try out new GLSL)
import { readFileSync, mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { open } from './cdp.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const args = process.argv.slice(2);
const opt = (name, fallback) => { const i = args.indexOf(name); return i >= 0 ? args.splice(i, 2)[1] : fallback; };
const time = Number(opt('--time', '12.5'));
const [width, height] = opt('--size', '480x307').split('x').map(Number);
const file = opt('--file', null);
const withLibs = opt('--with', 'Noise,PointerHelpers').split(',').filter(Boolean);
const [outDir, ...keys] = args;
if (!outDir || (!keys.length && !file)) { console.error('usage: render-builtins.mjs <outDir> <key ...> | --file x.glsl'); process.exit(2); }

// C# raw string constants: name -> resolved GLSL (concatenations of other constants followed by a """ literal).
const cs = readFileSync(path.join(here, '../../src/Wavelit.Core/Library/BuiltIn/BuiltInShaders.cs'), 'utf8').replace(/\r\n/g, '\n');
const consts = {};
for (const m of cs.matchAll(/(?:private|internal|public) const string (\w+) = ((?:\w+ \+ )*)"""\n([\s\S]*?)\n([ \t]*)""";/g)) {
  const indent = m[4].length;
  const body = m[3].split('\n').map(l => l.slice(Math.min(indent, l.length - l.trimStart().length))).join('\n');
  const parts = m[2].split('+').map(s => s.trim()).filter(Boolean);
  consts[m[1]] = parts.map(p => consts[p] ?? (() => { throw new Error('unknown constant ' + p); })()).join('') + body;
}
const defs = Object.fromEntries([...cs.matchAll(/\("(\w+)", "[^"]*", "\w+", (\w+)\)/g)].map(m => [m[1], m[2]]));

const jobs = file
  ? [{ name: path.basename(file, path.extname(file)), code: withLibs.map(l => consts[l]).join('\n') + '\n' + readFileSync(file, 'utf8') }]
  : keys.map(k => { if (!defs[k]) throw new Error('no built-in ' + k); return { name: k, code: consts[defs[k]] }; });

mkdirSync(outDir, { recursive: true });
const page = await open(path.join(here, 'harness.html'), { width, height });
try {
  for (const job of jobs) {
    const data = await page.evaluate(`(() => {
      const W = ${width}, H = ${height};
      const c = document.createElement('canvas');
      const view = () => ({ canvas: { width: W, height: H }, viewport: { x: 0, y: 0, width: W, height: H }, focus: { x: W / 2, y: H / 2, size: Math.min(W, H) } });
      const rt = new WavelitShaderRuntime(c, { name: ${JSON.stringify(job.name)}, passes: [{ type: 'image', code: ${JSON.stringify(job.code)}, inputs: [] }] },
        () => ({ fps: 60, scale: 1 }), () => ({ width: W, height: H }), view, () => ${time});
      rt.time = ${time};
      rt.render(1 / 60);
      const out = document.createElement('canvas');
      out.width = W; out.height = H;
      out.getContext('2d').drawImage(c, 0, 0);
      rt.dispose();
      return out.toDataURL('image/jpeg', 0.9);
    })()`);
    const target = path.join(outDir, job.name + '.jpg');
    writeFileSync(target, Buffer.from(data.split(',')[1], 'base64'));
    console.log('wrote', target);
  }
} finally {
  await page.close();
}

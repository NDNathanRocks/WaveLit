// Reads the built-in shaders' GLSL straight from BuiltInShaders.cs (C# raw string constants, possibly built from
// other constants: `Noise + PointerHelpers + """ ... """`), so the headless tools never drift from the app.
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));

/** { consts: name -> GLSL, defs: key -> constant name, source(key) -> GLSL } */
export function loadBuiltIns() {
  const cs = readFileSync(path.join(here, '../../src/Wavelit.Core/Library/BuiltIn/BuiltInShaders.cs'), 'utf8').replace(/\r\n/g, '\n');
  const consts = {};
  for (const m of cs.matchAll(/(?:private|internal|public) const string (\w+) = ((?:\w+ \+ )*)"""\n([\s\S]*?)\n([ \t]*)""";/g)) {
    const indent = m[4].length;
    const body = m[3].split('\n').map(l => l.slice(Math.min(indent, l.length - l.trimStart().length))).join('\n');
    const parts = m[2].split('+').map(s => s.trim()).filter(Boolean);
    consts[m[1]] = parts.map(p => { if (!(p in consts)) throw new Error('unknown constant ' + p); return consts[p]; }).join('') + body;
  }
  const defs = Object.fromEntries([...cs.matchAll(/\("(\w+)", "[^"]*", "\w+", (\w+)\)/g)].map(m => [m[1], m[2]]));
  const source = (key) => { if (!defs[key]) throw new Error('no built-in ' + key); return consts[defs[key]]; };
  return { consts, defs, source };
}

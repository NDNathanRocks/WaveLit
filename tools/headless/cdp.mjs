// Starts headless Chrome (SwiftShader WebGL) and opens a page over the DevTools protocol.
// Shared by the newer headless checks; see check-overlays.mjs for the original inline version.
import { spawn } from 'node:child_process';
import { existsSync, mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

const sleep = (ms) => new Promise(r => setTimeout(r, ms));
export { sleep };

/**
 * Opens `file` in headless Chrome. Returns { evaluate(expr), send(method, params), close() }.
 * gpu: true renders on the real graphics card (ANGLE D3D11) instead of SwiftShader, for real timings.
 */
export async function open(file, { width = 800, height = 600, gpu = false } = {}) {
  const chrome = ['C:/Program Files/Google/Chrome/Application/chrome.exe', 'C:/Program Files (x86)/Google/Chrome/Application/chrome.exe']
    .find(existsSync);
  if (!chrome) throw new Error('Chrome not found');
  const port = 9300 + Math.floor(Math.random() * 500);
  const profile = mkdtempSync(path.join(tmpdir(), 'wavelit-headless-'));
  const proc = spawn(chrome, [
    '--headless=new', `--remote-debugging-port=${port}`, `--user-data-dir=${profile}`, `--window-size=${width},${height}`,
    ...(gpu ? ['--use-angle=d3d11', '--enable-gpu', '--ignore-gpu-blocklist'] : ['--use-angle=swiftshader', '--enable-unsafe-swiftshader']),
    '--allow-file-access-from-files', '--disable-web-security',
    '--no-first-run', '--disable-gpu-watchdog', 'about:blank',
  ], { stdio: 'ignore' });

  const close = async () => {
    proc.kill();
    await sleep(300);
    try { rmSync(profile, { recursive: true, force: true }); } catch { /* Chrome may still hold a file */ }
  };

  try {
    let list;
    for (let i = 0; i < 50 && !list; i++) {
      try { list = await (await fetch(`http://127.0.0.1:${port}/json`)).json(); } catch { await sleep(200); }
    }
    if (!list) throw new Error('Chrome did not start');
    const ws = new WebSocket(list.find(t => t.type === 'page').webSocketDebuggerUrl);
    await new Promise((res, rej) => { ws.onopen = res; ws.onerror = rej; });
    let id = 0;
    const pending = new Map();
    ws.onmessage = (e) => { const m = JSON.parse(e.data); if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); } };
    const send = (method, params) => new Promise(res => { const n = ++id; pending.set(n, res); ws.send(JSON.stringify({ id: n, method, params })); });
    const evaluate = async (expression) => {
      const r = await send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
      if (r.result.exceptionDetails) throw new Error(JSON.stringify(r.result.exceptionDetails.exception || r.result.exceptionDetails));
      return r.result.result.value;
    };
    await send('Page.enable');
    await send('Runtime.enable');
    await send('Page.navigate', { url: pathToFileURL(file).href });
    for (let i = 0; i < 50 && !(await evaluate('document.readyState === "complete"').catch(() => false)); i++) await sleep(100);
    return { evaluate, send, close: async () => { ws.close(); await close(); } };
  } catch (err) {
    await close();
    throw err;
  }
}

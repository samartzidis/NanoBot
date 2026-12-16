// Takes the user guide screenshots (docs/user-guide/*.png): serves the web UI from ui/ with a fake backend
// (fake-backend.mjs) and photographs its pages in headless Chrome, as listed in shots.json.
//
//   node docs/user-guide/tools/screenshots.mjs              all shots
//   node docs/user-guide/tools/screenshots.mjs home.png     only the named ones
//
// Needs: ui/node_modules (npm install in ui/), the .NET 10 SDK, Chrome or Edge (or CHROME_PATH).
// To check a UI change at other sizes without touching the guide's images: SHOTS_JSON=<another shot list>
// and SHOTS_OUT=<folder for the images>.
// Nothing is written outside docs/user-guide/ and the temp folder, and nothing is left running.
import { spawn, spawnSync } from 'node:child_process';
import { createRequire } from 'node:module';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { createFakeBackend, defaultState } from './fake-backend.mjs';
import * as fakePictures from './fake-pictures.mjs';

const toolsDir = path.dirname(fileURLToPath(import.meta.url));
const outDir = path.resolve(process.env.SHOTS_OUT ?? path.resolve(toolsDir, '..'));
const uiDir = path.resolve(toolsDir, '../../../ui');
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

const config = JSON.parse(fs.readFileSync(process.env.SHOTS_JSON ?? path.join(toolsDir, 'shots.json'), 'utf8'));
const wanted = process.argv.slice(2);
const shots = wanted.length ? config.shots.filter(s => wanted.includes(s.file)) : config.shots;
const unknown = wanted.filter(w => !config.shots.some(s => s.file === w));
if (unknown.length) throw new Error(`Not in shots.json: ${unknown.join(', ')}`);

// 1. The settings form schema, generated from NanoBot's AppConfig
console.log('Generating the settings schema (schema-dump)...');
const schemaFile = path.join(os.tmpdir(), `nanobot-screenshots-schema-${process.pid}.json`);
const dump = spawnSync('dotnet', ['run', '--project', path.join(toolsDir, 'schema-dump'), '-p:BuildUI=false', '--', schemaFile],
  { encoding: 'utf8', maxBuffer: 16 * 1024 * 1024 });
if (dump.status !== 0) throw new Error(`schema-dump failed:\n${dump.stdout}\n${dump.stderr}${dump.error ?? ''}`);
const schema = fs.readFileSync(schemaFile, 'utf8');
fs.rmSync(schemaFile);
JSON.parse(schema); // fail here rather than with a spinner in the screenshots

// 2. The web UI from ui/, with the API answered by the fake backend
const uiRequire = createRequire(path.join(uiDir, 'package.json'));
const importFromUi = async name => import(pathToFileURL(uiRequire.resolve(name)).href);
const { createServer } = await importFromUi('vite');
const reactModule = await importFromUi('@vitejs/plugin-react');
const react = typeof reactModule.default === 'function' ? reactModule.default : reactModule.default.default;

const backend = createFakeBackend(schema);
let state = { ...defaultState };
const unhandled = new Set();

const fakeBackendPlugin = {
  name: 'nanobot-fake-backend',
  enforce: 'pre',
  // ui/src/config.ts points at localhost:8080 in dev mode; use this server instead
  resolveId(source, importer) {
    if (importer && /[\\/]src[\\/]/.test(importer) && /(^|\/)config$/.test(source)) return '\0nanobot-config';
    return null;
  },
  load(id) {
    if (id !== '\0nanobot-config') return null;
    const real = fs.readFileSync(path.join(uiDir, 'src/config.ts'), 'utf8');
    const projectUrl = /projectUrl\s*=\s*'([^']+)'/.exec(real)?.[1] ?? '';
    return `export const apiBaseUrl = window.location.origin;\nexport const projectUrl = ${JSON.stringify(projectUrl)};\n`;
  },
  configureServer(server) {
    server.middlewares.use((req, res, next) => {
      if (!req.url?.startsWith('/api/')) return next();
      req.resume(); // request bodies are not needed
      req.on('end', () => {
        const route = req.url.split('?')[0];
        const body = backend(req.method, route, state);
        if (body === undefined) {
          unhandled.add(`${req.method} ${route}`);
          res.statusCode = 404;
          return res.end();
        }
        res.setHeader('Content-Type', 'application/json');
        res.end(typeof body === 'string' ? body : JSON.stringify(body));
      });
    });
  },
};

const server = await createServer({
  root: uiDir,
  configFile: false,
  cacheDir: path.join(os.tmpdir(), 'nanobot-screenshots-vite'), // leaves ui/node_modules/.vite alone
  plugins: [react(), fakeBackendPlugin],
  server: { port: 5198, strictPort: false, open: false },
  logLevel: 'warn',
});
await server.listen();
const baseUrl = server.resolvedUrls.local[0].replace(/\/$/, '');

// 3. Headless Chrome, driven over the DevTools protocol
const chromePath = [
  process.env.CHROME_PATH,
  'C:/Program Files/Google/Chrome/Application/chrome.exe',
  'C:/Program Files (x86)/Google/Chrome/Application/chrome.exe',
  'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
  'C:/Program Files/Microsoft/Edge/Application/msedge.exe',
  '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
  '/usr/bin/google-chrome', '/usr/bin/chromium', '/usr/bin/chromium-browser',
].find(p => p && fs.existsSync(p));
if (!chromePath) throw new Error('Chrome or Edge not found; set CHROME_PATH.');

const profileDir = fs.mkdtempSync(path.join(os.tmpdir(), 'nanobot-screenshots-chrome-'));
const chrome = spawn(chromePath, [
  '--headless=new', '--remote-debugging-port=0', `--user-data-dir=${profileDir}`,
  '--no-first-run', '--no-default-browser-check', '--hide-scrollbars', 'about:blank',
], { stdio: 'ignore' });
const chromeExited = new Promise(resolve => chrome.once('exit', resolve));

let ws;
const pageErrors = [];
try {
  // Chrome writes the port it picked into the profile folder
  let port;
  for (let i = 0; i < 100 && !port; i++) {
    await sleep(100);
    try { port = fs.readFileSync(path.join(profileDir, 'DevToolsActivePort'), 'utf8').split('\n')[0]; } catch { /* not yet */ }
  }
  if (!port) throw new Error('Chrome did not start.');
  const targets = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
  ws = new WebSocket(targets.find(t => t.type === 'page').webSocketDebuggerUrl);
  await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = reject; });

  let nextId = 1;
  const pending = new Map();
  ws.onmessage = event => {
    const message = JSON.parse(event.data);
    if (message.method === 'Runtime.exceptionThrown')
      pageErrors.push(message.params.exceptionDetails.exception?.description ?? message.params.exceptionDetails.text);
    if (!message.id || !pending.has(message.id)) return;
    const { resolve, reject } = pending.get(message.id);
    pending.delete(message.id);
    if (message.error) reject(new Error(JSON.stringify(message.error)));
    else resolve(message.result);
  };
  const send = (method, params = {}) => new Promise((resolve, reject) => {
    const id = nextId++;
    pending.set(id, { resolve, reject });
    ws.send(JSON.stringify({ id, method, params }));
  });
  const evaluate = async expression => {
    const result = await send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
    if (result.exceptionDetails) throw new Error(`${expression}\n${JSON.stringify(result.exceptionDetails)}`);
    return result.result.value;
  };
  await send('Page.enable');
  await send('Runtime.enable');

  // Polls a page expression until it is truthy; returns its value, or null after `ms`
  const waitFor = async (expression, ms) => {
    for (const end = Date.now() + ms; ;) {
      // A page that reloads mid-check (Vite does after preparing its cache) counts as not ready yet
      const value = await evaluate(expression).catch(() => null);
      if (value || Date.now() > end) return value || null;
      await sleep(250);
    }
  };
  // The app bar is drawn and no settings page shows its loading animation any more
  const pageReady = '!!document.querySelector("header") && !document.querySelector("img[alt=\'Loading...\']")';

  // The first page load is slow while Vite prepares its dependency cache (and may reload the page)
  await send('Page.navigate', { url: baseUrl + '/' });
  await sleep(1000);
  if (!(await waitFor(pageReady, 120000))) throw new Error('The web UI did not load.');
  await sleep(2000);

  for (const shot of shots) {
    console.log(`${shot.file}...`);
    const viewport = config.viewports[shot.viewport];
    await send('Emulation.setDeviceMetricsOverride',
      { width: viewport.width, height: viewport.height, deviceScaleFactor: 2, mobile: viewport.mobile });
    // A phone has a touch screen: the page's "(pointer: fine)" checks then see what a phone would
    await send('Emulation.setTouchEmulationEnabled', { enabled: viewport.mobile, maxTouchPoints: viewport.mobile ? 5 : 1 });
    state = { ...defaultState, ...shot.state };
    await send('Page.navigate', { url: baseUrl + shot.page });
    await sleep(500);
    if (!(await waitFor(pageReady, 20000))) throw new Error(`${shot.file}: ${shot.page} did not finish loading.`);
    await sleep(shot.wait ?? 1000);

    for (const step of shot.steps ?? []) {
      if (step.click) {
        // The visible text of a button, link or list item (any case), or "css:<selector>"
        const found = await waitFor(`(() => {
          const q = ${JSON.stringify(step.click)};
          const el = q.startsWith('css:') ? document.querySelector(q.slice(4)) :
            [...document.querySelectorAll('button, [role=button], li, a')].find(e =>
              e.textContent.trim() === q || e.innerText.split('\\n')[0].trim().toLowerCase() === q.toLowerCase());
          if (!el) return false;
          el.scrollIntoView({ block: 'center' });
          el.click();
          return true;
        })()`, 10000);
        if (!found) throw new Error(`${shot.file}: nothing to click: ${step.click}`);
        await sleep(step.wait ?? 600);
      }
      if (step.type) {
        // Types into the field with this label (MUI adds " *" to required ones)
        const found = await waitFor(`(() => {
          const label = [...document.querySelectorAll('label')]
            .find(l => l.textContent.replace(/[\\s*]+$/, '').trim() === ${JSON.stringify(step.type.label)});
          const el = label && (document.getElementById(label.htmlFor) || label.parentElement.querySelector('input, textarea'));
          if (!el) return false;
          el.focus();
          el.select?.();
          return true;
        })()`, 10000);
        if (!found) throw new Error(`${shot.file}: no field labelled ${step.type.label}`);
        await send('Input.insertText', { text: step.type.text });
        await sleep(300);
      }
      if (step.picture) {
        // Gives the page's file picker a made-up picture from fake-pictures.mjs, as if the user had chosen it
        const draw = fakePictures[step.picture];
        if (!draw) throw new Error(`${shot.file}: no picture ${step.picture} in fake-pictures.mjs`);
        const found = await evaluate(`(async () => {
          const input = document.querySelector('input[type=file]:not([capture])') ?? document.querySelector('input[type=file]');
          if (!input) return false;
          const files = new DataTransfer();
          files.items.add(await (${draw.toString()})());
          input.files = files.files;
          input.dispatchEvent(new Event('change', { bubbles: true }));
          return true;
        })()`);
        if (!found) throw new Error(`${shot.file}: no file picker on ${shot.page}`);
        await sleep(step.wait ?? 1500);
      }
      if (step.sleep) await sleep(step.sleep);
    }

    // Clip: the whole page, or from clip.top / the top of clip.from, for clip.height (default: to the end)
    await evaluate('document.activeElement?.blur?.()');
    const clip = shot.clip ?? {};
    let top = clip.top ?? 0;
    if (clip.from) {
      top = await evaluate(`(() => {
        const text = ${JSON.stringify(clip.from.text)};
        const el = [...document.querySelectorAll('body *')].find(e => e.children.length === 0 && e.textContent.trim() === text);
        const box = el && (${JSON.stringify(clip.from.closest ?? '')} ? el.closest(${JSON.stringify(clip.from.closest ?? '*')}) : el);
        return box ? Math.max(0, Math.floor(box.getBoundingClientRect().top + window.scrollY) - 8) : null;
      })()`);
      if (top === null) throw new Error(`${shot.file}: clip start not found: ${JSON.stringify(clip.from)}`);
    }
    const pageHeight = await evaluate('Math.ceil(document.documentElement.scrollHeight)');
    const height = clip.height ?? pageHeight - top;
    const image = await send('Page.captureScreenshot', {
      format: 'png', captureBeyondViewport: true,
      clip: { x: 0, y: top, width: viewport.width, height, scale: 1 },
    });
    fs.writeFileSync(path.join(outDir, shot.file), Buffer.from(image.data, 'base64'));
    console.log(`  saved ${viewport.width}x${height}`);
  }
} finally {
  ws?.close();
  chrome.kill();
  await server.close();
  await chromeExited;
  // Chrome's helper processes can hold files for a moment after it exits
  try { fs.rmSync(profileDir, { recursive: true, force: true, maxRetries: 20, retryDelay: 250 }); } catch { /* left in the temp folder */ }
}

if (unhandled.size) console.warn(`\nAPI calls the fake backend does not answer (add them to fake-backend.mjs):\n  ${[...unhandled].join('\n  ')}`);
if (pageErrors.length) console.warn(`\nErrors in the page:\n  ${pageErrors.join('\n  ')}`);
console.log('\nDone. Look at every image before committing.');

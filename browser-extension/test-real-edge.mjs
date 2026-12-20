import assert from 'node:assert/strict';
import { spawn, spawnSync } from 'node:child_process';
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';

const [edgePath, extensionPath, nativeHostPath, profilePath, nativeManifestPath] = process.argv.slice(2);
assert.equal(process.platform, 'win32', 'The real Edge/native-messaging test runs on Windows.');
assert.ok(edgePath && extensionPath && nativeHostPath && profilePath && nativeManifestPath, 'Expected Edge, extension, native host, profile and manifest paths.');

const registryKey = 'HKCU\\Software\\Microsoft\\Edge\\NativeMessagingHosts\\com.boitier.bdm';
const originalQuery = spawnSync('reg.exe', ['query', registryKey, '/ve'], { encoding: 'utf8' });
const originalMatch = originalQuery.status === 0 ? originalQuery.stdout.match(/\(Default\)\s+REG_SZ\s+(.+)/i) : null;
const originalManifest = originalMatch?.[1]?.trim() ?? null;
let edge;
let edgeError = '';
let devToolsPort;
const extensionUrl = 'https://example.invalid/real-edge-native-message.bin';

function registry(...args) {
  const result = spawnSync('reg.exe', args, { encoding: 'utf8' });
  if (result.status !== 0) throw new Error(`Registry operation failed: ${result.stderr || result.stdout}`);
}

async function waitFor(predicate, timeoutMs, message) {
  const deadline = Date.now() + timeoutMs;
  let lastError;
  while (Date.now() < deadline) {
    try {
      const result = await predicate();
      if (result) return result;
    } catch (error) {
      lastError = error;
    }
    if (edge?.exitCode !== null) throw new Error(`Edge exited with code ${edge.exitCode}. ${lastError ?? ''}`);
    await delay(200);
  }
  throw new Error(`${message}${lastError ? ` ${lastError}` : ''}`);
}

async function getTargets() {
  const response = await fetch(`http://127.0.0.1:${devToolsPort}/json/list`);
  if (!response.ok) throw new Error(`DevTools target list returned HTTP ${response.status}.`);
  return response.json();
}

async function terminateEdge() {
  if (!edge || edge.exitCode !== null) return;
  spawnSync('taskkill.exe', ['/PID', String(edge.pid), '/T', '/F'], { encoding: 'utf8' });
  await Promise.race([new Promise(resolve => edge.once('exit', resolve)), delay(5000)]);
}

try {
  edge = spawn(edgePath, [
    '--headless=new',
    '--disable-gpu',
    '--no-first-run',
    '--no-default-browser-check',
    '--disable-background-networking',
    `--user-data-dir=${profilePath}`,
    '--remote-debugging-port=0',
    `--disable-extensions-except=${extensionPath}`,
    `--load-extension=${extensionPath}`,
    'about:blank',
  ], { stdio: ['ignore', 'ignore', 'pipe'], windowsHide: true });
  edge.stderr.setEncoding('utf8');
  edge.stderr.on('data', chunk => { edgeError = (edgeError + chunk).slice(-8000); });

  const activePortPath = path.join(profilePath, 'DevToolsActivePort');
  const activePort = await waitFor(async () => {
    const text = await readFile(activePortPath, 'utf8').catch(() => '');
    const port = Number(text.split(/\r?\n/, 1)[0]);
    return Number.isInteger(port) && port > 0 ? port : null;
  }, 30000, 'Edge did not publish its DevTools port.');
  devToolsPort = activePort;

  const worker = await waitFor(async () => {
    const targets = await getTargets();
    return targets.find(target => target.type === 'service_worker' && target.url.startsWith('chrome-extension://') && target.url.endsWith('/background.js'));
  }, 30000, 'The unpacked Edge extension service worker did not start.');
  const extensionId = new URL(worker.url).hostname;
  assert.match(extensionId, /^[a-p]{32}$/, `Edge reported an extension ID: ${extensionId}`);

  const manifest = {
    name: 'com.boitier.bdm',
    description: 'BDM real Edge integration test host',
    path: path.resolve(nativeHostPath),
    type: 'stdio',
    allowed_origins: [`chrome-extension://${extensionId}/`],
  };
  await writeFile(nativeManifestPath, JSON.stringify(manifest), 'utf8');
  registry('add', registryKey, '/ve', '/t', 'REG_SZ', '/d', path.resolve(nativeManifestPath), '/f');

  const popupUrl = `chrome-extension://${extensionId}/popup.html`;
  const newTarget = await fetch(`http://127.0.0.1:${devToolsPort}/json/new?${encodeURIComponent(popupUrl)}`, { method: 'PUT' });
  if (!newTarget.ok) throw new Error(`Could not open the extension popup context through Edge DevTools (HTTP ${newTarget.status}).`);
  const popup = await newTarget.json();
  assert.equal(popup.url, popupUrl);

  const socket = new WebSocket(popup.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => {
    socket.addEventListener('open', resolve, { once: true });
    socket.addEventListener('error', reject, { once: true });
  });
  let nextId = 1;
  const pending = new Map();
  socket.addEventListener('message', event => {
    const response = JSON.parse(event.data.toString());
    if (!response.id || !pending.has(response.id)) return;
    const { resolve, reject } = pending.get(response.id);
    pending.delete(response.id);
    if (response.error) reject(new Error(response.error.message));
    else resolve(response.result);
  });
  const command = (method, params = {}) => new Promise((resolve, reject) => {
    const id = nextId++;
    pending.set(id, { resolve, reject });
    socket.send(JSON.stringify({ id, method, params }));
  });

  await command('Runtime.enable');
  await waitFor(async () => {
    const state = await command('Runtime.evaluate', {
      expression: 'typeof chrome !== "undefined" && !!chrome.runtime',
      returnByValue: true,
    });
    return state.result?.value === true;
  }, 15000, 'Edge did not initialize the extension APIs in its popup page.');
  const expression = `(async () => JSON.stringify(await chrome.runtime.sendMessage({type:'bdm-send-current',url:${JSON.stringify(extensionUrl)}})))()`;
  const evaluation = await command('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
  if (evaluation.exceptionDetails) throw new Error(evaluation.exceptionDetails.text || 'Extension runtime evaluation failed.');
  const response = JSON.parse(evaluation.result.value);
  assert.equal(response?.ok, true, response?.error ?? 'Edge extension did not receive a successful native-host reply.');
  assert.equal(response.response?.type, 'accepted');
  assert.equal(response.response?.accepted, true);
  socket.close();
  console.log(JSON.stringify({ ok: true, browser: 'Microsoft Edge', extensionId, message: response.response.message }));
} catch (error) {
  console.error(`${error.stack ?? error}${edgeError ? `\nEdge stderr tail: ${edgeError}` : ''}`);
  process.exitCode = 1;
} finally {
  await terminateEdge();
  if (originalManifest) {
    registry('add', registryKey, '/ve', '/t', 'REG_SZ', '/d', originalManifest, '/f');
  } else if (originalQuery.status === 0) {
    spawnSync('reg.exe', ['delete', registryKey, '/ve', '/f'], { encoding: 'utf8' });
  } else {
    spawnSync('reg.exe', ['delete', registryKey, '/f'], { encoding: 'utf8' });
  }
  await rm(profilePath, { recursive: true, force: true });
}

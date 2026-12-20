import assert from 'node:assert/strict';
import { spawn, spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { cp, mkdir, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';

const [edgePath, extensionPath, nativeHostPath, profilePath, nativeManifestPath, downloadUrl, browserKind = 'edge'] = process.argv.slice(2);
assert.equal(process.platform, 'win32', 'The real Chromium/native-messaging test runs on Windows.');
assert.ok(edgePath && extensionPath && nativeHostPath && profilePath && nativeManifestPath && downloadUrl, 'Expected browser, extension, native host, profile, manifest and download URL.');
assert.ok(['edge', 'chrome'].includes(browserKind), `Unsupported Chromium target: ${browserKind}`);

const registryKey = browserKind === 'chrome'
  ? 'HKCU\\Software\\Google\\Chrome\\NativeMessagingHosts\\com.boitier.bdm'
  : 'HKCU\\Software\\Microsoft\\Edge\\NativeMessagingHosts\\com.boitier.bdm';
const originalQuery = spawnSync('reg.exe', ['query', registryKey, '/ve'], { encoding: 'utf8' });
const originalMatch = originalQuery.status === 0 ? originalQuery.stdout.match(/\(Default\)\s+REG_SZ\s+(.+)/i) : null;
const originalManifest = originalMatch?.[1]?.trim() ?? null;
let edge;
let edgeError = '';
let devToolsPort;
const extensionUrl = downloadUrl;
const testExtensionKey = 'MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAwygUuWbSsqN/dgkQokvCiD/KjTHjt760u5A8+kykRJ0VmQZNK5vde8xLoHXIlMnoxnnPnZ6mbqt9wTvROyYl9Z+XnIpbHD2yLXi67ONKT7WOByHA0YUHQ9/urTka7scfhfN/AViv6Z/zbHlk6cIT+o6kwQlE7ntpy/kNjp57l6ffS/2hXuRm+sanQFnQC9PiBIZMhRvzXRiXET626v5Cp7yYzSqjfBksOaSakXC/yUzninEJZzJ0GRXjJHayy1/vPCwre+GKa+ckt2IKe3K9sLzlmiehJi9w7JNTawcAX0HGccyPHhdhxsRJCf64kUwshlxUguXsdiWgG4vLZQlrPQIDAQAB';
const testExtensionId = [...createHash('sha256').update(Buffer.from(testExtensionKey, 'base64')).digest().subarray(0, 16)]
  .map(byte => String.fromCharCode(97 + (byte >> 4), 97 + (byte & 15))).join('');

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

async function waitForWorker(message) {
  try {
    return await waitFor(async () => {
      const targets = await getTargets();
      return targets.find(target => target.type === 'service_worker' && target.url === `chrome-extension://${testExtensionId}/background.js`);
    }, 30000, message);
  } catch (error) {
    const targets = await getTargets().catch(targetError => [{ error: targetError.message }]);
    throw new Error(`${error.message} Target snapshot: ${JSON.stringify(targets.map(({ type, url, title }) => ({ type, url, title })))}. Expected extension ID: ${testExtensionId}.`);
  }
}

async function terminateEdge() {
  if (!edge || edge.exitCode !== null) return;
  spawnSync('taskkill.exe', ['/PID', String(edge.pid), '/T', '/F'], { encoding: 'utf8' });
  await Promise.race([new Promise(resolve => edge.once('exit', resolve)), delay(5000)]);
}

try {
  const runtimeExtensionPath = path.join(profilePath, 'extension-under-test');
  await mkdir(runtimeExtensionPath, { recursive: true });
  await cp(extensionPath, runtimeExtensionPath, { recursive: true });
  const runtimeManifestPath = path.join(runtimeExtensionPath, 'manifest.json');
  const runtimeManifest = JSON.parse(await readFile(runtimeManifestPath, 'utf8'));
  runtimeManifest.key = testExtensionKey;
  await writeFile(runtimeManifestPath, JSON.stringify(runtimeManifest, null, 2), 'utf8');

  edge = spawn(edgePath, [
    '--disable-gpu',
    '--window-position=-32000,-32000',
    '--window-size=1,1',
    '--no-first-run',
    '--no-default-browser-check',
    '--disable-background-networking',
    `--user-data-dir=${profilePath}`,
    '--remote-debugging-port=0',
    `--disable-extensions-except=${runtimeExtensionPath}`,
    `--load-extension=${runtimeExtensionPath}`,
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

  let worker = await waitForWorker(`The unpacked ${browserKind} extension service worker did not start.`);
  const extensionId = testExtensionId;
  assert.equal(new URL(worker.url).hostname, extensionId, 'Edge loaded the isolated BDM extension copy.');
  assert.match(extensionId, /^[a-p]{32}$/, `Edge reported an extension ID: ${extensionId}`);

  const manifest = {
    name: 'com.boitier.bdm',
    description: `BDM real ${browserKind} integration test host`,
    path: path.resolve(nativeHostPath),
    type: 'stdio',
    allowed_origins: [`chrome-extension://${extensionId}/`],
  };
  await writeFile(nativeManifestPath, JSON.stringify(manifest), 'utf8');
  registry('add', registryKey, '/ve', '/t', 'REG_SZ', '/d', path.resolve(nativeManifestPath), '/f');

  // Edge resolves Native Messaging hosts at browser startup; restart after registration so
  // the extension worker sees the same real host configuration as an installed client.
  await terminateEdge();
  await rm(activePortPath, { force: true });
  edgeError = '';
  edge = spawn(edgePath, [
    '--disable-gpu',
    '--window-position=-32000,-32000',
    '--window-size=1,1',
    '--no-first-run',
    '--no-default-browser-check',
    '--disable-background-networking',
    `--user-data-dir=${profilePath}`,
    '--remote-debugging-port=0',
    `--disable-extensions-except=${runtimeExtensionPath}`,
    `--load-extension=${runtimeExtensionPath}`,
    'about:blank',
  ], { stdio: ['ignore', 'ignore', 'pipe'], windowsHide: true });
  edge.stderr.setEncoding('utf8');
  edge.stderr.on('data', chunk => { edgeError = (edgeError + chunk).slice(-8000); });
  devToolsPort = await waitFor(async () => {
    const text = await readFile(activePortPath, 'utf8').catch(() => '');
    const port = Number(text.split(/\r?\n/, 1)[0]);
    return Number.isInteger(port) && port > 0 ? port : null;
  }, 30000, 'Edge did not republish its DevTools port after the Native Messaging host was registered.');
  worker = await waitForWorker(`The ${browserKind} extension service worker did not restart after Native Messaging host registration.`);
  assert.equal(new URL(worker.url).hostname, extensionId, 'Edge kept the same extension ID after the restart.');

  const versionResponse = await fetch(`http://127.0.0.1:${devToolsPort}/json/version`);
  if (!versionResponse.ok) throw new Error(`DevTools version endpoint returned HTTP ${versionResponse.status}.`);
  const browserVersion = await versionResponse.json();
  const socket = new WebSocket(browserVersion.webSocketDebuggerUrl);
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
    const { sessionId, ...commandParams } = params;
    pending.set(id, { resolve, reject });
    socket.send(JSON.stringify({ id, method, params: commandParams, ...(sessionId ? { sessionId } : {}) }));
  });

  const attached = await command('Target.attachToTarget', { targetId: worker.id, flatten: true });
  const sessionId = attached.sessionId;
  const sessionCommand = (method, params = {}) => command(method, { ...params, sessionId });
  await sessionCommand('Runtime.runIfWaitingForDebugger');
  await sessionCommand('Runtime.enable');
  let extensionRuntimeState = 'not evaluated';
  try {
    await waitFor(async () => {
      const state = await sessionCommand('Runtime.evaluate', {
        expression: 'JSON.stringify({location:globalThis.location?.href, chrome:typeof globalThis.chrome, runtime:typeof globalThis.chrome?.runtime, connectNative:typeof globalThis.chrome?.runtime?.connectNative, permissions:globalThis.chrome?.runtime?.getManifest?.().permissions, runtimeKeys:Object.keys(globalThis.chrome?.runtime||{}), browserConnectNative:typeof globalThis.browser?.runtime?.connectNative})',
        returnByValue: true,
      });
      extensionRuntimeState = state.result?.value ?? JSON.stringify(state.exceptionDetails ?? state);
      const capabilities = JSON.parse(extensionRuntimeState);
      return capabilities.chrome === 'object' && capabilities.runtime === 'object' && capabilities.connectNative === 'function';
    }, 15000, 'Edge did not initialize Native Messaging APIs in the extension service worker.');
  } catch (error) {
    throw new Error(`${error.message} Last extension context: ${extensionRuntimeState}`);
  }
  const expression = `(async () => JSON.stringify(await new Promise((resolve, reject) => {
    let settled = false;
    let port;
    const finish = (callback, value) => { if (settled) return; settled = true; clearTimeout(timer); callback(value); };
    const timer = setTimeout(() => finish(reject, new Error('Edge Native Messaging timed out.')), 25000);
    try {
      port = chrome.runtime.connectNative('com.boitier.bdm');
      port.onMessage.addListener(message => { finish(resolve, message); try { port.disconnect(); } catch {} });
      port.onDisconnect.addListener(() => finish(reject, new Error(chrome.runtime.lastError?.message || 'Native host disconnected.')));
      port.postMessage({version:1,type:'add-downloads',source:'toolbar',urls:[${JSON.stringify(extensionUrl)}]});
    } catch (error) { finish(reject, error); }
  })))()`;
  const evaluation = await sessionCommand('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
  if (evaluation.exceptionDetails) throw new Error(evaluation.exceptionDetails.text || 'Edge Native Messaging evaluation failed.');
  const response = JSON.parse(evaluation.result.value);
  assert.equal(response?.type, 'accepted', response?.message ?? 'Edge extension did not receive a successful native-host reply.');
  assert.equal(response?.accepted, true);
  socket.close();
  console.log(JSON.stringify({ ok: true, browser: browserKind === 'chrome' ? 'Google Chrome' : 'Microsoft Edge', extensionId, message: response.message }));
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

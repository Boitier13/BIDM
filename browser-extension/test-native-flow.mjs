import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

const [backgroundPath, nativeHostPath, desktopPath, downloadUrl, apiNamespace = 'chrome'] = process.argv.slice(2);
assert.ok(backgroundPath && nativeHostPath && desktopPath && downloadUrl, 'Expected background script, native host, desktop app and test URL.');
assert.ok(['chrome', 'browser'].includes(apiNamespace), `Unsupported WebExtension API namespace: ${apiNamespace}`);

class EventHook {
  listeners = [];
  addListener(listener) { this.listeners.push(listener); }
  emit(...args) { for (const listener of this.listeners) listener(...args); }
}

let messageListener;
const port = {
  onMessage: new EventHook(),
  onDisconnect: new EventHook(),
  postMessage(message) {
    const body = Buffer.from(JSON.stringify(message));
    const header = Buffer.alloc(4);
    header.writeUInt32LE(body.length);
    host.stdin.write(Buffer.concat([header, body]));
  },
  disconnect() { host.stdin.end(); },
};

const host = spawn(nativeHostPath, ['--bdm-path', desktopPath], { stdio: ['pipe', 'pipe', 'pipe'] });
const hostExit = new Promise(resolve => host.once('close', resolve));
let output = Buffer.alloc(0);
let replyReceived = false;
host.stdout.on('data', chunk => {
  output = Buffer.concat([output, chunk]);
  while (output.length >= 4) {
    const length = output.readUInt32LE(0);
    if (length < 2 || length > 1024 * 1024) {
      port.onDisconnect.emit();
      host.kill();
      return;
    }
    if (output.length < length + 4) return;
    const body = output.subarray(4, length + 4);
    output = output.subarray(length + 4);
    try {
      port.onMessage.emit(JSON.parse(body.toString('utf8')));
      replyReceived = true;
    } catch {
      port.onDisconnect.emit();
    }
  }
});
host.on('close', () => {
  if (!replyReceived) port.onDisconnect.emit();
});

const api = {
  runtime: {
    onInstalled: new EventHook(),
    onStartup: new EventHook(),
    onMessage: new EventHook(),
    lastError: null,
    connectNative(name) {
      assert.equal(name, 'com.boitier.bdm');
      return port;
    },
  },
  contextMenus: {
    async removeAll() {},
    create() {},
    onClicked: new EventHook(),
  },
  storage: { local: { async get(defaults) { return defaults; } } },
};
api.runtime.onMessage.addListener = listener => { messageListener = listener; };

const context = {
  browser: apiNamespace === 'browser' ? api : null,
  chrome: apiNamespace === 'chrome' ? api : null,
  setTimeout,
  clearTimeout,
  URL,
  Promise,
  Error,
  console,
};
vm.runInNewContext(await readFile(backgroundPath, 'utf8'), context, { filename: backgroundPath });
assert.equal(typeof messageListener, 'function', 'Extension registered its toolbar-message handler.');

async function withTimeout(promise, milliseconds, message) {
  let timer;
  try {
    return await Promise.race([
      promise,
      new Promise((_, reject) => { timer = setTimeout(() => reject(new Error(message)), milliseconds); }),
    ]);
  } finally {
    clearTimeout(timer);
  }
}

const response = await withTimeout(
  Promise.resolve(messageListener({ type: 'bdm-send-current', url: downloadUrl }, {})),
  35000,
  'Extension-to-native-host flow timed out.',
);
assert.ok(response && typeof response.ok === 'boolean', 'Extension returned a result for the native-host request.');
if (response.ok) assert.ok(['accepted', 'rejected'].includes(response.response?.type), 'BDM returned a valid native-host response.');

const exitCode = await withTimeout(hostExit, 5000, 'Native host did not exit after replying.');
assert.equal(exitCode, 0, `Native host exited with code ${exitCode}.`);
console.log(JSON.stringify({
  ok: true,
  accepted: response.ok && response.response?.accepted === true,
  message: response.ok ? response.response?.message : response.error,
}));

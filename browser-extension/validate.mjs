import assert from 'node:assert/strict';
import { access, readFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.dirname(fileURLToPath(import.meta.url));
for (const browser of ['chrome', 'edge', 'firefox']) {
  const directory = path.join(root, 'packages', browser);
  const manifest = JSON.parse(await readFile(path.join(directory, 'manifest.json'), 'utf8'));
  assert.equal(manifest.name, 'BDM — Boitier Download Manager');
  assert.ok(manifest.permissions.includes('nativeMessaging'));
  assert.ok(manifest.optional_permissions.includes('downloads'));
  assert.equal(manifest.manifest_version, browser === 'firefox' ? 2 : 3);
  for (const file of ['background.js', 'popup.html', 'popup.js', 'options.html', 'options.js'])
    await access(path.join(directory, file));
}
console.log('Extension packages and manifests are structurally valid.');

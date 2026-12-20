import { cp, mkdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.dirname(fileURLToPath(import.meta.url));
const shared = ['background.js', 'popup.html', 'popup.css', 'popup.js', 'options.html', 'options.css', 'options.js'];
const targets = [
  { id: 'chrome', manifest: 'manifest.chrome.json' },
  { id: 'edge', manifest: 'manifest.chrome.json' },
  { id: 'firefox', manifest: 'manifest.firefox.json' },
];

for (const target of targets) {
  const output = path.join(root, 'packages', target.id);
  await mkdir(output, { recursive: true });
  for (const file of shared) await cp(path.join(root, file), path.join(output, file));
  const manifest = JSON.parse(await readFile(path.join(root, target.manifest), 'utf8'));
  await writeFile(path.join(output, 'manifest.json'), JSON.stringify(manifest, null, 2) + '\n');
  console.log(`Built unpacked ${target.id} extension at ${path.relative(root, output)}`);
}

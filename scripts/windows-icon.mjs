import { execFileSync } from 'node:child_process';
import { mkdtempSync, mkdirSync, readFileSync, writeFileSync, rmSync, existsSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const output = join(root, 'apps/windows/app/Assets');
let ictool;
try {
  const candidate = execFileSync('xcrun', ['--find', 'ictool'], { encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim();
  if (execFileSync(candidate, ['--help'], { encoding: 'utf8' }).includes('--export-image')) ictool = candidate;
} catch { }
if (!ictool) {
  ictool = execFileSync('mdfind', ['kMDItemFSName == ictool'], { encoding: 'utf8' }).trim().split('\n')
    .find(path => path.includes('/Icon Composer.app/') && existsSync(path));
  const bundled = '/Applications/Xcode.app/Contents/Applications/Icon Composer.app/Contents/Executables/ictool';
  if (!ictool && existsSync(bundled)) ictool = bundled;
}
if (!ictool) throw new Error('Icon Composer ictool was not found');
const temp = mkdtempSync(join(tmpdir(), 'noren-icon-'));
try {
  mkdirSync(output, { recursive: true });
  const original = join(temp, 'original.png');
  execFileSync(ictool, [join(root, 'apps/macos/Noren.icon'), '--export-image', '--output-file', original,
    '--platform', 'macOS', '--rendition', 'Default', '--width', '1024', '--height', '1024', '--scale', '1']);
  const sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
  const images = sizes.map(size => {
    const path = join(temp, `${size}.png`);
    execFileSync('sips', ['-z', String(size), String(size), original, '--out', path], { stdio: 'ignore' });
    return readFileSync(path);
  });
  const directory = Buffer.alloc(6 + sizes.length * 16);
  directory.writeUInt16LE(1, 2);
  directory.writeUInt16LE(sizes.length, 4);
  let offset = directory.length;
  sizes.forEach((size, index) => {
    const entry = 6 + index * 16;
    directory[entry] = directory[entry + 1] = size === 256 ? 0 : size;
    directory.writeUInt16LE(1, entry + 4);
    directory.writeUInt16LE(32, entry + 6);
    directory.writeUInt32LE(images[index].length, entry + 8);
    directory.writeUInt32LE(offset, entry + 12);
    offset += images[index].length;
  });
  writeFileSync(join(output, 'Noren.ico'), Buffer.concat([directory, ...images]));
  writeFileSync(join(output, 'Noren.png'), images.at(-1));
  console.log('Created apps/windows/app/Assets/Noren.ico and Noren.png');
} finally { rmSync(temp, { recursive: true, force: true }); }

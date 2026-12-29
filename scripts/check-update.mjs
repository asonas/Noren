import { createServer } from 'node:http';
import { generateKeyPairSync } from 'node:crypto';
import { spawn } from 'node:child_process';
import { mkdir, rm, writeFile, readFile, readdir, stat } from 'node:fs/promises';
import { homedir } from 'node:os';
import { resolve, join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

process.chdir(resolve(dirname(fileURLToPath(import.meta.url)), '..'));
const bundleID = 'as.ason.SansakuUpdateCheck';
const root = resolve('build/update-check.noindex');
const updateZip = 'Noren-0.0.2.zip';
const appPath = 'export/Noren.app';
const executablePath = 'Contents/MacOS/Noren';
const bin = resolve('build/release.noindex/derived/SourcePackages/artifacts/sparkle/Sparkle/bin');
const children = new Set();
const requests = [];
let stage = '準備';
let base;
let interrupted = false;

function lastLines(output) { return output.trimEnd().split('\n').slice(-20).join('\n'); }
function step(label) { stage = label; console.log(label); }
function start(command, args, options = {}) {
  const child = spawn(command, args, { stdio: ['ignore', 'pipe', 'pipe'], ...options });
  children.add(child);
  child.output = '';
  child.stdout?.on('data', chunk => { child.output += chunk; });
  child.stderr?.on('data', chunk => { child.output += chunk; });
  child.done = new Promise((resolve, reject) => {
    child.once('error', reject);
    child.once('close', code => resolve(code));
  });
  child.done.then(() => children.delete(child), () => children.delete(child));
  return child;
}
async function run(command, args) {
  const child = start(command, args);
  const code = await child.done;
  if (code !== 0) throw new Error(`${command}: exit ${code}\n${lastLines(child.output)}`);
  return child.output.trim();
}
async function waitFor(label, predicate) {
  const deadline = Date.now() + 60_000;
  while (Date.now() < deadline) {
    if (interrupted) throw new Error('中断しました');
    if (await predicate()) return;
    await delay(500);
  }
  throw new Error(`${label}: 60 秒で打ち切り`);
}
async function stop(child) {
  if (!children.has(child)) return;
  child.kill('SIGTERM');
  let timer;
  try {
    await Promise.race([child.done, new Promise(resolve => {
      timer = setTimeout(() => { child.kill('SIGKILL'); resolve(); }, 5000);
    })]);
    await child.done;
  } finally { clearTimeout(timer); }
}
const server = createServer(async (request, response) => {
  requests.push(`${request.method} ${request.url}`);
  response.setHeader('Cache-Control', 'no-store');
  try {
    const path = new URL(request.url, base).pathname;
    const name = path === '/appcast.xml' ? 'appcast.xml' : path === `/${updateZip}` ? updateZip : null;
    if (!name) { response.writeHead(404).end(); return; }
    const data = await readFile(join(root, 'feed', name));
    response.setHeader('Content-Type', name.endsWith('.xml') ? 'application/xml' : 'application/zip');
    response.setHeader('Content-Length', data.length);
    response.end(data);
  } catch { response.writeHead(404).end(); }
});
async function cleanup() {
  const stopped = await Promise.allSettled([...children].map(stop));
  await new Promise(resolve => { server.close(resolve); server.closeAllConnections(); });
  // Sparkle may reopen the updated copy; only this run's executable may be terminated.
  const executable = join(root, '0.0.1', appPath, executablePath);
  const processes = await run('ps', ['-axo', 'pid=,command=']);
  for (const line of processes.split('\n')) {
    const match = line.trim().match(/^(\d+)\s+(.+)$/);
    if (match && (match[2] === executable || match[2].startsWith(`${executable} `))) {
      try { process.kill(Number(match[1]), 'SIGTERM'); } catch (error) { if (error.code !== 'ESRCH') throw error; }
    }
  }
  // Only this test identity may be removed from the user's Library.
  await run('defaults', ['delete', bundleID]).catch(() => {});
  for (const directory of ['Caches', 'WebKit', 'HTTPStorages', 'Application Support', 'Saved Application State', 'Preferences']) {
    const parent = join(homedir(), 'Library', directory);
    const entries = await readdir(parent).catch(error => {
      if (error.code === 'ENOENT') return [];
      throw error;
    });
    for (const name of entries) {
      if (!name.startsWith(bundleID)) continue;
      if (dirname(join(parent, name)) !== parent || !name.startsWith(bundleID)) throw new Error('削除対象が確認用 bundle ID の範囲外です');
      await rm(join(parent, name), { recursive: true, force: true });
    }
  }
  const failure = stopped.find(result => result.status === 'rejected');
  if (failure) throw failure.reason;
}
for (const signal of ['SIGINT', 'SIGTERM']) {
  process.once(signal, () => {
    interrupted = true;
    for (const child of children) child.kill('SIGTERM');
  });
}

try {
  step('準備: 作業フォルダと一時 Ed25519 鍵を作成');
  await rm(root, { recursive: true, force: true });
  await mkdir(join(root, 'feed'), { recursive: true });
  const { privateKey, publicKey } = generateKeyPairSync('ed25519');
  const privateJWK = privateKey.export({ format: 'jwk' });
  const publicJWK = publicKey.export({ format: 'jwk' });
  const keyFile = join(root, 'ed25519.key');
  await writeFile(keyFile, `${Buffer.from(privateJWK.d, 'base64url').toString('base64')}\n`, { mode: 0o600 });
  const key = Buffer.from(publicJWK.x, 'base64url').toString('base64');
  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, 'localhost', resolve);
  });
  base = `http://localhost:${server.address().port}`;
  const apps = [];
  for (const [version, build] of [['0.0.1', '1'], ['0.0.2', '2']]) {
    step(`ビルド: ${version} (build ${build})`);
    const output = await run('bash', ['scripts/build-release.sh', join(root, version),
      `PRODUCT_BUNDLE_IDENTIFIER=${bundleID}`, `MARKETING_VERSION=${version}`, `CURRENT_PROJECT_VERSION=${build}`,
      `UPDATE_FEED_URL=${base}/appcast.xml`, `UPDATE_PUBLIC_KEY=${key}`]);
    const app = output.split('\n').at(-1);
    if (app !== join(root, version, appPath)) throw new Error('build-release.sh が予期しない app パスを返しました');
    const info = JSON.parse(await run('plutil', ['-convert', 'json', '-o', '-', join(app, 'Contents/Info.plist')]));
    if (info.CFBundleIdentifier !== bundleID) throw new Error('確認用 bundle ID が適用されていません');
    for (const key of ['CFBundleName', 'CFBundleDisplayName', 'CFBundleExecutable', 'CFBundleIconName']) {
      if (info[key] !== 'Noren') throw new Error(`${key} が Noren ではありません`);
    }
    for (const name of ['Noren.icns', 'Assets.car']) {
      const file = await stat(join(app, 'Contents/Resources', name));
      if (!file.isFile() || !file.size) throw new Error(`${name} を確認できません`);
    }
    apps.push(app);
  }
  step('配信: 新版 ZIP と署名付き appcast を作成');
  await run('ditto', ['-c', '-k', '--norsrc', '--noextattr', '--keepParent', apps[1], join(root, 'feed', updateZip)]);
  await run(join(bin, 'generate_appcast'), ['--ed-key-file', keyFile, '--maximum-deltas', '0', '--download-url-prefix', `${base}/`, join(root, 'feed')]);
  step('更新: 旧版を直接起動し ZIP の取得を待機');
  const executable = join(apps[0], executablePath);
  const old = start(executable, ['-SUEnableAutomaticChecks', 'YES', '-SUAutomaticallyUpdate', 'YES']);
  await waitFor('ZIP 取得', async () => {
    if (!children.has(old)) throw new Error(`更新前に旧版が終了しました\n${lastLines(old.output)}`);
    return requests.includes(`GET /${updateZip}`);
  });
  step('更新: Sparkle updater の登録を待機');
  await waitFor('updater 登録', async () => (await run('launchctl', ['list'])).includes(`${bundleID}-sparkle-updater`));
  await delay(3000);
  await stop(old);
  step('検証: 同じ場所の app が build 2 に置き換わるまで待機');
  await waitFor('app 置換', async () => {
    try { return await run('/usr/libexec/PlistBuddy', ['-c', 'Print :CFBundleVersion', join(apps[0], 'Contents/Info.plist')]) === '2'; }
    catch { return false; }
  });
  await run('codesign', ['--verify', '--deep', '--strict', apps[0]]);
  step('検証: 更新後の実行ファイルを起動して 5 秒間の生存を確認');
  const updated = start(executable, ['-SUEnableAutomaticChecks', 'NO']);
  await delay(5000);
  if (!children.has(updated)) throw new Error(`更新後のアプリが終了しました\n${lastLines(updated.output)}`);
  await stop(updated);
  step('完了: build 1 から build 2 への置換と起動を確認');
} catch (error) {
  console.error(`${stage} で失敗: ${error.message}\nserver requests:\n${requests.join('\n') || '(なし)'}`);
  process.exitCode = 1;
} finally {
  await cleanup().catch(error => {
    console.error(`片付けで失敗: ${error.message}\nserver requests:\n${requests.join('\n') || '(なし)'}`);
    process.exitCode = 1;
  });
}

import { createServer } from 'node:http';
import { spawn } from 'node:child_process';
import { mkdtemp, rm, mkdir } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { resolve, join } from 'node:path';

const executable = process.argv[2];
if (!executable) {
  console.error('使い方: node scripts/check-login-persistence.mjs <アプリの実行ファイル>');
  process.exit(1);
}

const children = new Set();
const folders = new Set();
const limit = 30_000;
let pending;
let base;

function start(command, args, options = {}) {
  const child = spawn(command, args, { stdio: 'ignore', ...options });
  children.add(child);
  child.done = new Promise((resolve, reject) => {
    child.once('error', reject);
    child.once('exit', (code, signal) => resolve({ code, signal }));
  });
  child.done.then(() => children.delete(child), () => children.delete(child));
  return child;
}

async function deadline(promise, label) {
  let timer;
  try {
    return await Promise.race([
      promise,
      new Promise((_, reject) => { timer = setTimeout(() => reject(new Error(`${label}: 30 秒で打ち切り`)), limit); }),
    ]);
  } finally { clearTimeout(timer); }
}

async function temporaryFolder() {
  const folder = await mkdtemp(join(tmpdir(), 'sansaku-login-check-'));
  folders.add(folder);
  return folder;
}

const server = createServer((request, response) => {
  const url = new URL(request.url, base);
  response.setHeader('Cache-Control', 'no-store');
  if (url.pathname === '/login') {
    response.setHeader('Set-Cookie', [
      'keep=test; Max-Age=2592000; Path=/; HttpOnly; SameSite=Lax',
      'session=test; Path=/; HttpOnly; SameSite=Lax',
    ]);
    response.setHeader('Content-Type', 'text/html; charset=utf-8');
    response.end(`<script>fetch('/ready?id=${url.searchParams.get('id')}')</script>`);
  } else if (url.pathname === '/ready' || url.pathname === '/me') {
    // Only names are retained; cookie values never enter the result.
    const names = (request.headers.cookie ?? '').split(';').map(part => part.trim().split('=')[0]).filter(Boolean);
    response.setHeader('Content-Type', 'text/html; charset=utf-8');
    response.end('確認しました');
    if (pending?.path === url.pathname && pending.id === url.searchParams.get('id')) {
      pending.resolve(names);
    }
  } else { response.writeHead(404).end(); }
});

async function launchAndWait(home, path, id) {
  let resolveRequest;
  const received = new Promise(resolve => { resolveRequest = resolve; });
  pending = { path: path === '/login' ? '/ready' : '/me', id, resolve: resolveRequest };
  const child = start(resolve(executable), ['-startURL', `${base}${path}?id=${id}`], {
    env: { ...process.env, CFFIXED_USER_HOME: home },
  });
  try {
    const names = await deadline(Promise.race([
      received,
      child.done.then(() => { throw new Error('ページの確認前にアプリが終了しました'); }),
    ]), path);
    return { child, names };
  } finally { pending = undefined; }
}

async function stop(child, mode) {
  if (mode === '通常終了') {
    const quit = start('osascript', ['-l', 'JavaScript', '-e',
      'function run(a){ObjC.import("AppKit"); return $.NSRunningApplication.runningApplicationWithProcessIdentifier(Number(a[0])).terminate}',
      String(child.pid)], { stdio: ['ignore', 'pipe', 'ignore'] });
    let output = '';
    quit.stdout.setEncoding('utf8');
    quit.stdout.on('data', chunk => { output += chunk; });
    const closed = new Promise(resolve => quit.once('close', resolve));
    const result = await deadline(Promise.all([quit.done, closed]).then(([result]) => result), '終了要求');
    if (result.code !== 0 || output.trim() !== 'true') throw new Error('終了要求に失敗しました');
  } else { child.kill('SIGKILL'); }
  await deadline(child.done, 'アプリ終了');
}

async function removeFolder(folder) {
  try {
    await rm(folder, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
    folders.delete(folder);
  } catch (error) {
    console.error(`一時フォルダの片付けに失敗しました: ${folder}: ${error.message}`);
  }
}

async function cleanup() {
  for (const child of children) child.kill('SIGKILL');
  await Promise.allSettled([...children].map(child => child.done));
  await new Promise(resolve => { server.close(resolve); server.closeAllConnections(); });
  await Promise.all([...folders].map(removeFolder));
}

let interrupted = false;
for (const signal of ['SIGINT', 'SIGTERM']) {
  process.once(signal, () => {
    interrupted = true;
    cleanup().finally(() => process.exit(1));
  });
}

try {
  await deadline(new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', resolve);
  }), 'サーバー起動');
  base = `http://127.0.0.1:${server.address().port}`;
  let passed = 0;
  for (const mode of ['通常終了', '強制終了']) {
    for (let attempt = 1; attempt <= 3; attempt++) {
      const home = await temporaryFolder();
      await mkdir(join(home, 'Library'), { recursive: true });
      let result;
      try {
        const id = `${mode === '通常終了' ? 'normal' : 'kill'}-${attempt}`;
        const first = await launchAndWait(home, '/login', id);
        await stop(first.child, mode);
        const second = await launchAndWait(home, '/me', id);
        await stop(second.child, '通常終了');
        const keep = second.names.includes('keep');
        if (keep) passed++;
        result = `keep=${keep ? 'あり' : 'なし'} session=${second.names.includes('session') ? 'あり' : 'なし'}`;
      } catch (error) {
        result = `失敗: ${error.message}`;
        for (const child of [...children]) child.kill('SIGKILL');
        await Promise.allSettled([...children].map(child => child.done));
      } finally {
        await removeFolder(home);
      }
      console.log(`${mode} ${attempt}/3: ${result}`);
    }
  }
  console.log(`集計: 期限付き cookie が残った試行 ${passed}/6`);
  process.exitCode = passed === 6 ? 0 : 1;
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
} finally {
  if (!interrupted) await cleanup();
}

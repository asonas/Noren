import { spawn } from 'node:child_process';
import { createHash, randomBytes } from 'node:crypto';
import { existsSync } from 'node:fs';
import { mkdir, readFile, rm, writeFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { homedir } from 'node:os';
import { dirname, resolve, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';
import { articleHTML, seedSQL } from './local-konpeito-seed.mjs';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const copy = join(root, 'build/local-konpeito');
const source = resolve((process.env.KONPEITO_SOURCE ?? join(homedir(), 'ghq/github.com/shikakun/konpeito')).replace(/^~\//, `${homedir()}/`));
const args = process.argv.slice(2);
let port = 5199;
let articlePort = 5198;
let command = [];
for (let i = 0; i < args.length; i++) {
  if (args[i] === '--') { command = args.slice(i + 1); break; }
  if (!['--port', '--article-port'].includes(args[i])) throw new Error(`Unknown option: ${args[i]}`);
  const name = args[i];
  const value = Number(args[++i]);
  if (!Number.isInteger(value) || value < 1 || value > 65535) throw new Error('Invalid port');
  if (name === '--port') port = value; else articlePort = value;
}
if (args.includes('--') && command.length === 0) throw new Error('Missing command after --');
if (port === articlePort) throw new Error('Ports must differ');
if (copy === source || source.startsWith(copy + '/')) throw new Error('Source must be outside the disposable copy');

const children = new Set();
let stopping = false;
const controller = new AbortController();
function start(executable, argv, cwd, options = {}) {
  if (stopping) throw new Error('Interrupted');
  const child = spawn(executable, argv, { cwd, detached: true, stdio: 'inherit', env: { ...process.env, WRANGLER_LOG_PATH: join(copy, '.sansaku-wrangler.log'), XDG_CONFIG_HOME: join(copy, '.sansaku-config') }, ...options });
  children.add(child);
  child.on('error', () => {});
  return child;
}
function completed(child) {
  return new Promise((resolve, reject) => {
    child.once('error', reject);
    child.once('exit', (code, signal) => code === 0 ? resolve(0) : reject(new Error(`Process failed (${code ?? signal})`)));
  });
}
async function run(executable, argv, cwd) { await completed(start(executable, argv, cwd)); }
async function capture(executable, argv, cwd) {
  const child = start(executable, argv, cwd, { stdio: ['ignore', 'pipe', 'inherit'] });
  let output = '';
  child.stdout.setEncoding('utf8').on('data', chunk => { output += chunk; });
  await completed(child);
  return output.trim();
}
function kill(signal) {
  for (const child of children) {
    if (!child.pid) continue;
    try { process.kill(-child.pid, signal); } catch (error) { if (error.code !== 'ESRCH') throw error; }
  }
}
function stop(signal) {
  stopping = true;
  process.exitCode = signal === 'SIGINT' ? 130 : 143;
  controller.abort();
  kill('SIGTERM');
}
process.on('SIGINT', stop);
process.on('SIGTERM', stop);
const requests = [];
const articles = createServer((req, res) => {
  const path = new URL(req.url, `http://127.0.0.1:${articlePort}`).pathname;
  if (path === '/__requests') {
    res.setHeader('Content-Type', 'application/json');
    res.end(JSON.stringify(requests));
  } else {
    requests.push({ path, authorization: req.headers.authorization !== undefined });
    res.setHeader('Content-Type', 'text/html; charset=utf-8');
    res.end(articleHTML(path));
  }
});
try {
  await mkdir(join(root, 'build'), { recursive: true });
  const head = await capture('git', ['rev-parse', 'HEAD'], source);
  const stamp = join(copy, '.sansaku-source-head');
  const previous = existsSync(stamp) ? (await readFile(stamp, 'utf8')).trim() : null;
  if (previous !== head) {
    await rm(copy, { recursive: true, force: true });
    await run('git', ['clone', '--no-hardlinks', '--no-checkout', source, copy], root);
    await run('git', ['checkout', '--detach', head], copy);
    await run('cp', ['-Rc', join(source, 'node_modules'), join(copy, 'node_modules')], root);
    await writeFile(stamp, head);
  }
  if (stopping) throw new Error('Interrupted');
  await writeFile(join(copy, '.dev.vars'), await readFile(join(copy, '.dev.vars.example')));
  await rm(join(copy, '.wrangler/state'), { recursive: true, force: true });
  const token = randomBytes(32).toString('hex');
  const seed = join(copy, '.sansaku-seed.sql');
  await writeFile(seed, seedSQL(createHash('sha256').update(token).digest('hex'), articlePort));
  await run('./node_modules/.bin/wrangler', ['d1', 'migrations', 'apply', 'DB', '--local'], copy);
  await run('./node_modules/.bin/wrangler', ['d1', 'execute', 'DB', '--local', '--file', seed], copy);
  await new Promise((resolve, reject) => { articles.once('error', reject); articles.listen(articlePort, '127.0.0.1', resolve); });
  const vite = start('./node_modules/.bin/vite', ['--host', '127.0.0.1', '--port', String(port), '--strictPort'], copy);
  const url = `http://127.0.0.1:${port}`;
  let ready = false;
  for (let attempt = 0; attempt < 120 && !stopping; attempt++) {
    if (vite.exitCode !== null) throw new Error('Vite stopped before becoming ready');
    try {
      const response = await fetch(`${url}/api/v1/bootstrap`, { headers: { Authorization: `Bearer ${token}` }, redirect: 'error', signal: AbortSignal.timeout(1000) });
      await response.arrayBuffer();
      if (response.status === 200) { ready = true; break; }
    } catch {}
    await delay(500, undefined, { signal: controller.signal });
  }
  if (!ready) throw new Error('Local konpeito did not become ready');
  if (command.length) {
    const child = start(command[0], command.slice(1), root, { env: { ...process.env, KONPEITO_URL: url, KONPEITO_TOKEN: token } });
    const exitCode = await new Promise((resolve, reject) => { child.once('error', reject); child.once('exit', (code, signal) => resolve(code ?? (signal === 'SIGINT' ? 130 : 1))); });
    if (!stopping) process.exitCode = exitCode;
  } else {
    console.log(`KONPEITO_URL=${url}\nKONPEITO_TOKEN=${token}`);
    await new Promise(resolve => controller.signal.addEventListener('abort', resolve, { once: true }));
  }
} catch (error) {
  if (!stopping) { console.error(error.message); process.exitCode = 1; }
} finally {
  kill('SIGTERM');
  articles.closeAllConnections();
  articles.close();
  await delay(500);
  kill('SIGKILL');
}

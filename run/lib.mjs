import cp from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
export const win = process.platform === 'win32', here = path.resolve(import.meta.dirname, '..');
export const base = win ? 'C:\\kpx' : fs.realpathSync('/tmp') + '/kpx', at = (...p) => path.join(base, ...p), app = at('app'), x = win ? '.exe' : '';
export const env0 = { ...process.env, EE_HOME: at('h'), EE_KNOWN: 'Runner.Worker', NEXT_TELEMETRY_DISABLED: '1', npm_config_update_notifier: 'false' };
export const sleep = ms => new Promise(r => setTimeout(r, ms));
export const run = (cmd, args, { env = {}, cwd = app, ms = 60000, input } = {}) => { const t = performance.now(), r = cp.spawnSync(cmd, args, { cwd, env: { ...env0, ...env }, encoding: 'utf8', timeout: ms, killSignal: 'SIGKILL', maxBuffer: 1e8, input }); return { ms: Math.round((performance.now() - t) * 10) / 10, code: r.error?.code === 'ETIMEDOUT' ? `HUNG, stopped after ${ms / 1000}s` : r.status ?? r.signal ?? r.error?.code, out: (r.stdout ?? '') + (r.stderr ?? ''), stdout: r.stdout ?? '' }; };
export const says = r => /RESULT \S+/.exec(r.out)?.[0] ?? `no result, exit ${r.code}: ${r.out.trim().replace(/\s+/g, ' ').slice(0, 200)}`;
export const write = (f, s, mode) => { fs.mkdirSync(path.dirname(at(f)), { recursive: true }); fs.writeFileSync(at(f), s, { mode }); };
export const asks = () => { const f = at('h', 'asks.jsonl'); const r = fs.existsSync(f) ? fs.readFileSync(f, 'utf8').trim().split('\n').filter(Boolean).map(l => JSON.parse(l)) : []; fs.rmSync(f, { force: true }); return r; };
export const start = (cmd, args, env = {}) => new Promise((ok, no) => { const p = cp.spawn(cmd, args, { env: { ...env0, ...env }, stdio: ['ignore', 'pipe', 'inherit'] }); p.stdout.on('data', d => /ready/.test(d) ? ok(p) : no(new Error(String(d)))); p.on('exit', c => no(new Error('exit ' + c))); });
export const med = a => [...a].sort((p, q) => p - q)[a.length >> 1];
export const node = process.execPath;
export function prepare() {
  fs.mkdirSync(at('h'), { recursive: true });
  const b = run('go', ['build', '-o', at('kp' + x), '.'], { cwd: path.join(here, 'kp'), ms: 240000 }); if (b.code !== 0) console.log('BUILD', b.out);
  fs.copyFileSync(at('kp' + x), at('fake-agent' + x));
  const show = "console.log('RESULT ' + (process.env.FAKE_SETTING ?? 'missing'));";
  write('app/package.json', JSON.stringify({ name: 'app', private: true, scripts: { app: 'node app.cjs', dot: 'node dot.cjs', dev: 'vite' } }));
  write('app/app.cjs', show); write('app/dot.cjs', `const r = require('dotenv').config({ quiet: true }); if (r.error) console.log('dotenv says ' + r.error.code); ${show}`);
  write('app/args.cjs', 'console.log(JSON.stringify(process.argv.slice(2)))');
  write('app/index.html', '<script type="module" src="/main.js"></script>'); write('app/main.js', 'console.log("built:" + import.meta.env.VITE_SETTING);');
  write('app/pages/index.js', "export const getServerSideProps = () => ({ props: { v: process.env.FAKE_SETTING ?? 'missing' } }); export default p => <p>{'RESULT ' + p.v}</p>;");
  write('app/dot.py', "import os\ntry:\n  from dotenv import load_dotenv; load_dotenv()\nexcept ImportError: pass\nprint('RESULT ' + os.environ.get('FAKE_SETTING', 'missing'))");
  write('app/compose.yaml', 'services:\n  a:\n    image: busybox\n    command: ["sh", "-c", "echo RESULT $$FAKE_SETTING"]\n    environment:\n      - FAKE_SETTING=${FAKE_SETTING:-missing}\n');
  write('app/compose-file.yaml', 'services:\n  a:\n    image: busybox\n    command: ["sh", "-c", "echo RESULT $$FAKE_SETTING"]\n    env_file: .env\n');
  const i = win ? cp.spawnSync('npm install --no-audit --no-fund dotenv vite@8 vite7@npm:vite@7 next@16 react@19 react-dom@19', { cwd: app, shell: true, encoding: 'utf8' }) : cp.spawnSync('npm', ['install', '--no-audit', '--no-fund', 'dotenv', 'vite@8', 'vite7@npm:vite@7', 'next@16', 'react@19', 'react-dom@19'], { cwd: app, encoding: 'utf8' });
  if (i.status !== 0) console.log(i.stdout, i.stderr);
}
export const server = (args, seconds, url, extra = {}) => { const f = at('server.txt'), o = fs.openSync(f, 'w'); const p = cp.spawn(node, args, { cwd: app, env: { ...env0, ...extra }, stdio: ['ignore', o, o], detached: !win }); let page = '';
  return sleep(1500).then(async () => { const end = Date.now() + seconds * 1000; while (Date.now() < end) { if (url) { try { page = await (await fetch(url, { signal: AbortSignal.timeout(20000) })).text(); } catch { } } if (/RESULT \S/.test(page.replace(/<!-- -->/g, ''))) break; await sleep(1000); }
    try { win ? cp.execSync(`taskkill /pid ${p.pid} /t /f`, { stdio: 'ignore' }) : process.kill(-p.pid, 'SIGKILL'); } catch { } return { code: '-', out: page.replace(/<!-- -->/g, '').replace(/</g, ' <'), log: fs.readFileSync(f, 'utf8') }; }); };
export const viteBuilt = r => { const d = at('app', 'dist', 'assets'); const m = fs.existsSync(d) && /built:"?\+?"?([\w-]+)/.exec(fs.readdirSync(d).map(f => fs.readFileSync(path.join(d, f), 'utf8')).join()); fs.rmSync(at('app', 'dist'), { recursive: true, force: true }); return m ? 'RESULT ' + m[1] : says(r); };

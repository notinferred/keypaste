// Node's NODE_OPTIONS and a virtual environment's .pth or .start file: reach, precedence, other processes, cost, failures.
import cp from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
const win = process.platform === 'win32', here = path.resolve(import.meta.dirname, '..'), base = win ? 'C:\\st' : '/tmp/st', at = (...p) => path.join(base, ...p);
fs.mkdirSync(base, { recursive: true }); fs.cpSync(path.join(here, 'start'), base, { recursive: true });
const env0 = { ...process.env, NEXT_TELEMETRY_DISABLED: '1', npm_config_update_notifier: 'false' };
const go = (cmd, args, env = {}, cwd = at('app')) => { const t = performance.now(), shell = win && /^(npm|npx)$/.test(cmd), r = cp.spawnSync(cmd, args, { cwd, shell, env: { ...env0, ...env }, encoding: 'utf8', timeout: 180000, maxBuffer: 1e8 }); return { ms: Math.round(performance.now() - t), code: r.status ?? r.signal ?? String(r.error), out: (r.stdout ?? '') + (r.stderr ?? '') }; };
const says = r => /RESULT \S+/.exec(r.out)?.[0] ?? `no result, exit ${r.code}: ${r.out.trim().replace(/\s+/g, ' ').slice(0, 250)}`;
const write = (f, s) => { fs.mkdirSync(path.dirname(at(f)), { recursive: true }); fs.writeFileSync(at(f), s); };
const hook = at('hook.cjs').replaceAll('\\', '/'), req = (mode, more) => ({ NODE_OPTIONS: `--require ${hook}`, EE_HOOK_MODE: mode, ...more });
write('app/package.json', JSON.stringify({ name: 'app', private: true, scripts: { app: 'node app.cjs' } }));
write('app/.env', 'FAKE_SETTING=from-dotenv\nVITE_SETTING=from-dotenv\n');
write('app/app.cjs', "console.log('RESULT ' + (process.env.FAKE_SETTING ?? 'missing'));");
write('app/app.mjs', "import './first.mjs';"); write('app/first.mjs', "console.log('RESULT ' + (process.env.FAKE_SETTING ?? 'missing'));");
write('app/dot.cjs', "require('dotenv').config({ quiet: true }); console.log('RESULT ' + process.env.FAKE_SETTING);");
write('app/index.html', '<script type="module" src="/main.js"></script>'); write('app/main.js', 'console.log("built:" + import.meta.env.VITE_SETTING);');
write('app/pages/index.js', "export const getServerSideProps = () => ({ props: { v: process.env.FAKE_SETTING ?? 'missing' } }); export default p => <p>{'RESULT ' + p.v}</p>;");
write('dep/package.json', JSON.stringify({ name: 'dep', version: '1.0.0', scripts: { postinstall: 'node post.js' } }));
write('dep/post.js', "require('fs').writeFileSync(require('path').join(process.env.INIT_CWD, 'post.txt'), 'RESULT ' + (process.env.FAKE_SETTING ?? 'missing'));");
const i = go('npm', ['install', '--no-audit', '--no-fund', 'dotenv', 'vite@7', 'next@16', 'react@19', 'react-dom@19']); if (i.code !== 0) console.log(i.out.slice(-600));
console.log(process.platform, 'node', process.version, 'npm', go('npm', ['--version']).out.trim());
const vite = e => { const r = go(process.execPath, ['node_modules/vite/bin/vite.js', 'build'], e); const d = at('app', 'dist', 'assets'); const m = fs.existsSync(d) && /built:"?\+?"?([\w-]+)/.exec(fs.readdirSync(d).map(f => fs.readFileSync(path.join(d, f), 'utf8')).join()); return { ...r, out: m ? 'RESULT ' + m[1] : r.out }; };
const next = e => { const f = at('next.txt'), o = fs.openSync(f, 'w'); const p = cp.spawn(process.execPath, ['node_modules/next/dist/bin/next', 'dev', '-p', '3111'], { cwd: at('app'), env: { ...env0, ...e }, stdio: ['ignore', o, o], detached: !win });
  let out = ''; for (let k = 0; k < 40 && !/RESULT \S/.test(out); k++) { cp.spawnSync(process.execPath, ['-e', 'setTimeout(()=>{},1000)'], { env: env0 }); out = cp.spawnSync('curl', ['-s', '-m', '20', 'http://localhost:3111/'], { encoding: 'utf8' }).stdout?.replace(/<!-- -->/g, '').replace(/</g, ' <') ?? ''; }
  try { win ? cp.execSync(`taskkill /pid ${p.pid} /t /f`, { stdio: 'ignore' }) : process.kill(-p.pid, 'SIGKILL'); } catch { } return { code: '-', out: out + fs.readFileSync(f, 'utf8') }; };
console.log('\n== NODE: reach and precedence');
const cases = { 'node app.cjs': e => go(process.execPath, ['app.cjs'], e), 'node app.mjs': e => go(process.execPath, ['app.mjs'], e), 'npm run': e => go('npm', ['run', 'app'], e), 'dotenv package': e => go(process.execPath, ['dot.cjs'], e), 'node --env-file=.env': e => go(process.execPath, ['--env-file=.env', 'app.cjs'], e), 'vite build': vite, 'next dev': next };
for (const [n, f] of Object.entries(cases)) for (const [m, e] of [['no hook', {}], ['--require', req('set')], ['--require, only if missing', req('if-missing')], ['--import', { NODE_OPTIONS: `--import ${pathToFileURL(at('hook.cjs'))}`, EE_HOOK_MODE: 'set' }]]) if (n !== 'next dev' || !m.startsWith('--import')) console.log(`${n} | ${m} | ${says(f(e))}`);
fs.writeFileSync(at('app', '.npmrc'), `node-options=--require ${hook}\n`);
console.log(`project .npmrc node-options, npm run | ${says(go('npm', ['run', 'app'], { EE_HOOK_MODE: 'set' }))}`); fs.rmSync(at('app', '.npmrc'));
console.log(`linked folder only | inside: ${says(go(process.execPath, ['app.cjs'], req('linked', { EE_LINKED: at('app') })))} | outside: ${says(go(process.execPath, [at('app', 'app.cjs')], req('linked', { EE_LINKED: at('app') }), base))}`);
go('npm', ['install', '--no-audit', '--no-fund', '--install-links', '--foreground-scripts', '../dep'], req('linked', { EE_LINKED: at('app') }));
const post = ['app/post.txt', 'dep/post.txt'].map(f => at(f)).find(f => fs.existsSync(f)); console.log(`a dependency's install script inside the linked folder | ${post ? fs.readFileSync(post, 'utf8') : 'script did not run'}`);
const count = (n, c, a, e, cwd) => { const log = at('log'); fs.rmSync(log, { recursive: true, force: true }); fs.mkdirSync(log); const r = go(c, a, { ...e, EE_HOOK_LOG: log }, cwd), names = {}; for (const f of fs.readdirSync(log)) { const k = fs.readFileSync(path.join(log, f), 'utf8'); names[k] = (names[k] ?? 0) + 1; } console.log(`${n} | exit ${r.code} | ran in ${fs.readdirSync(log).length}: ${JSON.stringify(names)}`); };
console.log('\n== NODE: where it runs');
count('npm --version', 'npm', ['--version'], req('set')); count('npm run app', 'npm', ['run', 'app'], req('set')); count('vite build', process.execPath, ['node_modules/vite/bin/vite.js', 'build'], req('set')); count('next build', process.execPath, ['node_modules/next/dist/bin/next', 'build'], req('set'));
const med = a => a.sort((p, q) => p - q)[a.length >> 1];
const time = (n, c, a, variants, times) => { const t = variants.map(() => []); for (let k = 0; k < times; k++) variants.forEach(([, e, x], j) => t[j].push(go(c, x ?? a, e).ms)); console.log(`${n} | ${variants.map(([m], j) => `${m} ${med(t[j])} ms`).join(' | ')} | n=${times}`); };
console.log('\n== NODE: time');
time('node -e 0', process.execPath, ['-e', '0'], [['without', {}], ['hook', req('set')], ['hook outside its folder', req('linked', { EE_LINKED: '/nowhere' })], ['hook that starts one small program', req('ask')]], 21);
time('npm --version', 'npm', ['--version'], [['without', {}], ['hook', req('set')]], 9);
console.log('\n== NODE: file missing, hook throws');
for (const [m, e] of [['missing', { NODE_OPTIONS: '--require /nowhere/hook.cjs' }], ['throws', req('throw')]]) for (const [n, c, a] of [['node app.cjs', process.execPath, ['app.cjs']], ['npm --version', 'npm', ['--version']]]) { const r = go(c, a, e); console.log(`${m} | ${n} | exit ${r.code} | ${r.out.trim().replace(/\s+/g, ' ').slice(0, 200)}`); }

console.log('\n== PYTHON');
const sys = cp.spawnSync('python3', ['--version']).status === 0 ? 'python3' : 'python'; const plain = { PYTHONPATH: '' };
go(sys, ['-m', 'pip', 'install', '--quiet', '--target', at('uv'), 'uv']); const uv = at('uv', 'bin', win ? 'uv.exe' : 'uv');
write('py/app.py', "import os; print('RESULT ' + os.environ.get('FAKE_SETTING', 'missing'))"); write('py/dot.py', "from dotenv import load_dotenv; load_dotenv(); import os; print('RESULT ' + os.environ.get('FAKE_SETTING', 'missing'))"); write('py/.env', 'FAKE_SETTING=from-dotenv\n');
write('py/test_a.py', "import os\ndef test_a(): print('RESULT ' + os.environ.get('FAKE_SETTING', 'missing'))\n");
for (const v of ['3.13', '3.15']) {
  const venv = at('venv' + v), py = path.join(venv, win ? 'Scripts\\python.exe' : 'bin/python');
  const r = go(uv, ['venv', '--quiet', '--seed', '--python', v, venv], plain, at('py')); if (r.code !== 0) { console.log(v, 'not available', r.out.slice(0, 200)); continue; }
  go(py, ['-m', 'pip', 'install', '-q', 'pytest', 'python-dotenv'], plain, at('py'));
  const site = go(py, ['-c', 'import site; print([p for p in site.getsitepackages() if p.endswith("site-packages")][0])'], plain, at('py')).out.trim(), kinds = [['.pth', 'zz_ee.pth', 'import ee_start; ee_start.start()\n'], ...(v === '3.15' ? [['.start', 'zz_ee.start', 'ee_start:start\n']] : [])];
  const run = (n, a, e, c = py) => console.log(`${v} | ${n} | ${says(go(c, a, { ...plain, ...e }, at('py')))}`);
  run('no hook, app.py', ['app.py']); const bare = []; for (let k = 0; k < 15; k++) bare.push(go(py, ['-c', '0'], plain, at('py')).ms);
  for (const [kind, file, text] of kinds) {
    fs.copyFileSync(at('ee_start.py'), path.join(site, 'ee_start.py')); fs.writeFileSync(path.join(site, file), text);
    run(kind + ', app.py', ['app.py']); run(kind + ', python-dotenv', ['dot.py']); run(kind + ', pytest', ['-m', 'pytest', '-q', '-s', 'test_a.py']); run(kind + ', python -I', ['-I', 'app.py']); run(kind + ', the computer\'s own Python', ['app.py'], {}, sys);
    count(`${v} | ${kind}, pip list`, py, ['-m', 'pip', 'list', '-q'], plain, at('py'));
    const t = []; for (let k = 0; k < 15; k++) t.push(go(py, ['-c', '0'], plain, at('py')).ms); console.log(`${v} | ${kind} time | without ${med(bare)} ms | with ${med(t)} ms | n=15`);
    run(kind + ', hook throws', ['app.py'], { EE_HOOK_MODE: 'throw' }); run(kind + ', hook exits', ['app.py'], { EE_HOOK_MODE: 'exit' });
    fs.rmSync(path.join(site, 'ee_start.py')); run(kind + ', module missing', ['app.py']); fs.rmSync(path.join(site, file));
  }
}

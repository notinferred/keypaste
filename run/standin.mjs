// Stand-ins for node, npm and others, first in PATH.
import cp from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { win, at, app, env0, sleep, run, says, write, asks, start, med, node, prepare, server, viteBuilt, x } from './lib.mjs';
if (!fs.existsSync(at('kp' + x))) prepare();
const dir = at('standins'), names = ['node', 'npm', 'npx', 'pnpm', 'yarn', 'python', 'python3', 'dotnet', 'docker']; fs.mkdirSync(dir, { recursive: true });
for (const n of names) { const f = path.join(dir, n + x); fs.rmSync(f, { force: true }); win ? fs.linkSync(at('kp' + x), f) : fs.symlinkSync(at('kp'), f); }
write('h/linked.txt', app + '\n');
const key = Object.keys(env0).find(k => k.toUpperCase() === 'PATH'), first = { [key]: dir + path.delimiter + env0[key] }, with_ = { env: first }, st = n => path.join(dir, n + x);
const v = await start(at('kp' + x), ['vault']); const agent = at('fake-agent' + x);
const line = async (n, f) => { asks(); const r = await f(); const a = asks(); console.log(`${n} | ${typeof r === 'string' ? r : says(r)} | asked ${a.length}${a[0] ? ', by ' + a[0].who.split(' < ').slice(0, 4).join(' < ') + ' -> ' + a[0].answer : ''}`); };
console.log('\n== stand-ins: reach');
await line('real npm run', () => run(win ? process.env.ComSpec : 'npm', win ? ['/c', 'npm', 'run', 'app'] : ['run', 'app']));
for (const [n, c, a, cwd] of [['npm run', 'npm', ['run', 'app']], ['node app.cjs', 'node', ['app.cjs']], ['npx vite build', 'npx', ['vite', 'build']], ['python3', win ? 'python' : 'python3', ['dot.py']], ['node outside the folder', 'node', [at('app', 'app.cjs')], at('h')]]) await line(n, () => { const r = run(st(c), a, { ...with_, ...(cwd ? { cwd } : {}) }); return n.includes('vite') ? viteBuilt(r) : r; });
await line('real node by its full path', () => run(node, ['app.cjs'], with_));
if (!win) { write('app/bin.sh', '#!/usr/bin/env node\nrequire("./app.cjs")\n', 0o755); await line('#!/usr/bin/env node', () => run('sh', ['-c', './bin.sh'], with_)); await line('npm run through a shell script', () => run('sh', ['-c', 'npm run app'], with_)); }
await line('next dev, started by npx', async () => 'see VS Code');
await line('agent runs npm run', () => run(agent, [st('npm'), 'run', 'app'], with_)); await line('agent runs cat .env', () => run(agent, win ? ['cmd', '/c', 'type', '.env'] : ['cat', '.env']).out.trim().slice(0, 90));
await line('agent prints node\'s environment', () => run(agent, [st('node'), '-p', "'RESULT ' + process.env.FAKE_SETTING"], with_));
if (!win) await line('agent detaches first', () => { run(agent, ['sh', '-c', `(nohup sh -c 'sleep 1; "${st('node')}" app.cjs > ../detached.txt' >/dev/null 2>&1 &)`], with_); run('sleep', ['3']); return fs.readFileSync(at('detached.txt'), 'utf8').trim(); });
if (process.platform === 'linux' && run('docker', ['pull', '-q', 'busybox']).code === 0) { fs.rmSync(at('app', '.env'), { force: true }); await line('docker compose, ${...}', () => run(st('docker'), ['compose', 'run', '--rm', 'a'], with_)); await line('docker compose, env_file', () => run(st('docker'), ['compose', '-f', 'compose-file.yaml', 'run', '--rm', 'a'], with_)); run('docker', ['compose', 'down']); }
console.log('\n== arguments, input, exit codes, signals');
const odd = ['', ' ', 'a b', '"', "it's", '\\', 'a\\"b', '*', '%PATH%', '$HOME', '&', '|', '^', 'é', '--x=1 2', ...(win ? [] : ['line\nbreak'])];
{ const a = run(node, ['args.cjs', ...odd]).stdout, b = run(st('node'), ['args.cjs', ...odd], with_).stdout; console.log('node arguments identical |', a === b && a.length > 5); }
{ write('app/package.json', JSON.stringify({ ...JSON.parse(fs.readFileSync(at('app', 'package.json'))), scripts: { app: 'node app.cjs', args: 'node args.cjs', seven: 'exit 7' } })); const plain = win ? cp.spawnSync('npm run -s args -- "a b" "x&y" %OS% ^^ --k=1', { cwd: app, shell: true, encoding: 'utf8' }).stdout : run('npm', ['run', '-s', 'args', '--', ...odd]).stdout, b = win ? cp.spawnSync(`"${st('npm')}" run -s args -- "a b" "x&y" %OS% ^^ --k=1`, { cwd: app, shell: true, encoding: 'utf8', env: { ...env0, ...first } }).stdout : run(st('npm'), ['run', '-s', 'args', '--', ...odd], with_).stdout; console.log('npm arguments identical |', plain === b, plain === b ? '' : plain.trim() + ' / ' + b.trim()); }
console.log('exit code |', run(st('node'), ['-e', 'process.exit(7)'], with_).code, '| npm |', run(st('npm'), ['run', '-s', 'seven'], with_).code, '| input |', run(st('node'), ['-e', 'process.stdin.pipe(process.stdout)'], { ...with_, input: 'hello' }).stdout);
await new Promise(done => { const p = cp.spawn(st('node'), ['-e', "process.on('SIGTERM', () => { console.log('caught'); process.exit(9); }); console.log(process.pid); setInterval(() => {}, 1000)"], { cwd: app, env: { ...env0, ...first } }); let o = ''; p.stdout.on('data', d => { o += d; if (/^\d+\s$/.test(o)) setTimeout(() => p.kill(), 100); }); p.on('exit', (c, s) => setTimeout(() => { const pid = +o.match(/\d+/)[0]; let alive = true; try { process.kill(pid, 0); } catch { alive = false; } console.log(`stopped | same process number ${pid === p.pid} | program saw it ${o.includes('caught')} | exit ${c ?? s} | program still running ${alive}`); done(); }, 500)); });
console.log('\n== time, median ms');
const t = (n, c, a, o) => { const r = []; for (let i = 0; i < 31; i++) r.push(run(c, a, o).ms); console.log(`${n} | ${med(r)}`); };
t('real node', node, ['-e', '0'], {}); t('stand-in outside a linked folder', st('node'), ['-e', '0'], { ...with_, cwd: at('h') }); t('stand-in inside, answered at once', st('node'), ['-e', '0'], with_);
{ asks(); run(st('node'), ['-e', '0'], with_); console.log('finding who asked, ms |', asks()[0]?.ms); }
console.log('\n== helper not running'); v.kill('SIGKILL'); await sleep(300); console.log(run(st('npm'), ['run', 'app'], with_).out.trim().replace(/\s+/g, ' '));
if (win) {
  console.log('\n== which one a new program finds'); const ps = c => cp.spawnSync('pwsh', ['-NoProfile', '-Command', c], { encoding: 'utf8' }).stdout.trim().replace(/\s+/g, ' ');
  console.log('node folders in the computer\'s PATH |', ps("[Environment]::GetEnvironmentVariable('Path','Machine') -split ';' | ? { Test-Path (Join-Path $_ 'node.exe') -ErrorAction SilentlyContinue }"));
  ps(`[Environment]::SetEnvironmentVariable('Path', '${dir};' + [Environment]::GetEnvironmentVariable('Path','User'), 'User')`); fs.writeFileSync('C:\\w.cmd', '@where node > C:\\w.txt\r\n@where npm >> C:\\w.txt\r\n'); ps('explorer.exe C:\\w.cmd; Start-Sleep 5'); console.log('opened by Explorer, stand-ins in the person\'s own PATH |', fs.existsSync('C:\\w.txt') ? fs.readFileSync('C:\\w.txt', 'utf8').trim().replace(/\s+/g, ' ') : 'did not run');
} else {
  console.log('\n== version managers'); const v2 = await start(at('kp'), ['vault']); const HOME = at('home'); fs.rmSync(HOME, { recursive: true, force: true }); fs.mkdirSync(HOME, { recursive: true });
  const linuxOs = process.platform === 'linux', arch = process.arch === 'arm64' ? 'arm64' : 'x64';
  const setup = { nvm: 'git clone -q --depth 1 -b v0.40.3 https://github.com/nvm-sh/nvm.git "$HOME/.nvm" && . "$HOME/.nvm/nvm.sh" && nvm install 22 >/dev/null 2>&1; nvm install 20 >/dev/null 2>&1', fnm: `mkdir -p "$HOME/fnm" && curl -sSfL -o "$HOME/f.zip" https://github.com/Schniz/fnm/releases/latest/download/fnm-${linuxOs ? 'linux' : 'macos'}.zip && unzip -qo "$HOME/f.zip" -d "$HOME/fnm" && chmod +x "$HOME/fnm/fnm" && "$HOME/fnm/fnm" install 22 >/dev/null 2>&1; "$HOME/fnm/fnm" install 20 >/dev/null 2>&1`, volta: `mkdir -p "$HOME/.volta/bin" && curl -sSfL https://github.com/volta-cli/volta/releases/download/v2.0.2/volta-2.0.2-${linuxOs ? 'linux' : 'macos'}.tar.gz | tar xz -C "$HOME/.volta/bin" && export VOLTA_HOME="$HOME/.volta" && "$HOME/.volta/bin/volta" setup >/dev/null 2>&1; "$HOME/.volta/bin/volta" install node@22 >/dev/null 2>&1` };
  const use = { nvm: ['. "$HOME/.nvm/nvm.sh"; nvm use 22 >/dev/null', 'nvm use 20 >/dev/null'], fnm: ['eval "$("$HOME/fnm/fnm" env --shell bash)"; "$HOME/fnm/fnm" use 22 >/dev/null 2>&1', '"$HOME/fnm/fnm" use 20 >/dev/null 2>&1'], volta: ['export VOLTA_HOME="$HOME/.volta" PATH="$HOME/.volta/bin:$PATH"', 'true'] };
  const b = c => run('bash', ['--noprofile', '--norc', '-c', c], { env: { HOME, NVM_DIR: '', PATH: env0.PATH }, ms: 120000 }); const show = 'echo "$(command -v node) $(node -v) $(node app.cjs)"';
  for (const n of Object.keys(setup)) { const s = b('unset NVM_DIR; ' + setup[n]); if (s.code !== 0) console.log(n, 'setup', s.code, s.out.slice(-200)); const put = `export PATH="${dir}:$PATH"`;
    for (const [w, c] of [['stand-ins added after it', `${use[n][0]}; ${put}; ${show}`], ['then switching version', `${use[n][0]}; ${put}; ${use[n][1]}; hash -r; ${show}`], ['stand-ins added before it', `${put}; ${use[n][0]}; ${show}`]]) console.log(`${n} | ${w} | ${b('unset NVM_DIR; ' + c).out.trim().replaceAll(base(), '').slice(0, 200)}`); }
  function base() { return at(''); }
  v2.kill('SIGKILL');
}
process.exit(0);

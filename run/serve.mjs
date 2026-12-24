// A .env that a program serves: who can read it, who is recognised, and what happens when it can't answer.
import cp from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { win, here, at, app, env0, sleep, run, says, write, asks, start, med, node, prepare, server, viteBuilt } from './lib.mjs';
const linux = process.platform === 'linux', env = at('app', '.env'), kp = at('kp'), agent = at('fake-agent');
prepare(); const py = run('python3', ['-m', 'pip', 'install', '--quiet', '--target', at('py'), 'python-dotenv']); if (py.code !== 0) console.log(py.out);
fs.copyFileSync(kp, at('app-reader'));
const pye = { env: { PYTHONPATH: at('py') } };
const docker = linux && run('docker', ['pull', '-q', 'busybox']).code === 0;
const summary = a => { const k = {}; for (const q of a) { const n = `${q.who.replace(/ < (systemd|launchd|hosted-compute|Runner|provjobd|bash|sh|sudo|init).*/i, '') || 'nobody found'} -> ${q.answer}`; k[n] = (k[n] ?? 0) + 1; } return JSON.stringify(k); };
const readers = async tag => {
  const line = async (n, f) => { asks(); const r = await f(); await sleep(100); const a = asks(); console.log(`${tag} | ${n} | ${typeof r === 'string' ? r : says(r)} | reads ${a.length}: ${summary(a)}`); };
  await line('dotenv', () => run(node, ['dot.cjs'], { ms: 8000 }));
  await line('node --env-file', () => run(node, ['--env-file=.env', 'app.cjs'], { ms: 8000 }));
  await line('npm run', () => run('npm', ['run', 'dot'], { ms: 15000 }));
  for (const v of ['vite7', 'vite']) await line(`${v} ${JSON.parse(fs.readFileSync(at('app', 'node_modules', v, 'package.json'))).version} build`, () => viteBuilt(run(node, [`node_modules/${v}/bin/vite.js`, 'build'], { ms: 20000 })));
  const every = async f => { let on = true; const loop = (async () => { while (on) { await new Promise(d => cp.spawn(at('app-reader'), ['.env'], { cwd: app, stdio: 'ignore' }).on('exit', d)); await sleep(1000); } })(); const r = await f(); on = false; await loop; return r; };
  const vite = async () => { const r = await server(['node_modules/vite/bin/vite.js', '--port', '3112'], 10); return `restarts ${(r.log.match(/restarted|restarting/g) ?? []).length}`; };
  const next = async () => { const r = await server(['node_modules/next/dist/bin/next', 'dev', '-p', '3111'], 40, 'http://localhost:3111/'); return says(r) + `, reloads ${(r.log.match(/Reload env/g) ?? []).length}`; };
  await line('vite dev for 10 s', vite); await line('vite dev, another program reading each second', () => every(vite));
  await line('next dev', next); await line('next dev left open 10 s, another program reading each second', () => every(async () => { const r = await server(['node_modules/next/dist/bin/next', 'dev', '-p', '3111'], 10); return `reloads ${(r.log.match(/Reload env/g) ?? []).length}`; }));
  await line('python-dotenv', () => run('python3', ['dot.py'], { ms: 8000, ...pye }));
  if (docker) { await line('docker compose, ${...}', () => run('docker', ['compose', 'run', '--rm', 'a'], { ms: 40000 })); await line('docker compose, env_file', () => run('docker', ['compose', '-f', 'compose-file.yaml', 'run', '--rm', 'a'], { ms: 40000 })); run('docker', ['compose', 'down']); }
  await line('cat', () => { const r = run('cat', ['.env'], { ms: 5000 }); return `cat got ${r.stdout.includes('FAKE_VALUE') ? 'THE VALUE' : 'nothing'}, exit ${r.code} ${r.out.slice(0, 80)}`; });
  await line('agent runs cat', () => `got ${run(agent, ['cat', '.env'], { ms: 5000 }).stdout.includes('FAKE_VALUE') ? 'THE VALUE' : 'nothing'}`);
  await line('agent runs the app', () => run(agent, ['npm', 'run', 'dot'], { ms: 15000 }));
  await line('agent detaches first', () => { run(agent, ['sh', '-c', `(${linux ? 'setsid ' : ''}nohup sh -c 'sleep 1; "${node}" dot.cjs > ../detached.txt' >/dev/null 2>&1 &)`]); run('sleep', ['3']); return fs.readFileSync(at('detached.txt'), 'utf8').trim(); });
  await line('git status and add', () => { run('git', ['init', '-q']); const r = run('git', ['status', '--short', '.env'], { ms: 5000 }), a = run('git', ['add', '.env'], { ms: 5000 }); return `status ${r.code} "${r.out.trim()}", add ${a.code} "${a.out.trim().slice(0, 90)}", in Git: ${run('git', ['ls-files', '.env']).out.includes('.env')}`; });
  await line('grep -r', () => { const r = run('grep', ['-rl', 'FAKE_VALUE', '.', '--exclude-dir=node_modules', '--exclude-dir=.next'], { ms: 5000 }); return `exit ${r.code} ${r.stdout.trim().slice(0, 100)}`; });
  await line('two readers at once, 20 times', async () => { let both = 0, one = 0; for (let i = 0; i < 20; i++) { const g = () => new Promise(done => { let o = ''; const p = cp.spawn(node, ['dot.cjs'], { cwd: app, env: env0 }); p.stdout.on('data', d => o += d); const k = setTimeout(() => p.kill('SIGKILL'), 5000); p.on('exit', () => { clearTimeout(k); done(o.includes('served')); }); }); const r = await Promise.all([g(), g()]); if (r[0] && r[1]) both++; else if (r[0] || r[1]) one++; } return `both got it ${both}, only one ${one}`; });
};
const race = async (tag, opt) => { const s = await start(kp, ['serve', env, ...opt]); asks(); let good = 0, leak = 0, n = 200;
  const g = c => new Promise(done => { let o = ''; const p = cp.spawn(c, ['.env'], { cwd: app }); p.stdout.on('data', d => o += d); const k = setTimeout(() => p.kill('SIGKILL'), 3000); p.on('exit', () => { clearTimeout(k); done(o.includes('FAKE_VALUE')); }); });
  for (let i = 0; i < n; i++) { const [a, c] = await Promise.all([g(at('app-reader')), g('cat')]); good += a; leak += c; }
  const a = asks(); console.log(`race, ${tag} | ${n} pairs | the app got it ${good} | cat got it ${leak} | lookup ms median ${med(a.map(q => q.ms))}, worst ${Math.max(...a.map(q => q.ms))} | nobody found ${a.filter(q => !q.readers).length} of ${a.length}`); s.kill('SIGKILL'); };
console.log(process.platform, node, process.version);
console.log('\n== named pipe'); for (const [t, o] of [['same pipe', []], ['new pipe for each reader', ['swap']]]) { const s = await start(kp, ['serve', env, ...o]); await readers(t); s.kill('SIGKILL'); }
console.log('\n== a reader that joins as another is answered'); await race('same pipe', []); await race('new pipe each time', ['swap']); await race('new pipe, looked up twice', ['swap', 'twice']);
{ const s = await start(kp, ['serve', env, 'swap']); asks(); const p = run('python3', ['-c', "import os; fd = os.open('.env', os.O_RDONLY | os.O_NONBLOCK); os.close(fd)"]); await sleep(200); console.log('a reader that left at once |', p.code, JSON.stringify(asks())); console.log('the next reader |', says(run(node, ['dot.cjs'], { ms: 5000 }))); s.kill('SIGKILL'); }
console.log('\n== who is asked about, by how the program was started'); { const s = await start(kp, ['serve', env, 'swap']); const f = at('o.txt'), job = `cd ${app} && "${node}" dot.cjs > ${f} 2>&1`;
  write('job.sh', '#!/bin/sh\n' + job + '\n', 0o755); const j = at('job.sh');
  const one = async (n, go, wait = 2500) => { fs.rmSync(f, { force: true }); asks(); const r = go(); await sleep(wait); const a = asks(); console.log(`${n} | program got ${fs.existsSync(f) ? /RESULT \S+/.exec(fs.readFileSync(f, 'utf8')) : 'nothing, exit ' + r?.code + ' ' + (r?.out ?? '').trim().slice(0, 160)} | ${a.map(q => q.answer + ': ' + (q.who || 'nobody found')).join(' ; ') || 'never asked'}`); };
  await one('plain start', () => run('sh', [j])); await one('left in the background, shell gone', () => run('sh', ['-c', `(nohup ${j} >/dev/null 2>&1 &)`])); await one('agent detaches first', () => run(agent, ['sh', '-c', `(nohup sh -c 'sleep 1; ${j}' >/dev/null 2>&1 &)`]));
  await one('tmux', () => { if (!linux) return { code: '-', out: 'skipped' }; run('sudo', ['apt-get', 'install', '-yq', 'tmux'], { ms: 90000 }); return run('tmux', ['-L', 'ee', 'new-session', '-d', j]); });
  if (linux) { run('sh', ['-c', 'sudo loginctl enable-linger $(id -un); sleep 2']); const u = 'export XDG_RUNTIME_DIR=/run/user/$(id -u); ';
    await one('service of the person (systemd --user)', () => run('sh', ['-c', u + `systemd-run --user --quiet ${j}`])); await one('cron', () => run('sh', ['-c', `sudo service cron start; echo '* * * * * ${j}' | crontab -`]), 63000); run('crontab', ['-r']);
    await one('container, .env mounted', () => { const r = run('docker', ['run', '--rm', '-v', `${env}:/e`, 'busybox', 'timeout', '5', 'cat', '/e'], { ms: 20000 }); fs.writeFileSync(f, r.out.includes('FAKE') ? 'RESULT value' : 'RESULT nothing'); return r; }); }
  else await one('launch agent', () => { const p = at('ee.plist'); fs.writeFileSync(p, `<?xml version="1.0"?><plist version="1.0"><dict><key>Label</key><string>invalid.example.job</string><key>ProgramArguments</key><array><string>/bin/sh</string><string>${j}</string></array><key>RunAtLoad</key><true/></dict></plist>`); return run('sh', ['-c', `launchctl bootstrap gui/$(id -u) ${p}`]); });
  s.kill('SIGKILL'); }
console.log('\n== locked: waits 3 s, then answers nothing'); { const s = await start(kp, ['serve', env, 'swap', 'locked']); for (const [n, a] of [['dotenv', ['dot.cjs']], ['node --env-file', ['--env-file=.env', 'app.cjs']]]) { const r = run(node, a, { ms: 10000 }); console.log(`${n} | ${r.out.trim()} | ${r.ms} ms`); } s.kill('SIGKILL'); await sleep(200); }
console.log('\n== not running, pipe left behind'); for (const [n, c, a, o] of [['dotenv', node, ['dot.cjs']], ['node --env-file', node, ['--env-file=.env', 'app.cjs']], ['python-dotenv', 'python3', ['dot.py'], pye], ['vite build', node, ['node_modules/vite/bin/vite.js', 'build']], ['next build', node, ['node_modules/next/dist/bin/next', 'build']], ['git status', 'git', ['status', '--short']], ['git add -A', 'git', ['add', '-A', '--', '.env', 'app.cjs']], ['grep -r', 'grep', ['-r', 'FAKE_VALUE', '.', '--exclude-dir=node_modules']], ['cp -R', 'cp', ['-R', '.env', '../copy.env']]]) { const r = run(c, a, { ms: 5000, ...o }); console.log(`${n} | exit ${r.code} | printed: "${r.out.trim().slice(0, 100)}"`); }
fs.rmSync(env, { force: true }); console.log('not running, pipe removed | dotenv |', run(node, ['dot.cjs']).out.trim());
process.exit(0);

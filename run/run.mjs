import { downloadAndUnzipVSCode, resolveCliArgsFromVSCodeExecutablePath } from '@vscode/test-electron';
import cp from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
const scan = createRequire(import.meta.url)('./scan.js');
const win = process.platform === 'win32', here = path.resolve(import.meta.dirname, '..');
const base = win ? 'C:\\ee' : '/tmp/ee';
fs.mkdirSync(base, { recursive: true });
const root = win ? base : fs.realpathSync(base);
const at = (...p) => path.join(root, ...p);
const sh = (c, cwd = here) => cp.execSync(c, { cwd, stdio: ['ignore', 'pipe', 'inherit'], encoding: 'utf8', maxBuffer: 1e9 });
const step = s => console.log(`\n### ${new Date().toISOString().slice(11, 19)} ${s}`);
fs.cpSync(path.join(here, 'ws'), at('ws'), { recursive: true });

step('build the sample programs');
sh('npm install --no-audit --no-fund --ignore-scripts', at('ws', 'vt'));
sh('dotnet new sln -n all --format sln && dotnet sln add cs-plain cs-settings cs-tests && dotnet build all.sln -v q', at('ws'));

step('download the editor and add-ons');
let exe = await downloadAndUnzipVSCode({ version: 'stable', cachePath: at('vscode') });
const cli = resolveCliArgsFromVSCodeExecutablePath(exe)[0];
if (!fs.existsSync(exe)) exe = path.join(path.dirname(exe), fs.readdirSync(path.dirname(exe))[0]); // the macOS program is no longer named Electron
const install = (...x) => console.log(sh(`"${cli}" --user-data-dir "${at('install')}" --extensions-dir "${at('e')}" ${x.map(i => `--install-extension "${i}"`).join(' ')} --force`).split('\n').filter(l => /success|fail/i.test(l)).join('\n'));
for (const n of ['addon', 'observer', 'driver']) {
  if (n === 'driver') fs.copyFileSync(path.join(here, 'run', 'scan.js'), path.join(here, 'ext', n, 'scan.js'));
  sh(`node "${path.join(here, 'run', 'node_modules', '@vscode', 'vsce', 'vsce')}" package --no-dependencies --allow-missing-repository -o "${at(n + '.vsix')}"`, path.join(here, 'ext', n));
}
install('ms-python.python', 'ms-dotnettools.csharp', 'vitest.explorer', at('observer.vsix'), at('driver.vsix'));

const lines = f => fs.existsSync(f) ? fs.readFileSync(f, 'utf8').trim().split('\n').map(l => JSON.parse(l)) : [];
let profile = '';
async function phase(name, extra = [], bashrc) {
  step(`phase: ${name}`);
  for (const d of ['u', 'h', 't', 'out']) { fs.rmSync(at(d), { recursive: true, force: true }); fs.mkdirSync(at(d)); }
  const env = { ...process.env, EE_OUT: at('out'), EE_PHASE: name };
  delete env.GITHUB_TOKEN; delete env.ELECTRON_RUN_AS_NODE;
  if (win) { env.APPDATA_REAL = env.APPDATA; } else {
    Object.assign(env, { HOME: at('h'), TMPDIR: at('t'), NUGET_PACKAGES: path.join(process.env.HOME, '.nuget', 'packages') });
    for (const k of Object.keys(env)) if (k.startsWith('XDG_CONFIG') || k.startsWith('XDG_CACHE') || k.startsWith('XDG_DATA_HOME')) delete env[k];
    if (process.platform === 'darwin') env.SHELL = '/bin/zsh';
    if (process.platform === 'linux') { env.SHELL = '/bin/bash'; fs.writeFileSync(at('h', '.bashrc'), bashrc ?? fs.readFileSync('/etc/skel/.bashrc')); }
  }
  if (!win && profile) fs.writeFileSync(at('h', process.platform === 'darwin' ? '.zprofile' : '.profile'), profile);
  const roots = win ? [at('u'), at('ws'), process.env.TEMP, process.env.APPDATA] : [at('u'), at('h'), at('t'), at('ws')];
  env.EE_ROOTS = JSON.stringify(roots);
  const args = [at('ws'), `--user-data-dir=${at('u')}`, `--extensions-dir=${at('e')}`, '--no-sandbox', '--disable-gpu', '--password-store=basic', '--use-inmemory-secretstorage', '--disable-workspace-trust', '--skip-welcome', '--skip-release-notes', '--disable-updates', ...extra];
  const p = cp.spawn(exe, args, { env, stdio: 'ignore' });
  const code = await Promise.race([new Promise(r => p.on('exit', r)), new Promise(r => setTimeout(r, 420000, 'timed out'))]);
  if (code === 'timed out') p.kill('SIGKILL');
  await new Promise(r => setTimeout(r, 3000));
  console.log('editor exit:', code);
  for (const r of lines(at('out', 'results.jsonl'))) console.log(JSON.stringify(r));
  console.log('-- add-on calls');
  const calls = {}; for (const c of lines(at('out', 'addon.jsonl'))) { if (c.name) c.name = c.name.replace(/\d{3,}/, 'N'); const k = `${c.what} ${c.name ?? ''} ${c.type ?? ''} ${c.request ?? ''} child=${c.child ?? ''}`; calls[k] = (calls[k] ?? 0) + 1; } console.log(calls);
  console.log('-- what the second add-on sees'); const obs = {}; for (const o of lines(at('out', 'observer.jsonl'))) { o.name = o.name.replace(/\d{3,}/, 'N'); const k = `${o.where} | ${o.name} | sees=${o.sees}`; obs[k] = (obs[k] ?? 0) + 1; } console.log(obs);
  const after = scan.files([...roots, at('e')]);
  console.log('-- files holding the value after the editor closed'); console.log(JSON.stringify(after, null, 1));
  const { DatabaseSync } = await import('node:sqlite');
  for (const f of after.hits.map(h => h.replace(/ \(.*/, '')).filter(h => h.endsWith('.vscdb'))) {
    const db = new DatabaseSync(f, { readOnly: true });
    for (const row of db.prepare('select key, value from ItemTable').all()) {
      const text = typeof row.value === 'string' ? row.value : Buffer.from(row.value).toString('utf8'), i = text.indexOf(scan.value);
      if (i >= 0) console.log(`stored in ${path.relative(root, f)} key ${row.key}: ...${text.slice(Math.max(0, i - 60), i + 30)}...`);
    }
    db.close();
  }
}
for (const which of process.argv.slice(2)) {
  if (['with', 'isolate', 'devkit'].includes(which)) install(at('addon.vsix'));
  if (which === 'devkit') install('ms-dotnettools.csdevkit');
  if (which === 'hook') { sh(`dotnet build lib -o "${at('hook')}" -v q`, path.join(here, 'hook')); Object.assign(process.env, { DOTNET_STARTUP_HOOKS: at('hook', 'hook.dll'), EE_HOOK_MODE: 'set' }); }
  if (which === 'hook-project') { sh(`dotnet build lib -o "${at('hook')}" -v q`, path.join(here, 'hook')); process.env.EE_HOOK_MODE = 'set'; for (const p of ['cs-plain', 'cs-settings', 'cs-tests']) fs.writeFileSync(at('ws', p, p + '.csproj.user'), `<Project><ItemGroup><RuntimeHostConfigurationOption Include="STARTUP_HOOKS" Value="${at('hook', 'hook.dll')}" /></ItemGroup></Project>`); sh('dotnet build all.sln -v q', at('ws')); }
  if (which === 'start') {
    fs.cpSync(path.join(here, 'start'), at('start'), { recursive: true }); fs.mkdirSync(at('hooklog'));
    const python = win ? 'python' : 'python3', py = at('ws', '.venv', win ? 'Scripts' : 'bin', win ? 'python.exe' : 'python'); delete process.env.PYTHONPATH;
    sh(`${python} -m venv "${at('ws', '.venv')}"`); sh(`"${py}" -m pip install -q pytest`);
    const site = sh(`"${py}" -c "import site; print([p for p in site.getsitepackages() if p.endswith('site-packages')][0])"`).trim();
    fs.copyFileSync(at('start', 'ee_start.py'), path.join(site, 'ee_start.py')); fs.writeFileSync(path.join(site, 'zz_ee.pth'), 'import ee_start; ee_start.start()\n');
    const f = at('ws', '.vscode', 'settings.json'), j = JSON.parse(fs.readFileSync(f)); j['python.defaultInterpreterPath'] = py; fs.writeFileSync(f, JSON.stringify(j));
    Object.assign(process.env, { NODE_OPTIONS: `--require ${at('start', 'hook.cjs').replaceAll('\\', '/')}`, EE_HOOK_MODE: 'set', EE_HOOK_LOG: at('hooklog') });
  }
  let helper;
  if (which === 'standins' || which.startsWith('served')) {
    fs.rmSync(at('kh'), { recursive: true, force: true }); fs.mkdirSync(at('kh')); fs.writeFileSync(at('kh', 'linked.txt'), at('ws') + '\n'); const kp = at(win ? 'kp.exe' : 'kp'); sh(`go build -o "${kp}" .`, path.join(here, 'kp')); Object.assign(process.env, { EE_HOME: at('kh'), EE_KNOWN: 'code,Code,Electron' });
    helper = cp.spawn(kp, which.startsWith('served') ? ['serve', at('ws', '.env'), ...(which === 'served' ? ['swap'] : [])] : ['vault'], { stdio: ['ignore', 'pipe', 'inherit'] }); await new Promise(r => helper.stdout.once('data', r));
    if (which === 'standins') { fs.mkdirSync(at('standins'), { recursive: true }); for (const n of ['node', 'npm', 'npx', 'python', 'python3', 'dotnet']) win ? fs.linkSync(kp, at('standins', n + '.exe')) : fs.symlinkSync(kp, at('standins', n)); profile = `export PATH="${at('standins')}:$PATH"\n`; if (win) { const k = Object.keys(process.env).find(k => k.toUpperCase() === 'PATH'); process.env[k] = at('standins') + ';' + process.env[k]; } }
  }
  if (which.startsWith('node-')) {
    fs.cpSync(path.join(here, 'start'), at('start'), { recursive: true }); fs.rmSync(at('hooklog'), { recursive: true, force: true }); fs.mkdirSync(at('hooklog')); Object.assign(process.env, { EE_HOOK_MODE: 'set', EE_HOOK_LOG: at('hooklog') });
    const h = at('start', 'hook.cjs').replaceAll('\\', '/'), v = `--require ${h}`; profile = which === 'node-shell' ? `export NODE_OPTIONS="${v}"\n` : '';
    if (which === 'node-project') {
      const f = at('ws', '.vscode', 'launch.json'), j = JSON.parse(fs.readFileSync(f)); for (const c of j.configurations) { if (c.name === 'node') c.env = { NODE_OPTIONS: v }; if (c.name === 'node-args') c.runtimeArgs[1] = h; } fs.writeFileSync(f, JSON.stringify(j));
      const g = at('ws', '.vscode', 'settings.json'), k = JSON.parse(fs.readFileSync(g)); for (const o of ['linux', 'osx', 'windows']) k['terminal.integrated.env.' + o] = { NODE_OPTIONS: v }; k['vitest.nodeEnv'] = { NODE_OPTIONS: v }; fs.writeFileSync(g, JSON.stringify(k));
      fs.writeFileSync(at('ws', 'node', '.npmrc'), `node-options=${v}\n`);
    }
  }
  await phase(which);
  if (which === 'start' || which.startsWith('node-')) { const n = {}; for (const f of fs.readdirSync(at('hooklog'))) { const k = fs.readFileSync(at('hooklog', f), 'utf8'); n[k] = (n[k] ?? 0) + 1; } console.log('-- processes the hooks ran in', n); }
  if (helper) { helper.kill('SIGKILL'); fs.rmSync(at('ws', '.env'), { force: true }); profile = ''; }
  delete process.env.NODE_OPTIONS; delete process.env.EE_HOOK_LOG;
  delete process.env.DOTNET_STARTUP_HOOKS;
}
step('end');

// What a .NET startup hook reaches, which value wins, where else it runs, what it costs and what breaks.
import cp from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
const win = process.platform === 'win32', here = path.resolve(import.meta.dirname, '..');
const base = win ? 'C:\\hk' : '/tmp/hk', at = (...p) => path.join(base, ...p), x = win ? '.exe' : '';
const rid = { win32: 'win', linux: 'linux', darwin: 'osx' }[process.platform] + '-' + process.arch;
fs.cpSync(path.join(here, 'hook'), base, { recursive: true }); fs.cpSync(path.join(here, 'ws', 'cs-tests'), at('cs-tests'), { recursive: true });
fs.mkdirSync(path.join(base, '..', 'out'), { recursive: true });
const env0 = { ...process.env, DOTNET_NOLOGO: '1', DOTNET_CLI_TELEMETRY_OPTOUT: '1' }; delete env0.DOTNET_STARTUP_HOOKS;
const go = (cmd, args, env = {}, cwd = base) => { const t = performance.now(), r = cp.spawnSync(cmd, args, { cwd, env: { ...env0, ...env }, encoding: 'utf8', timeout: 240000, maxBuffer: 1e8 }); return { ms: Math.round(performance.now() - t), code: r.status ?? r.signal ?? String(r.error), out: (r.stdout ?? '') + (r.stderr ?? '') }; };
const must = (args, cwd) => { const r = go('dotnet', args, {}, cwd); if (r.code !== 0) console.log(`FAILED TO PREPARE ${args.join(' ')}: ${r.out.slice(-600)}`); };
const dll = at('lib', 'out', 'hook.dll'), on = (mode, more = {}) => ({ DOTNET_STARTUP_HOOKS: dll, EE_HOOK_MODE: mode, ...more });
const says = r => /RESULT .*/.exec(r.out)?.[0].trim() ?? `no result, exit ${r.code}: ${r.out.trim().replace(/\s+/g, ' ').slice(0, 260)}`;
console.log('SDK', go('dotnet', ['--version']).out.trim());
must(['build', 'lib', '-o', at('lib', 'out'), '-v', 'q']);
for (const p of ['console', 'web', 'aot', 'cs-tests']) must(['build', p, '-v', 'q']);
const bin = p => at(p, 'bin', 'Debug', 'net10.0', p);
const testFile = path.join(base, '..', 'out', 'cstest.json');
const test = env => { fs.rmSync(testFile, { force: true }); const r = go('dotnet', ['test', 'cs-tests', '--no-build'], env); return { ...r, out: fs.existsSync(testFile) ? 'RESULT ' + JSON.parse(fs.readFileSync(testFile)).got : r.out }; };
const cases = {
  'dotnet run, console': e => go('dotnet', ['run', '--project', 'console', '--no-build'], e),
  'built executable': e => go(bin('console') + x, [], e),
  'dotnet app.dll': e => go('dotnet', [bin('console') + '.dll'], e),
  'dotnet test': test,
  'ASP.NET by dotnet run (launchSettings + appsettings)': e => go('dotnet', ['run', '--project', 'web', '--no-build'], e),
  'ASP.NET executable (appsettings only)': e => go(bin('web') + x, [], e, at('web')),
  'dotnet run, project with PublishAot': e => go('dotnet', ['run', '--project', 'aot', '--no-build'], e),
  'dotnet run single.cs': e => go('dotnet', ['run', at('single.cs')], e),
};
const touch = () => fs.appendFileSync(at('console', 'Program.cs'), '\n');
if (process.argv[2] !== 'project') {
console.log('\n== reach and precedence');
for (const [n, f] of Object.entries(cases)) for (const [m, e] of [['no hook', {}], ['hook always sets', on('set')], ['hook sets if missing', on('if-missing')]]) console.log(`${n} | ${m} | ${says(f(e))}`);
console.log('\n== dotnet watch');
for (const [m, e] of [['no hook', {}], ['hook', on('set')]]) await new Promise(done => {
  const p = cp.spawn('dotnet', ['watch', '--project', 'web', '--non-interactive', 'run'], { cwd: base, env: { ...env0, ...e }, detached: !win }); let o = '', over = false;
  const end = () => { if (over) return; over = true; console.log(`dotnet watch | ${m} | ${says({ out: o, code: '-' })}`); try { win ? cp.execSync(`taskkill /pid ${p.pid} /t /f`, { stdio: 'ignore' }) : process.kill(-p.pid, 'SIGKILL'); } catch { } done(); };
  for (const s of [p.stdout, p.stderr]) s.on('data', d => { o += d; if (/RESULT/.test(o)) setTimeout(end, 300); }); setTimeout(end, 60000);
});
console.log('\n== published kinds');
const kinds = { 'framework-dependent single file': ['--no-self-contained', '-p:PublishSingleFile=true'], 'self-contained': ['--self-contained'], 'self-contained single file': ['--self-contained', '-p:PublishSingleFile=true'], trimmed: ['--self-contained', '-p:PublishTrimmed=true'], native: ['-p:PublishAot=true'] };
for (const [k, a] of Object.entries(kinds)) {
  const p = k === 'native' ? 'aot' : 'console', o = at('pub', k.replace(/ /g, '-')); const r = go('dotnet', ['publish', p, '-c', 'Release', '-r', rid, '-o', o, '-v', 'q', ...a]);
  console.log(`${k} | ${r.code === 0 ? `no hook: ${says(go(path.join(o, p + x), []))} | hook: ${says(go(path.join(o, p + x), [], on('set')))}` : 'publish failed ' + r.out.slice(-300)}`);
}
if (win) { must(['build', 'net48', '-v', 'q']); console.log(`.NET Framework 4.8 | hook: ${says(go(at('net48', 'bin', 'Debug', 'net48', 'net48.exe'), [], on('set')))}`); }
console.log('\n== where else it runs');
const tool = at('tools'); must(['tool', 'install', 'dotnetsay', '--tool-path', tool]);
for (const [n, c, a, before] of [['dotnet --version', 'dotnet', ['--version']], ['dotnet build', 'dotnet', ['build', 'console', '-v', 'q'], touch], ['dotnet run', 'dotnet', ['run', '--project', 'console'], touch], ['dotnet test', 'dotnet', ['test', 'cs-tests', '--no-build']], ['installed tool', path.join(tool, 'dotnetsay' + x), []]]) {
  go('dotnet', ['build-server', 'shutdown']); before?.();
  const log = at('log'); fs.rmSync(log, { recursive: true, force: true }); fs.mkdirSync(log);
  const r = go(c, a, on('set', { EE_HOOK_LOG: log }));
  const l = fs.readdirSync(log).map(f => fs.readFileSync(path.join(log, f), 'utf8')), names = {};
  for (const s of l) { const k = s.split(' ').map(w => path.basename(w.replaceAll('\\', '/'))).slice(0, 3).join(' ').slice(0, 70); names[k] = (names[k] ?? 0) + 1; }
  console.log(`${n} | exit ${r.code} | hook ran in ${l.length} processes: ${JSON.stringify(names)}`);
}
console.log('\n== time, median ms (without, with a hook that only sets a value)');
const med = a => a.sort((p, q) => p - q)[a.length >> 1];
go('dotnet', ['build', 'console', '-v', 'q']);
for (const [n, c, a, times] of [['built executable', bin('console') + x, [], 21], ['dotnet --version', 'dotnet', ['--version'], 11], ['dotnet build, nothing changed', 'dotnet', ['build', 'console', '-v', 'q'], 7]]) {
  const off = [], w = []; for (let i = 0; i < times; i++) { off.push(go(c, a).ms); w.push(go(c, a, on('set')).ms); } console.log(`${n} | ${med(off)} | ${med(w)} | n=${times}`);
}
console.log('\n== hook file missing, and hook throws');
go('dotnet', ['build-server', 'shutdown']);
for (const [m, e] of [['missing', { DOTNET_STARTUP_HOOKS: at('nowhere', 'hook.dll') }], ['throws', on('throw')]]) for (const [n, c, a] of [['built executable', bin('console') + x, []], ['dotnet --version', 'dotnet', ['--version']], ['dotnet build', 'dotnet', ['build', 'console', '-v', 'q']]]) {
  const r = go(c, a, e); console.log(`${m} | ${n} | exit ${r.code} | ${r.out.trim().replace(/\s+/g, ' ').slice(0, 330)}`);
}
go('dotnet', ['build-server', 'shutdown']);
}
console.log('\n== hook named in the project\'s own .csproj.user file, no variable set');
const user = f => `<Project><ItemGroup Condition="'$(Configuration)' == 'Debug'"><RuntimeHostConfigurationOption Include="STARTUP_HOOKS" Value="${f}" /></ItemGroup></Project>`;
for (const p of ['console', 'web', 'cs-tests']) { fs.writeFileSync(at(p, p + '.csproj.user'), user(dll)); must(['build', p, '-v', 'q']); }
for (const n of ['dotnet run, console', 'built executable', 'dotnet test', 'ASP.NET by dotnet run (launchSettings + appsettings)', 'ASP.NET executable (appsettings only)']) console.log(`${n} | ${says(cases[n]({ EE_HOOK_MODE: 'set' }))}`);
{ const log = at('log'); touch(); fs.rmSync(log, { recursive: true, force: true }); fs.mkdirSync(log); const r = go('dotnet', ['run', '--project', 'console'], { EE_HOOK_LOG: log }); console.log(`dotnet run with a build | ${says(r)} | hook ran in ${fs.readdirSync(log).length} process`); }
{ const o = at('pub', 'user'); go('dotnet', ['publish', 'console', '-c', 'Release', '-o', o, '-v', 'q']); console.log(`published in Release | names the hook: ${fs.readFileSync(path.join(o, 'console.runtimeconfig.json'), 'utf8').includes('STARTUP_HOOKS')} | ${says(go(path.join(o, 'console' + x), []))}`); }
{ const r = go(bin('console') + x, [], { EE_HOOK_MODE: 'throw' }); console.log(`throws | exit ${r.code} | ${r.out.trim().replace(/\s+/g, ' ').slice(0, 160)}`); }
console.log(`project with PublishAot, built executable, variable set | ${says(go(bin('aot') + x, [], on('set')))}`);
fs.writeFileSync(at('aot', 'aot.csproj.user'), user(dll)); must(['build', 'aot', '-v', 'q']); console.log(`project with PublishAot, built executable, .csproj.user | ${says(go(bin('aot') + x, [], { EE_HOOK_MODE: 'set' }))}`);

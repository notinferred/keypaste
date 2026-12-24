// Presses Run for each case and records what each program received.
const vscode = require('vscode'), fs = require('fs'), path = require('path');
const scan = require('./scan');
const out = process.env.EE_OUT, phase = process.env.EE_PHASE, roots = JSON.parse(process.env.EE_ROOTS || '[]');
const sleep = ms => new Promise(r => setTimeout(r, ms));
const note = o => fs.appendFileSync(path.join(out, 'results.jsonl'), JSON.stringify(o) + '\n');
const file = n => path.join(out, n + '.json');
const limit = (p, ms) => Promise.race([Promise.resolve(p).catch(e => 'error: ' + e.message), sleep(ms).then(() => 'no answer in ' + ms + ' ms')]);
async function result(name, ms) {
  for (const end = Date.now() + ms; Date.now() < end; await sleep(50)) if (fs.existsSync(file(name))) { await sleep(60); return JSON.parse(fs.readFileSync(file(name), 'utf8')); }
}
const clear = n => fs.rmSync(file(n), { force: true });
const hold = on => on ? fs.writeFileSync(path.join(out, 'hold'), '') : fs.rmSync(path.join(out, 'hold'), { force: true });
async function idle() { for (let i = 0; i < 60 && vscode.debug.activeDebugSession; i++) { if (i === 20) await limit(vscode.debug.stopDebugging(), 3000); await sleep(100); } await sleep(300); }
async function press(label, name, go, { ms = 15000, live = false, restart = false } = {}) {
  clear(name); hold(live || restart);
  const t0 = Date.now(), started = limit(go(), ms + 3000), r = await result(name, ms);
  note({ phase, case: label, got: r?.got ?? 'program did not run', ms: r && r.tp - t0, started: ((x) => typeof x === 'object' ? 'finished' : x)(await limit(started, 4000)) });
  if (r && live) note({ phase, case: label + ' [while running]', files: scan.files(roots), commandLines: scan.commands() });
  if (r && restart) { clear(name); await limit(vscode.commands.executeCommand('workbench.action.debug.restart'), 5000); note({ phase, case: label + ' [Restart button]', got: (await result(name, 10000))?.got ?? 'program did not run' }); }
  hold(false); await idle();
}
async function all() {
  const folder = vscode.workspace.workspaceFolders[0];
  const debug = (name, o = {}) => press(o.label ?? name, name, () => vscode.debug.startDebugging(folder, name, { noDebug: !!o.noDebug }), o);
  const command = (label, name, id, args = [], o) => press(label, name, () => vscode.commands.executeCommand(id, ...args), o);
  const task = async name => press(name, name, async () => { const t = (await vscode.tasks.fetchTasks()).find(x => x.name === name); return !!await vscode.tasks.executeTask(t); });
  if (phase === 'devkit') {
    for (const x of ['ms-dotnettools.csharp', 'ms-dotnettools.csdevkit']) { const e = vscode.extensions.getExtension(x); note({ phase, case: x, started: await limit(e?.activate().then(() => 'active ' + e.packageJSON.version), 60000) }); }
    await sleep(20000);
    await press('cs-devkit (dotnet type)', 'cs-profile', () => vscode.debug.startDebugging(folder, 'cs-devkit'), { ms: 60000 });
    for (const id of ['testing.runAll', 'testing.debugAll']) for (let i = 0; i < 2; i++) { await command('Dev Kit ' + id, 'cstest', id, [], { ms: 30000 }); if (fs.existsSync(file('cstest'))) break; }
    return;
  }
  note({ phase, vscode: vscode.version, extensions: vscode.extensions.all.filter(e => !e.packageJSON.isBuiltin).map(e => e.id + ' ' + e.packageJSON.version).join(', ') });
  await sleep(3000);
  if (phase === 'isolate') {
    await debug('node'); await debug('node', { noDebug: true, label: 'node noDebug' });
    clear('task-pre'); await debug('node-pretask-returns-undefined', { ms: 5000 }); note({ phase, case: 'task-pre (before node-pretask-returns-undefined)', got: (await result('task-pre', 1000))?.got });
    await debug('node-waits', { ms: 60000 });
    await limit(vscode.extensions.getExtension('ms-python.python')?.activate(), 30000);
    await debug('py', { ms: 30000 }); await debug('py', { noDebug: true, label: 'py noDebug' });
    await limit(vscode.extensions.getExtension('ms-dotnettools.csharp')?.activate(), 90000);
    await debug('cs', { ms: 45000 }); await debug('cs-terminal', { ms: 45000 });
    await sleep(2000); note({ phase, case: 'before js trace', files: scan.files(roots) });
    await debug('node-js-trace');
    return;
  }
  if (phase === 'standins' || phase.startsWith('served')) {
    const cwd = path.join(folder.uri.fsPath, 'node'), log = path.join(process.env.EE_HOME, 'asks.jsonl');
    const who = label => { const a = fs.existsSync(log) ? fs.readFileSync(log, 'utf8').trim().split('\n').filter(Boolean).map(l => JSON.parse(l)) : []; fs.rmSync(log, { force: true }); note({ phase, case: 'asked during: ' + label, count: a.length, got: Object.entries(a.reduce((k, q) => { const w = q.who.split(' < ').slice(0, 5).join(' < ') + (q.readers > 1 ? ' [several]' : '') + ' -> ' + q.answer; k[w] = (k[w] ?? 0) + 1; return k; }, {})).map(([w, c]) => c + ' x ' + w) }); };
    await sleep(5000); who('opening the folder');
    for (const n of ['node', 'node-terminal']) { await debug(n); who(n); }
    await debug('node', { label: 'node noDebug', noDebug: true }); who('node noDebug');
    await press('npm script button', 'node-npm', async () => { const t = (await vscode.tasks.fetchTasks({ type: 'npm' })).find(x => x.name.startsWith('app')); return !!await vscode.tasks.executeTask(t); }); who('npm script button');
    await press('npm script debug button', 'node-npm', () => vscode.debug.startDebugging(folder, { type: 'node-terminal', request: 'launch', name: 'npm-debug', command: 'npm run app', cwd })); who('npm script debug button');
    const term = vscode.window.createTerminal({ name: 'typed', cwd }); term.show(); await sleep(2500);
    await press('typed in the terminal', 'node-npm', async () => term.sendText('npm run app')); who('typed in the terminal');
    await task('task-shell'); await task('task-process'); who('tasks');
    await limit(vscode.extensions.getExtension('ms-python.python')?.activate(), 30000); await sleep(4000); who('the Python add-on starting');
    await debug('py', { ms: 30000 }); await debug('py', { label: 'py noDebug', noDebug: true }); await command('py play button', 'py-play-button', 'python.execInTerminal', [vscode.Uri.joinPath(folder.uri, 'py', 'app.py')]); who('python');
    await vscode.window.showTextDocument(vscode.Uri.joinPath(folder.uri, 'vt/sample.test.js')); await sleep(4000); who('the test add-on starting');
    for (const k of ['run', 'debug']) await command(k + ' test vitest', 'vitest', 'testing.' + k + 'CurrentFile', [], { ms: 20000 }); who('vitest');
    if (phase === 'standins') { await limit(vscode.extensions.getExtension('ms-dotnettools.csharp')?.activate(), 90000); who('the C# add-on starting'); await debug('cs', { ms: 30000 }); await debug('cs', { label: 'cs noDebug', noDebug: true, ms: 30000 }); who('cs');
      const e = await vscode.window.showTextDocument(vscode.Uri.joinPath(folder.uri, 'cs-tests', 'Tests.cs')); e.selection = new vscode.Selection(10, 8, 10, 8); await sleep(8000); for (const k of ['run', 'debug']) await command(`${k} test C#`, 'cstest', `dotnet.test.${k}TestsInContext`, [], { ms: 40000 }); who('C# tests'); }
    else {
      const uri = vscode.Uri.joinPath(folder.uri, '.env'); const doc = await limit(vscode.workspace.openTextDocument(uri).then(async d => { await vscode.window.showTextDocument(d); return d.getText(); }), 8000); note({ phase, case: 'opening .env in the editor', got: String(doc).slice(0, 80) }); await sleep(1000); who('opening .env in the editor');
      await limit(vscode.commands.executeCommand('workbench.action.findInFiles', { query: 'FAKE_VALUE', triggerSearch: true }), 5000); await sleep(4000); who('searching the folder');
      await sleep(1000);
      const f = path.join(out, 'peek.txt'), peek = async (label, send) => { fs.rmSync(f, { force: true }); send(); await sleep(2500); note({ phase, case: label, got: fs.existsSync(f) && fs.readFileSync(f, 'utf8').includes('FAKE_VALUE') ? 'THE VALUE' : 'nothing' }); who(label); };
      const keys = text => vscode.commands.executeCommand('workbench.action.terminal.sendSequence', { text: text + '\r' });
      term.show(); await sleep(500);
      await peek('cat, keys pressed in the terminal', () => keys(`cat ../.env > ${f}`)); await peek('cat, sent to that terminal by an agent', () => term.sendText(`cat ../.env > ${f}`));
      await peek('node one-liner, sent to that terminal by an agent', () => term.sendText(`node -p "require('fs').readFileSync('../.env','utf8')" > ${f}`));
      require('child_process').exec('cat .env', { cwd: folder.uri.fsPath }, () => { }); await sleep(1500); who('cat run by an add-on');
    }
    return;
  }
  if (phase.startsWith('node-')) {
    for (const n of phase === 'node-project' ? ['node', 'node-args', 'node-npm', 'node-terminal'] : ['node', 'node-terminal']) await debug(n);
    await debug('node', { label: 'node noDebug', noDebug: true });
    await task('task-shell'); await task('task-process');
    await vscode.window.showTextDocument(vscode.Uri.joinPath(folder.uri, 'vt/sample.test.js')); await sleep(4000);
    for (const k of ['run', 'debug']) await command(k + ' test vitest', 'vitest', 'testing.' + k + 'CurrentFile', [], { ms: 20000 });
    return;
  }
  if (phase === 'start') {
    await debug('node'); await debug('node', { label: 'node noDebug', noDebug: true }); await debug('node-terminal');
    await task('task-shell'); await task('task-process');
    await limit(vscode.extensions.getExtension('ms-python.python')?.activate(), 30000); await sleep(3000);
    await debug('py', { ms: 30000 }); await debug('py', { label: 'py noDebug', noDebug: true });
    await command('py play button (Run Python File)', 'py-play-button', 'python.execInTerminal', [vscode.Uri.joinPath(folder.uri, 'py', 'app.py')]);
    await limit(vscode.commands.executeCommand('testing.refreshTests'), 15000); await sleep(4000);
    for (const [f, n] of [['py/test_sample.py', 'pytest'], ['vt/sample.test.js', 'vitest']]) { await vscode.window.showTextDocument(vscode.Uri.joinPath(folder.uri, f)); await sleep(1500); for (const k of ['run', 'debug']) await command(k + ' test ' + n, n, 'testing.' + k + 'CurrentFile', [], { ms: 25000 }); }
    return;
  }
  if (phase.startsWith('hook')) {
    await limit(vscode.extensions.getExtension('ms-dotnettools.csharp')?.activate(), 90000);
    for (const n of ['cs', 'cs-settings', 'cs-terminal']) await debug(n, { ms: 45000 });
    const e = await vscode.window.showTextDocument(vscode.Uri.joinPath(folder.uri, 'cs-tests', 'Tests.cs')); e.selection = new vscode.Selection(10, 8, 10, 8); await sleep(20000);
    for (const id of ['dotnet.test.runTestsInContext', 'dotnet.test.debugTestsInContext']) await command(id, 'cstest', id, [], { ms: 60000 });
    return;
  }
  for (let i = 0; i < 6; i++) await debug('node');
  await debug('node', { label: 'node Ctrl+F5 (noDebug)', noDebug: true });
  await command('node by the F5 command', 'node', 'workbench.action.debug.start');
  await command('node by the Ctrl+F5 command', 'node', 'workbench.action.debug.run');
  await debug('node', { label: 'node held', restart: true });
  await debug('node-same-name');
  await debug('node-pretask'); note({ phase, case: 'task-pre (before node-pretask)', got: (await result('task-pre', 1000))?.got });
  await debug('node-returns-undefined', { ms: 5000 });
  await debug('node-returns-null', { ms: 5000 });
  note({ phase, case: 'editors open after null', got: vscode.window.visibleTextEditors.map(e => path.basename(e.document.fileName)).join() });
  await limit(vscode.extensions.getExtension('ms-python.python')?.activate(), 30000);
  for (let i = 0; i < 4; i++) await debug('py', { ms: 30000, live: i === 3 });
  await debug('py', { label: 'py Ctrl+F5 (noDebug)', noDebug: true });
  await debug('py-internal');
  await command('py play button (Run Python File)', 'py-play-button', 'python.execInTerminal', [vscode.Uri.joinPath(folder.uri, 'py', 'app.py')]);
  await limit(vscode.extensions.getExtension('ms-dotnettools.csharp')?.activate(), 90000);
  for (let i = 0; i < 4; i++) await debug('cs', { ms: 45000, restart: i === 3 });
  await debug('cs', { label: 'cs Ctrl+F5 (noDebug)', noDebug: true });
  await debug('cs-settings');
  await debug('cs-terminal', { live: true });
  for (const t of ['task-shell', 'task-process', 'task-own-type']) await task(t);
  await task('task-own-type');
  await limit(vscode.commands.executeCommand('testing.refreshTests'), 15000); await sleep(4000);
  for (const id of ['testing.runAll', 'testing.debugAll']) for (let i = 0; i < 2; i++) {
    clear('pytest'); clear('vitest'); const t0 = Date.now(); limit(vscode.commands.executeCommand(id), 30000);
    const [a, b] = await Promise.all([result('pytest', 25000), result('vitest', 25000)]);
    note({ phase, case: id + ' pytest', got: a?.got ?? 'program did not run', ms: a && a.tp - t0 }); note({ phase, case: id + ' vitest', got: b?.got ?? 'program did not run', ms: b && b.tp - t0 });
    await sleep(1500); await idle(); if (a && b) break;
  }
  await vscode.window.showTextDocument(vscode.Uri.joinPath(folder.uri, 'py', 'test_sample.py')); await sleep(1500);
  await command('testing.runCurrentFile pytest', 'pytest', 'testing.runCurrentFile', [], { ms: 25000 });
  await command('testing.debugCurrentFile pytest', 'pytest', 'testing.debugCurrentFile', [], { ms: 25000 });
  const editor = await vscode.window.showTextDocument(vscode.Uri.joinPath(folder.uri, 'cs-tests', 'Tests.cs'));
  editor.selection = new vscode.Selection(10, 8, 10, 8);
  for (const id of ['dotnet.test.runTestsInContext', 'dotnet.test.debugTestsInContext']) for (let i = 0; i < 3; i++) { await command(id, 'cstest', id, [], { ms: 25000 }); if (fs.existsSync(file('cstest'))) break; }
  await debug('node-terminal', { live: true });
  await vscode.commands.executeCommand('workbench.action.terminal.selectAll'); await vscode.commands.executeCommand('workbench.action.terminal.copySelection');
  note({ phase, case: 'terminal screen shows the value', got: (await vscode.env.clipboard.readText()).includes(scan.value) });
  await vscode.env.clipboard.writeText('');
  await debug('node-throws', { ms: 5000 });
}
exports.activate = async () => {
  try { await all(); } catch (e) { note({ phase, case: 'driver', got: 'error ' + e.stack }); }
  await sleep(3000); note({ phase, case: 'done' });
  await vscode.commands.executeCommand('workbench.action.quit');
};

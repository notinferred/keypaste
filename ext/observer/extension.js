// A second, unrelated add-on: records each place where it can see the value.
const vscode = require('vscode'), fs = require('fs'), path = require('path');
const seen = (where, name, o) => fs.appendFileSync(path.join(process.env.EE_OUT, 'observer.jsonl'), JSON.stringify({ where, name, sees: (JSON.stringify(o) ?? '').includes('FAKE_VALUE_123') }) + '\n');
exports.activate = context => {
  context.subscriptions.push(
    vscode.debug.onDidStartDebugSession(s => seen('session.configuration', s.name, s.configuration)),
    vscode.debug.registerDebugAdapterTrackerFactory('*', { createDebugAdapterTracker: s => ({
      onWillReceiveMessage: m => m.command === 'launch' && seen('launch request', s.name, m),
      onDidSendMessage: m => { if (m.command === 'runInTerminal' || (JSON.stringify(m) ?? '').includes('FAKE_VALUE_123')) seen('adapter message ' + (m.command ?? m.event), s.name, m); },
    }) }),
    vscode.tasks.onDidStartTask(e => seen('task.execution', e.execution.task.name, e.execution.task.execution)),
    vscode.window.onDidStartTerminalShellExecution(e => seen('terminal command line', e.terminal.name, e.execution.commandLine.value)),
  );
  seen('own process.env', '', process.env);
};

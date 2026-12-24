// The add-on under test: one provider for every debugger type, adding a made-up value just before the start.
const vscode = require('vscode'), fs = require('fs'), path = require('path');
let n = 0;
const note = o => fs.appendFileSync(path.join(process.env.EE_OUT, 'addon.jsonl'), JSON.stringify({ t: Date.now(), ...o }) + '\n');
const value = () => ['FAKE', 'VALUE', '123', ++n].join('_');
exports.activate = context => {
  note({ what: 'activated' });
  context.subscriptions.push(vscode.debug.registerDebugConfigurationProvider('*', {
    async resolveDebugConfigurationWithSubstitutedVariables(_folder, config) {
      const child = '__pendingTargetId' in config;
      note({ what: 'debug', name: config.name, type: config.type, request: config.request, child, next: n + 1 });
      if (config.name.endsWith('undefined')) return undefined;
      if (config.name.endsWith('null')) return null;
      if (config.name.endsWith('throws')) throw new Error('refused');
      if (config.name.endsWith('waits')) await new Promise(r => setTimeout(r, 45000));
      if (child || config.request !== 'launch') return config;
      return { ...config, env: { ...config.env, FAKE_SETTING: value() } };
    },
  }), vscode.tasks.registerTaskProvider('fakeenv', {
    provideTasks: () => [],
    resolveTask(task) {
      note({ what: 'task', name: task.name, next: n + 1 });
      return new vscode.Task(task.definition, task.scope, task.name, 'fakeenv', new vscode.ShellExecution(task.definition.command, { env: { FAKE_SETTING: value() } }), []);
    },
  }));
};

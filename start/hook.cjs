// Runs before the program. A made-up value stands in for asking a vault.
const fs = require('fs'), path = require('path'), mode = process.env.EE_HOOK_MODE;
const w = require('worker_threads');
if (process.env.EE_HOOK_LOG) try { fs.writeFileSync(path.join(process.env.EE_HOOK_LOG, `${process.pid}-${w.threadId}-${Date.now()}.txt`), `${w.isMainThread ? '' : 'worker of '}${path.basename(process.execPath)} ${process.argv.slice(1, 3).map(a => path.basename(a)).join(' ')}`); } catch { }
if (mode === 'throw') throw new Error('locked');
if (mode === 'linked' && !(process.cwd() + path.sep).startsWith(process.env.EE_LINKED + path.sep)) return;
if (mode === 'ask') require('child_process').execFileSync(process.platform === 'win32' ? 'cmd' : '/bin/sh', [process.platform === 'win32' ? '/c' : '-c', 'exit 0']);
if (!(mode === 'if-missing' && process.env.FAKE_SETTING)) { process.env.FAKE_SETTING = 'FAKE_VALUE_123_node'; process.env.VITE_SETTING = 'FAKE_VALUE_123_node'; }

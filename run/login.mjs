// Does a per-user variable reach a program that the desktop starts, rather than one started from this terminal?
import cp from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
const sh = c => { const r = cp.spawnSync(c, { shell: process.platform === 'win32' ? 'pwsh' : '/bin/bash', encoding: 'utf8', timeout: 60000 }); return ((r.stdout ?? '') + (r.stderr ?? '')).trim().replace(/\s+/g, ' ').slice(0, 400); };
const say = (n, v) => console.log(`${n} | ${v || '(empty)'}`), home = os.homedir();
if (process.platform === 'linux') {
  sh('sudo loginctl enable-linger $(id -un); sleep 2'); const x = 'export XDG_RUNTIME_DIR=/run/user/$(id -u); ', q = x + 'systemd-run --user --wait --pipe --quiet /usr/bin/printenv EE_LOGIN || echo missing';
  say('user service before', sh(q)); fs.mkdirSync(path.join(home, '.config/environment.d'), { recursive: true }); fs.writeFileSync(path.join(home, '.config/environment.d/60-ee.conf'), 'EE_LOGIN=holds-no-secret\n');
  say('file written, nothing reloaded', sh(q)); say('after daemon-reload', sh(x + 'systemctl --user daemon-reload; ' + q));
  say('after the user manager restarts, as at a new login', sh('sudo systemctl restart user@$(id -u); sleep 3; ' + q)); say('a shell already open', sh('printenv EE_LOGIN || echo missing'));
} else if (process.platform === 'darwin') {
  const app = '/tmp/EETest.app/Contents'; fs.mkdirSync(app + '/MacOS', { recursive: true });
  fs.writeFileSync(app + '/Info.plist', '<?xml version="1.0"?><plist version="1.0"><dict><key>CFBundleExecutable</key><string>t</string><key>CFBundleIdentifier</key><string>invalid.example.ee</string><key>CFBundlePackageType</key><string>APPL</string><key>LSUIElement</key><true/></dict></plist>');
  fs.writeFileSync(app + '/MacOS/t', '#!/bin/bash\necho "${EE_LOGIN:-missing}, from this terminal: ${EE_TERMINAL:-missing}" > /tmp/ee-login.txt\n', { mode: 0o755 });
  const q = 'rm -f /tmp/ee-login.txt; EE_TERMINAL=yes open -W /tmp/EETest.app; sleep 1; cat /tmp/ee-login.txt';
  say('app opened by the system, before', sh(q)); say('after launchctl setenv', sh('launchctl setenv EE_LOGIN holds-no-secret; ' + q)); say('after unsetenv', sh('launchctl unsetenv EE_LOGIN; ' + q));
  const p = path.join(home, 'Library/LaunchAgents/invalid.example.ee.plist'); fs.mkdirSync(path.dirname(p), { recursive: true });
  fs.writeFileSync(p, '<?xml version="1.0"?><plist version="1.0"><dict><key>Label</key><string>invalid.example.ee</string><key>ProgramArguments</key><array><string>/bin/launchctl</string><string>setenv</string><string>EE_LOGIN</string><string>set-by-login-agent</string></array><key>RunAtLoad</key><true/></dict></plist>');
  say('after loading a login agent that sets it', sh(`launchctl bootstrap gui/$(id -u) ${p}; sleep 2; ` + q)); say('system', sh('sw_vers -productVersion'));
} else {
  const f = 'C:\\ee-login.txt', cmd = 'C:\\ee-login.cmd'; fs.writeFileSync(cmd, `@if defined EE_LOGIN (echo %EE_LOGIN%> ${f}) else (echo missing> ${f})\r\n`);
  const read = go => { fs.rmSync(f, { force: true }); const e = sh(go); return fs.existsSync(f) ? fs.readFileSync(f, 'utf8').trim() : 'did not run ' + e; };
  const task = `schtasks /create /f /tn eelogin /sc once /st 23:59 /it /tr ${cmd} | Out-Null; schtasks /run /tn eelogin | Out-Null; Start-Sleep 4`, shell = `(New-Object -ComObject Shell.Application).Windows() | Out-Null; explorer.exe ${cmd}; Start-Sleep 5`;
  say('desktop shell running', sh('(Get-Process explorer -ErrorAction SilentlyContinue).Count')); say('scheduled task before', read(task)); say('opened by Explorer before', read(shell));
  sh("[Environment]::SetEnvironmentVariable('EE_LOGIN','holds-no-secret','User')");
  say('stored for the user', sh("[Environment]::GetEnvironmentVariable('EE_LOGIN','User')")); say('this process', process.env.EE_LOGIN ?? 'missing'); say('scheduled task after', read(task)); say('opened by Explorer after', read(shell));
  say('Start-Process -UseNewEnvironment', read(`Start-Process -UseNewEnvironment -Wait cmd -ArgumentList '/c ${cmd}'`));
}

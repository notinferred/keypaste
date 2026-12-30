#!/usr/bin/env node
'use strict';

// Holds the generator's window to coming in front of a browser with the keyboard, and to giving it back to the page as it closes. Only a real
// screen can say so: a page in a real Chromium has the focus, its extension starts a native host as keypaste's does its relay, and that host
// asks a process of its own, tests/Keypaste.AppDriver, for the app's real window. The page says by document.hasFocus() whether it has the
// keyboard. No vault, no keypaste home and no network are used.
//
// Usage: node scripts/check-generator-window.js <Keypaste.AppDriver> <chromium>
//        On a GitHub-hosted runner alone: it opens windows. On Linux, inside Xvfb with a window manager running.

const { spawn, execFileSync } = require('node:child_process');
const crypto = require('node:crypto');
const fs = require('node:fs');
const http = require('node:http');
const os = require('node:os');
const path = require('node:path');
const readline = require('node:readline');

const [ driver, chromium ] = process.argv.slice(2).map(file => path.resolve(file));
if (!driver || !chromium) {
    throw new Error('usage: check-generator-window.js <Keypaste.AppDriver> <chromium>');
}
if (!process.env.GITHUB_ACTIONS) {
    throw new Error('this opens windows, so it runs on a GitHub-hosted runner alone');
}

const HOST = 'com.keypaste.generator_check';
const WAIT_MS = 30000;
const isWindows = process.platform === 'win32';
const root = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), 'keypaste-generator-')));
const env = { ...process.env, KEYPASTE_DRIVER_GENERATOR_PIPE: `kp-gen-${process.pid}` };

const until = async (what, check) => {
    const end = Date.now() + WAIT_MS;
    while (!check()) {
        if (Date.now() > end) {
            throw new Error(`waited ${WAIT_MS / 1000} s for ${what}`);
        }
        await new Promise(resolve => setTimeout(resolve, 100));
    }
};

// An extension that asks its host for the window once the page has the keyboard, as a press in keypaste's popup does.
const extension = path.join(root, 'extension');
fs.mkdirSync(extension);
const write = (name, text) => fs.writeFileSync(path.join(extension, name), text);
write('manifest.json', JSON.stringify({ manifest_version: 3, name: 'check', version: '1', permissions: [ 'nativeMessaging' ], background: { service_worker: 'background.js' },
    content_scripts: [ { matches: [ 'http://127.0.0.1/*' ], js: [ 'page.js' ] } ] }));
write('background.js', `chrome.runtime.onMessage.addListener(() => { self.port = chrome.runtime.connectNative('${HOST}'); });`);
write('page.js', 'window.addEventListener("message", () => chrome.runtime.sendMessage("open"));');
// Chromium names an unpacked extension by its folder's path.
const id = [ ...crypto.createHash('sha256').update(Buffer.from(extension, isWindows ? 'utf16le' : 'utf8')).digest('hex').slice(0, 32) ]
    .map(digit => String.fromCharCode(97 + parseInt(digit, 16))).join('');

const profile = path.join(root, 'profile');
const hosts = path.join(profile, 'NativeMessagingHosts');
fs.mkdirSync(hosts, { recursive: true });
const manifest = path.join(hosts, `${HOST}.json`);
fs.writeFileSync(manifest, JSON.stringify({ name: HOST, description: 'check', path: driver, type: 'stdio', allowed_origins: [ `chrome-extension://${id}/` ] }));
if (isWindows) {
    execFileSync('reg', [ 'add', `HKCU\\Software\\Chromium\\NativeMessagingHosts\\${HOST}`, '/ve', '/t', 'REG_SZ', '/d', manifest, '/f' ]);
}

const PAGE = `<!doctype html><title>check</title><input id="field" autofocus><script>
    const say = () => fetch('/saw?focus=' + (document.hasFocus() && document.activeElement.id === 'field'));
    field.focus();
    setInterval(say, 100);
    let asked = false;
    setInterval(() => { if (!asked && document.hasFocus()) { asked = true; setTimeout(() => postMessage('open', '*'), 1000); } }, 100);
</script>`;

const main = async () => {
    let pageHas;
    const server = http.createServer((request, response) => {
        if (request.url.startsWith('/saw')) {
            pageHas = request.url.endsWith('true');
        }
        response.setHeader('content-type', 'text/html');
        response.end(request.url === '/' ? PAGE : '');
    });
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));

    const said = [];
    const app = spawn(driver, [ 'generator-window' ], { env, stdio: [ 'pipe', 'pipe', 'inherit' ] });
    readline.createInterface({ input: app.stdout }).on('line', line => (console.log(`window: ${line}`), said.push(line)));
    let browser;
    try {
        await until('the window\'s process', () => said.includes('ready'));
        browser = spawn(chromium, [ `--user-data-dir=${profile}`, `--load-extension=${extension}`, `--disable-extensions-except=${extension}`, '--no-first-run',
            '--no-default-browser-check', ...(process.platform === 'linux' ? [ '--no-sandbox' ] : []), `http://127.0.0.1:${server.address().port}/` ], { env, stdio: 'ignore' });
        await until('the page to have the keyboard', () => pageHas === true);
        await until('the window', () => said.some(line => line.startsWith('window keyboard=')));
        if (!said.includes('window keyboard=True')) {
            throw new Error('the generator came up without the keyboard');
        }
        // On macOS the browser stays the active app while a panel has the keyboard, and may go on saying it has the focus.
        if (process.platform !== 'darwin') {
            await until('the page to lose the keyboard', () => pageHas === false);
        }
        app.stdin.write('close\n');
        await until('the window to close', () => said.includes('closed'));
        pageHas = undefined;
        await until('the page to have the keyboard back in its field', () => pageHas === true);
        console.log(`the generator took the keyboard from the browser and gave it back on ${process.platform}`);
    } finally {
        app.kill();
        browser?.kill();
        server.close();
        if (isWindows) {
            execFileSync('reg', [ 'delete', `HKCU\\Software\\Chromium\\NativeMessagingHosts\\${HOST}`, '/f' ]);
        }
    }
};

main().then(() => process.exit(0), error => {
    console.error(`::error::${error.message}`);
    process.exit(1);
});

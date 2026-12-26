// Reads each case's .env with dotenv, dotenv with dotenv-expand, Vite, Next.js and node --env-file. Usage: read.mjs <packages> <cases> <out>
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

const [packages, cases, out] = process.argv.slice(2).map((each) => path.resolve(each));
const require = createRequire(path.join(packages, 'package.json'));
const dotenv = require('dotenv');
const { expand } = require('dotenv-expand');
const { loadEnvConfig } = require('@next/env');
const vite = path.join(packages, 'node_modules', 'vite');
const { loadEnv } = await import(pathToFileURL(path.join(vite, JSON.parse(fs.readFileSync(path.join(vite, 'package.json'))).exports['.'])).href);
const quiet = { info() {}, error() {} };
const system = { PATH: process.env.PATH, SystemRoot: process.env.SystemRoot };

const readers = {
  dotenv: (folder, text) => dotenv.parse(text),
  'dotenv-expand': (folder, text) => expand({ parsed: dotenv.parse(text), processEnv: {} }).parsed,
  vite: (folder) => loadEnv('development', folder, ''),
  next: (folder) => loadEnvConfig(folder, true, quiet, true).combinedEnv,
  node: (folder) =>
    JSON.parse(execFileSync(process.execPath, [`--env-file=${path.join(folder, '.env')}`, '-e', 'console.log(JSON.stringify(process.env))'], { env: system, stdio: ['ignore', 'pipe', 'ignore'] })),
};

const read = Object.fromEntries(Object.keys(readers).map((name) => [name, {}]));
for (const name of fs.readdirSync(cases)) {
  const folder = path.join(cases, name);
  const text = fs.readFileSync(path.join(folder, '.env'), 'utf8');
  for (const [reader, parse] of Object.entries(readers)) {
    // @next/env writes what it reads into this process, and Vite lets this process's own variables win.
    for (const key of ['BEFORE', 'KEY', 'AFTER']) delete process.env[key];
    try {
      const { BEFORE = null, KEY = null, AFTER = null } = parse(folder, text);
      read[reader][name] = [BEFORE, KEY, AFTER];
    } catch {
      read[reader][name] = ['error'];
    }
  }
}
fs.writeFileSync(out, JSON.stringify(read));

import 'dotenv/config';
import { execFileSync } from 'node:child_process';
const names = ['APP_NAME', 'DATABASE_URL', 'API_TOKEN', 'QUOTED', 'HASH', 'SPACE_HASH', 'MULTI', 'ONLY_DEV', 'VITE_API_URL', 'api_url', 'NEW_KEY'];
for (const n of names) console.log(`GOT ${n}=${process.env[n] === undefined ? '<missing>' : JSON.stringify(process.env[n])}`);
console.log('CHILD ' + execFileSync(process.execPath, ['-p', 'process.env.API_TOKEN']).toString().trim());

import { test } from 'vitest';
import fs from 'node:fs';
import path from 'node:path';
test('sample', () => {
  fs.writeFileSync(path.join(import.meta.dirname, '..', '..', 'out', 'vitest.json'), JSON.stringify({ tp: Date.now(), got: process.env.FAKE_SETTING ?? 'missing' }));
});

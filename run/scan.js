// Finds the made-up value in files (UTF-8, UTF-16, base64) and in process command lines.
const fs = require('fs'), path = require('path'), cp = require('child_process');
const v = ['FAKE', 'VALUE', '123'].join('_');
const forms = { utf8: Buffer.from(v), utf16: Buffer.from(v, 'utf16le'), base64: Buffer.from(Buffer.from(v).toString('base64').slice(0, 16)) };
exports.files = (roots, skip = []) => {
  const r = { files: 0, unread: 0, hits: [] };
  const walk = d => {
    let list; try { list = fs.readdirSync(d, { withFileTypes: true }); } catch { r.unread++; return; }
    for (const e of list) {
      const p = path.join(d, e.name);
      if (skip.some(s => p === s)) continue;
      if (e.isDirectory()) walk(p);
      else if (e.isFile()) try { const b = fs.readFileSync(p); r.files++; for (const [f, x] of Object.entries(forms)) if (b.includes(x)) r.hits.push(`${p} (${f})`); } catch { r.unread++; }
    }
  };
  roots.filter(x => x && fs.existsSync(x)).forEach(walk);
  return r;
};
exports.commands = () => {
  let o = '';
  try {
    o = process.platform === 'win32'
      ? cp.execFileSync('powershell', ['-NoProfile', '-Command', 'Get-CimInstance Win32_Process | ForEach-Object { $_.CommandLine }'], { encoding: 'utf8', maxBuffer: 1e8 })
      : cp.execFileSync('ps', ['-axww', '-o', 'args='], { encoding: 'utf8', maxBuffer: 1e8 });
  } catch (e) { return ['error ' + e.message]; }
  return o.split('\n').filter(l => l.includes(v)).map(l => l.trim().slice(0, 200));
};
exports.value = v;

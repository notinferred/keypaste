const tp = Date.now();
const fs = require('fs'), path = require('path');
const out = path.join(__dirname, '..', '..', 'out'), name = process.argv[2] || 'node-noarg';
fs.writeFileSync(path.join(out, name + '.json'), JSON.stringify({ tp, got: process.env.FAKE_SETTING ?? 'missing' }));
const end = Date.now() + 25000;
(function hold() { if (fs.existsSync(path.join(out, 'hold')) && Date.now() < end) setTimeout(hold, 100); })();

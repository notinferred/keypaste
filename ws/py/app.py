import time; tp = int(time.time() * 1000)
import json, os, sys
out = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'out')
dot = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '.env')
if os.path.exists(dot): os.environ.update(l.strip().split('=', 1) for l in open(dot) if '=' in l)
name = sys.argv[1] if len(sys.argv) > 1 else 'py-play-button'
with open(os.path.join(out, name + '.json'), 'w') as f: json.dump({'tp': tp, 'got': os.environ.get('FAKE_SETTING', 'missing')}, f)
while os.path.exists(os.path.join(out, 'hold')) and time.time() * 1000 < tp + 25000: time.sleep(0.1)

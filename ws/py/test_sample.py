import json, os, time
def test_sample():
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'out')
    with open(os.path.join(out, 'pytest.json'), 'w') as f: json.dump({'tp': int(time.time() * 1000), 'got': os.environ.get('FAKE_SETTING', 'missing')}, f)

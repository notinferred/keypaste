import os, sys, time
def start():
    log = os.environ.get('EE_HOOK_LOG')
    if log:
        with open(os.path.join(log, f'{os.getpid()}-{time.time_ns()}.txt'), 'w') as f: f.write('python ' + ' '.join(os.path.basename(a)[:40] for a in sys.orig_argv[1:4]))
    mode = os.environ.get('EE_HOOK_MODE')
    if mode == 'throw': raise RuntimeError('locked')
    if mode == 'exit': sys.stderr.write('locked\n'); raise SystemExit(3)
    os.environ['FAKE_SETTING'] = 'FAKE_VALUE_123_python'

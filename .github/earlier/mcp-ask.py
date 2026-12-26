#!/usr/bin/env python3
"""Starts the bridge an AI tool's own configuration names and makes one request at a time.

mcp-ask.py <config.json> <servers-key> <requests.json> <seconds> <out.jsonl>
Each request is {"name": ..., "tool": ..., "arguments": {...}, "find": text?, "wanted": the end of its id?}.
Prints one line a request: <name> <gives|refused|asks> <the value it gave or -> <first words of the answer>.
"""
import json, queue, re, subprocess, sys, threading, time

config, key, requests, seconds, out = sys.argv[1:6]
entry = json.load(open(config))[key]['keypaste']
process = subprocess.Popen([entry['command'], *entry.get('args', [])], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
replies = queue.Queue()
threading.Thread(target=lambda: [replies.put(json.loads(line)) for line in process.stdout], daemon=True).start()
threading.Thread(target=lambda: [sys.stderr.write(line) for line in process.stderr], daemon=True).start()
kept = open(out, 'a')
count = 0


def call(method, params, wait):
    global count
    count += 1
    process.stdin.write(json.dumps({'jsonrpc': '2.0', 'id': count, 'method': method, 'params': params}) + '\n')
    process.stdin.flush()
    until = time.monotonic() + wait
    while (left := until - time.monotonic()) > 0:
        try:
            reply = replies.get(timeout=left)
        except queue.Empty:
            return None
        if reply.get('id') == count:
            kept.write(json.dumps(reply) + '\n')
            kept.flush()
            return reply
    return None


def said(reply):
    result = reply.get('result') or {}
    return ' '.join(part.get('text', '') for part in result.get('content', [])) or json.dumps(result.get('structuredContent') or reply)


started = call('initialize', {'protocolVersion': '2025-11-25', 'capabilities': {}, 'clientInfo': {'name': key, 'version': '1'}}, 30)
if not started:
    sys.exit('the bridge did not start')
process.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n')
process.stdin.flush()
values = {'login-password-1': 'login', 'dev-value-1': 'dev', 'prod-value-1': 'prod', 'eu-west-9': 'region', 'memo-line-1': 'memo', 'other-memo-1': 'other memo'}
for request in json.load(open(requests)):
    arguments = dict(request['arguments'])
    if request.get('find'):
        # An item's own ID, as an agent finds it first.
        found = call('tools/call', {'name': 'find', 'arguments': {'text': request['find']}}, 30)
        ids = re.findall(r'k2_[A-Za-z0-9_-]+', said(found) if found else '')
        if not ids:
            print(request['name'], 'unseen', '-', said(found)[:420] if found else 'find gave nothing')
            continue
        arguments['ids'] = [ids[0] + request['wanted']]
    reply = call('tools/call', {'name': request['tool'], 'arguments': arguments}, float(seconds))
    if reply is None:
        print(request['name'], 'asks', '-', 'no answer within', seconds, 's')
        sys.stdout.flush()
        break
    text = said(reply)
    given = [name for value, name in values.items() if value in text]
    result = reply.get('result') or {}
    status = (result.get('_meta') or {}).get('keypaste/status', '')
    if given:
        verdict = 'gives'
    elif 'answered yet' in text or 'was asked' in text or 'has been asked' in text:
        verdict = 'asks'
    else:
        verdict = 'refused' if result.get('isError') or status else 'answers'
    print(request['name'], verdict, ','.join(given) or '-', f'[{status}]', text.replace('\n', ' ')[:420])
    sys.stdout.flush()
process.stdin.close()
try:
    process.wait(10)
except subprocess.TimeoutExpired:
    process.kill()

"""Reads each case's .env with python-dotenv and by sourcing it in bash. Usage: read.py <bash> <cases> <out>"""
import json
import os
import subprocess
import sys

from dotenv import dotenv_values

KEYS = ("BEFORE", "KEY", "AFTER")
SOURCE = 'set -a; . ./.env >/dev/null 2>&1; for name in BEFORE KEY AFTER; do printf "%s\\0" "${!name-<none>}"; done'

bash, cases, out = sys.argv[1:]
read = {"python-dotenv": {}, "bash": {}}
for name in os.listdir(cases):
    folder = os.path.join(cases, name)
    values = dotenv_values(os.path.join(folder, ".env"))
    read["python-dotenv"][name] = [values.get(key) for key in KEYS]
    environment = {key: value for key, value in os.environ.items() if key not in KEYS}
    said = subprocess.run([bash, "-c", SOURCE], cwd=folder, env=environment, capture_output=True, timeout=20).stdout
    read["bash"][name] = [None if part == "<none>" else part for part in said.decode("utf-8", "replace").split("\0")[:3]]
with open(out, "w", encoding="utf-8") as file:
    json.dump(read, file)

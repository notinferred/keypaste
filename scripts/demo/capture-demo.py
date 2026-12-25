#!/usr/bin/env python3
"""Records the demo GIF's session from the real binaries, as a tape for render-gif.py.

An agent asks for a value keypaste doesn't hold, the person types it in the app's prompt and chooses Use once,
and the agent's next run gets it. A scripted MCP client stands in for Claude Code and sends exactly the calls
below, so nothing in the recording is a model's choice. tests/Keypaste.AppDriver holds the vault as the app
does and puts each request in the app's own prompt window on a headless display, where it types the value,
clicks, and saves each prompt as drawn into the tape's folder. The fixture's first refusal runs as the client's
own command would. The waits are the recording's pacing; every timestamp in the tape is real.

Build both programs first, with the SDK global.json pins (verify.sh says where it takes it from), then capture
and render:

  dotnet build src/Keypaste.Cli -c Release && dotnet build tests/Keypaste.AppDriver -c Release
  python3 scripts/demo/capture-demo.py --out artifacts/demo/tape.json
  python3 scripts/demo/render-gif.py artifacts/demo/tape.json docs/demo/keypaste-demo.gif
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import threading
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
FIXTURE = ROOT / "scripts/demo/deploy.sh"

MASTER = "demo-master-pw"
SECRET = "sk_test_EXAMPLE_ONLY_not_a_real_key_0000"
PROJECT = "demo"
STAGE = "dev"
KEY = "STRIPE_KEY"
REASON = "deploy the billing service to staging"
CLIENT = "claude-code"
COLUMNS, ROWS = 103, 29
TYPING_CPS = 30


class Tape:
    def __init__(self):
        self.started = time.monotonic()
        self.events = []
        self.lock = threading.Lock()

    def add(self, kind, **fields):
        with self.lock:
            self.events.append({"t": round(time.monotonic() - self.started, 3), "type": kind, **fields})


class App:
    """The app driver holding the vault, its printed lines read as they arrive."""

    def __init__(self, argv, env):
        self.lines = []
        self.arrived = threading.Condition()
        self.process = subprocess.Popen(argv, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, env=env, text=True, bufsize=1)
        threading.Thread(target=self._read, daemon=True).start()

    def _read(self):
        for line in self.process.stdout:
            with self.arrived:
                self.lines.append(line.rstrip("\n"))
                self.arrived.notify_all()
        with self.arrived:
            self.arrived.notify_all()

    def wait_for(self, start, timeout=60):
        """Waits for the next line starting with start that no earlier wait took, and returns it."""

        def found():
            return next((i for i, line in enumerate(self.lines) if line.startswith(start)), None)

        with self.arrived:
            if not self.arrived.wait_for(lambda: found() is not None, timeout):
                sys.exit(f"capture: the app never printed {start!r}; so far:\n" + "\n".join(self.lines))
            return self.lines.pop(found())

    def send(self, command):
        self.process.stdin.write(command + "\n")
        self.process.stdin.flush()

    def close(self):
        self.process.stdin.close()
        self.process.wait(timeout=30)


class McpClient:
    """The stand-in for Claude Code: a transport that sends exactly the calls this script makes."""

    def __init__(self, tape, argv, env, stderr):
        self.tape = tape
        self.replies = {}
        self.arrived = threading.Condition()
        self.process = subprocess.Popen(argv, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=stderr, env=env)
        threading.Thread(target=self._read, daemon=True).start()

    def _read(self):
        for line in self.process.stdout:
            message = json.loads(line)
            self.tape.add("receive", message=message)
            with self.arrived:
                self.replies[message.get("id")] = message
                self.arrived.notify_all()

    def send(self, message):
        self.tape.add("send", message=message)
        self.process.stdin.write((json.dumps(message) + "\n").encode())
        self.process.stdin.flush()

    def ask(self, message):
        self.send(message)
        return message["id"]

    def reply(self, request_id, timeout=90):
        with self.arrived:
            if not self.arrived.wait_for(lambda: request_id in self.replies, timeout):
                sys.exit(f"capture: no reply to request {request_id}")
        return self.replies[request_id]

    def close(self):
        self.process.stdin.close()
        self.process.wait(timeout=30)


def tool(request_id, name, arguments):
    return {"jsonrpc": "2.0", "id": request_id, "method": "tools/call", "params": {"name": name, "arguments": arguments}}


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--keypaste", default=str(ROOT / "artifacts/bin/Keypaste.Cli/release/keypaste"))
    parser.add_argument("--driver", default=str(ROOT / "artifacts/bin/Keypaste.AppDriver/release/Keypaste.AppDriver"))
    parser.add_argument("--home", default="/tmp/keypaste-demo", help="an empty directory for the vault, keypaste's home and the project")
    parser.add_argument("--out", required=True)
    options = parser.parse_args()

    out = Path(options.out).resolve()
    frames = out.parent / "frames"
    shutil.rmtree(frames, ignore_errors=True)
    frames.mkdir(parents=True)

    # The run's prompt shows its directory in full, so the default is short and the same on every capture.
    if os.path.exists(options.home) and os.listdir(options.home):
        sys.exit(f"capture: {options.home} is not empty; give an empty --home")
    os.makedirs(options.home, exist_ok=True)
    home = os.path.realpath(options.home)
    vault = os.path.join(home, "keypaste-demo.kdbx")
    project = os.path.join(home, "billing")
    os.makedirs(project)
    shutil.copy2(FIXTURE, project)

    env = {
        "PATH": os.environ.get("PATH", "/usr/bin:/bin"),
        "HOME": home,
        "KEYPASTE_HOME": os.path.join(home, ".keypaste"),
        "LANG": "C.UTF-8",
    }
    if "DOTNET_ROOT" in os.environ:
        env["DOTNET_ROOT"] = os.environ["DOTNET_ROOT"]

    subprocess.run([options.keypaste, "init", vault], input=f"{MASTER}\n{MASTER}\n".encode(), env=env, check=True, capture_output=True)

    # The value is typed in the prompt from the environment, as the driver takes every secret.
    app = App([options.driver, "hold", vault], dict(env, KEYPASTE_DRIVER_PASSWORD=MASTER, KEYPASTE_DRIVER_NEW_PASSWORD=SECRET))
    app.wait_for("holding session")

    # Use once goes into the agent's next run, so the agent may run commands; the app asks to allow that change.
    allowing = subprocess.Popen([options.keypaste, "agents", "set", CLIENT, "--run", "on", "--vault", vault],
                                stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, env=env)
    allowing.stdin.write(f"{MASTER}\n".encode())
    allowing.stdin.close()
    app.wait_for("edit-prompt command=")
    app.send("allow")
    if allowing.wait(timeout=60) != 0:
        sys.exit("capture: the agent's run could not be turned on")

    tape = Tape()

    def frame(name):
        path = frames / f"{name}.png"
        app.send(f"frame {path}")
        app.wait_for("frame ")
        tape.add("prompt", frame=f"frames/{name}.png")

    time.sleep(0.6)
    command = "./deploy.sh"
    tape.add("command", text=command, cps=TYPING_CPS)
    time.sleep(len(command) / TYPING_CPS + 0.3)
    refused = subprocess.run([str(Path(project) / "deploy.sh")], cwd=project, env=env, capture_output=True, text=True)
    tape.add("output", text=refused.stdout + refused.stderr, failed=refused.returncode != 0)
    if refused.returncode == 0:
        sys.exit("capture: the deploy ran without its key")
    time.sleep(2.0)

    with open(os.path.join(home, "bridge.stderr"), "wb") as bridge_stderr:
        client = McpClient(tape, [options.keypaste, "mcp", "--vault", vault, "--client-label", CLIENT, "--allow-run"], env, bridge_stderr)
        client.reply(client.ask({
            "jsonrpc": "2.0",
            "id": 1,
            "method": "initialize",
            "params": {"protocolVersion": "2025-11-25", "capabilities": {}, "clientInfo": {"name": CLIENT, "version": "2.0.0"}},
        }))
        client.send({"jsonrpc": "2.0", "method": "notifications/initialized"})

        asked = client.ask(tool(2, "ask", {"ids": [f"kp://{PROJECT}/{STAGE}/{KEY}"], "reason": REASON}))
        app.wait_for("value-prompt title=")
        frame("value-asked")
        time.sleep(2.2)
        app.send("type")
        app.wait_for("typed ")
        tape.add("act", text="you typed the key in keypaste")
        frame("value-typed")
        time.sleep(1.4)
        tape.add("act", text="you clicked Use once")
        time.sleep(0.7)
        app.send("once")
        app.wait_for("value-prompt withdrawn")
        tape.add("prompt", frame=None)
        used = client.reply(asked)
        time.sleep(3.0)

        asked = client.ask(tool(3, "run", {"command": ["./deploy.sh"], "directory": project, "project": PROJECT, "environment": STAGE, "keys": [KEY], "reason": REASON}))
        app.wait_for("run-prompt title=")
        frame("run-asked")
        time.sleep(2.2)
        tape.add("act", text="you clicked Run once")
        time.sleep(0.7)
        app.send("once")
        app.wait_for("prompt withdrawn")
        tape.add("prompt", frame=None)
        ran = client.reply(asked)
        time.sleep(0.5)

        client.close()
    app.close()

    if used["result"].get("isError") or json.loads(used["result"]["content"][0]["text"])["status"] != "typed for one run":
        sys.exit("capture: the typed value was not used once")
    if ran["result"].get("isError") or json.loads(ran["result"]["content"][0]["text"].splitlines()[0])["exit"] != 0:
        sys.exit("capture: the run did not deploy")

    recorded = json.dumps(tape.events) + "\n".join(app.lines)
    for leak, what in ((MASTER, "the master password"), (SECRET, "the typed value")):
        if leak in recorded:
            sys.exit(f"capture: {what} reached the tape")

    with open(out, "w", encoding="utf-8") as tape_file:
        json.dump({"columns": COLUMNS, "rows": ROWS, "events": tape.events}, tape_file, indent=1, ensure_ascii=False)
    print(f"capture: {len(tape.events)} events, {tape.events[-1]['t']:.1f}s, written to {out}")
    shutil.rmtree(home, ignore_errors=True)


if __name__ == "__main__":
    main()

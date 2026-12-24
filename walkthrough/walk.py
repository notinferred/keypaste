"""Walks keypaste's projects as a developer does, in a real terminal, and prints every command, word, question and time."""
import json, os, re, shutil, subprocess, sys, threading, time, traceback, urllib.request
from pathlib import Path

TOOLS, CODE, VERSION = Path(sys.argv[1]).resolve(), Path(sys.argv[2]), sys.argv[3]
ONLY = set(os.environ.get("ONLY", "").split())
WIN, MAC = os.name == "nt", sys.platform == "darwin"
FIX = Path(__file__).parent / "fixtures"
HOME = Path(os.environ["RUNNER_TEMP"]) / "devhome"
KP_HOME = (Path.home() if os.name == "nt" else HOME) / ".keypaste"  # Windows takes the profile, not a variable
VAULT = HOME / "vault.kdbx"
MASTER = "FAKE-master-password-1"
if WIN:
    from winpty import PtyProcess
else:
    from ptyprocess import PtyProcessUnicode as PtyProcess

ANSI = re.compile(r"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|\x1b\[[0-9;?<>=]*[ -/]*[@-~]|\x1b[=>()][0-9A-B]?|\x1b[78M]")
MARK = re.compile(r"@@(\d+)@@ ?\s*$")
QUESTIONS = [
    ("master password", re.compile(r"(?i)master password: ?$"), MASTER),
    ("yes or no", re.compile(r"\[y/N\] ?$"), "y"),
    ("use, save or link", re.compile(r"\[U/s/l\] ?$"), "U"),
    ("a missing value", re.compile(r"\(hidden\): ?$"), "FAKE_typed_when_asked"),
    ("end the batch job", re.compile(r"Terminate batch job \(Y/N\)\? ?$"), "Y"),
    ("a value", re.compile(r"Value for \w+: ?$"), "FAKE_changed"),
]
BASE = {k: v for k, v in os.environ.items() if k not in ("CI", "GITHUB_ACTIONS", "KEYPASTE_HOME", "PSModulePath", "TERM", "ONLY") and not k.startswith(("GITHUB_", "RUNNER_", "ACTIONS_", "INPUT_"))}
SCRIPTS = str(Path(sys.executable).parent)
CLEANPATH = SCRIPTS + os.pathsep + os.environ["PATH"]
BASE.update(HOME=str(HOME), PATH=str(TOOLS / "cli") + os.pathsep + CLEANPATH, TERM="xterm-256color",
            NUGET_PACKAGES=str(HOME / "nuget"), npm_config_update_notifier="false", npm_config_fund="false")
if WIN:
    BASE.update(USERPROFILE=str(HOME))


class App:
    """The app's own authority and prompt windows on a headless display; each window is answered with its yes button, in place of a person's click."""
    def __init__(self, *opts):
        exe = TOOLS / "driver" / ("Keypaste.AppDriver.exe" if WIN else "Keypaste.AppDriver")
        self.lines = []
        self.p = subprocess.Popen([str(exe), *(["launch"] if "launch" in opts else ["hold", str(VAULT), *opts])], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                  text=True, encoding="utf-8", env={**os.environ, "HOME": str(HOME), **({"USERPROFILE": str(HOME)} if WIN else {}), "KEYPASTE_HOME": str(KP_HOME), "KEYPASTE_DRIVER_PASSWORD": MASTER, "KEYPASTE_DRIVER_NEW_PASSWORD": "FAKE_typed_in_app"})
        threading.Thread(target=self._read, daemon=True).start()
        self.wait("screen unlock" if "launch" in opts else "holding session")
        print("   (app: started, vault %s)" % ("locked" if "launch" in opts else "unlocked"))
    def _read(self):
        for line in self.p.stdout:
            line = line.rstrip(); self.lines.append(line)
            if re.match(r"([a-z]+-)?prompt (?!withdrawn|expired|raised)", line):
                for answer in (["type", "once"] if line.startswith("value-prompt") else ["allow"] if line.startswith("edit-prompt") else ["once"]):
                    self.p.stdin.write(answer + "\n"); self.p.stdin.flush()
    def wait(self, text, secs=60, since=0):
        end = time.time() + secs
        while time.time() < end:
            if any(text in l for l in self.lines[since:]): return
            if self.p.poll() is not None: break
            time.sleep(.1)
        print("   (app never said %r: %r)" % (text, self.lines[-8:]))
    def say(self, line, expect):
        n = len(self.lines); self.p.stdin.write(line + "\n"); self.p.stdin.flush(); self.wait(expect, since=n)
        print("   (app: %s)" % line)
    def quit(self):
        global APP
        self.p.stdin.close(); self.p.wait(30); APP = None
        print("   (app: quit)")

APP = None

class Term:
    n = 0
    def __init__(self, cwd, hook=True, path=None):
        Term.n += 1; self.name = f"terminal {Term.n}"
        env = dict(BASE)
        if path: env["PATH"] = path
        rc = HOME / ("rc_hook" if hook else "rc_plain"); rc.mkdir(exist_ok=True)
        if WIN:
            f = rc / "profile.ps1"
            f.write_text("function prompt { $c = if ($?) { 0 } else { if ($LASTEXITCODE) { $LASTEXITCODE } else { 1 } }; \"@@$c@@ \" }\nRemove-Module PSReadLine -ErrorAction SilentlyContinue\n" +
                         ("keypaste hook init pwsh | Out-String | Invoke-Expression\n" if hook else ""))
            argv = ["pwsh", "-NoLogo", "-NoProfile", "-NoExit", "-ExecutionPolicy", "Bypass", "-File", str(f)]
        elif MAC:
            (rc / ".zshrc").write_text("unsetopt zle prompt_cr prompt_sp\nPROMPT='@@%?@@ '\n" + ('eval "$(keypaste hook init zsh)"\n' if hook else ""))
            env["ZDOTDIR"] = str(rc); argv = ["/bin/zsh", "-i"]
        else:
            (rc / "bashrc").write_text("bind 'set enable-bracketed-paste off'\nPS1='@@$?@@ '\n" + ('eval "$(keypaste hook init bash)"\n' if hook else ""))
            argv = ["bash", "--noprofile", "--rcfile", str(rc / "bashrc"), "-i"]
        self.p = PtyProcess.spawn(argv, cwd=str(cwd), env=env, dimensions=(60, 250))
        self.buf = ""; self.lock = threading.Lock()
        threading.Thread(target=self._read, daemon=True).start()
        print(f"\n   [{self.name} opened in {cwd}, hook {'on' if hook else 'off'}]")
        self._collect("", {}, 40, time.time(), len(APP.lines) if APP else 0)
    def _read(self):
        while True:
            try: d = self.p.read(4096)
            except Exception: return
            if d:
                with self.lock: self.buf += d
    def text(self):
        with self.lock: return ANSI.sub("", self.buf).replace("\r\n", "\n").replace("\r", "\n")
    def send(self, s): self.p.write(s)
    def start(self, cmd):
        with self.lock: self.buf = ""
        self.cmd, self.t0, self.a0 = cmd, time.time(), len(APP.lines) if APP else 0
        self.send(cmd + "\r" if WIN else cmd + "\n")
    def run(self, cmd, answers=None, timeout=70, quiet=False):
        self.start(cmd); return self._collect(cmd, answers or {}, timeout, self.t0, self.a0, quiet)
    def finish(self, answers=None, timeout=70): return self._collect(self.cmd, answers or {}, timeout, self.t0, self.a0)
    def _collect(self, cmd, answers, timeout, t0, a0, quiet=False):
        asked, seen, hang, person = [], 0, False, 0
        while True:
            t = self.text()
            if len(t) > seen:
                tail = t[seen:]
                m = MARK.search(tail)
                if m and (cmd == "" or t.count("\n")): break
                for name, rx, reply in QUESTIONS:
                    if rx.search(tail.rstrip("\n") if WIN else tail):
                        r = answers.get(name, reply)
                        asked.append(name); seen = len(t); self.send(r + ("\r" if WIN else "\n")); break
            if time.time() - t0 > timeout:
                hang = True; self.send("\x03"); time.sleep(3)
                m = MARK.search(self.text()); break
            time.sleep(.02)
        secs = time.time() - t0
        out = self.text(); code = int(m.group(1)) if m else -1
        body = MARK.sub("", out).split("\n")
        if cmd and body and cmd[:20] in body[0]: body = body[1:]
        time.sleep(.05)
        app = [l for l in (APP.lines[a0:] if APP else []) if re.match(r"([a-z]+-)?prompt (?!withdrawn|raised)|waiting row|driver could", l)]
        r = dict(cmd=cmd, out="\n".join(body).strip("\n"), code=code, secs=round(secs, 2), asked=asked, app=app, hang=hang)
        if not quiet:
            if cmd: print(f"\n   $ {cmd}")
            for l in r["out"].split("\n"):
                if l.strip() and not re.match(r"^\s*(\([0-9.]+s\)|\S*csproj net.*|[\u2800-\u28ff])\s*$", l): print("   | " + l[:400])
            print(f"   = exit {code}, {secs:.2f}s, terminal asked {asked or 'nothing'}, app asked {app or 'nothing'}{', GAVE UP WAITING' if hang else ''}")
        return r
    def close(self):
        try: self.p.terminate(True)
        except Exception: pass


def section(id, title):
    def deco(f):
        if ONLY and id not in ONLY: return f
        print(f"\n\n######## {id} {title}")
        try: f()
        except Exception: print("   SCRIPT PROBLEM\n" + traceback.format_exc())
        return f
    return deco

def got(r): return {m[1]: m[2] for m in re.finditer(r"^GOT ([^=]+)=(.*)$", r["out"], re.M)}
def check(label, r, want):
    g = got(r); bad = {k: g.get(k, "<not printed>") for k, v in want.items() if g.get(k) != (v if v == "<missing>" else json.dumps(v))}
    print(f"   => {label}: " + ("every value as expected" if not bad else "DIFFERS " + json.dumps(bad)))

DEV = dict(APP_NAME="FAKE_shop", DATABASE_URL="postgres://fake:FAKE_pw@localhost:5432/dev", API_TOKEN="FAKE_vault", QUOTED='FAKE say "hi"', HASH="FAKE_a#b", SPACE_HASH="FAKE_a #b", MULTI="FAKE_1\nFAKE_2\nFAKE_3", ONLY_DEV="FAKE_only_dev")
DEVFILE = '''# made-up values
APP_NAME=FAKE_shop
DATABASE_URL=postgres://fake:FAKE_pw@localhost:5432/dev
API_TOKEN=FAKE_vault
QUOTED='FAKE say "hi"'
HASH=FAKE_a#b
SPACE_HASH="FAKE_a #b"
MULTI="FAKE_1
FAKE_2
FAKE_3"
ONLY_DEV=FAKE_only_dev
'''
EXTRA = dict(node="VITE_API_URL=http://FAKE_vault\n", python="", dotnet="ConnectionStrings__Default=FAKE_vault\nApi__Token=FAKE_vault\n")
PRODFILE = "APP_NAME=FAKE_shop\nDATABASE_URL=postgres://fake:FAKE_pw@prod/shop\nAPI_TOKEN=FAKE_prod\n"
STALE = "API_TOKEN=FAKE_old_file\nVITE_API_URL=http://FAKE_old_file\nConnectionStrings__Default=FAKE_old_file\n"
PY = "python"
RUNAPP = dict(node="npm start", python="python app.py", dotnet="dotnet run")
KINDS = ["node", "python", "dotnet"]
def wants(kind):
    w = {k: v for k, v in DEV.items()}
    if kind == "dotnet":
        w.pop("APP_NAME"); w.pop("DATABASE_URL"); w["ConnectionStrings:Default"] = w["Api:Token"] = "FAKE_vault"
    if kind == "node": w["VITE_API_URL"] = "http://FAKE_vault"
    return w

def sh(cmd, cwd): 
    r = subprocess.run(cmd, cwd=cwd, shell=True, env=BASE, text=True, capture_output=True, encoding="utf-8")
    if r.returncode: print("   setup failed:", cmd, r.stdout[-1500:], r.stderr[-1500:])

HOME.mkdir(exist_ok=True); CODE.mkdir(exist_ok=True); CODE = CODE.resolve()
SDK = subprocess.run(["dotnet", "--version"], capture_output=True, text=True, cwd=Path(__file__).parents[2] / "kp").stdout.strip()
(CODE / "global.json").write_text(json.dumps({"sdk": {"version": SDK, "rollForward": "latestMajor"}}))
for k in KINDS:
    shutil.copytree(FIX / k, CODE / k)
    (CODE / k / ".env").write_text(DEVFILE + EXTRA[k], newline="\n"); (CODE / k / ".env.production").write_text(PRODFILE, newline="\n")
    (CODE / k / ".gitignore").write_text(".env\n.env.production\nnode_modules\nbin\nobj\n")
proj = CODE / "dotnet" / "shop.csproj"; proj.write_text(proj.read_text().replace("TFM", SDK.split(".")[0]))
sh("npm install --no-audit --silent", CODE / "node"); sh("dotnet build -v q", CODE / "dotnet")
sh("git config --global user.email fake@example.com && git config --global user.name Fake && git config --global init.defaultBranch main", CODE)
for k in KINDS: sh("git init -q && git add -A && git commit -qm start", CODE / k)


def vite(label, prefix=""):
    t = Term(CODE / "node"); t.start(prefix + "npm run dev")
    end = time.time() + 60; url = None
    while time.time() < end and url is None:
        try: url = urllib.request.urlopen("http://localhost:5173/env.js", timeout=3).read().decode()
        except Exception: time.sleep(.5)
    print(f"   {label}: browser code gets " + str(re.findall(r'"?VITE_API_URL"?: ?"[^"]*"', url or "") or url))
    t.send("\x03"); time.sleep(1)
    r = t.finish(timeout=25); t.close()

def global_app():
    global APP
    if APP is None: APP = App()

@section("0", "Set keypaste up")
def _():
    t = Term(HOME, hook=False)
    t.run("keypaste version"); t.run("keypaste init " + str(VAULT)); t.run("keypaste use " + str(VAULT)); t.close()

@section("1a", "What each framework reads from the plain .env, before keypaste")
def _():
    for k in KINDS:
        t = Term(CODE / k, hook=False); check(k + " with its .env", t.run(RUNAPP[k]), wants(k)); t.close()

@section("1b", "Bring in the .env, link the folder and run, app not open")
def _():
    for k in KINDS:
        t = Term(CODE / k, hook=False)
        t.run(f"keypaste project import {k}shop")
        print("   .env still there: %s" % (CODE / k / ".env").exists())
        t.run(f"keypaste project use {k}shop")
        check(k + " through keypaste run", t.run("keypaste run -- " + RUNAPP[k]), wants(k))
        t.run(f"keypaste project import {k}shop .env.production --stage prod")
        t.close()
        # Where the import refused, the walk goes on with what it can.

@section("1c", "Lines real .env files hold")
def _():
    d = CODE / "messy"; d.mkdir(); t = Term(d, hook=False)
    for name, text in [("expansion, export and empty", "APP_NAME=FAKE_shop\nEXPAND=FAKE_${APP_NAME}\nexport EXPORTED=FAKE_exported\nEMPTY=\nTRAILING=FAKE_x # a note\n"),
                       ("a name given twice", "TWICE=FAKE_1\nOTHER=FAKE\nTWICE=FAKE_2\n"), ("a name with a dash", "my-key=FAKE\nOTHER=FAKE\n"), ("a value of a private key's form", "APP_NAME=FAKE_shop\nSIGNING_KEY=\"-----BEGIN PRIVATE KEY-----\nFAKE\n-----END PRIVATE KEY-----\"\n")]:
        print("   " + name); (d / ".env").write_text(text, newline="\n"); n = "messy" + str(len(name)); t.run(f"keypaste project import {n} --yes --keep")
        t.run(f'keypaste run {n} -- node -p "JSON.stringify([\'EXPAND\',\'EXPORTED\',\'EMPTY\',\'TRAILING\',\'TWICE\',\'SIGNING_KEY\',\'OTHER\'].map(k => [k, process.env[k]]))"')
    t.close()

@section("2", "The usual way, a new terminal with the hook, app unlocked")
def _():
    global APP; APP = App()
    for k in KINDS:
        t = Term(HOME); t.run(f"cd {CODE / k}"); check(k + " the usual way", t.run(RUNAPP[k]), wants(k)); t.close()
    t = Term(CODE / "node"); t.close()
    vite("vite dev server, hook, no .env")

@section("3", "Ten runs in a row")
def _():
    t = Term(CODE / "node")
    for label, cmd, n in [("hook, npm start", "npm start", 10), ("empty prompt", "cd .", 10), ("keypaste run, app open", "keypaste run -- npm start", 10)]:
        rs = [t.run(cmd, quiet=True) for _ in range(n)]
        print(f"   {label} x{n}: app asked {sum(len(r['app']) for r in rs)} times, terminal asked {sum(len(r['asked']) for r in rs)} times, seconds {[r['secs'] for r in rs]}, exits {[r['code'] for r in rs]}")
    t.close(); t = Term(CODE / "node", hook=False)
    rs = [t.run("npm start", quiet=True) for _ in range(3)]; print("   npm start, no hook, seconds", [r["secs"] for r in rs])
    t.close()
    a = [Term(CODE / "node") for _ in range(3)]; print("   three new terminals were each asked as shown by the app's lines:", [l for l in APP.lines if re.match(r"([a-z]+-)?prompt (?!withdrawn)", l)][-3:])
    for x in a: x.close()

@section("4", "The old .env is still there with other values")
def _():
    for k in KINDS: (CODE / k / ".env").write_text(STALE)
    for k in KINDS:
        t = Term(CODE / k); t.run(RUNAPP[k]); t.run("keypaste run -- " + RUNAPP[k])
        if k == "python": t.run("python app.py --override")
        t.close()
    vite("vite, hook, old .env there")
    (CODE / "dotnet/Properties/launchSettings.json").write_text(json.dumps({"profiles": {"shop": {"commandName": "Project", "environmentVariables": {"ASPNETCORE_ENVIRONMENT": "Development", "API_TOKEN": "FAKE_launchsettings", "ConnectionStrings__Default": "FAKE_launchsettings"}}}}))
    t = Term(CODE / "dotnet"); print("\n   launchSettings.json now sets API_TOKEN and ConnectionStrings__Default")
    t.run("dotnet run"); t.run("keypaste run -- dotnet run"); t.run("keypaste run -- dotnet run --no-launch-profile"); t.close()
    sh("git checkout -q Properties/launchSettings.json", CODE / "dotnet")
    for k in KINDS: (CODE / k / ".env").unlink()

@section("5", "Change a value, add one, take one away")
def _():
    t = Term(CODE / "node")
    t.run("keypaste project set nodeshop API_TOKEN"); print("   same terminal, straight after the change:"); t.run("npm start"); t.run("keypaste run -- npm start")
    t.run("keypaste project set nodeshop NEW_KEY"); t.run("npm start")
    t.run("keypaste project rm nodeshop ONLY_DEV"); t.run("npm start")
    print("   leaving and coming back:"); t.run("cd .."); t.run("cd node"); t.run("npm start")
    t.run("keypaste project set nodeshop api_url"); t.run("keypaste run -- npm start")
    t.close(); print("   a new terminal:"); t = Term(CODE / "node"); t.run("npm start"); t.run("keypaste project show nodeshop"); t.run("keypaste project show"); t.run("keypaste project ls"); t.close()

@section("6", "The prod stage, which lacks keys dev has")
def _():
    t = Term(CODE / "node"); t.run("keypaste run --stage prod -- npm start"); t.run("keypaste project diff nodeshop dev prod"); t.run("keypaste stage prod"); t.run("npm start")
    t.run("keypaste run --stage staging -- npm start"); t.close()

@section("7", "Subfolder, two apps in one repository, a second clone, a moved folder")
def _():
    (CODE / "node/src").mkdir(); t = Term(CODE / "node/src"); t.run("node ../index.js"); t.run("keypaste run -- node ../index.js"); t.close()
    mono = CODE / "mono"
    for a in ("web", "api"):
        (mono / "apps" / a).mkdir(parents=True); (mono / "apps" / a / "show.js").write_text("console.log('GOT API_TOKEN=' + JSON.stringify(process.env.API_TOKEN))")
        (mono / "apps" / a / ".env").write_text(f"API_TOKEN=FAKE_{a}\n")
        (mono / "apps" / a / "package.json").write_text(json.dumps({"name": a, "scripts": {"start": "node show.js"}}))
    (mono / "package.json").write_text(json.dumps({"private": True, "workspaces": ["apps/*"]})); sh("git init -q", mono)
    t = Term(mono, hook=False); t.run("cd apps/web"); t.run("keypaste project import web --yes --delete-source")
    r = t.run("keypaste project use web")
    if r["code"]:
        print("   refused while the app holds the vault; the app is closed for it, as a developer would have to"); APP.quit()
        t.run("keypaste project use web")
    t.run("cd ../api"); t.run("keypaste project import api --yes --delete-source"); t.run("keypaste project use api"); t.close()
    global_app()
    t = Term(mono); print("   from the repository's root:"); t.run("npm start --workspaces"); t.run("keypaste run -- npm start --workspaces")
    t.run("cd apps/web"); t.run("node show.js"); t.run("cd ../api"); t.run("node show.js"); t.run("cd ../web"); t.run("node show.js"); t.close()
    sh("git add -A -f .env.keypaste && git commit -qm link", CODE / "node"); sh("git clone -q node clone", CODE)
    if WIN: shutil.copytree(CODE / "node/node_modules", CODE / "clone/node_modules")
    else: (CODE / "clone/node_modules").symlink_to(CODE / "node/node_modules")
    print("   a second clone:"); t = Term(CODE / "clone", hook=False); t.run("keypaste run -- npm start"); t.run("keypaste run -- npm start"); t.close()
    t = Term(CODE / "clone"); t.run("npm start"); t.close()
    shutil.move(CODE / "clone", CODE / "moved"); print("   the clone's folder moved:"); t = Term(CODE / "moved"); t.run("npm start"); t.run("keypaste run -- npm start"); t.close()

@section("8", "Hot reload, child process, Ctrl+C, exit codes, piped input")
def _():
    global_app(); n = CODE / "node"
    t = Term(n); t.run('keypaste run -- node -e "process.exit(7)"'); t.run("keypaste run -- no-such-command")
    t.start("keypaste run -- npm run serve"); time.sleep(6); t.send("\x03"); t.finish(timeout=20)
    t.start("keypaste run -- node server.js"); time.sleep(4); t.send("\x03"); t.finish(timeout=20)
    (n / "hot.js").write_text("console.log('one ' + process.env.API_TOKEN)\n")
    t.start("keypaste run -- node --watch hot.js"); time.sleep(6); (n / "hot.js").write_text("console.log('two ' + process.env.API_TOKEN)\n"); time.sleep(4); t.send("\x03"); t.finish(timeout=20)
    t.run('echo hello | node -e "process.stdin.pipe(process.stdout)"')
    t.run('echo hello | keypaste run -- node -e "process.stdin.pipe(process.stdout)"')
    t.run('echo hello | keypaste run --stage dev -- node -e "process.stdin.pipe(process.stdout)"')
    t.run('echo hello | keypaste run --session --stage dev -- node -e "process.stdin.pipe(process.stdout)"')
    if not WIN: t.run("keypaste run -- npm start < /dev/null"); t.run("keypaste run --stage dev -- npm start < /dev/null"); t.run("keypaste run --session --stage dev -- npm start < /dev/null")
    t.run("keypaste run -- npm start > out.txt"); print("   out.txt:", (n / "out.txt").read_text(errors="replace")[:200])
    print("   inside a package.json script that starts programs side by side:"); t.run("npm run both", timeout=25)
    print("   a package.json script that calls keypaste run:"); t.run("npm run kp"); t.close()

@section("9", "keypaste locked, not running, not installed")
def _():
    global APP; global_app(); n = CODE / "node"
    t = Term(n); t.run("npm start"); APP.say("lock", "locked"); print("   the same terminal after the vault locked:"); t.run("npm start"); t.run("npm start")
    APP.say("unlock", "holding session"); print("   the same terminal after unlocking:"); t.run("npm start"); t.run("npm start"); t.close()
    APP.quit(); print("   app not running:"); t = Term(n); t.run("npm start"); t.run("keypaste run -- npm start"); t.run("keypaste run -- npm start"); t.close()
    print("   the whole app, started locked on a headless display (its windows are not answered here):")
    APP = App("launch"); t = Term(n); t.run("npm start"); t.run("keypaste run -- npm start", timeout=60)
    print("   unlocked while keypaste run waits:"); t.start("keypaste run -- npm start"); time.sleep(4); APP.say("unlock " + str(VAULT), "screen shell"); t.finish(timeout=60); t.close(); APP.quit()
    print("   keypaste not installed:"); t = Term(n, path=CLEANPATH); t.run("npm start"); t.run("keypaste run -- npm start"); t.close()

@section("10", "Follow-up")
def _():
    global APP
    n = CODE / "node"; d = n / "mini"; d.mkdir(); sh("git init -q", d)
    (d / ".env").write_text("APP_NAME=FAKE_shop\nEXPAND=FAKE_${APP_NAME}\n", newline="\n")
    (d / "d.mjs").write_text("import 'dotenv/config'; console.log('dotenv', process.env.EXPAND)")
    (d / "v.mjs").write_text("import { loadEnv } from 'vite'; console.log('vite', loadEnv('development', process.cwd(), '').EXPAND)")
    (d / "p.py").write_text("import os; from dotenv import load_dotenv; load_dotenv(); print('python-dotenv', os.environ.get('EXPAND'))")
    t = Term(d, hook=False)
    for c in ("node d.mjs", "node v.mjs", "python p.py"): t.run(c)
    t.run("keypaste project import mini --yes --delete-source"); t.run("keypaste project use mini")
    for c in ("node d.mjs", "node v.mjs", "python p.py"): t.run("keypaste run -- " + c)
    print("   a private key in the .env, as a cloud account's file holds:")
    (d / "key.env").write_text('SIGNING_KEY="-----BEGIN PRIVATE KEY-----\nFAKE\n-----END PRIVATE KEY-----"\n', newline="\n")
    t.run("keypaste project import mini ./key.env --yes --delete-source"); t.run("keypaste run -- node d.mjs")
    t.close(); global_app()
    t = Term(d); t.run("node d.mjs"); t.close(); APP.quit()
    t = Term(d, hook=False); t.run("keypaste project show mini"); t.close()
    global_app()
    pj = json.loads((n / "package.json").read_text()); pj["scripts"]["both"] = pj["scripts"]["both"].replace("run --stage", "run --session --stage"); (n / "package.json").write_text(json.dumps(pj))
    t = Term(n, hook=False); print("   side by side with --session:"); t.run("npm run both", timeout=25); t.close()
    if WIN:
        print("   ways around, hook off then on:"); t = Term(n, hook=False)
        for c in ("keypaste run -- npm.cmd start", "keypaste run -- cmd /c npm start", "keypaste run -- npx --version"): t.run(c)
        t.close(); t = Term(n)
        for c in ("keypaste run -- node index.js", "keypaste run '--' node index.js", "keypaste.exe run -- node index.js", "Write-Output $LASTEXITCODE"): t.run(c)
        t.close()
    else:
        print("   a value the shell already has:"); t = Term(HOME); t.run("export API_TOKEN=FAKE_from_shell"); t.run("cd " + str(n)); t.run("npm start"); t.run("keypaste run -- npm start"); t.close()

if APP: APP.quit()
print("\nthe walk is finished")

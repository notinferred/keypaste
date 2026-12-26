"""Runs one group of .github/chosen-tests.json: puts older sources in place, installs tools, builds, tests, reports."""
import json
import os
import re
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

RESULT = Path("chosen-tests-result.json")
TIME_LIMIT = 50 * 60
# Processes.Tests references none of the programs it starts, as scripts/verify.sh says.
PROCESS_PROGRAMS = ["src/Keypaste.Cli", "src/Keypaste.Desktop", "tests/Keypaste.AppDriver", "tests/Keypaste.FakeBrowser", "tests/Keypaste.FakeMcpClient"]


def run(*command, **options):
    print("+", " ".join(command), flush=True)
    return subprocess.run(command, check=True, **options)


def sources(group, plan):
    """Every file but the tests goes back to the older commit; the tests stay the candidate's, or only the named ones do."""
    if group["code"] != "old":
        return
    base, kept = group.get("old", plan["old"]), plan["old_tests"] or ["tests"]
    run("git", "fetch", "--no-tags", "--depth=1", "origin", base)
    run("git", "restore", f"--source={base}", "--staged", "--worktree", "--", ".", ":!.github", *[f":!{path}" for path in kept])
    run("git", "submodule", "update", "--init", "--depth=1")


def tools(group, _):
    if any(".KeePassXC." in name for name in group["classes"]) or (group["trait"] == "Level=Process" and group["project"].endswith("Core.Tests")):
        cli = run("bash", "scripts/install-keepassxc.sh", os.environ["RUNNER_TEMP"] + "/keepassxc", stdout=subprocess.PIPE, text=True, timeout=600).stdout.strip()
        with open(os.environ["GITHUB_ENV"], "a") as env:
            env.write(f"KPXC_CLI={cli}\nKEYPASTE_KEEPASSXC=required\n")
    if group["project"].endswith("Processes.Tests") and sys.platform == "linux":
        run("bash", "scripts/apt-install.sh", "--no-install-recommends", "zsh")
        with open(os.environ["GITHUB_ENV"], "a") as env:
            env.write("KEYPASTE_SHELLS=required\n")


def logged(command, limit=None):
    """Runs a command, shows its output as it comes, and returns its exit code (None when stopped at the limit) and its lines."""
    print("+", " ".join(command), flush=True)
    command = [shutil.which("bash") if command[0] == "bash" else command[0], *command[1:]]
    wrapped = (["timeout", "--kill-after=30", str(limit)] if limit and shutil.which("timeout") and os.name != "nt" else []) + command
    process = subprocess.Popen(wrapped, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace")
    lines = []
    for line in process.stdout:
        print(line, end="", flush=True)
        lines.append(re.sub(r"\x1b\[[0-9;]*[A-Za-z]", "", line.rstrip()))
    code = process.wait()
    return (None if limit and code in (124, 137) else code), lines


def finish(result):
    RESULT.write_text(json.dumps(result, indent=1))
    print(f"\n{result['name']}: {result['verdict']}. total {result['total']}, failed {result['failed']}, skipped {result['skipped']}")
    sys.exit(0 if result["ok"] else 1)


def test(group, _):
    project = group["project"]
    result = {"name": group["name"], "code": group["code"], "total": 0, "failed": 0, "skipped": 0, "failures": [], "skips": [], "tail": [], "ok": False}
    checked = ["keypaste.slnx", "keypaste.app.slnx", "tests/Keypaste.Consistency.Tests/Keypaste.Consistency.Tests.csproj"]
    builds = [["bash", "scripts/build-libsodium.sh"]] if project.endswith(("Browser.Tests", "Processes.Tests")) and (not group["classes"] or any("Browser" in name for name in group["classes"])) else []
    if group.get("format"):
        builds = [["dotnet", "restore", file, "--locked-mode"] for file in checked]
    for folder in [] if group.get("format") else (PROCESS_PROGRAMS if project.endswith("Processes.Tests") else []) + [project]:
        file = f"{folder}/{folder.split('/')[-1]}.csproj"
        builds += [["dotnet", "restore", file, "--locked-mode"], ["dotnet", "build", file, "--no-restore", "-c", "Release", "-warnaserror"]]
    for command in builds:
        code, lines = logged(command)
        if code != 0:
            errors = list(dict.fromkeys(line for line in lines if "error" in line.lower()))
            finish({**result, "verdict": "did not build", "tail": (errors or lines)[-20:]})

    if group.get("commands"):
        bad, tail = [], []
        for command in group["commands"]:
            code, lines = logged([shutil.which("bash"), *command], 900)
            tail += [f"{command[0]} exit {code}", *(lines[-25:] if code != 0 else lines[-2:])]
            bad += [command[0]] if code != 0 else []
        finish({**result, "ok": not bad, "verdict": "passed" if not bad else "failed", "failures": [[each, "", ""] for each in bad], "tail": tail})

    if group.get("format"):
        bad = []
        for file in checked:
            code, lines = logged(["dotnet", "format", file, "--verify-no-changes", "--no-restore", "--exclude", "third_party/"])
            bad += [line.split(" [")[0] for line in lines if "error" in line or "warning" in line]
        finish({**result, "ok": not bad, "verdict": "formatted" if not bad else "formatting differs", "tail": bad[:40]})

    # A script of the repository's that starts its own tests, as verify.sh runs it. Its bash is named whole, since Windows would start WSL's.
    if group.get("script"):
        code, lines = logged([shutil.which("bash"), group["script"]], 480)
        counts = {word: int(found[-1]) if (found := re.findall(rf"^\s*{word}: (\d+)", "\n".join(lines), re.M)) else 0 for word in ("total", "failed", "skipped")}
        good = code == 0 and counts["total"] > 0 and counts["skipped"] == 0
        finish({**result, **counts, "ok": good, "verdict": "passed" if good else f"exit {code}", "tail": lines[-60:]})

    folder = Path("chosen-tests-report").resolve()
    # test_backend's quarter of the repetition counts, which its job sets and the desktop job doesn't.
    if not project.endswith(("Desktop.Tests", "Processes.Tests", "Consistency.Tests")):
        os.environ["KEYPASTE_TEST_SCALE"] = "0.25"
    # One part of the drawn states, of several that together hold each state once.
    if group.get("states"):
        part, parts = group["states"]
        drawn = json.loads(Path("tests/Keypaste.Desktop.Tests/Rendering/drawn-states.json").read_text(encoding="utf-8"))
        held = {state["id"] for state in drawn["states"]}
        # A narrow state takes its vault and place names from the wide state of the same page, so a page's states stay together.
        pages = {}
        for state in drawn["states"]:
            pages.setdefault(state["file"], []).append(state)
        shares = [[] for _ in range(parts)]
        for states in sorted(pages.values(), key=len, reverse=True):
            min(shares, key=len).extend(states)
        drawn["states"] = shares[part - 1]
        kept = {state["id"] for state in drawn["states"]}
        drawn["finished"] = [name for name in drawn["finished"] if name in kept or name not in held]
        file = Path(os.environ["RUNNER_TEMP"], "drawn-states.json")
        file.write_text(json.dumps(drawn), encoding="utf-8")
        os.environ["KEYPASTE_STATES"] = str(file)
    for name, value in group.get("env", {}).items():
        os.environ[name] = str(Path(value).resolve())
    options = ["--report-xunit-trx", "--zero-tests-policy", "strict"]
    options += ["--long-running", "60"]
    # A passing test's own lines are only in xunit's own report, and the speed test's times are wanted then too.
    timed = any(name.endswith(".ProjectTableTests") for name in group["classes"])
    options += ["--report-xunit"] if timed else []
    options += ["--filter-class", *group["classes"]] if group["classes"] else ["--filter-trait", group["trait"]]
    code, lines = logged(["dotnet", "test", f"{project}/{project.split('/')[-1]}.csproj", "--no-build", "-c", "Release", "--results-directory", str(folder), "--", *options], TIME_LIMIT)

    ran, times = set(), {}
    said = [line.strip() for report in folder.rglob("*.xunit") for told in ET.parse(report).iter("output") for line in (told.text or "").splitlines() if " opened in " in line] if timed else []
    result["said"] = said
    result["times"] = times
    for report in folder.rglob("*.trx"):
        tree = ET.parse(report)
        for node in tree.iter():
            node.tag = node.tag.split("}")[-1]
        owners = {test.get("id"): test.find("TestMethod").get("className", "").split(",")[0] for test in tree.iter("UnitTest")}
        for entry in tree.iter("UnitTestResult"):
            hours, minutes, seconds = (entry.get("duration") or "0:0:0").split(":")
            owner = owners.get(entry.get("testId"), "?")
            times[owner] = round(times.get(owner, 0) + int(hours) * 3600 + int(minutes) * 60 + float(seconds), 2)
        for method in tree.iter("TestMethod"):
            ran.add(method.get("className", "").split(",")[0])
        for entry in tree.iter("UnitTestResult"):
            result["total"] += 1
            if any(word in entry.get("testName", "") for word in ("QuitRepeats", "under_half_a_second")):
                result.setdefault("quit", []).append([entry.get("testName"), entry.get("outcome"), entry.findtext(".//StdOut") or ""])
            outcome = entry.get("outcome")
            message = (entry.findtext(".//Message") or entry.findtext(".//StdOut") or "").strip()
            if outcome == "NotExecuted":
                result["skipped"] += 1
                result["skips"].append([entry.get("testName"), message[:300]])
            elif outcome != "Passed":
                result["failed"] += 1
                stack = [line.strip() for line in (entry.findtext(".//StackTrace") or "").splitlines() if "/tests/" in line]
                result["failures"].append([entry.get("testName"), message[:4000], stack[:2]])
    absent = [name for name in group["classes"] if name not in ran]
    if code is None:
        verdict = f"stopped after {TIME_LIMIT // 60} minutes"
    elif result["total"] == 0:
        verdict = "no test was selected"
    elif absent:
        verdict = "no test ran from " + ", ".join(absent)
    elif result["total"] == result["skipped"]:
        verdict = "every test was skipped, so nothing was tested"
    elif group["code"] == "old":
        # Exit code 2 is the test platform's for failed tests; anything else is a crash and proves nothing.
        result["ok"] = result["failed"] > 0 and code == 2
        verdict = "failed on the old code, as expected" if result["ok"] else "passed on the old code, so the tests don't prove the change" if code == 0 else f"the test program ended with {code}"
    else:
        result["ok"] = code == 0 and result["failed"] == 0
        verdict = "passed" if result["ok"] else "failed" if result["failed"] else f"the test program ended with {code}"
    if not result["ok"] and not result["failures"] and not result["skips"]:
        result["tail"] = lines[-30:]
    finish({**result, "verdict": verdict})


if __name__ == "__main__":
    step, name = sys.argv[1:]
    held = json.loads(Path(".github/chosen-tests.json").read_text())
    {"sources": sources, "tools": tools, "test": test}[step](next(group for group in held["groups"] if group["name"] == name), held)

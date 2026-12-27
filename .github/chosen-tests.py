"""Runs one group of .github/chosen-tests.json: puts older sources in place, installs tools, builds, tests, reports."""
import json
import os
import re
import shutil
import subprocess
import sys
import time
import xml.etree.ElementTree as ET
from pathlib import Path

RESULT = Path("chosen-tests-result.json")
TIME_LIMIT = 45 * 60
REPEATS_LIMIT = 150 * 60
WINDOWS = os.name == "nt"
# Processes.Tests references none of the programs it starts, as scripts/verify.sh says.
PROCESS_PROGRAMS = ["src/Keypaste.Cli", "src/Keypaste.Desktop", "tests/Keypaste.AppDriver", "tests/Keypaste.FakeBrowser", "tests/Keypaste.FakeMcpClient"]


def found(command):
    """The command with its program's full path, since a Windows program started by the name bash is the system's own, not Git's."""
    return [shutil.which(command[0]) or command[0], *command[1:]]


def run(*command, **options):
    print("+", " ".join(command), flush=True)
    return subprocess.run(found(command), check=True, **options)


def sources(group, plan):
    """Every file but the tests goes back to the older commit; the tests stay the candidate's, or only the named ones do."""
    if group["code"] != "old":
        return
    base, kept = plan["old"], plan["old_tests"] or ["tests"]
    run("git", "fetch", "--no-tags", "--depth=1", "origin", base)
    run("git", "restore", f"--source={base}", "--staged", "--worktree", "--", ".", ":!.github", *[f":!{path}" for path in kept])
    run("git", "submodule", "update", "--init", "--depth=1")


def tools(group, _):
    if any(".KeePassXC." in name for name in group["classes"]) or (group["trait"] == "Level=Process" and group["project"].endswith("Core.Tests")):
        cli = run("bash", "scripts/install-keepassxc.sh", os.environ["RUNNER_TEMP"] + "/keepassxc", stdout=subprocess.PIPE, text=True, timeout=600).stdout.strip()
        with open(os.environ["GITHUB_ENV"], "a") as env:
            env.write(f"KPXC_CLI={cli}\nKEYPASTE_KEEPASSXC=required\n")
    if group["project"].endswith("Processes.Tests") and not WINDOWS:
        run("bash", "scripts/apt-install.sh", "--no-install-recommends", "zsh")
        with open(os.environ["GITHUB_ENV"], "a") as env:
            env.write("KEYPASTE_SHELLS=required\n")


def logged(command, limit=None):
    """Runs a command, shows its output as it comes, and returns its exit code (None when stopped at the limit) and its lines."""
    print("+", " ".join(command), flush=True)
    wrapped = (["timeout", "--kill-after=30", str(limit)] if limit and not WINDOWS else []) + found(command)
    process = subprocess.Popen(wrapped, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace")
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


def findings(states, folder):
    """What StateChecks found, passed or not: its own files, and each case's warnings, which only xUnit's own report keeps."""
    files = {file.name: file.read_text() for file in sorted((states / "checks").glob("*.md"))}
    warnings = [[case.get("name"), line.text] for report in folder.rglob("*.xunit.xml") for case in ET.parse(report).iter("test") for line in case.iter("warning")]
    return {"findings": files, "warnings": warnings}


def outcome(group, folder, code, lines):
    """One turn's totals, failures and verdict, read from the reports it left in the folder."""
    result = {"total": 0, "failed": 0, "skipped": 0, "failures": [], "skips": [], "tail": [], "ok": False}
    ran = set()
    for report in folder.rglob("*.trx"):
        tree = ET.parse(report)
        for node in tree.iter():
            node.tag = node.tag.split("}")[-1]
        for method in tree.iter("TestMethod"):
            ran.add(method.get("className", "").split(",")[0])
        for entry in tree.iter("UnitTestResult"):
            result["total"] += 1
            ending = entry.get("outcome")
            message = (entry.findtext(".//Message") or entry.findtext(".//StdOut") or "").strip()
            if ending == "NotExecuted":
                result["skipped"] += 1
                result["skips"].append([entry.get("testName"), message[:300]])
            elif ending != "Passed":
                result["failed"] += 1
                stack = [line.strip() for line in (entry.findtext(".//StackTrace") or "").splitlines() if "/tests/" in line]
                result["failures"].append([entry.get("testName"), message[:2000], stack[:2]])
    absent = [name for name in group["classes"] if name not in ran]
    if code is None:
        verdict = "stopped at its time limit"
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
    return {**result, "verdict": verdict}


def test(group, _):
    project = group["project"]
    result = {"name": group["name"], "code": group["code"], "total": 0, "failed": 0, "skipped": 0, "failures": [], "skips": [], "tail": [], "ok": False}
    # A Windows machine has no libargon2 of its own.
    builds = [["bash", "scripts/build-argon2.sh"]] if WINDOWS else []
    builds += [["bash", "scripts/build-libsodium.sh"]] if project.endswith(("Browser.Tests", "Processes.Tests")) else []
    for folder in (PROCESS_PROGRAMS if project.endswith("Processes.Tests") else []) + [project]:
        file = f"{folder}/{folder.split('/')[-1]}.csproj"
        builds += [["dotnet", "restore", file, "--locked-mode"], ["dotnet", "build", file, "--no-restore", "-c", "Release", "-warnaserror"]]
    for command in builds:
        code, lines = logged(command)
        if code != 0:
            errors = list(dict.fromkeys(line for line in lines if "error" in line.lower()))
            finish({**result, "verdict": "did not build", "tail": (errors or lines)[-20:]})

    # test_backend's quarter of the repetition counts, which its job sets and the desktop job doesn't.
    if not project.endswith(("Desktop.Tests", "Processes.Tests", "Consistency.Tests")):
        os.environ["KEYPASTE_TEST_SCALE"] = "0.25"
    options = ["--report-xunit-trx", "--zero-tests-policy", "strict"]
    if project.endswith("Desktop.Tests"):
        options += ["--long-running", "120"]
    states = Path("chosen-tests-states").resolve()
    if group.get("findings"):
        os.environ["KEYPASTE_STATES_OUT"] = str(states)
        options += ["--report-xunit", "--report-xunit-filename", "states.xunit.xml"]
    options += ["--filter-class", *group["classes"]] if group["classes"] else ["--filter-trait", group["trait"]]
    times, began, turns = group.get("repeat", 1), time.monotonic(), []
    while len(turns) < times:
        folder = Path(f"chosen-tests-report/{len(turns) + 1}").resolve()
        limit = int(min(TIME_LIMIT, REPEATS_LIMIT - (time.monotonic() - began)))
        if limit <= 0:
            finish({**result, "ok": False, "turns": turns, "verdict": f"only {len(turns)} of {times} turns fitted in {REPEATS_LIMIT // 60} minutes"})
        code, lines = logged(["dotnet", "test", f"{project}/{project.split('/')[-1]}.csproj", "--no-build", "-c", "Release", "--results-directory", str(folder), "--", *options], limit)
        result.update(outcome(group, folder, code, lines))
        if group.get("findings"):
            result.update(findings(states, folder))
        turns.append({key: result[key] for key in ("ok", "total", "failed", "skipped")})
        if not result["ok"]:
            break
    finish({**result, "turns": turns})


if __name__ == "__main__":
    step, name = sys.argv[1:]
    held = json.loads(Path(".github/chosen-tests.json").read_text())
    {"sources": sources, "tools": tools, "test": test}[step](next(group for group in held["groups"] if group["name"] == name), held)

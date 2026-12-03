#!/usr/bin/env bash
# Labels each failed job of a CI run, so a failure says what to do next: rerun it, or reproduce it.
#
# Usage:
#   ci-verdict.sh <run-id> <workflow-file>    reads the run's latest jobs through gh api and labels each failed one
#   ci-verdict.sh --selftest
#
# Each failed job gets one label, and the labels never change ci ok's verdict:
#   cancelled   a newer push or a person stopped it while it ran; not the change's fault, and still no verdict: rerun or
#               push again.
#   timed-out   its time ran out, by its check run's annotation: a hang in a test, or a slow runner. Both commands.
#   infra       no verdict on the code: it ran no step, as when no runner started; it stopped in no failed step, as when
#               its runner was lost; or the step that failed sets up, installs, downloads, caches or uploads, and the
#               change touched nothing such a step reads. The command that reruns the failed jobs.
#   regression  any other failure, a failed setup step included when the change touched what setup steps read: the
#               command that reproduces it, the failed step's own from the workflow, as `bash scripts/verify.sh ...`
#               where the step runs verify.sh.
# Each label is an ::error:: annotation and a line of the job summary.
#
# Environment: GITHUB_REPOSITORY (owner/name) and GH_TOKEN with actions: read and checks: read, for gh api;
# KEYPASTE_SETUP_CHANGED=true when the change touched what a setup step reads (plan's setup output).
set -euo pipefail

die() { echo "ci-verdict: $*" >&2; exit 1; }

# Step names that set up, install, download, cache or upload, as these workflows and GitHub name them.
setup_step() {
  case "$1" in
    'Set up job' | 'Set up runner' | 'Initialize containers' | 'Complete job' | 'Post '*) return 0 ;;
    'Run actions/checkout@'* | 'Run ./.github/actions/'* | 'Run actions/setup-'* | 'Run actions/cache'*) return 0 ;;
    'Run actions/download-artifact@'* | 'Run actions/upload-artifact@'* | 'Run azure/login@'*) return 0 ;;
    'Install '* | 'Keep '* | 'Restore the pinned '* | 'Sign in to '*) return 0 ;;
  esac
  return 1
}

# The command of the step named $1 in workflow $2: the first line of its run that calls verify.sh, else its first line.
step_command() {
  STEP="$1" awk '
    function finish() {
      if (named && command == "" && first != "") command = first
      if (named && command != "") { print command; found = 1; exit }
      named = 0; in_run = 0; first = ""; command = ""
    }
    /^      - / { finish() }
    {
      line = $0
      sub(/^[ \t]*(- )?/, "", line)
      if (line == "name: " ENVIRON["STEP"]) named = 1
      if (in_run) {
        match($0, /^ */)
        if (RLENGTH <= run_indent && line != "") in_run = 0
        else if (line != "" && line != "set -euo pipefail") {
          if (first == "") first = line
          if (command == "" && line ~ /scripts\/verify\.sh/) command = line
        }
      }
      if (line ~ /^run:/) {
        value = line
        sub(/^run:[ \t]*/, "", value)
        if (value ~ /^[|>][+-]?$/) {
          in_run = 1
          match($0, /^ */)
          run_indent = RLENGTH
        } else {
          first = value
          if (value ~ /scripts\/verify\.sh/) command = value
        }
      }
    }
    END { if (!found) finish() }' "$2" \
    | sed -E 's#^.*(scripts/verify\.sh)#bash \1#'
}

# The command that reproduces the step named $1 in workflow $2.
reproduce() {
  local command
  command="$(step_command "$1" "$2")"
  [ -n "$command" ] || command="${1#Run }"
  echo "Reproduce: $command"
}

# Prints one label per failed job in the jobs JSON at $1, for run $2 of workflow $3. A job's timed_out field, which the
# caller adds from its check run's annotations, marks a job its time limit ended.
label() {
  local jobs="$1" run="$2" workflow="$3" job conclusion timed_out steps failed stopped verdict why next count=0
  local rerun="Rerun: gh run rerun $run --failed"
  # Split on a unit separator: a tab is whitespace to read, which would merge an empty field into the next.
  while IFS=$'\037' read -r job conclusion timed_out steps failed stopped; do
    [ -n "$job" ] || continue
    count=$((count + 1))
    if [ "$timed_out" = true ]; then
      verdict=timed-out why="timed out during '${stopped:-${failed:-its last step}}' (a hang in a test, or a slow runner)"
      next="$rerun. $(reproduce "${stopped:-$failed}" "$workflow")"
    elif [ "$steps" = 0 ]; then
      # GitHub also cancels a job no runner took up in time, as hosted macOS runners can leave one.
      verdict=infra why="ran no step: no runner started it, or the run was stopped first" next="$rerun"
    elif [ "$conclusion" = cancelled ]; then
      verdict=cancelled why="was cancelled: a newer push or a person stopped it, not the change's fault, and nothing finished checking it"
      next="$rerun, or push again"
    elif [ -z "$failed" ]; then
      verdict=infra why="stopped during '${stopped:-its last step}' with no failed step, as when its runner is lost" next="$rerun"
    elif setup_step "$failed" && [ "${KEYPASTE_SETUP_CHANGED:-false}" = true ]; then
      verdict=regression why="failed at '$failed', a setup step, and this change touched what setup steps read"
      next="$(reproduce "$failed" "$workflow")"
    elif setup_step "$failed"; then
      verdict=infra why="failed at '$failed', which sets up, installs, downloads or uploads" next="$rerun"
    else
      verdict=regression why="failed at '$failed'" next="$(reproduce "$failed" "$workflow")"
    fi
    echo "::error title=$verdict::$job $why. $next"
    if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then
      # shellcheck disable=SC2016 # the backticks are Markdown code marks, not a command.
      printf -- '- **%s** %s: %s. `%s`\n' "$verdict" "$job" "$why" "$next" >> "$GITHUB_STEP_SUMMARY"
    fi
  done < <(jq -r '.jobs[]
    | select(.name != "ci ok" and .status == "completed" and (.conclusion | IN("success", "skipped", "neutral") | not))
    | [.name, .conclusion, (.timed_out // false), (.steps | length),
       ([.steps[] | select(.conclusion == "failure") | .name] | first // ""),
       ([.steps[] | select(.conclusion == "cancelled" or .status != "completed") | .name] | first // "")]
    | map(tostring) | join("\u001f")' "$jobs" | tr -d '\r')
  [ "$count" -gt 0 ] || echo "::error::no job of run $run failed by the API's account; read the run's page"
}

selftest() {
  local work failures=0 cases=0
  work="$(mktemp -d)"
  # shellcheck disable=SC2064
  trap "rm -rf '$work'" EXIT
  unset GITHUB_STEP_SUMMARY KEYPASTE_SETUP_CHANGED
  cat > "$work/ci.yml" <<'YAML'
jobs:
  test:
    steps:
      - uses: actions/checkout@0000000000000000000000000000000000000000 # v7
      - name: Install keepassxc-cli
        run: bash scripts/install-keepassxc.sh
      - name: Build and test the backend solution
        shell: bash
        run: bash scripts/verify.sh backend
      - name: Publish the payload and check it
        run: |
          set -euo pipefail
          bash scripts/package-desktop.sh linux-x64 payload
      - name: Check the extension
        run: |
          set -euo pipefail
          echo checking
          bash scripts/verify.sh extension --test-only
YAML
  cat > "$work/jobs.json" <<'JSON'
{"jobs": [
  {"name": "plan", "status": "completed", "conclusion": "success", "steps": [{"name": "Set up job", "status": "completed", "conclusion": "success"}]},
  {"name": "desktop (macos-15)", "status": "completed", "conclusion": "failure", "steps": []},
  {"name": "test (ubuntu-24.04)", "status": "completed", "conclusion": "failure", "steps": [
    {"name": "Set up job", "status": "completed", "conclusion": "success"},
    {"name": "Build and test the backend solution", "status": "completed", "conclusion": "failure"}]},
  {"name": "test (windows-2025)", "status": "completed", "conclusion": "failure", "steps": [
    {"name": "Install keepassxc-cli", "status": "completed", "conclusion": "failure"}]},
  {"name": "aot", "status": "completed", "conclusion": "failure", "steps": [
    {"name": "Set up job", "status": "completed", "conclusion": "success"},
    {"name": "Build and test the backend solution", "status": "completed", "conclusion": "cancelled"}]},
  {"name": "macos", "status": "completed", "conclusion": "failure", "timed_out": true, "steps": [
    {"name": "Set up job", "status": "completed", "conclusion": "success"},
    {"name": "Build and test the backend solution", "status": "completed", "conclusion": "cancelled"}]},
  {"name": "desktop (ubuntu-24.04)", "status": "completed", "conclusion": "cancelled", "steps": [
    {"name": "Set up job", "status": "completed", "conclusion": "success"},
    {"name": "Build and test the backend solution", "status": "completed", "conclusion": "cancelled"}]},
  {"name": "package (linux-x64)", "status": "completed", "conclusion": "failure", "steps": [
    {"name": "Publish the payload and check it", "status": "completed", "conclusion": "failure"}]},
  {"name": "extension", "status": "completed", "conclusion": "failure", "steps": [
    {"name": "Check the extension", "status": "completed", "conclusion": "failure"}]},
  {"name": "format", "status": "completed", "conclusion": "failure", "steps": [
    {"name": "Run bash scripts/verify.sh format", "status": "completed", "conclusion": "failure"}]},
  {"name": "checks", "status": "completed", "conclusion": "failure", "steps": [
    {"name": "Run actions/checkout@0000000000000000000000000000000000000000", "status": "completed", "conclusion": "failure"}]},
  {"name": "tools (ubuntu-24.04)", "status": "completed", "conclusion": "skipped", "steps": []},
  {"name": "ci ok", "status": "in_progress", "conclusion": null, "steps": []}
]}
JSON
  label "$work/jobs.json" 42 "$work/ci.yml" > "$work/out"
  expect() {
    cases=$((cases + 1))
    if grep -qxF -- "$1" "$work/out"; then echo "ok: $2"; else failures=$((failures + 1)); echo "FAIL: $2: no line '$1'"; fi
  }
  expect "::error title=infra::desktop (macos-15) ran no step: no runner started it, or the run was stopped first. Rerun: gh run rerun 42 --failed" \
    'a job with no steps is infra'
  expect "::error title=regression::test (ubuntu-24.04) failed at 'Build and test the backend solution'. Reproduce: bash scripts/verify.sh backend" \
    "a failed verify.sh step reproduces with its profile"
  expect "::error title=infra::test (windows-2025) failed at 'Install keepassxc-cli', which sets up, installs, downloads or uploads. Rerun: gh run rerun 42 --failed" \
    'a failed install is infra'
  expect "::error title=infra::aot stopped during 'Build and test the backend solution' with no failed step, as when its runner is lost. Rerun: gh run rerun 42 --failed" \
    'a job that stopped with no failed step and no timeout is infra'
  expect "::error title=timed-out::macos timed out during 'Build and test the backend solution' (a hang in a test, or a slow runner). Rerun: gh run rerun 42 --failed. Reproduce: bash scripts/verify.sh backend" \
    'a job its time limit ended prints the rerun and the reproduce command'
  expect "::error title=cancelled::desktop (ubuntu-24.04) was cancelled: a newer push or a person stopped it, not the change's fault, and nothing finished checking it. Rerun: gh run rerun 42 --failed, or push again" \
    'a cancelled job is labelled cancelled'
  expect "::error title=regression::package (linux-x64) failed at 'Publish the payload and check it'. Reproduce: bash scripts/package-desktop.sh linux-x64 payload" \
    "a step that runs no verify.sh reproduces with its own command"
  expect "::error title=regression::extension failed at 'Check the extension'. Reproduce: bash scripts/verify.sh extension --test-only" \
    "a block step reproduces with its verify.sh line"
  expect "::error title=regression::format failed at 'Run bash scripts/verify.sh format'. Reproduce: bash scripts/verify.sh format" \
    'an unnamed step reproduces with the command its name carries'
  expect "::error title=infra::checks failed at 'Run actions/checkout@0000000000000000000000000000000000000000', which sets up, installs, downloads or uploads. Rerun: gh run rerun 42 --failed" \
    'a failed checkout is infra'
  cases=$((cases + 1))
  if [ "$(grep -c '^::error' "$work/out")" = 10 ]; then
    echo "ok: passed, skipped and running jobs get no label"
  else
    failures=$((failures + 1)); echo "FAIL: expected 10 labels, got:"; sed 's/^/  /' "$work/out"
  fi
  KEYPASTE_SETUP_CHANGED=true label "$work/jobs.json" 42 "$work/ci.yml" > "$work/out"
  expect "::error title=regression::test (windows-2025) failed at 'Install keepassxc-cli', a setup step, and this change touched what setup steps read. Reproduce: bash scripts/install-keepassxc.sh" \
    'a failed install is a regression when the change touched what setup steps read'
  expect "::error title=regression::checks failed at 'Run actions/checkout@0000000000000000000000000000000000000000', a setup step, and this change touched what setup steps read. Reproduce: actions/checkout@0000000000000000000000000000000000000000" \
    'so is a failed checkout'
  expect "::error title=cancelled::desktop (ubuntu-24.04) was cancelled: a newer push or a person stopped it, not the change's fault, and nothing finished checking it. Rerun: gh run rerun 42 --failed, or push again" \
    'a cancelled job stays cancelled whatever the change touched'
  echo "ci-verdict selftest: $((cases - failures)) of $cases cases passed"
  [ "$failures" = 0 ]
}

if [ "${1:-}" = --selftest ]; then
  [ "$#" = 1 ] || die '--selftest takes no other argument'
  selftest
  exit
fi

[ "$#" = 2 ] || die "usage: ci-verdict.sh <run-id> <workflow-file> | --selftest"
run="$1" workflow="$2"
case "$run" in '' | *[!0-9]*) die "$run is not a run ID" ;; esac
[ -f "$workflow" ] || die "no workflow at $workflow"
[ -n "${GITHUB_REPOSITORY:-}" ] || die 'GITHUB_REPOSITORY is not set; nothing to ask about'
jobs="$(mktemp)"
trap 'rm -f "$jobs"' EXIT
gh api --paginate "repos/$GITHUB_REPOSITORY/actions/runs/$run/jobs?filter=latest&per_page=100" --jq '.jobs[]' \
  | jq -s '{jobs: .}' > "$jobs" || die "could not read the jobs of run $run"
# A job its time limit ended says so only in its check run's annotations; asked only of jobs with no failed step.
timed_out=' '
while read -r id url; do
  [ -n "$id" ] || continue
  if gh api "${url#https://api.github.com/}/annotations" --jq '.[].message' 2>/dev/null | grep -q 'exceeded the maximum execution time'; then
    timed_out="$timed_out$id "
  fi
done < <(jq -r '.jobs[] | select(.name != "ci ok" and .status == "completed" and (.conclusion | IN("success", "skipped", "neutral") | not)
  and ([.steps[] | select(.conclusion == "failure")] | length == 0)) | "\(.id) \(.check_run_url)"' "$jobs" | tr -d '\r')
jq --arg ids "$timed_out" '.jobs |= map(.timed_out = (.id as $id | $ids | contains(" \($id) ")))' "$jobs" > "$jobs.labelled"
mv "$jobs.labelled" "$jobs"
label "$jobs" "$run" "$workflow"

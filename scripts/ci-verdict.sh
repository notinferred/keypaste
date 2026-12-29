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
#   unconfirmed any other failure on a run's first attempt: one rerun tells a flake from a regression, so both commands.
#   regression  such a failure again on a rerun, and not on the commit before the change, or a failed setup step when
#               the change touched what setup steps read: the command that reproduces it, the failed step's own from
#               the workflow, as `bash scripts/verify.sh ...` where the step runs verify.sh.
#   inherited   such a failure again on a rerun that the same job also has on the commit before the change: not this
#               change's fault, so the earlier change is reverted or the check fixed, apart from this one.
# A job that failed on an earlier attempt and passed on the rerun gets a ::warning:: titled flake: a test that fails and
# then passes on the same commit is quarantined or fixed, never left retried (the Testing section of docs/development.md).
# Each label is an ::error:: annotation and a line of the job summary. A failed advisory job, one that never fails ci ok,
# gets its label as a ::warning:: titled advisory instead, with the reason it is advisory, unless it was cancelled, which
# fails ci ok whatever the job. While install-acts or macos-card is advisory and ran, a ::notice:: counts its green runs in a row on
# release branches and main's schedule, up to the 10 that make it blocking.
#
# Environment: GITHUB_REPOSITORY (owner/name) and GH_TOKEN with actions: read and checks: read, for gh api;
# KEYPASTE_SETUP_CHANGED=true when the change touched what a setup step reads (plan's setup output);
# KEYPASTE_ADVISORY_JOBS, the space-separated job IDs whose jobs are advisory, each job named after its ID;
# KEYPASTE_VERDICT=success when ci ok passed, so a run with no failed job is not reported as a puzzle;
# KEYPASTE_RUN_ATTEMPT, the run's attempt, 1 when unset; KEYPASTE_BASE_SHA, the commit before the change.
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

# Whether the job named $1 belongs to an advisory job: its name is the job ID, or starts with it and a space.
advisory_job() {
  local id
  for id in ${KEYPASTE_ADVISORY_JOBS:-}; do
    case "$1" in "$id" | "$id "*) return 0 ;; esac
  done
  return 1
}

# Why the job named $1 is advisory.
advisory_note() {
  case "$1" in
    install-acts*) echo "install-acts: advisory until it has 10 green runs in a row; plan's install_acts_blocks in ci.yml makes it block" ;;
    macos-card*) echo "macos-card: advisory until it has 10 green runs in a row; plan's macos_card_blocks in ci.yml makes it block" ;;
    branded-browsers*) echo "branded-browsers: advisory, since the runner image's browsers change without a commit" ;;
    *) echo "advisory: it never fails ci ok" ;;
  esac
}

# passed, failed or none: the result in the jobs JSON on stdin of job $1's jobs, named after it or starting with it and a
# space. Cancelled or timed out is failed; a job that did not run is none.
job_result() {
  jq -r --arg id "$1" '
    [.jobs[] | select((.name == $id or (.name | startswith($id + " "))) and .conclusion != "skipped" and .conclusion != null)]
    | if length == 0 then "none" elif all(.conclusion == "success") then "passed" else "failed" end'
}

# How many of the latest ci runs that ran job $1 passed it in a row, up to 10: this run's own result first when
# it is one of them, then each finished run before it, newest first. They are a release branch's push runs, where each
# release's changes land, and main's schedule runs.
readonly STREAK_GOAL=10
green_streak() {
  local job="$1" run="$2" jobs="$3" n=0 result id ids release_runs main_runs
  local runs="repos/$GITHUB_REPOSITORY/actions/workflows/ci.yml/runs?status=completed&per_page=50"
  case "${GITHUB_REF:-}" in
    refs/heads/main | refs/heads/release/*)
      result="$(job_result "$job" < "$jobs")"
      case "$result" in failed) echo 0; return ;; passed) n=1 ;; esac
      ;;
  esac
  release_runs="$(gh api "$runs&event=push" \
    --jq '.workflow_runs[] | select((.head_branch | startswith("release/")) and .conclusion != "cancelled")
      | "\(.created_at) \(.id)"')" \
    || die "could not list the release branches' ci runs"
  main_runs="$(gh api "$runs&branch=main" \
    --jq '.workflow_runs[] | select(.event == "schedule") | "\(.created_at) \(.id)"')" \
    || die "could not list main's ci runs"
  ids="$(printf '%s\n%s\n' "$release_runs" "$main_runs" | tr -d '\r' | sort -r | awk 'NF == 2 { print $2 }')"
  for id in $ids; do
    [ "$n" -lt "$STREAK_GOAL" ] || break
    [ "$id" != "$run" ] || continue
    result="$(gh api "repos/$GITHUB_REPOSITORY/actions/runs/$id/jobs?filter=latest&per_page=100" | job_result "$job")" \
      || die "could not read the jobs of run $id"
    case "$result" in failed) break ;; passed) n=$((n + 1)) ;; esac
  done
  echo "$n"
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

# Warns of each job that failed with a failed step in the earlier attempt's jobs at $1 and passed in the latest at $2.
flakes() {
  local name
  while IFS= read -r name; do
    [ -n "$name" ] || continue
    echo "::warning title=flake::$name failed on attempt $3 and passed on the rerun of the same commit: quarantine it or fix it, as the Testing section of docs/development.md says"
    if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then
      printf -- '- **flake** %s: failed on attempt %s, passed on the rerun\n' "$name" "$3" >> "$GITHUB_STEP_SUMMARY"
    fi
  done < <(jq -r --slurpfile now "$2" '.jobs[]
    | select(.conclusion == "failure" and ([.steps[] | select(.conclusion == "failure")] | length > 0)) | .name as $name
    | select([$now[0].jobs[] | select(.name == $name and .conclusion == "success")] | length > 0) | $name' "$1" | tr -d '\r')
}

# passed, failed or none: job $1's result in the latest finished ci run of the commit before the change.
base_result() {
  local base="${KEYPASTE_BASE_SHA:-}" id
  case "$base" in '' | *[!0-9a-f]* | 0000000000000000000000000000000000000000) echo none; return ;; esac
  id="$(gh api "repos/$GITHUB_REPOSITORY/actions/workflows/ci.yml/runs?head_sha=$base&status=completed&per_page=1" \
    --jq '.workflow_runs[0].id // empty')" || { echo none; return; }
  [ -n "$id" ] || { echo none; return; }
  gh api --paginate "repos/$GITHUB_REPOSITORY/actions/runs/$id/jobs?filter=latest&per_page=100" --jq '.jobs[]' 2>/dev/null \
    | jq -s '{jobs: .}' | jq -r --arg name "$1" '
      [.jobs[] | select(.name == $name and .conclusion != "skipped" and .conclusion != null)]
      | if length == 0 then "none" elif all(.conclusion == "success") then "passed" else "failed" end' || echo none
}

# Prints one label per failed job in the jobs JSON at $1, for run $2 of workflow $3. A job's timed_out field, which the
# caller adds from its check run's annotations, marks a job its time limit ended.
label() {
  local jobs="$1" run="$2" workflow="$3" job conclusion timed_out steps failed stopped verdict why next level count=0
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
    elif [ "${KEYPASTE_RUN_ATTEMPT:-1}" -le 1 ]; then
      verdict=unconfirmed why="failed at '$failed'; one rerun tells a flake from a regression"
      next="$rerun. $(reproduce "$failed" "$workflow")"
    elif [ "$(base_result "$job")" = failed ]; then
      verdict=inherited why="failed at '$failed' again on rerun, and also on ${KEYPASTE_BASE_SHA:0:8}, the commit before this change"
      next="$(reproduce "$failed" "$workflow"); revert the change that broke it, or fix the check, apart from this one"
    else
      verdict=regression why="failed at '$failed' again on rerun" next="$(reproduce "$failed" "$workflow")"
    fi
    level=error
    if advisory_job "$job" && [ "$conclusion" != cancelled ]; then
      level=warning why="$why. $(advisory_note "$job")" verdict="advisory, $verdict"
    fi
    echo "::$level title=$verdict::$job $why. $next"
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
  [ "$count" -gt 0 ] || [ "${KEYPASTE_VERDICT:-}" = success ] || echo "::error::no job of run $run failed by the API's account; read the run's page"
}

selftest() {
  local work failures=0 cases=0
  work="$(mktemp -d)"
  # shellcheck disable=SC2064
  trap "rm -rf '$work'" EXIT
  unset GITHUB_STEP_SUMMARY KEYPASTE_SETUP_CHANGED KEYPASTE_ADVISORY_JOBS KEYPASTE_VERDICT KEYPASTE_BASE_SHA
  # A rerun's labels, with no commit before the change to compare with, unless a case says otherwise.
  export KEYPASTE_RUN_ATTEMPT=2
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
  {"name": "install-acts / install-desktop (linux-x64)", "status": "completed", "conclusion": "failure", "steps": [
    {"name": "Build and test the backend solution", "status": "completed", "conclusion": "failure"}]},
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
  expect "::error title=regression::test (ubuntu-24.04) failed at 'Build and test the backend solution' again on rerun. Reproduce: bash scripts/verify.sh backend" \
    "a failed verify.sh step reproduces with its profile"
  expect "::error title=infra::test (windows-2025) failed at 'Install keepassxc-cli', which sets up, installs, downloads or uploads. Rerun: gh run rerun 42 --failed" \
    'a failed install is infra'
  expect "::error title=infra::aot stopped during 'Build and test the backend solution' with no failed step, as when its runner is lost. Rerun: gh run rerun 42 --failed" \
    'a job that stopped with no failed step and no timeout is infra'
  expect "::error title=timed-out::macos timed out during 'Build and test the backend solution' (a hang in a test, or a slow runner). Rerun: gh run rerun 42 --failed. Reproduce: bash scripts/verify.sh backend" \
    'a job its time limit ended prints the rerun and the reproduce command'
  expect "::error title=cancelled::desktop (ubuntu-24.04) was cancelled: a newer push or a person stopped it, not the change's fault, and nothing finished checking it. Rerun: gh run rerun 42 --failed, or push again" \
    'a cancelled job is labelled cancelled'
  expect "::error title=regression::package (linux-x64) failed at 'Publish the payload and check it' again on rerun. Reproduce: bash scripts/package-desktop.sh linux-x64 payload" \
    "a step that runs no verify.sh reproduces with its own command"
  expect "::error title=regression::extension failed at 'Check the extension' again on rerun. Reproduce: bash scripts/verify.sh extension --test-only" \
    "a block step reproduces with its verify.sh line"
  expect "::error title=regression::format failed at 'Run bash scripts/verify.sh format' again on rerun. Reproduce: bash scripts/verify.sh format" \
    'an unnamed step reproduces with the command its name carries'
  expect "::error title=infra::checks failed at 'Run actions/checkout@0000000000000000000000000000000000000000', which sets up, installs, downloads or uploads. Rerun: gh run rerun 42 --failed" \
    'a failed checkout is infra'
  cases=$((cases + 1))
  expect "::error title=regression::install-acts / install-desktop (linux-x64) failed at 'Build and test the backend solution' again on rerun. Reproduce: bash scripts/verify.sh backend" \
    'install-acts is labelled like any job when no job is advisory'
  cases=$((cases + 1))
  if [ "$(grep -c '^::error' "$work/out")" = 11 ]; then
    echo "ok: passed, skipped and running jobs get no label"
  else
    failures=$((failures + 1)); echo "FAIL: expected 11 labels, got:"; sed 's/^/  /' "$work/out"
  fi
  KEYPASTE_ADVISORY_JOBS='branded-browsers install-acts' label "$work/jobs.json" 42 "$work/ci.yml" > "$work/out"
  expect "::warning title=advisory, regression::install-acts / install-desktop (linux-x64) failed at 'Build and test the backend solution' again on rerun. install-acts: advisory until it has 10 green runs in a row; plan's install_acts_blocks in ci.yml makes it block. Reproduce: bash scripts/verify.sh backend" \
    'an advisory job is a warning that says why it is advisory'
  expect "::error title=regression::test (ubuntu-24.04) failed at 'Build and test the backend solution' again on rerun. Reproduce: bash scripts/verify.sh backend" \
    'a job that is not advisory stays an error beside one that is'
  printf '{"jobs": [{"name": "install-acts / install-desktop (linux-x64)", "status": "completed", "conclusion": "cancelled", "steps": [
    {"name": "Set up job", "status": "completed", "conclusion": "success"},
    {"name": "Perform the acts", "status": "completed", "conclusion": "cancelled"}]}]}\n' > "$work/cancelled.json"
  KEYPASTE_ADVISORY_JOBS='install-acts' label "$work/cancelled.json" 42 "$work/ci.yml" > "$work/out"
  expect "::error title=cancelled::install-acts / install-desktop (linux-x64) was cancelled: a newer push or a person stopped it, not the change's fault, and nothing finished checking it. Rerun: gh run rerun 42 --failed, or push again" \
    'a cancelled advisory job is an error, since a cancel fails ci ok'
  printf '{"jobs": [{"name": "ci ok", "status": "in_progress", "conclusion": null, "steps": []}]}\n' > "$work/green.json"
  KEYPASTE_VERDICT=success label "$work/green.json" 42 "$work/ci.yml" > "$work/out"
  cases=$((cases + 1))
  if [ ! -s "$work/out" ]; then
    echo "ok: a passing verdict with no failed job prints nothing"
  else
    failures=$((failures + 1)); echo "FAIL: a passing verdict with no failed job printed:"; sed 's/^/  /' "$work/out"
  fi
  KEYPASTE_SETUP_CHANGED=true label "$work/jobs.json" 42 "$work/ci.yml" > "$work/out"
  expect "::error title=regression::test (windows-2025) failed at 'Install keepassxc-cli', a setup step, and this change touched what setup steps read. Reproduce: bash scripts/install-keepassxc.sh" \
    'a failed install is a regression when the change touched what setup steps read'
  expect "::error title=regression::checks failed at 'Run actions/checkout@0000000000000000000000000000000000000000', a setup step, and this change touched what setup steps read. Reproduce: actions/checkout@0000000000000000000000000000000000000000" \
    'so is a failed checkout'
  expect "::error title=cancelled::desktop (ubuntu-24.04) was cancelled: a newer push or a person stopped it, not the change's fault, and nothing finished checking it. Rerun: gh run rerun 42 --failed, or push again" \
    'a cancelled job stays cancelled whatever the change touched'
  # The counted runs, newest first, as a fake gh answers them: 9 passed install-acts, 8 ran without it, 7 passed, 6 failed.
  # The release branches' and main's runs come from two lists, merged by when each run was created.
  mkdir "$work/bin"
  cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
case "$2" in
  *workflows/ci.yml/runs*event=push*) printf '%s\n' '2026-12-05T00:00:00Z 9' '2026-12-03T00:00:00Z 7' '2026-12-01T00:00:00Z 5' ;;
  *workflows/ci.yml/runs*branch=main*) printf '2026-12-04T00:00:00Z 8\n2026-12-02T00:00:00Z 6\n' ;;
  */runs/9/jobs* | */runs/7/jobs* | */runs/5/jobs*) echo '{"jobs": [{"name": "install-acts / install-desktop (linux-x64)", "conclusion": "success"}]}' ;;
  */runs/8/jobs*) echo '{"jobs": [{"name": "install-acts", "conclusion": "skipped"}]}' ;;
  */runs/6/jobs*) echo '{"jobs": [{"name": "install-acts / install-desktop (linux-x64)", "conclusion": "failure"}]}' ;;
esac
GH
  chmod +x "$work/bin/gh"
  echo '{"jobs": [{"name": "install-acts / install-desktop (linux-x64)", "conclusion": "success"}]}' > "$work/this.json"
  streak_case() {
    cases=$((cases + 1))
    local got
    got="$(PATH="$work/bin:$PATH" GITHUB_REPOSITORY=o/r GITHUB_REF="$1" green_streak install-acts 10 "$work/this.json")"
    if [ "$got" = "$2" ]; then echo "ok: $3"; else failures=$((failures + 1)); echo "FAIL: $3: got $got, not $2"; fi
  }
  streak_case refs/heads/main 3 "main's streak counts this run, skips runs without install-acts and stops at a failure"
  streak_case refs/heads/release/1.0.2 3 "a release branch's run counts itself"
  streak_case refs/heads/task 2 "a task branch's run reads the streak without counting itself"
  echo '{"jobs": [{"name": "macos-card (macos-26)", "conclusion": "failure"}]}' > "$work/card.json"
  cases=$((cases + 1))
  if [ "$(PATH="$work/bin:$PATH" GITHUB_REPOSITORY=o/r GITHUB_REF=refs/heads/main green_streak macos-card 10 "$work/card.json")" = 0 ]; then
    echo "ok: each advisory job has a streak of its own"
  else
    failures=$((failures + 1)); echo "FAIL: macos-card's failure did not end its own streak"
  fi
  # A first attempt cannot tell a flake from a regression; a rerun that fails as the commit before it did is inherited.
  KEYPASTE_RUN_ATTEMPT=1 label "$work/jobs.json" 42 "$work/ci.yml" > "$work/out"
  expect "::error title=unconfirmed::test (ubuntu-24.04) failed at 'Build and test the backend solution'; one rerun tells a flake from a regression. Rerun: gh run rerun 42 --failed. Reproduce: bash scripts/verify.sh backend" \
    "a first attempt's failure is unconfirmed, with both commands"
  mkdir "$work/base"
  cat > "$work/base/gh" <<'GH'
#!/usr/bin/env bash
case "$*" in
  *head_sha=abcdef12*) echo 77 ;;
  */runs/77/jobs*) echo '{"name": "test (ubuntu-24.04)", "conclusion": "failure"}' ;;
  */attempts/1/jobs*) echo '{"name": "test (ubuntu-24.04)", "conclusion": "failure", "steps": [{"name": "Build", "conclusion": "failure"}]}'
    echo '{"name": "macos", "conclusion": "failure", "steps": []}' ;;
esac
GH
  chmod +x "$work/base/gh"
  PATH="$work/base:$PATH" GITHUB_REPOSITORY=o/r KEYPASTE_BASE_SHA=abcdef1234 label "$work/jobs.json" 42 "$work/ci.yml" > "$work/out"
  expect "::error title=inherited::test (ubuntu-24.04) failed at 'Build and test the backend solution' again on rerun, and also on abcdef12, the commit before this change. Reproduce: bash scripts/verify.sh backend; revert the change that broke it, or fix the check, apart from this one" \
    'a rerun failing as the commit before it did is inherited'
  echo '{"jobs": [{"name": "test (ubuntu-24.04)", "conclusion": "success"}, {"name": "macos", "conclusion": "success"}]}' > "$work/now.json"
  PATH="$work/base:$PATH" GITHUB_REPOSITORY=o/r gh api "runs/42/attempts/1/jobs" | jq -s '{jobs: .}' > "$work/earlier.json"
  flakes "$work/earlier.json" "$work/now.json" 1 > "$work/out"
  expect "::warning title=flake::test (ubuntu-24.04) failed on attempt 1 and passed on the rerun of the same commit: quarantine it or fix it, as the Testing section of docs/development.md says" \
    'a job that failed in a step and passed on the rerun is a flake'
  cases=$((cases + 1))
  if grep -q 'macos' "$work/out"; then failures=$((failures + 1)); echo 'FAIL: a job that ran no step is no flake'; else echo 'ok: a job that ran no step is no flake'; fi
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
  if grep -q 'exceeded the maximum execution time' <<< "$(gh api "${url#https://api.github.com/}/annotations" --jq '.[].message' 2>/dev/null)"; then
    timed_out="$timed_out$id "
  fi
done < <(jq -r '.jobs[] | select(.name != "ci ok" and .status == "completed" and (.conclusion | IN("success", "skipped", "neutral") | not)
  and ([.steps[] | select(.conclusion == "failure")] | length == 0)) | "\(.id) \(.check_run_url)"' "$jobs" | tr -d '\r')
jq --arg ids "$timed_out" '.jobs |= map(.timed_out = (.id as $id | $ids | contains(" \($id) ")))' "$jobs" > "$jobs.labelled"
mv "$jobs.labelled" "$jobs"
label "$jobs" "$run" "$workflow"
if [ "${KEYPASTE_RUN_ATTEMPT:-1}" -gt 1 ]; then
  for attempt in $(seq 1 $((KEYPASTE_RUN_ATTEMPT - 1))); do
    gh api --paginate "repos/$GITHUB_REPOSITORY/actions/runs/$run/attempts/$attempt/jobs?per_page=100" --jq '.jobs[]' \
      | jq -s '{jobs: .}' > "$jobs.earlier" || die "could not read attempt $attempt of run $run"
    flakes "$jobs.earlier" "$jobs" "$attempt"
  done
  rm -f "$jobs.earlier"
fi
for id in install-acts macos-card; do
  if ! advisory_job "$id" || [ "$(job_result "$id" < "$jobs")" = none ]; then continue; fi
  streak="$(green_streak "$id" "$run" "$jobs")"
  echo "::notice title=$id streak::$id: $streak of $STREAK_GOAL green in a row"
  if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then
    echo "- $id: $streak of $STREAK_GOAL green in a row" >> "$GITHUB_STEP_SUMMARY"
  fi
done

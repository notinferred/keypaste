#!/usr/bin/env bash
# Refuses to release a commit unless the newest run of build.yml and of test.yml at exactly it, on main, passed whole.
#
# Usage: require-ready.sh <sha> | --selftest
#
# It asks for the runs of each workflow file, not for a check's name, which any workflow can give a job. The newest run
# decides, whether it waits, runs or failed, so an earlier pass never stands in for it. The jobs a run must hold are
# counted, since GitHub reports a job that is missing or was skipped as nothing wrong. release.yml asks before it builds
# and again before it uploads, since retrying a release keeps the first answer.
#
# Environment: GITHUB_REPOSITORY, and GH_TOKEN with actions: read.
set -euo pipefail

die() { echo "::error::$*" >&2; exit 1; }

# The jobs each run must hold, by how their names start, and how many. A job added to a workflow must pass without a line here.
readonly EXPECTED='{
  "build.yml": {"compile": 1, "format": 1, "sign-off, scripts + workflows": 1, "build ok": 1},
  "test.yml": {"backend (": 3, "cultures (": 3, "desktop (": 5, "aot ": 3, "extension (": 6, "packages / package": 7,
    "macos-card": 1, "installed / install-desktop": 3, "tools (": 3, "nothing to fix": 1}}'
readonly WEEKLY='{"branded-browsers (": 3, "scaled-tests (": 3}'
# What a run may skip: the weekly jobs on other days, the packages it was not asked to sign or leave unsigned, and the
# inputs only a person gives.
readonly SKIPPED='^(rerun$|branded-browsers|scaled-tests|packages / package|installed / dispatch inputs)'

require_passed() {
  local workflow="$1" sha="$2" run id event state jobs wrong
  # test.yml's runs that only start a dropped job again say so in their title, and are no test of anything.
  run="$(gh api "repos/$GITHUB_REPOSITORY/actions/workflows/$workflow/runs?branch=main&head_sha=$sha&per_page=100" \
    | jq -r --arg sha "$sha" --arg repo "$GITHUB_REPOSITORY" '
      [.workflow_runs[] | select(.head_sha == $sha and .head_branch == "main" and .head_repository.full_name == $repo
        and (.event | IN("push", "schedule", "workflow_dispatch")) and (.display_title | startswith("test retry") | not))]
      | max_by(.run_number) // {id: "none"} | "\(.id) \(.event) \(.status)/\(.conclusion)"')" || die "could not ask for $workflow's runs at $sha"
  read -r id event state <<< "$run"
  [ "$id" != none ] || die "$workflow never ran at $sha on main"
  [ "$state" = completed/success ] || die "$workflow's newest run at $sha, $id, is $state"
  jobs="$(gh api "repos/$GITHUB_REPOSITORY/actions/runs/$id/jobs?filter=latest&per_page=100")" || die "could not ask for the jobs of run $id"
  wrong="$(jq -r --argjson expected "$EXPECTED" --argjson weekly "$WEEKLY" --arg skipped "$SKIPPED" --arg workflow "$workflow" --arg event "$event" '
    .jobs as $jobs
    | ($expected[$workflow] + (if $event == "schedule" then $weekly else {} end) | to_entries[]
       | .key as $name | .value as $count | ([$jobs[] | select(.conclusion == "success" and (.name | startswith($name)))] | length) as $passed
       | select($passed < $count) | "\($passed) of \($count) jobs named \($name)... passed"),
      ($jobs[] | select(.conclusion != "success" and (.conclusion != "skipped" or (.name | test($skipped) | not))) | "\(.name) ended \(.conclusion)"),
      (select(.total_count != ($jobs | length)) | "GitHub listed \($jobs | length) of \(.total_count) jobs")' <<< "$jobs")" || die "could not read the jobs of run $id"
  [ -z "$wrong" ] || die "$workflow's run $id at $sha is not whole: ${wrong//$'\n'/; }"
  echo "ok: $workflow's run $id passed whole at $sha"
}

selftest() {
  local run jobs built names other
  GITHUB_REPOSITORY=o/r
  # Answers $RUNS for test.yml's runs and $JOBS for run 1's jobs; build.yml always passed, unless $BUILT says otherwise.
  gh() {
    case "$2" in
      */workflows/build.yml/*) echo "{\"workflow_runs\":[${BUILT-$built}]}" ;;
      */workflows/test.yml/*) [ "$RUNS" != unanswered ] && echo "{\"workflow_runs\":[$RUNS]}" ;;
      */runs/2/*) jq -c '{total_count: 4, jobs: ["compile", "format", "sign-off, scripts + workflows", "build ok"] | map({name: ., conclusion: "success"})}' <<< null ;;
      */runs/1/*) echo "$JOBS" ;;
      *) return 1 ;;
    esac
  }
  run='{"id":1,"run_number":5,"head_sha":"abc","head_branch":"main","head_repository":{"full_name":"o/r"},"event":"push","display_title":"A merge","status":"completed","conclusion":"success"}'
  built="${run/\"id\":1/\"id\":2}"
  names="$(jq -c '."test.yml" | to_entries | map(.key as $n | range(.value) | "\($n)\(.)")' <<< "$EXPECTED" | jq -cs add)"
  jobs="$(jq -c '(map({name: ., conclusion: "success"}) + [{name: "scaled-tests (${{ matrix.os }})", conclusion: "skipped"}]) | {total_count: length, jobs: .}' <<< "$names")"
  with() { jq -c "$1" <<< "$2"; }
  ready() { (RUNS="$1" JOBS="${2:-$jobs}"; require_passed build.yml abc && require_passed test.yml abc) > /dev/null 2>&1; }
  accepts() { ready "$2" "${3:-}" || die "refused $1"; }
  refuses() { if ready "$2" "${3:-}"; then die "accepted $1"; fi; }

  accepts 'a whole run' "$run"
  accepts 'a whole run beside one that only retried a job' "$run,$(with '.run_number=6 | .display_title="test retry 1:2"' "$run")"
  refuses 'no answer' unanswered
  refuses 'no run' ''
  refuses 'an older pass beside a newer failure' "$run,$(with '.run_number=6 | .conclusion="failure"' "$run")"
  refuses 'an older pass beside a waiting run' "$run,$(with '.run_number=6 | .status="queued" | .conclusion=null' "$run")"
  refuses 'an older pass beside a newer cancelled run' "$run,$(with '.run_number=6 | .conclusion="cancelled"' "$run")"
  refuses 'another commit' "$(with '.head_sha="def"' "$run")"
  refuses 'another branch' "$(with '.head_branch="work"' "$run")"
  refuses 'another repository' "$(with '.head_repository.full_name="fork/r"' "$run")"
  refuses "a pull request's run" "$(with '.event="pull_request"' "$run")"
  refuses 'a skipped job' "$run" "$(with '.jobs[0].conclusion="skipped"' "$jobs")"
  refuses 'a skipped job nobody counts' "$run" "$(with '.jobs += [{name:"new",conclusion:"skipped"}] | .total_count+=1' "$jobs")"
  refuses 'a failed job nobody counts' "$run" "$(with '.jobs += [{name:"new",conclusion:"failure"}] | .total_count+=1' "$jobs")"
  refuses 'a missing job' "$run" "$(with 'del(.jobs[0]) | .total_count-=1' "$jobs")"
  refuses 'half a list of jobs' "$run" "$(with '.total_count+=1' "$jobs")"
  refuses 'a weekly run without its weekly jobs' "$(with '.event="schedule"' "$run")"
  if (BUILT=''; ready "$run"); then die 'accepted a commit that was never built'; fi
  if (BUILT="$(with '.conclusion="failure"' "$built")"; ready "$run"); then die 'accepted a commit that did not build'; fi
  # Another workflow's job may carry any name, so only runs asked for by their workflow count.
  if (other="$run"; gh() { case "$2" in */workflows/*) echo '{"workflow_runs":[]}' ;; *) echo "{\"check_runs\":[$other],\"workflow_runs\":[$other]}" ;; esac; }; ready "$run"); then
    die "accepted another workflow's job"
  fi
  echo 'ok: require-ready takes only a commit whose newest build and test on main passed whole'
}

case "${1:-}" in
  --selftest) selftest ;;
  '') die 'usage: require-ready.sh <sha>' ;;
  *) require_passed build.yml "$1"; require_passed test.yml "$1" ;;
esac

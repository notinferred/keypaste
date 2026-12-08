#!/usr/bin/env bash
# Keeps one GitHub issue per advisory CI job, so a warning that fails no check is still seen and tracked.
#
# Usage:
#   ci-advisory.sh <run-id> <job-id>...   for each job ID, reads that job's result in the run and opens, comments on or
#                                         closes its issue
#   ci-advisory.sh --selftest
#
# A job's jobs in the run are those named after its ID, or starting with it and a space. When any of them failed, timed
# out or was cancelled, the open issue titled "ci advisory: <job-id>" with the ci-advisory label gets a comment linking
# the run, or is opened with one. When all of them succeeded, that issue is closed with a comment linking the run. A job
# that did not run changes nothing.
#
# Environment: GITHUB_REPOSITORY (owner/name) and GH_TOKEN with actions: read and issues: write; GITHUB_SERVER_URL for
# the run's link (default https://github.com).
set -euo pipefail

readonly LABEL=ci-advisory

die() { echo "ci-advisory: $*" >&2; exit 1; }

# failed, passed or none: the result of job $1's jobs in the jobs JSON at $2.
job_result() {
  jq -r --arg id "$1" '
    [.jobs[] | select((.name == $id or (.name | startswith($id + " "))) and .conclusion != "skipped" and .conclusion != null)]
    | if length == 0 then "none"
      elif all(.conclusion == "success") then "passed"
      else "failed" end' "$2"
}

# The number of the open advisory issue for job $1, or nothing.
open_issue() {
  gh api "repos/$GITHUB_REPOSITORY/issues?labels=$LABEL&state=open&per_page=100" \
    | jq -r --arg title "ci advisory: $1" '[.[] | select(.title == $title) | .number] | first // empty'
}

report() {
  local run="$1" jobs="$2" id result issue link
  shift 2
  link="${GITHUB_SERVER_URL:-https://github.com}/$GITHUB_REPOSITORY/actions/runs/$run"
  for id in "$@"; do
    result="$(job_result "$id" "$jobs")"
    issue="$(open_issue "$id")"
    case "$result:$issue" in
      none:*) echo "$id did not run in run $run" ;;
      passed:) echo "$id passed, with no open issue" ;;
      passed:*)
        gh issue close "$issue" -R "$GITHUB_REPOSITORY" --comment "Passed again in $link."
        echo "$id passed; closed #$issue"
        ;;
      failed:)
        gh label create "$LABEL" -R "$GITHUB_REPOSITORY" --force --color D93F0B \
          --description 'An advisory CI job failed; it fails no check' > /dev/null
        gh issue create -R "$GITHUB_REPOSITORY" --label "$LABEL" --title "ci advisory: $id" \
          --body "The advisory CI job $id failed on main or its merge queue in $link. It fails no check; this issue closes when it passes again."
        echo "$id failed; opened its issue"
        ;;
      failed:*)
        gh issue comment "$issue" -R "$GITHUB_REPOSITORY" --body "Failed again in $link."
        echo "$id failed; commented on #$issue"
        ;;
    esac
  done
}

selftest() {
  local work failures=0 cases=0
  work="$(mktemp -d)"
  # shellcheck disable=SC2064
  trap "rm -rf '$work'" EXIT
  mkdir "$work/bin"
  # A gh that records each call and answers the open-issues query from $work/issues.json.
  cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
echo "$*" >> "$FAKE_GH_LOG"
case "$1 $2" in
  'api repos/'*) cat "$FAKE_GH_ISSUES" ;;
esac
GH
  chmod +x "$work/bin/gh"
  cat > "$work/jobs.json" <<'JSON'
{"jobs": [
  {"name": "install-acts / install-desktop (linux-x64)", "conclusion": "failure"},
  {"name": "branded-browsers (ubuntu-24.04)", "conclusion": "success"},
  {"name": "branded-browsers (macos-15)", "conclusion": "success"},
  {"name": "weekly", "conclusion": "skipped"},
  {"name": "install-acts-other", "conclusion": "cancelled"}
]}
JSON
  expect() {
    cases=$((cases + 1))
    if grep -qxF -- "$1" "$work/log"; then echo "ok: $2"; else failures=$((failures + 1)); echo "FAIL: $2: no call '$1' in:"; sed 's/^/  /' "$work/log"; fi
  }
  refuse() {
    cases=$((cases + 1))
    if grep -q -- "$1" "$work/log"; then failures=$((failures + 1)); echo "FAIL: $2"; sed 's/^/  /' "$work/log"; else echo "ok: $2"; fi
  }
  run_case() {
    : > "$work/log"
    printf '%s' "$1" > "$work/issues.json"
    PATH="$work/bin:$PATH" FAKE_GH_LOG="$work/log" FAKE_GH_ISSUES="$work/issues.json" GITHUB_REPOSITORY=o/r \
      GITHUB_SERVER_URL=https://github.com report 7 "$work/jobs.json" install-acts branded-browsers weekly > /dev/null
  }

  run_case '[]'
  expect "issue create -R o/r --label ci-advisory --title ci advisory: install-acts --body The advisory CI job install-acts failed on main or its merge queue in https://github.com/o/r/actions/runs/7. It fails no check; this issue closes when it passes again." \
    'a failed job with no open issue opens one'
  refuse '^issue close' 'a passed job with no open issue closes nothing'
  refuse 'install-acts-other' 'a job is matched by its ID, not by a longer name it begins'

  run_case '[{"number": 3, "title": "ci advisory: install-acts"}, {"number": 4, "title": "ci advisory: branded-browsers"}]'
  expect 'issue comment 3 -R o/r --body Failed again in https://github.com/o/r/actions/runs/7.' 'a failed job comments on its open issue'
  expect 'issue close 4 -R o/r --comment Passed again in https://github.com/o/r/actions/runs/7.' 'a passed job closes its open issue'
  refuse '^issue create' 'an open issue is never duplicated'
  refuse 'weekly' 'a job that did not run changes nothing'

  echo "ci-advisory selftest: $((cases - failures)) of $cases cases passed"
  [ "$failures" = 0 ]
}

if [ "${1:-}" = --selftest ]; then
  [ "$#" = 1 ] || die '--selftest takes no other argument'
  selftest
  exit
fi

[ "$#" -ge 2 ] || die "usage: ci-advisory.sh <run-id> <job-id>... | --selftest"
run="$1"
shift
case "$run" in '' | *[!0-9]*) die "$run is not a run ID" ;; esac
[ -n "${GITHUB_REPOSITORY:-}" ] || die 'GITHUB_REPOSITORY is not set; nothing to report on'
jobs="$(mktemp)"
trap 'rm -f "$jobs"' EXIT
gh api --paginate "repos/$GITHUB_REPOSITORY/actions/runs/$run/jobs?filter=latest&per_page=100" --jq '.jobs[]' \
  | jq -s '{jobs: .}' > "$jobs" || die "could not read the jobs of run $run"
report "$run" "$jobs" "$@"

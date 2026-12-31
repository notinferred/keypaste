#!/usr/bin/env bash
# Lists what the runs of test.yml found to fix: each failed test, the job it failed in, and the changes that can have brought it.
#
# Usage:
#   what-to-fix.sh <run-id>
#   what-to-fix.sh --selftest    # fake gh and curl; no network, no credential
#
# On main the list is one issue labelled what-to-fix, and only the newest run writes to it. A failure stays until its whole
# job passes without a retry, so a job that did not run, or failed for another reason, takes nothing off. The changes are
# those since that job last passed on the branch. A job no machine finished says nothing about the code: its run starts it
# again, up to 10 times. When GitHub does not answer in full, the script fails and the list stays as it was.
# It decides nothing: test.yml's last job fails while any job has not passed.
#
# Environment: GITHUB_REPOSITORY, GITHUB_RUN_ATTEMPT, GITHUB_STEP_SUMMARY, and GH_TOKEN with checks: read, actions: write and
# issues: write.
# shellcheck disable=SC2016,SC2028 # jq reads the variables, and the backticks and escapes are data
set -euo pipefail

readonly LABEL=what-to-fix SHOWN=200
readonly API="repos/${GITHUB_REPOSITORY:-}"
export GH_REPO="${GITHUB_REPOSITORY:-}"

die() { echo "::error::$*; the list stays as it was" >&2; exit 1; }

# Prints each job run $1 ran, "<passed|failed>\t<id>\t<attempts that did not pass, by id>\t<name>", from every attempt.
# A later attempt lists the jobs it did not repeat under new IDs with the same end, so an end counts once, by its first ID.
jobs_of() {
  local all
  # GitHub answers 502 for a page of 100 once a run has had several attempts.
  all="$(gh api --paginate "$API/actions/runs/$1/jobs?filter=all&per_page=30")" || die "could not ask for the jobs of run $1"
  jq -rs '
    if (map(.jobs | length) | add) != .[0].total_count or .[0].total_count == 0 then error("not every job") else . end
    | [.[].jobs[] | select(.name != "nothing to fix" and .name != "rerun")] | group_by(.name)[] | sort_by(.run_attempt)
    | last as $last | select($last.conclusion != "skipped")
    | if $last.conclusion == null then error("\($last.name) has not ended") else . end
    | [(if $last.conclusion == "success" then "passed" else "failed" end), $last.id,
       ([.[] | select(.conclusion | IN("success", "skipped") | not)] | unique_by(.completed_at) | map(.id | tostring) | join(" ") | if . == "" then "-" else . end),
       $last.name] | @tsv' <<< "$all" || die "GitHub listed only part of run $1"
}

# What went wrong in job $1, one a line: its failed tests, which verify.sh names in the job's log, else its failed steps, else
# "dropped" when GitHub says no machine finished it, else "never finished", as when a person stopped it or its time ran out.
wrong_in() {
  local log='' said job
  job="$(gh api "$API/actions/jobs/$1")" || die "could not ask for job $1"
  said="$(gh api --paginate "$API/check-runs/$1/annotations" --jq '.[].message')" || die "could not ask what GitHub said of job $1"
  # A job that was cancelled, or whose machine was lost, can have no log.
  log="$(curl -fsSL --retry 3 -H "Authorization: Bearer ${GH_TOKEN:-}" "https://api.github.com/$API/actions/jobs/$1/logs")" \
    || [ "$(jq -r .conclusion <<< "$job")" = cancelled ] || [[ "$said" = *'lost communication with the server'* ]] || die "could not read the log of job $1"
  sed -n 's/^.*##\[error\]failed //p' <<< "$log" | tr -d '\r' | sort -u | grep . \
    || jq -er '[.steps[]? | select(.conclusion == "failure") | .name] | if . == [] then empty else .[] end' <<< "$job" \
    || case "$said" in
      *'was not acquired by Runner'* | *'lost communication with the server'*) echo dropped ;;
      *) echo 'never finished' ;;
    esac
}

# The changes since job $1 last passed before the run at $2; $work/earlier holds "<run> <sha>", newest first.
since_passed() {
  local run sha jobs
  while read -r run sha; do
    jobs="$(gh api --paginate "$API/actions/runs/$run/jobs?filter=latest&per_page=100" --jq '.jobs[] | "\(.conclusion) \(.name)"')" || die "could not ask for the jobs of run $run"
    grep -qxF -- "success $1" <<< "$jobs" || continue
    if [ "$sha" = "$2" ]; then echo 'nothing: it passed at the same commit, so it comes and goes'; return; fi
    gh api "$API/compare/$sha...$2" --jq '(.commits | length) as $n | if $n > 5 then "\(.total_commits) changes, \(.commits[0].sha[0:9]) to \(.commits[-1].sha[0:9])"
      else [.commits[] | "\(.sha[0:9]) \(.commit.message | split("\n")[0])"] | join("; or ") end' || die "could not compare $sha with $2"
    return
  done < "$work/earlier"
  echo "${2:0:9} or before, since no known run passed it"
}

report() {
  local run="$1" number sha branch state id tries job test since try wrong newest issue='' old='' dropped='' list
  gh api "$API/actions/runs/$run" --jq '[.run_number, .head_sha, .head_branch] | @tsv' > "$work/run" || die "could not ask for run $run"
  IFS=$'\t' read -r number sha branch < "$work/run"
  gh api "$API/actions/workflows/test.yml/runs?branch=$branch&per_page=100" --jq '.workflow_runs[] | "\(.run_number) \(.status) \(.id) \(.head_sha) \(.display_title)"' > "$work/runs" \
    || die "could not ask for the runs of $branch"
  awk -v n="$number" '$1 < n && !/ test retry [0-9]+:/ { print $3, $4 }' "$work/runs" > "$work/earlier"
  newest="$(awk -v n="$number" '$1 > n && $2 == "completed" && !/ test retry [0-9]+:/ { print $1; exit }' "$work/runs")"
  jobs_of "$run" > "$work/jobs" || exit 1
  if [ "$branch" = main ]; then
    issue="$(gh issue list --label "$LABEL" --state open --json number --jq '.[0].number // empty')" || die 'could not ask for the issue'
    if [ -n "$issue" ]; then old="$(gh issue view "$issue" --json body --jq .body | tr -d '\r' | sed -n '/^- `/p')" || die 'could not read the issue'; fi
  fi

  # What was on the list stays, with the changes it named, unless its job passed at the first try.
  while IFS= read -r test; do
    [ -n "$test" ] || continue
    job="${test##*\` in }"; job="${job%%, from *}"; job="${job%, passed on a retry}"
    awk -F '\t' -v job="$job" '$1 == "passed" && $3 == "-" && $4 == job { passed = 1 } END { exit !passed }' "$work/jobs" || printf '%s\n' "$test"
  done <<< "$old" > "$work/list"
  while IFS=$'\t' read -r state id tries job; do
    [ "$tries" != - ] || continue
    since=''
    for try in $tries; do
      wrong="$(wrong_in "$try")" || exit 1
      if [ "$wrong" = dropped ]; then
        # Only the last attempt's drop is still open.
        if [ "$state" = failed ] && [ "$try" = "${tries##* }" ]; then dropped="$dropped${dropped:+$'\n'}$id $job"; fi
        continue
      fi
      since="${since:-$(since_passed "$job" "$sha")}"
      while IFS= read -r test; do
        grep -qF -- "- \`$test\` in $job, " "$work/list" \
          || printf -- '- `%s` in %s%s, from %s\n' "$test" "$job" "$([ "$state" = failed ] || echo ', passed on a retry')" "$since" >> "$work/list"
      done <<< "$wrong"
    done
  done < "$work/jobs"
  list="$(head -n "$SHOWN" "$work/list")"
  [ "$(wc -l < "$work/list")" -le "$SHOWN" ] || list="$list"$'\n\n'"And $(($(wc -l < "$work/list") - SHOWN)) more, in the runs' logs."
  [ -z "$dropped" ] || list="$list${list:+$'\n\n'}$(sed -E 's/^[0-9]+ (.*)/No machine finished \1, so it is not known./' <<< "$dropped")"
  printf '### What to fix at %s\n\n%s\n' "${sha:0:9}" "${list:-Nothing.}" | tee -a "${GITHUB_STEP_SUMMARY:-/dev/null}"

  if [ -n "$dropped" ] && [ "${GITHUB_RUN_ATTEMPT:-1}" -le 10 ]; then gh workflow run test.yml --ref "$branch" -f "rerun=$run:${dropped%% *}"; fi
  if [ "$branch" != main ]; then return; fi
  if [ -n "$newest" ]; then echo "Run number $newest is newer, so this one leaves the issue alone."; return; fi
  if [ -z "$list" ]; then
    [ -z "$issue" ] || gh issue close "$issue" --comment "Nothing left at $sha."
    return
  fi
  list="$list"$'\n\n'"From [this run](https://github.com/$GITHUB_REPOSITORY/actions/runs/$run) at $sha."
  if [ -n "$issue" ]; then
    gh issue edit "$issue" --body "$list"
  else
    gh label create "$LABEL" --force --description 'What the tests found, kept by test.yml'
    gh issue create --label "$LABEL" --title 'What to fix before the next release' --body "$list"
  fi
}

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

selftest() {
  local out rc
  mkdir "$work/bin"
  # Answers from $FAKE/<path with / as _>, applying --jq as gh does, and records whatever changes something.
  cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
case "$1 $2" in
  'issue list') cat "$FAKE/issue"; exit ;;
  'issue view') cat "$FAKE/body"; exit ;;
  api\ *) ;;
  *) echo "$*" >> "$FAKE/did"; exit ;;
esac
filter=.
while [ $# -gt 0 ]; do case "$1" in repos/*) path="${1%%\?*}" ;; --jq) filter="$2" ;; esac; shift; done
jq -r "$filter" "$FAKE/${path//\//_}"
GH
  printf '%s\n' '#!/usr/bin/env bash' 'for url; do :; done; id="${url%/logs}"; cat "$FAKE/log_${id##*/}"' > "$work/bin/curl"
  chmod +x "$work/bin/gh" "$work/bin/curl"
  export FAKE="$work/api" GITHUB_REPOSITORY=o/r GITHUB_STEP_SUMMARY="$work/summary"
  mkdir "$FAKE"; : > "$FAKE/issue"; : > "$FAKE/body"
  local at="$FAKE/repos_o_r_actions"
  # job <id> <name> <conclusion> [attempt] [log line or, for a job with no step, what GitHub said]
  job() {
    local steps='[]' said='[]'
    case "${5:-}" in *Runner*) said="[{\"message\":\"$5\"}]" ;; *) steps="[{\"name\":\"Run it\",\"conclusion\":\"$3\"}]"; echo "9Z ##[error]${5:-}" > "$FAKE/log_$1" ;; esac
    echo "$said" > "$FAKE/repos_o_r_check-runs_$1_annotations"
    echo "{\"id\":$1,\"run_attempt\":${4:-1},\"completed_at\":\"$1\",\"name\":\"$2\",\"conclusion\":\"$3\",\"steps\":$steps}" | tee "${at}_jobs_$1"
  }
  jobs() { local run="$1"; shift; printf '%s\n' "$@" | jq -s '{total_count: length, jobs: .}' > "${at}_runs_${run}_jobs"; }
  runs() { printf '%s\n' "$@" | jq -s '{workflow_runs: .}' > "${at}_workflows_test.yml_runs"; }
  run_of() { echo "{\"id\":$1,\"run_number\":$1,\"created_at\":\"$1\",\"status\":\"completed\",\"display_title\":\"${3:-A merge}\",\"head_sha\":\"$2\",\"head_branch\":\"main\"}" | tee "${at}_runs_$1"; }
  changes() { local from="$1" to="$2"; shift 2; printf '%s\n' "$@" | jq -R '{sha: ., commit: {message: "Change \(.)\n\nMore"}}' | jq -s '{total_commits: length, commits: .}' > "$FAKE/repos_o_r_compare_$from...$to"; }
  look() { : > "$FAKE/did"; rc=0; out="$(PATH="$work/bin:$PATH" bash "$0" "$1" 2>&1)" || rc=$?; out="$out"$'\n'"$(cat "$FAKE/did")"; }
  fault() { printf '::error::what-to-fix %s\n%s\n' "$1" "$out"; exit 1; }
  said() { case "$out" in *"$1"*) ;; *) fault "never said: $1" ;; esac; }
  unsaid() { case "$out" in *"$1"*) fault "said: $1" ;; esac; }
  untouched() { ! grep -q '^issue' "$FAKE/did" || fault 'wrote to the issue'; }

  # 1 passed; at 2 the job stopped before its tests; 3 fails A, names the range since 1, and loses its Mac.
  runs "$(run_of 3 c3)" "$(run_of 2 c2)" "$(run_of 1 c1)"
  jobs 1 "$(job 11 app success)" "$(job 12 mac success)"
  jobs 2 "$(job 21 app failure)"
  changes c1 c3 c2 c3
  jobs 3 "$(job 31 app failure 1 'failed A')" "$(job 32 mac cancelled 1 'The job was not acquired by Runner')" "$(job 33 'nothing to fix' failure)"
  look 3
  said '- `A` in app, from c2 Change c2; or c3 Change c3'
  said 'No machine finished mac'
  said 'workflow run test.yml --ref main -f rerun=3:32'
  said 'issue create --label what-to-fix'

  # An older run does not write, and neither does one GitHub does not answer about, or answers in part.
  echo 7 > "$FAKE/issue"; echo '- `A` in app, from old' > "$FAKE/body"
  look 1; said 'leaves the issue alone'; untouched
  mv "${at}_runs_3_jobs" "$FAKE/kept"
  look 3; [ "$rc" != 0 ] || fault 'passed without an answer'; untouched
  jq '.total_count += 1' "$FAKE/kept" > "${at}_runs_3_jobs"
  look 3; [ "$rc" != 0 ] || fault 'passed on half an answer'; untouched
  mv "$FAKE/log_31" "$FAKE/log"; mv "$FAKE/kept" "${at}_runs_3_jobs"
  look 3; [ "$rc" != 0 ] || fault 'passed without a log'; untouched
  mv "$FAKE/log" "$FAKE/log_31"

  # A stays, as first named, while its job fails for another reason or does not run, and goes when the job passes.
  jobs 3 "$(job 31 app failure 1 'failed B')"
  look 3; said '- `A` in app, from old'; said '- `B` in app, from c2'; said 'issue edit 7'
  jobs 3 "$(job 31 app skipped)" "$(job 32 mac success)"
  look 3; said '- `A` in app, from old'; said 'issue edit 7'
  jobs 3 "$(job 31 app success)"
  look 3; said 'Nothing.'; said 'issue close 7'

  # A failure that passed on a retry stays, and is not started again though its machine was lost too.
  : > "$FAKE/issue"
  jobs 3 "$(job 31 app failure 1 'failed A')" "$(job 34 app success 2)"
  look 3; said '- `A` in app, passed on a retry, from c2'; unsaid 'rerun='
  jobs 3 "$(job 32 mac cancelled 1 'The job was not acquired by Runner')" "$(job 35 mac success 2)"
  look 3; said 'Nothing.'
  # More failures than an issue holds are counted.
  jobs 3 "$(job 31 app failure 1)"; seq 203 | sed 's/^/9Z ##[error]failed T/' > "$FAKE/log_31"
  look 3; said 'And 3 more'
  # More changes than fit are named by their range.
  changes c1 c3 d1 d2 d3 d4 d5 c3
  look 3; said 'from 6 changes, d1 to c3'
  echo 'ok: what-to-fix keeps each failure until its job passes, and changes nothing without a whole answer'
}

case "${1:-}" in
  --selftest) selftest ;;
  '' | *[!0-9]*) echo 'usage: what-to-fix.sh <run-id>' >&2; exit 2 ;;
  *) report "$1" ;;
esac

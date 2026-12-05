#!/usr/bin/env bash
# Lands finished branches on main one at a time, first finished first landed, once ci passes at each.
#
# Usage:
#   merge-queue.sh <event>    advances the queue from origin's state; <event> is the GitHub event that started it
#   merge-queue.sh --selftest
#
# An entry is a branch ready/<UTC yyyymmddHHMMSS>-<name>, and the entries' sort order is the queue's. Only the head, the
# lowest, moves:
#   - not on top of main: rebased onto main with keypaste as committer and its author kept, pushed back with a lease,
#     and ci dispatched on it, since a push with the workflow token starts no run. The queue stops there.
#   - a ci run at its tip still going: the queue stops.
#   - no ci run at its tip: a schedule or manual start dispatches one; any other event waits, since the push's own run
#     may not be registered yet.
#   - ci's latest run at its tip succeeded: main is pushed to that commit, which refuses anything but a fast-forward,
#     the entry is deleted, ci is dispatched on main, and the next head is taken.
#   - that run failed, the rebase conflicts or a push is refused: the entry is kept as failed/<same name> and leaves
#     ready/, the open issue titled "merge queue: <same name>" gets the reason and a link, or is opened with them, and
#     the next head is taken.
# It writes no branch but main, ready/ and failed/, never forces main and never makes a merge commit.
#
# Environment: GITHUB_REPOSITORY (owner/name) and GH_TOKEN with contents, actions and issues write; GITHUB_SERVER_URL
# and GITHUB_RUN_ID name this run in an issue. It runs in a clone whose origin it may push to.
set -euo pipefail

die() { echo "merge-queue: $*" >&2; exit 1; }
say() { echo "merge-queue: $*"; }

# A queue run that lands this many entries stops, and the next event carries on.
readonly MAX_STEPS=20

server() { echo "${GITHUB_SERVER_URL:-https://github.com}/$GITHUB_REPOSITORY"; }
# What git's refusal says: the remote's own lines and the rejected ref, without git's closing summary.
refusal() { sed -nE 's/^remote: +//p; s/^ *! \[(remote )?rejected\] +//p' <<< "$1" | grep -v -e '^ *$' -e '^Review all' | tr -s ' ' | paste -sd ' ' -; }

this_run() { if [ -n "${GITHUB_RUN_ID:-}" ]; then echo "$(server)/actions/runs/$GITHUB_RUN_ID"; else echo 'a local run'; fi; }

fetch() {
  git fetch -q --prune --no-tags origin '+refs/heads/main:refs/remotes/origin/main' '+refs/heads/ready/*:refs/remotes/origin/ready/*'
}

# The lowest ready/ branch, or nothing.
queue_head() {
  git for-each-ref --format='%(refname)' 'refs/remotes/origin/ready/' | sed 's|^refs/remotes/origin/||' | LC_ALL=C sort | head -n 1
}

# none, running, success, or failed and the run's link: ci's runs at commit $1, a pull request's aside.
ci_state() {
  gh api "repos/$GITHUB_REPOSITORY/actions/workflows/ci.yml/runs?head_sha=$1&per_page=100" | jq -r '
    [.workflow_runs[] | select(.event != "pull_request")]
    | if length == 0 then "none"
      elif any(.status != "completed") then "running"
      else max_by(.id) | if .conclusion == "success" then "success" else "failed \(.html_url)" end end'
}

dispatch_ci() {
  gh workflow run ci.yml -R "$GITHUB_REPOSITORY" --ref "$1"
  say "dispatched ci on $1"
}

# Deletes branch $1 only while it still holds $2, so a commit pushed to it meanwhile stays.
delete_branch() {
  git push -q --force-with-lease="refs/heads/$1:$2" origin ":refs/heads/$1"
}

# Takes entry $1 at commit $2 out of the queue for reason $3, with link $4.
fail_entry() {
  local branch="$1" tip="$2" reason="$3" link="$4" name issue body
  name="${branch#ready/}"
  git push -q --force origin "$tip:refs/heads/failed/$name" || die "could not keep $branch as failed/$name; it stays in the queue"
  delete_branch "$branch" "$tip" || die "could not delete $branch after keeping it as failed/$name"
  body="$reason: $link. The queue moved $(git rev-parse --short "$tip") to failed/$name and went on with the next entry. Fix it and push it again as a new ready/ branch."
  issue="$(gh issue list -R "$GITHUB_REPOSITORY" --state open --search "\"merge queue: $name\" in:title" --json number,title \
    | jq -r --arg title "merge queue: $name" '[.[] | select(.title == $title) | .number] | first // empty')"
  if [ -n "$issue" ]; then
    gh issue comment "$issue" -R "$GITHUB_REPOSITORY" --body "$body" > /dev/null
  else
    gh issue create -R "$GITHUB_REPOSITORY" --title "merge queue: $name" --body "$body" > /dev/null
  fi
  say "$branch failed: $reason; kept as failed/$name"
}

# Rebases entry $1 at $2 onto main and pushes it back. Returns 1 when it was taken out of the queue instead.
rebase_entry() {
  local branch="$1" tip="$2" rebased error
  git checkout -q --detach "$tip"
  # The environment's committer would outrank git config, so keypaste is set there.
  if ! GIT_COMMITTER_NAME=keypaste GIT_COMMITTER_EMAIL=contact@keypaste.com git rebase -q origin/main > /dev/null 2>&1; then
    git rebase --abort 2> /dev/null || true
    fail_entry "$branch" "$tip" "it conflicts with main $(git rev-parse --short origin/main) when rebased" "$(this_run)"
    return 1
  fi
  rebased="$(git rev-parse HEAD)"
  if ! error="$(git push -q --force-with-lease="refs/heads/$branch:$tip" origin "$rebased:refs/heads/$branch" 2>&1)"; then
    fetch
    if [ "$(git rev-parse -q --verify "refs/remotes/origin/$branch" || true)" != "$tip" ]; then
      say "$branch moved while it was rebased; the next event takes it from there"
      return 0
    fi
    fail_entry "$branch" "$tip" "pushing it rebased onto main was refused ($(refusal "$error"))" "$(this_run)"
    return 1
  fi
  say "rebased $branch onto main as $(git rev-parse --short "$rebased")"
  dispatch_ci "$branch"
}

# Fast-forwards main to entry $1 at $2. Returns 1 when the queue should look at its head again.
land_entry() {
  local branch="$1" tip="$2" error
  if ! error="$(git push -q origin "$tip:refs/heads/main" 2>&1)"; then
    fetch
    if ! git merge-base --is-ancestor origin/main "$tip"; then
      say "main moved while $branch landed; it is rebased next"
      return 1
    fi
    fail_entry "$branch" "$tip" "pushing it to main was refused ($(refusal "$error"))" "$(this_run)"
    return 1
  fi
  say "landed $branch on main at $(git rev-parse --short "$tip")"
  delete_branch "$branch" "$tip" || say "$branch was pushed to after it passed, so it stays in the queue"
  dispatch_ci main
}

# Advances the queue for event $1 until it must wait for ci or holds nothing.
advance() {
  local event="$1" steps=0 branch tip state
  while [ "$steps" -lt "$MAX_STEPS" ]; do
    steps=$((steps + 1))
    fetch
    branch="$(queue_head)"
    if [ -z "$branch" ]; then say 'the queue is empty'; return 0; fi
    tip="$(git rev-parse "refs/remotes/origin/$branch")"
    if ! [[ "${branch#ready/}" =~ ^[0-9]{14}-[A-Za-z0-9._-]+$ ]]; then
      fail_entry "$branch" "$tip" "its name is not ready/<UTC yyyymmddHHMMSS>-<name>, which orders the queue" "$(this_run)"
      continue
    fi
    if git merge-base --is-ancestor "$tip" origin/main; then
      say "main already holds $branch"
      delete_branch "$branch" "$tip" || true
      continue
    fi
    if ! git merge-base --is-ancestor origin/main "$tip"; then
      rebase_entry "$branch" "$tip" || continue
      return 0
    fi
    state="$(ci_state "$tip")"
    case "$state" in
      running) say "ci is running at $branch's tip; waiting"; return 0 ;;
      none)
        case "$event" in
          schedule|workflow_dispatch) dispatch_ci "$branch" ;;
          *) say "no ci run at $branch's tip yet; waiting for the push's own" ;;
        esac
        return 0
        ;;
      success) land_entry "$branch" "$tip" || continue ;;
      failed\ *) fail_entry "$branch" "$tip" 'ci failed' "${state#failed }" ;;
      *) die "unexpected ci state for $branch: $state" ;;
    esac
  done
  say "stopped after $MAX_STEPS steps; the next event carries on"
}

# shellcheck disable=SC2016,SC2034 # check evaluates its quoted condition, and the variables it names, when it runs.
selftest() {
  local work failures=0 cases=0
  work="$(mktemp -d)"
  # shellcheck disable=SC2064
  trap "rm -rf '$work'" EXIT
  mkdir "$work/bin" "$work/runs"
  # A gh that records each call, answers a commit's ci runs from $FAKE_RUNS/<sha> and the open issues from $FAKE_ISSUES.
  cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
echo "$*" >> "$FAKE_GH_LOG"
case "$1 $2" in
  'api repos/'*)
    sha="${2#*head_sha=}"
    sha="${sha%%&*}"
    if [ -f "$FAKE_RUNS/$sha" ]; then cat "$FAKE_RUNS/$sha"; else echo '{"workflow_runs": []}'; fi
    ;;
  'issue list') cat "$FAKE_ISSUES" ;;
esac
GH
  chmod +x "$work/bin/gh"
  export FAKE_GH_LOG="$work/gh.log" FAKE_RUNS="$work/runs" FAKE_ISSUES="$work/issues.json" GITHUB_REPOSITORY=o/r
  export GITHUB_SERVER_URL=https://github.com GITHUB_RUN_ID=9 PATH="$work/bin:$PATH"
  export GIT_AUTHOR_NAME=someone GIT_AUTHOR_EMAIL=someone@example.com GIT_COMMITTER_NAME=someone GIT_COMMITTER_EMAIL=someone@example.com
  echo '[]' > "$FAKE_ISSUES"

  git init -q --bare -b main "$work/origin.git"
  git init -q -b main "$work/dev"
  git clone -q "$work/origin.git" "$work/queue" 2> /dev/null
  dev() { git -C "$work/dev" "$@"; }
  remote_sha() { git -C "$work/origin.git" rev-parse -q --verify "refs/heads/$1" || true; }
  # Commits file $2 holding $3 on dev's branch $1 and pushes it to origin's ready/$1.
  entry() {
    dev fetch -q origin
    dev checkout -q -B "$1" origin/main
    echo "$3" > "$work/dev/$2"
    dev add "$2"
    dev commit -q -m "$1"
    dev push -q -f origin "$1:refs/heads/ready/$1"
  }
  runs() { echo "{\"workflow_runs\": [$2]}" > "$FAKE_RUNS/$1"; }
  run_of() { echo "{\"id\": $1, \"event\": \"${4:-push}\", \"status\": \"$2\", \"conclusion\": \"$3\", \"html_url\": \"https://github.com/o/r/actions/runs/$1\"}"; }
  queue() { : > "$FAKE_GH_LOG"; (cd "$work/queue" && advance "$1") > "$work/out" 2>&1 || { echo "advance exited $?:"; cat "$work/out"; }; }
  check() {
    cases=$((cases + 1))
    if eval "$1"; then echo "ok: $2"; else failures=$((failures + 1)); echo "FAIL: $2"; sed 's/^/  /' "$work/out" "$FAKE_GH_LOG"; fi
  }

  echo base > "$work/dev/base"
  dev add base
  dev commit -q -m base
  dev remote add origin "$work/origin.git"
  dev push -q origin main
  dev fetch -q origin

  queue push
  check 'grep -q "the queue is empty" "$work/out"' 'an empty queue does nothing'

  # Two entries on top of main whose ci passed land in their names' order, each deleted, with ci dispatched on main.
  entry 20261205000002-second second 2
  entry 20261205000001-first first 1
  first="$(remote_sha ready/20261205000001-first)" second="$(remote_sha ready/20261205000002-second)"
  runs "$first" "$(run_of 1 completed success)"
  runs "$second" "$(run_of 2 completed success)"
  queue workflow_run
  check '[ "$(remote_sha main)" = "$first" ] && [ -z "$(remote_sha ready/20261205000001-first)" ]' \
    'the lower name lands first and its branch is deleted'
  check 'grep -qxF "workflow run ci.yml -R o/r --ref main" "$FAKE_GH_LOG"' 'landing dispatches ci on main'
  check 'grep -q "rebased ready/20261205000002-second" "$work/out" && ! grep -q "landed ready/20261205000002-second" "$work/out"' \
    'the next entry, no longer on top of main, is rebased rather than landed'
  rebased="$(remote_sha ready/20261205000002-second)"
  check '[ "$rebased" != "$second" ] && git -C "$work/origin.git" merge-base --is-ancestor "$first" "$rebased"' \
    'the rebased entry is pushed back on top of main'
  check '[ "$(git -C "$work/origin.git" log -1 --format="%an <%ae>|%cn <%ce>" "$rebased")" = "someone <someone@example.com>|keypaste <contact@keypaste.com>" ]' \
    'a rebase keeps the author and commits as keypaste'
  check 'grep -qxF "workflow run ci.yml -R o/r --ref ready/20261205000002-second" "$FAKE_GH_LOG"' 'a rebase dispatches ci on the entry'

  runs "$rebased" "$(run_of 3 completed success), $(run_of 4 in_progress null)"
  queue workflow_run
  check '[ "$(remote_sha main)" = "$first" ] && grep -q "ci is running" "$work/out"' 'a run still going at the tip waits, even beside a green one'

  runs "$rebased" "$(run_of 3 completed failure), $(run_of 4 completed success)"
  queue workflow_run
  check '[ "$(remote_sha main)" = "$rebased" ] && [ -z "$(remote_sha ready/20261205000002-second)" ]' \
    'the latest run at the tip decides, and a green one lands'
  check '[ "$(git -C "$work/origin.git" rev-list --merges main | wc -l | tr -d " ")" = 0 ]' 'main holds no merge commit'

  # A failed entry moves to failed/ with an issue, and the queue goes on to the next.
  entry 20261205000003-broken broken 3
  entry 20261205000004-after after 4
  broken="$(remote_sha ready/20261205000003-broken)" after="$(remote_sha ready/20261205000004-after)"
  runs "$broken" "$(run_of 5 completed failure)"
  runs "$after" "$(run_of 6 completed success)"
  queue workflow_run
  check '[ "$(remote_sha failed/20261205000003-broken)" = "$broken" ] && [ -z "$(remote_sha ready/20261205000003-broken)" ]' \
    'a failed entry is kept as failed/ and leaves ready/'
  check 'grep -q "^issue create -R o/r --title merge queue: 20261205000003-broken --body ci failed: https://github.com/o/r/actions/runs/5\." "$FAKE_GH_LOG"' \
    'a failed entry opens its issue with the run link'
  check '[ "$(remote_sha main)" = "$after" ] && [ -z "$(remote_sha ready/20261205000004-after)" ]' \
    'the queue goes on with the next entry after a failure'

  # A rebase that conflicts takes the entry out, commenting on its open issue, and the next entry is rebased.
  entry 20261205000006-later later 6
  entry 20261205000005-clash base theirs
  clash="$(remote_sha ready/20261205000005-clash)"
  later="$(remote_sha ready/20261205000006-later)"
  dev checkout -q -B ours "$after"
  echo ours > "$work/dev/base"
  dev commit -q -am ours
  dev push -q origin ours:refs/heads/main
  echo '[{"number": 12, "title": "merge queue: 20261205000005-clash"}, {"number": 13, "title": "merge queue: 20261205000005-clash-2"}]' > "$FAKE_ISSUES"
  queue push
  check '[ "$(remote_sha failed/20261205000005-clash)" = "$clash" ] && [ -z "$(remote_sha ready/20261205000005-clash)" ]' \
    'a conflicting rebase takes the entry out'
  check 'grep -q "^issue comment 12 -R o/r --body it conflicts with main .* when rebased: https://github.com/o/r/actions/runs/9\." "$FAKE_GH_LOG" && ! grep -q "^issue create" "$FAKE_GH_LOG"' \
    'a failure comments on the open issue with the same title, never a second'
  check '[ -z "$(git -C "$work/queue" status --porcelain)" ]' 'an aborted rebase leaves the clone clean'
  check '[ "$(remote_sha ready/20261205000006-later)" != "$later" ] && grep -qxF "workflow run ci.yml -R o/r --ref ready/20261205000006-later" "$FAKE_GH_LOG"' \
    'the entry after a conflict is rebased and checked'
  echo '[]' > "$FAKE_ISSUES"

  # With no ci run at the tip, a push waits for its own run and a schedule dispatches one.
  later="$(remote_sha ready/20261205000006-later)"
  queue push
  check '! grep -q "^workflow run" "$FAKE_GH_LOG" && grep -q "waiting for the push" "$work/out"' 'a push with no run yet waits'
  queue schedule
  check 'grep -qxF "workflow run ci.yml -R o/r --ref ready/20261205000006-later" "$FAKE_GH_LOG"' 'a schedule with no run dispatches one'

  # A pull request's run never counts, and a name outside the pattern is taken out rather than ordered.
  runs "$later" "$(run_of 8 completed success pull_request)"
  queue workflow_run
  check '[ -n "$(remote_sha ready/20261205000006-later)" ] && grep -q "waiting for the push" "$work/out"' "a pull request's run is not the entry's verdict"
  dev push -q origin "$(remote_sha main):refs/heads/ready/0-early"
  early="$(remote_sha main)"
  queue push
  check '[ -z "$(remote_sha ready/0-early)" ] && [ "$(remote_sha failed/0-early)" = "$early" ] && grep -q "is not ready/<UTC" "$FAKE_GH_LOG"' \
    'a malformed name is taken out with its reason'
  # A push to main the remote refuses takes the entry out with the remote's own reason.
  printf '#!/usr/bin/env bash\nwhile read -r _ _ ref; do [ "$ref" != refs/heads/main ] || { echo "- Required status check is expected." >&2; exit 1; }; done\n' \
    > "$work/origin.git/hooks/pre-receive"
  chmod +x "$work/origin.git/hooks/pre-receive"
  git -C "$work/origin.git" update-ref -d refs/heads/ready/20261205000006-later
  entry 20261205000007-refused refused 7
  refused="$(remote_sha ready/20261205000007-refused)"
  runs "$refused" "$(run_of 9 completed success)"
  queue workflow_run
  check '[ "$(remote_sha failed/20261205000007-refused)" = "$refused" ] && grep -q "^issue create .*refused (- Required status check is expected\." "$FAKE_GH_LOG"' \
    "a refused push to main takes the entry out with the remote's reason"
  rm "$work/origin.git/hooks/pre-receive"

  check '[ -z "$(git -C "$work/origin.git" for-each-ref refs/heads/ | grep -v -e refs/heads/main -e refs/heads/ready/ -e refs/heads/failed/)" ]' \
    'the queue writes no branch outside main, ready/ and failed/'

  echo "merge-queue selftest: $((cases - failures)) of $cases cases passed"
  [ "$failures" = 0 ]
}

if [ "${1:-}" = --selftest ]; then
  [ "$#" = 1 ] || die '--selftest takes no other argument'
  selftest
  exit
fi

[ "$#" = 1 ] || die 'usage: merge-queue.sh <event> | --selftest'
[ -n "${GITHUB_REPOSITORY:-}" ] || die 'GITHUB_REPOSITORY is not set'
advance "$1"

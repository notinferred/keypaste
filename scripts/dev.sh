#!/usr/bin/env bash
# Pushes the current release branch and follows the ci run the push starts.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."

usage() {
  cat <<'USAGE'
Usage: bash scripts/dev.sh [--wait]

Pushes the current release branch, release/<version>, and follows the ci run the push starts, which
runs every job the whole release can affect, on every runner; a task branch's push starts no run. Needs only git and gh; nothing builds
on this machine, and no pull request is opened. Each job is printed as it finishes. The first failure
ends the wait with that job's log and ci-verdict.sh's label for it: infra with the command that reruns
it, or regression with the command that reproduces it. The run carries on until the next push cancels
it. A failed advisory job is printed and never ends the wait. It follows only a run created after this
push, waits at most 30 minutes for it to appear and 90 for it to finish, and exits 2 with the run's
address when a wait runs out. It names bash scripts/verify.sh prepush when that has not passed at the
commit it pushes, and never runs it.

--wait    wait for every job and print each failed one, rather than stopping at the first
USAGE
}

bad_usage() { echo "$1" >&2; usage >&2; exit 2; }
die() { echo "dev: $1" >&2; exit 1; }

wait_all=false
while [ "$#" -gt 0 ]; do
  case "$1" in
    --help|-h) usage; exit 0 ;;
    --wait) wait_all=true ;;
    *) bad_usage "unknown argument: $1" ;;
  esac
  shift
done

branch="$(git symbolic-ref --short -q HEAD)" || die 'HEAD is detached; check out a branch'
[ "$branch" != main ] || die 'refusing to run on main; work on a branch'
case "$branch" in
  dependabot/*) die "ci starts no run for a push to $branch; its pull request's run tests it" ;;
  release/*) ;;
  *) die "ci starts no run for a push to $branch; its pull request into main starts one, and one into a release branch merges once bash scripts/verify.sh prepush passes" ;;
esac
[ -z "$(git status --porcelain)" ] || die 'the tree has uncommitted or untracked files; commit first; the runner tests the pushed commit'

# The jobs ci ok holds advisory, as ci.yml's plan job sets them; ci-verdict.sh labels their failures as warnings.
advisory='branded-browsers'
grep -q "^ *install_acts_blocks: 'true'" .github/workflows/ci.yml || advisory="$advisory install-acts"
grep -q "^ *macos_card_blocks: 'true'" .github/workflows/ci.yml || advisory="$advisory macos-card"
is_advisory() {
  local id
  for id in $advisory; do
    case "$1" in "$id" | "$id "*) return 0 ;; esac
  done
  return 1
}

# A gh call that has failed this many times in a row ends the wait with its error, rather than waiting on in silence.
readonly GH_FAILURES=5
gh_failed=0 gh_error="$(mktemp)"
trap 'rm -f "$gh_error"' EXIT
gh_failure() {
  gh_failed=$((gh_failed + 1))
  echo "dev: gh failed ($gh_failed in a row): $(tail -n 1 "$gh_error")" >&2
  [ "$gh_failed" -lt "$GH_FAILURES" ] || die "gh failed $GH_FAILURES times in a row; the last error is above"
}

sha="$(git rev-parse HEAD)"
# A suggestion only: a push whose local checks were skipped still gets ci's full verdict.
if [ "$(cat artifacts/prepush/passed-at 2>/dev/null || true)" != "$sha" ]; then
  echo "dev: bash scripts/verify.sh prepush has not passed at $(git rev-parse --short HEAD); it checks locally what this push touches"
fi
remote="$(git ls-remote origin "refs/heads/$branch" | cut -f1)"
[ "$remote" != "$sha" ] || die "origin's $branch already holds $sha, so this push starts no run; follow its run with gh run watch, or commit and push again"

start=$SECONDS
# GitHub's clock and this one may disagree; a run of this commit created two minutes before the push is still this push's.
since="$(jq -nr 'now - 120 | todate')"
git push -u origin HEAD

# This push's ci run: this commit on this branch, created since the push. GitHub can deliver a push event minutes late,
# so the wait is long and says so.
readonly WAIT_MINUTES=30 FOLLOW_MINUTES=90
run='' said=0
while [ -z "$run" ]; do
  if found="$(gh api "repos/{owner}/{repo}/actions/runs?head_sha=$sha&event=push&per_page=50" 2> "$gh_error")"; then
    gh_failed=0
    run="$(jq -r --arg branch "$branch" --arg since "$since" '[.workflow_runs[]
      | select((.path | startswith(".github/workflows/ci.yml")) and .head_branch == $branch and .created_at >= $since)]
      | max_by(.id) | .id // empty' <<< "$found" | tr -d '\r')"
  else
    gh_failure
  fi
  [ -z "$run" ] || break
  waited=$((SECONDS - start))
  if [ "$waited" -ge $((WAIT_MINUTES * 60)) ]; then
    echo "dev: no ci run for $sha on $branch after $WAIT_MINUTES minutes; look at the Actions page, then push again" >&2
    exit 2
  fi
  if [ "$waited" -ge $((said + 60)) ]; then
    said=$waited
    echo "dev: no ci run for $sha yet after ${waited}s; GitHub can deliver a push event minutes late, so waiting up to $WAIT_MINUTES minutes"
  fi
  sleep 10
done
url="$(gh run view "$run" --json url --jq .url)"
echo "$url"
followed=$SECONDS

# The end of a finished job's log, read while the run goes on, which gh run view refuses. Its colours and
# other control characters are dropped, and with them the timestamps and the runner's cleanup.
job_log() {
  local esc=$'\033' log='' tries=0
  # A job's log is published a few seconds after the job completes.
  while [ -z "$log" ] && [ "$tries" -lt 6 ]; do
    [ "$tries" -eq 0 ] || sleep 5
    tries=$((tries + 1))
    log="$(gh api --allow-escape-sequences "repos/{owner}/{repo}/actions/jobs/$1/logs" 2>/dev/null || true)"
  done
  printf '%s\n' "$log" \
    | sed "s/${esc}\[[0-9;]*[A-Za-z]//g" | LC_ALL=C tr -d '\000-\010\013-\037\177' \
    | sed -E 's/^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9:.]+Z //' | sed '/^Post job cleanup\./,$d' | tail -n 150 || true
}

# Each poll prints the jobs that finished since the last; a job a condition skipped prints nothing.
seen=' ' failed=() status='' conclusion=''
while :; do
  sleep 10
  if [ $((SECONDS - followed)) -ge $((FOLLOW_MINUTES * 60)) ]; then
    echo "dev: run $run has not finished after $FOLLOW_MINUTES minutes; follow it at $url" >&2
    exit 2
  fi
  if ! report="$(gh run view "$run" --json status,conclusion,jobs --jq '"\(.status) \(.conclusion)", (.jobs[]
    | select(.status == "completed" and .conclusion != "skipped")
    | "\(.databaseId)\u001f\(.conclusion)\u001f\(try ((.completedAt | fromdateiso8601) - (.startedAt | fromdateiso8601)) catch 0)\u001f\(.name)")' 2> "$gh_error")"; then
    gh_failure
    continue
  fi
  gh_failed=0
  read -r status conclusion <<< "$(sed -n 1p <<< "$report")"
  while IFS=$'\037' read -r job result seconds name; do
    [ -n "$job" ] || continue
    case "$seen" in *" $job "*) continue ;; esac
    seen="$seen$job "
    note=''
    # A cancelled job fails ci ok, advisory or not.
    if [ "$result" != success ] && [ "$result" != cancelled ] && is_advisory "$name"; then note='  (advisory)'; fi
    printf '%-9s %5ss  %s%s\n' "$result" "$seconds" "$name" "$note"
    if [ "$result" != success ] && [ -z "$note" ]; then failed+=("$job $name"); fi
  done < <(sed 1d <<< "$report")
  [ "$status" != completed ] || break
  if [ "${#failed[@]}" -gt 0 ] && [ "$wait_all" = false ]; then break; fi
done

# A run GitHub failed with no failed job: a broken workflow file, or a job it never created.
if [ "$status" = completed ] && [ "$conclusion" != success ] && [ "${#failed[@]}" -eq 0 ]; then
  gh run view "$run" || true
  die "run $run ended $conclusion with no failed job"
fi

if [ "${#failed[@]}" -gt 0 ]; then
  for entry in "${failed[@]}"; do
    printf '\n==== %s ====\n' "${entry#* }"
    job_log "${entry%% *}"
  done
  # The labels ci ok writes, for the jobs failed so far: whether the change touched what a setup step reads decides
  # whether a failed setup step is infra or a regression.
  printf '\n==== labels ====\n'
  setup="$(bash scripts/plan.sh 2>/dev/null | sed -n 's/^setup=//p' || true)"
  GITHUB_REPOSITORY="$(gh repo view --json nameWithOwner --jq .nameWithOwner)" KEYPASTE_SETUP_CHANGED="${setup:-false}" \
    KEYPASTE_ADVISORY_JOBS="$advisory" bash scripts/ci-verdict.sh "$run" .github/workflows/ci.yml 2>&1 \
    | sed -E 's/^::(error|warning) title=([^:]*)::/\2: /' || true
  echo "dev: ${failed[0]#* } failed after $((SECONDS - start))s." >&2
  exit 1
fi

echo "green in $((SECONDS - start))s"

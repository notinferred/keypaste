#!/usr/bin/env bash
# Holds scripts/require-green-gates.sh to refusing a commit whose gates are not all green.
#
# The check it drives runs in release.yml's guard under `if: ref_type == 'tag'`, so nothing but a
# real tag executes it there - and a tag is the worst possible place to discover that a guard does
# not guard. This drives the same script against a fake `gh` on PATH, the technique
# verify-release-destination.sh uses with a fake `aws` and verify-install.sh with a fake `curl`.
# No token, no network, no repository is involved.
#
# What it holds:
#   - a commit with every required gate green is accepted, and it is the ONLY shape that is;
#   - a commit with no green ci run, or whose only one a pull request or a push to main triggered, refuses;
#   - a ci run counts only when its real-tools jobs ran and all passed, whether a dispatch or the schedule
#     ran them, a desktop job and a package job passed, and it skipped no other job but those a full run
#     skips by design; one whose tools jobs were skipped, that ran only them, that skipped its desktop jobs, that
#     packaged nothing, or whose list holds no package job or no desktop job at all does not;
#   - the required set is read from release-targets.json, so a component with its own gate is
#     required without an edit here, and the release workflow never requires itself;
#   - --wait waits for the tag's own run: one still going that then succeeds is accepted, and one still going
#     at the last poll, one that never appears and one that failed each refuse;
#   - an empty or malformed reply, about the runs or about a run's jobs, refuses rather than counting as
#     zero and passing something.
#
# A RED RUN AND AN ABSENT ONE ARE ONE ANSWER. The query asks only for successful runs, so a failed
# run is not in the reply at all. Both cases are still driven, because they arrive by different
# routes - one is a gate that ran and failed, the other a gate that never ran - and a
# future edit that tried to tell them apart would have to break one of these two.
#
# Usage:
#   verify-green-gates.sh
#
# NEGATIVE CONTROL: the last phase runs a copy of the script that no longer reads the required set
# from the definition - the guard's older shape - and requires it to ACCEPT the commit whose own
# component workflow's run is missing. If the weakened one refuses too, this gate proves nothing about
# the fix. A second copy without the tools requirement - the shape before ci's tools jobs were required -
# must accept the ci run whose tools jobs were skipped.
set -euo pipefail

# The expected number is counted here rather than written down: a floor somebody raises by hand
# falls behind as cases are added, and a case that stops being driven then passes as a smaller suite.
readonly SELF="${BASH_SOURCE[0]}"
declared_cases() {
  local n
  n="$(grep -cE '^[[:space:]]*run_case ' "$SELF" || true)"
  case "$n" in "" | 0 | *[!0-9]*) echo "" ;; *) echo "$n" ;; esac
}

readonly SUBJECT="${KEYPASTE_REQUIRE_GATES:-scripts/require-green-gates.sh}"
readonly SHA='0123456789abcdef0123456789abcdef01234567'
readonly REPO='notinferred/keypaste-fixture'

die() { echo "::error::$*" >&2; exit 1; }

[ -f "$SUBJECT" ] || die "no script to check: $SUBJECT"
command -v jq >/dev/null 2>&1 || die "no jq; this gate reads a JSON reply and cannot run without it"

WORK="$(mktemp -d)"
trap 'chmod -R u+w "$WORK" 2>/dev/null || true; rm -rf "$WORK"' EXIT

readonly SHIM="$WORK/shim"
readonly OUT="$WORK/out.txt"
mkdir -p "$SHIM"

# The fake honours `status=success` the way the API does. Getting that wrong would let the "red"
# scenario answer with a failed run present, and the subject would then be judged against a reply
# the real API never sends.
cat > "$SHIM/gh" <<'FAKE'
#!/usr/bin/env bash
set -euo pipefail
[ "${1:-}" = "api" ] || { echo "fake gh: only 'api' is implemented" >&2; exit 64; }
url="${2:-}"
case "$url" in
  */jobs*)
    case "$KEYPASTE_FIXTURE_SCENARIO" in
      jobs-empty) printf '' ; exit 0 ;;
      jobs-garbage) printf 'not json at all\n' ; exit 0 ;;
    esac
    id="${url%/jobs*}"
    id="${id##*/}"
    printf '%s' "$KEYPASTE_FIXTURE_JOBS" | jq -c --arg id "$id" '(.[$id] // []) as $jobs | {total_count: ($jobs | length), jobs: $jobs}'
    exit 0
    ;;
esac
case "$KEYPASTE_FIXTURE_SCENARIO" in
  api-fails)  exit 1 ;;
  api-empty)  printf '' ; exit 0 ;;
  api-garbage) printf 'not json at all\n' ; exit 0 ;;
esac
# A run with no status has completed. The first $KEYPASTE_FIXTURE_PENDING replies show every run still going,
# as the API does until a run finishes; the calls are counted in a file because each call is a new process.
runs="$(printf '%s' "$KEYPASTE_FIXTURE_RUNS" | jq -c 'map(.status = (.status // "completed"))')"
calls=$(( $(cat "$KEYPASTE_FIXTURE_CALLS" 2>/dev/null || echo 0) + 1 ))
echo "$calls" > "$KEYPASTE_FIXTURE_CALLS"
if [ "$calls" -le "$KEYPASTE_FIXTURE_PENDING" ]; then
  runs="$(printf '%s' "$runs" | jq -c 'map(.status = "in_progress" | .conclusion = null)')"
fi
case "$url" in
  *status=success*) runs="$(printf '%s' "$runs" | jq -c '[.[] | select(.conclusion == "success")]')" ;;
esac
printf '%s' "$runs" | jq -c '{workflow_runs: [.[] | {name, status, conclusion, id, head_branch, event}]}'
FAKE
chmod +x "$SHIM/gh"

export PATH="$SHIM:$PATH"
[ "$(command -v gh)" = "$SHIM/gh" ] \
  || { echo "::error::the fake gh is not first on PATH; this fixture would be asking the real one" >&2; exit 90; }

cases_run=0
accepted=0

# run_case <name> <scenario> <runs-json> <subject> <expect-rc> <expect-in-output>
run_case() {
  local name="$1" scenario="$2" runs="$3" subject="$4" want_rc="$5" want_text="$6" rc=0
  shift 6
  local args=("$@")
  [ ${#args[@]} -gt 0 ] || args=("$SHA")
  cases_run=$((cases_run + 1))
  (
    export GITHUB_REPOSITORY="$REPO"
    export KEYPASTE_FIXTURE_SCENARIO="$scenario"
    export KEYPASTE_FIXTURE_RUNS="$runs"
    export KEYPASTE_FIXTURE_JOBS="$JOBS"
    export KEYPASTE_FIXTURE_PENDING="$PENDING"
    export KEYPASTE_FIXTURE_CALLS="$WORK/calls-$cases_run"
    export KEYPASTE_GATES_WAIT_POLLS=3
    export KEYPASTE_GATES_WAIT_SECONDS=0
    if [ -n "${KEYPASTE_RELEASE_DEFINITION:-}" ]; then export KEYPASTE_RELEASE_DEFINITION; else unset KEYPASTE_RELEASE_DEFINITION; fi
    bash "$subject" "${args[@]}"
  ) >"$OUT" 2>&1 || rc=$?
  [ "$rc" -eq 0 ] && accepted=$((accepted + 1))
  [ "$rc" -eq "$want_rc" ] \
    || { sed -n '1,20p' "$OUT" >&2; die "$name: exit $rc, expected $want_rc"; }
  grep -qF "$want_text" "$OUT" \
    || { sed -n '1,20p' "$OUT" >&2; die "$name: exited $rc but never said '$want_text'"; }
  printf '  %-14s %-16s exit %s\n' "$( [ "$rc" -eq 0 ] && echo accepted || echo refused )" "$name" "$rc"
}

# ci is dispatched at the commit with its tools jobs, and runs again on the tag, packaging what the release takes.
readonly CI_FULL='{"name":"ci","conclusion":"success","id":11,"head_branch":"main","event":"workflow_dispatch"}'
readonly CI_TAG='{"name":"ci","conclusion":"success","id":22,"head_branch":"v9.9.9","event":"push"}'
readonly GREEN="[$CI_FULL,$CI_TAG]"
readonly CI_ABSENT='[]'
readonly CI_RED='[{"name":"ci","conclusion":"failure","id":11,"head_branch":"main","event":"workflow_dispatch"},'"$CI_TAG]"
readonly CI_ONLY_ON_A_PR="[{\"name\":\"ci\",\"conclusion\":\"success\",\"id\":11,\"head_branch\":\"k6a\",\"event\":\"pull_request\"},$CI_TAG]"
readonly CI_ONLY_ON_A_MAIN_PUSH="[{\"name\":\"ci\",\"conclusion\":\"success\",\"id\":11,\"head_branch\":\"main\",\"event\":\"push\"},$CI_TAG]"
# Two green ci runs on the tag, a green one only on main, and one from a pull request whose branch carries the tag's name.
readonly TAG_TWICE="[$CI_FULL,$CI_TAG"',{"name":"ci","conclusion":"success","id":23,"head_branch":"v9.9.9","event":"push"}]'
readonly TAG_ON_MAIN="[$CI_FULL]"
readonly TAG_ON_A_PR_NAMED_LIKE_THE_TAG="[$CI_FULL"',{"name":"ci","conclusion":"success","id":22,"head_branch":"v9.9.9","event":"pull_request"}]'
# The tag's ci run still going, as release.yml finds it when both start with the tag push, and one that failed.
readonly TAG_GOING="[$CI_FULL"',{"name":"ci","status":"in_progress","conclusion":null,"id":22,"head_branch":"v9.9.9","event":"push"}]'
readonly TAG_RED="[$CI_FULL"',{"name":"ci","conclusion":"failure","id":22,"head_branch":"v9.9.9","event":"push"}]'
readonly SCHEDULED_GREEN="[{\"name\":\"ci\",\"conclusion\":\"success\",\"id\":12,\"head_branch\":\"main\",\"event\":\"schedule\"},$CI_TAG]"
# A component with its own workflow beside ci: the extra fixture definition below declares it.
readonly EXTRA_GREEN="[$CI_FULL,$CI_TAG"',{"name":"extra","conclusion":"success","id":33,"head_branch":"main","event":"workflow_dispatch"}]'
readonly EXTRA_RED="[$CI_FULL,$CI_TAG"',{"name":"extra","conclusion":"failure","id":33,"head_branch":"main","event":"workflow_dispatch"}]'
# The jobs of each ci run. A full one: its tools jobs green on every runner, the desktop jobs and one package job green,
# and the jobs a full run skips by design listed once, unexpanded, as skipped. Then the shapes that must not count.
readonly FULL_JOBS='{"name":"test (ubuntu-24.04)","conclusion":"success"},{"name":"desktop tests and gates (ubuntu-24.04)","conclusion":"success"},{"name":"workflow rules","conclusion":"skipped"},{"name":"package (${{ matrix.rid }})","conclusion":"skipped"},{"name":"package-signed (linux-x64)","conclusion":"success"},{"name":"package-signed (win-x64)","conclusion":"success"},{"name":"install-acts","conclusion":"skipped"},{"name":"branded-browsers (${{ matrix.os }})","conclusion":"skipped"}'
readonly TOOLS_GREEN_ON_EVERY_RUNNER='{"name":"tools (ubuntu-24.04)","conclusion":"success"},{"name":"tools (windows-2025)","conclusion":"success"},{"name":"tools (macos-15)","conclusion":"success"}'
readonly TOOLS_RAN="[$FULL_JOBS,$TOOLS_GREEN_ON_EVERY_RUNNER]"
readonly TOOLS_GREEN="{\"11\":$TOOLS_RAN,\"12\":$TOOLS_RAN}"
readonly TOOLS_SKIPPED="{\"11\":[$FULL_JOBS"',{"name":"tools (${{ matrix.os }})","conclusion":"skipped"}]}'
readonly TOOLS_ONLY='{"11":[{"name":"test (${{ matrix.os }})","conclusion":"skipped"},{"name":"desktop tests and gates (${{ matrix.os }})","conclusion":"skipped"},{"name":"package (${{ matrix.rid }})","conclusion":"skipped"},{"name":"package-signed (${{ matrix.rid }})","conclusion":"skipped"},'"$TOOLS_GREEN_ON_EVERY_RUNNER]}"
readonly DESKTOP_SKIPPED='{"11":[{"name":"test (ubuntu-24.04)","conclusion":"success"},{"name":"desktop tests and gates (${{ matrix.os }})","conclusion":"skipped"},{"name":"package-signed (linux-x64)","conclusion":"success"},'"$TOOLS_GREEN_ON_EVERY_RUNNER]}"
readonly NOTHING_PACKAGED='{"11":[{"name":"test (ubuntu-24.04)","conclusion":"success"},{"name":"desktop tests and gates (ubuntu-24.04)","conclusion":"success"},{"name":"package (${{ matrix.rid }})","conclusion":"skipped"},{"name":"package-signed (${{ matrix.rid }})","conclusion":"skipped"},'"$TOOLS_GREEN_ON_EVERY_RUNNER]}"
readonly NO_PACKAGE_JOB='{"11":[{"name":"test (ubuntu-24.04)","conclusion":"success"},{"name":"desktop tests and gates (ubuntu-24.04)","conclusion":"success"},{"name":"workflow rules","conclusion":"skipped"},'"$TOOLS_GREEN_ON_EVERY_RUNNER]}"
readonly NO_DESKTOP_JOB='{"11":[{"name":"test (ubuntu-24.04)","conclusion":"success"},{"name":"package-signed (linux-x64)","conclusion":"success"},{"name":"workflow rules","conclusion":"skipped"},'"$TOOLS_GREEN_ON_EVERY_RUNNER]}"
JOBS="$TOOLS_GREEN"
PENDING=0

# The real definition with one more component, whose own workflow is extra.yml.
EXTRA_DEFINITION="$WORK/extra-definition.json"
jq '.components.extra = (.components.app | .workflow = ".github/workflows/extra.yml")' release-targets.json > "$EXTRA_DEFINITION"

echo "== the shapes a tag can arrive in"
run_case "ci-green"    ok "$GREEN"     "$SUBJECT" 0 "every required gate is green"
run_case "ci-absent"   ok "$CI_ABSENT" "$SUBJECT" 1 "no full successful ci run"
run_case "ci-red"      ok "$CI_RED"    "$SUBJECT" 1 "no full successful ci run"
run_case "ci-green-only-on-a-pr" ok "$CI_ONLY_ON_A_PR" "$SUBJECT" 1 "no full successful ci run"
run_case "ci-green-only-on-a-main-push" ok "$CI_ONLY_ON_A_MAIN_PUSH" "$SUBJECT" 1 "no full successful ci run"

echo "== a component with its own workflow is required from the definition"
KEYPASTE_RELEASE_DEFINITION="$EXTRA_DEFINITION"
run_case "extra-green"  ok "$EXTRA_GREEN" "$SUBJECT" 0 "every required gate is green"
run_case "extra-absent" ok "$GREEN"       "$SUBJECT" 1 "no full successful extra run"
run_case "extra-red"    ok "$EXTRA_RED"   "$SUBJECT" 1 "no full successful extra run"
KEYPASTE_RELEASE_DEFINITION=''

echo "== a reply that cannot be counted refuses rather than counting as zero"
run_case "api-fails"   api-fails   "$GREEN" "$SUBJECT" 1 "could not ask"
run_case "api-empty"   api-empty   "$GREEN" "$SUBJECT" 1 "refusing without a verified answer"
run_case "api-garbage" api-garbage "$GREEN" "$SUBJECT" 1 "refusing without a verified answer"

echo "== ci counts only with its real-tools jobs green and no other job skipped"
run_case "ci-scheduled-with-tools" ok "$SCHEDULED_GREEN" "$SUBJECT" 0 "every required gate is green"
JOBS="$TOOLS_SKIPPED"
run_case "ci-tools-skipped" ok "$GREEN" "$SUBJECT" 1 "dispatch ci.yml at this commit with -f tools=true"
JOBS="$TOOLS_ONLY"
run_case "ci-tools-only" ok "$GREEN" "$SUBJECT" 1 "dispatch ci.yml at this commit with -f tools=true"
JOBS="$DESKTOP_SKIPPED"
run_case "ci-desktop-skipped" ok "$GREEN" "$SUBJECT" 1 "dispatch ci.yml at this commit with -f tools=true"
JOBS="$NOTHING_PACKAGED"
run_case "ci-nothing-packaged" ok "$GREEN" "$SUBJECT" 1 "dispatch ci.yml at this commit with -f tools=true"
JOBS="$NO_PACKAGE_JOB"
run_case "ci-lists-no-package-job" ok "$GREEN" "$SUBJECT" 1 "dispatch ci.yml at this commit with -f tools=true"
JOBS="$NO_DESKTOP_JOB"
run_case "ci-lists-no-desktop-job" ok "$GREEN" "$SUBJECT" 1 "dispatch ci.yml at this commit with -f tools=true"
JOBS="$TOOLS_GREEN"
run_case "jobs-empty"   jobs-empty   "$GREEN" "$SUBJECT" 1 "refusing without a verified answer"
run_case "jobs-garbage" jobs-garbage "$GREEN" "$SUBJECT" 1 "refusing without a verified answer"

echo "== which ci run built this commit's packages on the tag"
run_case "run-id-resolved"    ok "$GREEN"      "$SUBJECT" 0 "run_id=22" --run-id ci "$SHA" refs/tags/v9.9.9
run_case "run-id-absent"      ok "$CI_ABSENT"  "$SUBJECT" 1 "a release cannot take packages from a run that did not happen" --run-id ci "$SHA" refs/tags/v9.9.9
run_case "run-id-not-at-the-ref" ok "$TAG_ON_MAIN" "$SUBJECT" 1 "a release cannot take packages from a run that did not happen" --run-id ci "$SHA" refs/tags/v9.9.9
run_case "run-id-ambiguous"   ok "$TAG_TWICE"  "$SUBJECT" 1 "must not choose between them" --run-id ci "$SHA" refs/tags/v9.9.9
run_case "run-id-from-a-pr"   ok "$TAG_ON_A_PR_NAMED_LIKE_THE_TAG" "$SUBJECT" 1 "a release cannot take packages from a run that did not happen" --run-id ci "$SHA" refs/tags/v9.9.9

echo "== the tag's own run is waited for, three polls apart here"
PENDING=2
run_case "wait-then-green"    ok "$GREEN"       "$SUBJECT" 0 "finished green after 3 poll(s)" --wait ci "$SHA" refs/tags/v9.9.9
PENDING=0
run_case "wait-still-going"   ok "$TAG_GOING"   "$SUBJECT" 1 "still going after 3 polls" --wait ci "$SHA" refs/tags/v9.9.9
run_case "wait-red"           ok "$TAG_RED"     "$SUBJECT" 1 "finished failure" --wait ci "$SHA" refs/tags/v9.9.9
run_case "wait-never-started" ok "$TAG_ON_MAIN" "$SUBJECT" 1 "appeared in 3 polls" --wait ci "$SHA" refs/tags/v9.9.9
run_case "wait-api-garbage"   api-garbage "$GREEN" "$SUBJECT" 1 "refusing without a verified answer" --wait ci "$SHA" refs/tags/v9.9.9

echo "== negative control"
WEAK="$WORK/weakened.sh"
# Deleting the one line that reads the definition leaves `echo ci` behind, which is exactly the
# guard's older required set. Asserted rather than assumed: a copy that still derived
# the set would make this control vacuous and the gate would pass while proving nothing.
sed '/jq -r --arg self/d' "$SUBJECT" > "$WEAK"
grep -q 'jq -r --arg self' "$WEAK" \
  && die "the weakened copy still derives the required set; the control would be vacuous"
KEYPASTE_RELEASE_DEFINITION="$EXTRA_DEFINITION"
run_case "weakened-accepts-extra-absent" ok "$GREEN" "$WEAK" 0 "every required gate is green"
KEYPASTE_RELEASE_DEFINITION=''
echo "  the weakened copy accepts a commit with no run of a component's own workflow, so reading the definition is what refuses it"
WITHOUT_TOOLS="$WORK/without-tools.sh"
# Deleting the one line that reads ci's jobs gives back the guard before ci's tools jobs were required; asserted as above.
sed '/green_tools_runs "/d' "$SUBJECT" > "$WITHOUT_TOOLS"
grep -qF 'green_tools_runs "' "$WITHOUT_TOOLS" \
  && die "the copy without the tools requirement still reads ci's jobs; the control would be vacuous"
JOBS="$TOOLS_SKIPPED"
run_case "without-tools-accepts-skipped" ok "$GREEN" "$WITHOUT_TOOLS" 0 "every required gate is green"
echo "  the copy without the tools requirement accepts a ci run that skipped them, so reading the jobs is what refuses it"

DECLARED="$(declared_cases)"
[ -n "$DECLARED" ] || die "no case lines found in $SELF; the count this gate checks itself against is derived from them"
[ "$cases_run" -eq "$DECLARED" ] || die "$cases_run cases ran, but $DECLARED are written in $SELF; a case is defined and not driven"
[ "$accepted" -eq 7 ] \
  || die "$accepted cases were accepted, expected exactly 7 (ci green, ci and extra green, the scheduled run with its tools, the resolved run id, the wait that ended green, and the two weakened controls)"

cat <<EOF
ok: $cases_run cases. One shape was accepted by the real script - every required gate green in a
    full run, ci's dispatched or scheduled with its tools jobs green and no job skipped but those a full
    run skips by design - and a commit with no green ci run, a ci run only a pull request or a push to main
    triggered, a ci run whose tools jobs were skipped, that ran only them, that skipped its desktop jobs,
    that packaged nothing or that lists no package or no desktop job, a component whose own workflow's run is absent or red, a failed call, and an
    empty or unparseable reply about the runs or a run's jobs all refused. Off the same reply it resolves
    which ci run built the tag's packages, and refuses when there is none, when the only green run belongs
    to the branch rather than the tag or to a pull request whose branch carries the tag's name, and
    when two green runs would have to be chosen between. It waits for the tag's own run until it finishes
    green, and refuses one still going at the last poll, one that failed, one that never appeared and an
    unparseable reply. The pre-R.0a shape, same fixture and same fake, accepts the commit whose component
    workflow never ran, and the shape before ci's tools jobs were required accepts the ci run whose tools
    jobs were skipped.
not proved here: that the guard step is reached on a tag, which only a tag shows; and that GitHub
    returns runs in the shape this fake does, which R.0c's first real tag observes.
EOF

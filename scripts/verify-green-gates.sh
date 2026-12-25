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
#   - the tag's own ci push run, green and whole, is accepted, and it is the ONLY shape that is;
#   - no other run at the commit stands in for it: a green push to main, a dispatch on main or at the tag, the
#     schedule or a pull request named like the tag, with no green tag run, refuses, as do two green tag runs;
#   - the tag's ci run counts only whole: one whose tools jobs were skipped or one failed, whose desktop jobs were
#     skipped or absent, that packaged unsigned or lists no package-signed job, that skipped scripts + workflows, or
#     where any other blocking job failed or was skipped refuses; a failed advisory job does not;
#   - only explicit deferral of the musl target permits its one Alpine job to skip, even on a candidate;
#   - the required set is read from release-targets.json, so a component with its own gate is
#     required at the tag without an edit here, and the release workflow never requires itself;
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
# NEGATIVE CONTROLS: the last phase runs copies of the script with one rule each taken back to an older shape, and
# requires each to ACCEPT what the real script refuses; a copy that refuses too would mean this gate proves nothing
# about that rule. Without the definition's required set, a commit whose own component workflow never ran; without
# reading the run's jobs, a tag run that skipped its tools; taking any run at the commit, a green dispatch.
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

# run_case <name> <scenario> <runs-json> <subject> <expect-rc> <expect-in-output> <subject's arguments>...
run_case() {
  local name="$1" scenario="$2" runs="$3" subject="$4" want_rc="$5" want_text="$6" rc=0
  shift 6
  local args=("$@")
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

# The tag's own ci push run, and beside it the runs at the same commit that are not a release's evidence.
readonly CI_TAG='{"name":"ci","conclusion":"success","id":22,"head_branch":"v9.9.9","event":"push"}'
readonly CI_MAIN='{"name":"ci","conclusion":"success","id":11,"head_branch":"main","event":"push"}'
readonly CI_DISPATCH='{"name":"ci","conclusion":"success","id":11,"head_branch":"main","event":"workflow_dispatch"}'
readonly GREEN="[$CI_MAIN,$CI_TAG]"
readonly CI_ABSENT='[]'
readonly TAG_RED="[$CI_MAIN"',{"name":"ci","conclusion":"failure","id":22,"head_branch":"v9.9.9","event":"push"}]'
readonly DISPATCH_ONLY="[$CI_DISPATCH]"
readonly DISPATCH_AT_THE_TAG='[{"name":"ci","conclusion":"success","id":22,"head_branch":"v9.9.9","event":"workflow_dispatch"}]'
readonly SCHEDULE_ONLY='[{"name":"ci","conclusion":"success","id":11,"head_branch":"main","event":"schedule"}]'
readonly MAIN_ONLY="[$CI_MAIN]"
# Two green ci runs at the tag, and one from a pull request whose branch carries the tag's name.
readonly TAG_TWICE="[$CI_TAG"',{"name":"ci","conclusion":"success","id":23,"head_branch":"v9.9.9","event":"push"}]'
readonly TAG_ON_A_PR_NAMED_LIKE_THE_TAG="[$CI_MAIN"',{"name":"ci","conclusion":"success","id":22,"head_branch":"v9.9.9","event":"pull_request"}]'
# The tag's ci run still going, as release.yml finds it when both start with the tag push.
readonly TAG_GOING="[$CI_MAIN"',{"name":"ci","status":"in_progress","conclusion":null,"id":22,"head_branch":"v9.9.9","event":"push"}]'
# A component with its own workflow beside ci: the extra fixture definition below declares it.
readonly EXTRA_GREEN="[$CI_MAIN,$CI_TAG"',{"name":"extra","conclusion":"success","id":33,"head_branch":"v9.9.9","event":"push"}]'
readonly EXTRA_RED="[$CI_MAIN,$CI_TAG"',{"name":"extra","conclusion":"failure","id":33,"head_branch":"v9.9.9","event":"push"}]'
readonly EXTRA_DISPATCHED="[$CI_MAIN,$CI_TAG"',{"name":"extra","conclusion":"success","id":33,"head_branch":"main","event":"workflow_dispatch"}]'

# The jobs of a whole tag run: every blocking job green on every runner, the tools, desktop and package-signed jobs among
# them, and the jobs a tag's run skips by design listed once, unexpanded, as skipped. Then the shapes that must not count.
readonly BLOCKING='{"name":"plan","conclusion":"success"},{"name":"scripts + workflows","conclusion":"success"},{"name":"test (ubuntu-24.04)","conclusion":"success"},{"name":"test (windows-2025)","conclusion":"success"},{"name":"aot publish (linux-x64)","conclusion":"success"},{"name":"aot publish and KeePassXC (linux-musl-x64)","conclusion":"success"},{"name":"ci ok","conclusion":"success"}'
readonly DESKTOP='{"name":"desktop tests and gates (ubuntu-24.04)","conclusion":"success"},{"name":"desktop tests of the drawn screens (ubuntu-24.04)","conclusion":"success"},{"name":"desktop tests, gates and clipboard markers (macos-15)","conclusion":"success"}'
readonly SIGNED='{"name":"package-signed (linux-x64)","conclusion":"success"},{"name":"package-signed (linux-arm64)","conclusion":"success"},{"name":"package-signed (win-x64)","conclusion":"success"},{"name":"package-signed (linux repository)","conclusion":"success"}'
readonly TOOLS='{"name":"tools (ubuntu-24.04)","conclusion":"success"},{"name":"tools (windows-2025)","conclusion":"success"},{"name":"tools (macos-15)","conclusion":"success"}'
# shellcheck disable=SC2016 # the fixtures hold workflow ${{ }} text literally
readonly SKIPPED_BY_DESIGN='{"name":"workflow rules","conclusion":"skipped"},{"name":"package (${{ matrix.rid }})","conclusion":"skipped"},{"name":"package (linux repository)","conclusion":"skipped"},{"name":"install-acts","conclusion":"skipped"},{"name":"branded-browsers (${{ matrix.os }})","conclusion":"skipped"},{"name":"advisory-report","conclusion":"skipped"}'
# shellcheck disable=SC2016 # the fixture holds workflow ${{ }} text literally
readonly WEEKLY_ONLY_SKIPPED='{"name":"cultures-full","conclusion":"skipped"},{"name":"scaled-tests (${{ matrix.os }})","conclusion":"skipped"}'
readonly WHOLE="$BLOCKING,$DESKTOP,$SIGNED,$TOOLS,$SKIPPED_BY_DESIGN"
# The jobs of run 22, the tag's, with run 11's whole, so a refusal can only come from which run is the evidence.
jobs_of_the_tag_run() { printf '{"11":[%s],"22":[%s]}' "$WHOLE" "$1"; }
WHOLE_RUN="$(jobs_of_the_tag_run "$WHOLE")"
# shellcheck disable=SC2016 # the fixture holds workflow ${{ }} text literally
TOOLS_SKIPPED="$(jobs_of_the_tag_run "$BLOCKING,$DESKTOP,$SIGNED,$SKIPPED_BY_DESIGN"',{"name":"tools (${{ matrix.os }})","conclusion":"skipped"}')"
TOOLS_ONE_FAILED="$(jobs_of_the_tag_run "$BLOCKING,$DESKTOP,$SIGNED,$SKIPPED_BY_DESIGN"',{"name":"tools (ubuntu-24.04)","conclusion":"success"},{"name":"tools (macos-15)","conclusion":"failure"}')"
# shellcheck disable=SC2016 # the fixture holds workflow ${{ }} text literally
DESKTOP_SKIPPED="$(jobs_of_the_tag_run "$BLOCKING,$SIGNED,$TOOLS,$SKIPPED_BY_DESIGN"',{"name":"desktop tests and gates (${{ matrix.os }})","conclusion":"skipped"}')"
DESKTOP_SCREENS_FAILED="$(jobs_of_the_tag_run "$BLOCKING,$SIGNED,$TOOLS,$SKIPPED_BY_DESIGN"',{"name":"desktop tests and gates (ubuntu-24.04)","conclusion":"success"},{"name":"desktop tests of the drawn screens (ubuntu-24.04)","conclusion":"failure"}')"
NO_DESKTOP_JOB="$(jobs_of_the_tag_run "$BLOCKING,$SIGNED,$TOOLS,$SKIPPED_BY_DESIGN")"
# shellcheck disable=SC2016 # the fixture holds workflow ${{ }} text literally
PACKAGED_UNSIGNED="$(jobs_of_the_tag_run "$BLOCKING,$DESKTOP,$TOOLS"',{"name":"package (linux-x64)","conclusion":"success"},{"name":"package-signed (${{ matrix.rid }})","conclusion":"skipped"},{"name":"workflow rules","conclusion":"skipped"}')"
NO_SIGNED_JOB="$(jobs_of_the_tag_run "$BLOCKING,$DESKTOP,$TOOLS,$SKIPPED_BY_DESIGN")"
CHECKS_SKIPPED="$(jobs_of_the_tag_run "$(printf '%s' "$WHOLE" | sed 's/"scripts + workflows","conclusion":"success"/"scripts + workflows","conclusion":"skipped"/')")"
A_BLOCKING_JOB_FAILED="$(jobs_of_the_tag_run "$WHOLE"',{"name":"backend, integration and compat (macos-15)","conclusion":"failure"}')"
WEEKLY_ONLY_JOBS_SKIPPED="$(jobs_of_the_tag_run "$WHOLE,$WEEKLY_ONLY_SKIPPED")"
PUSH_RUN_SKIPPED="$(jobs_of_the_tag_run "$WHOLE,$WEEKLY_ONLY_SKIPPED"',{"name":"push-run","conclusion":"skipped"}')"
PUSH_RUN_FAILED="$(jobs_of_the_tag_run "$WHOLE,$WEEKLY_ONLY_SKIPPED"',{"name":"push-run","conclusion":"failure"}')"
# shellcheck disable=SC2016 # the fixture holds workflow ${{ }} text literally
AN_UNKNOWN_JOB_SKIPPED="$(jobs_of_the_tag_run "$WHOLE,$WEEKLY_ONLY_SKIPPED"',{"name":"nightly-depth (${{ matrix.os }})","conclusion":"skipped"}')"
A_BLOCKING_JOB_SKIPPED="$(jobs_of_the_tag_run "$(printf '%s' "$WHOLE" | sed 's/"aot publish (linux-x64)","conclusion":"success"/"aot publish (linux-x64)","conclusion":"skipped"/')")"
# shellcheck disable=SC2016 # the fixture holds workflow ${{ }} text literally
ADVISORY_FAILED="$(jobs_of_the_tag_run "$BLOCKING,$DESKTOP,$SIGNED,$TOOLS"',{"name":"workflow rules","conclusion":"skipped"},{"name":"package (${{ matrix.rid }})","conclusion":"skipped"},{"name":"install-acts / install and acts (linux-x64)","conclusion":"failure"},{"name":"branded-browsers (macos-15)","conclusion":"failure"},{"name":"macos-card (macos-26)","conclusion":"failure"},{"name":"advisory-report","conclusion":"skipped"}')"
# The repository metadata's signed job skipped, as when a Linux package-signed job failed before it.
REPOSITORY_SKIPPED="$(jobs_of_the_tag_run "$(printf '%s' "$WHOLE" | sed 's/"package-signed (linux repository)","conclusion":"success"/"package-signed (linux repository)","conclusion":"skipped"/')")"
readonly WHOLE_RUN TOOLS_SKIPPED TOOLS_ONE_FAILED DESKTOP_SKIPPED DESKTOP_SCREENS_FAILED NO_DESKTOP_JOB PACKAGED_UNSIGNED REPOSITORY_SKIPPED \
  NO_SIGNED_JOB CHECKS_SKIPPED A_BLOCKING_JOB_FAILED WEEKLY_ONLY_JOBS_SKIPPED AN_UNKNOWN_JOB_SKIPPED \
  A_BLOCKING_JOB_SKIPPED ADVISORY_FAILED
JOBS="$WHOLE_RUN"
PENDING=0

# The real definition with one more component, whose own workflow is extra.yml.
EXTRA_DEFINITION="$WORK/extra-definition.json"
jq '.components.extra = (.components.app | .workflow = ".github/workflows/extra.yml")' release-targets.json > "$EXTRA_DEFINITION"

readonly REF=refs/tags/v9.9.9

echo "== only the tag's own push run is a release's evidence"
run_case "tag-run-green"       ok "$GREEN"     "$SUBJECT" 0 "every required gate is green" "$SHA" "$REF"
run_case "tag-run-absent"      ok "$CI_ABSENT" "$SUBJECT" 1 "no successful ci run at v9.9.9" "$SHA" "$REF"
run_case "tag-run-red"         ok "$TAG_RED"   "$SUBJECT" 1 "no successful ci run at v9.9.9" "$SHA" "$REF"
run_case "only-main-green"     ok "$MAIN_ONLY" "$SUBJECT" 1 "no successful ci run at v9.9.9" "$SHA" "$REF"
run_case "only-dispatch-green" ok "$DISPATCH_ONLY" "$SUBJECT" 1 "no successful ci run at v9.9.9" "$SHA" "$REF"
run_case "dispatch-at-the-tag" ok "$DISPATCH_AT_THE_TAG" "$SUBJECT" 1 "no successful ci run at v9.9.9" "$SHA" "$REF"
run_case "only-schedule-green" ok "$SCHEDULE_ONLY" "$SUBJECT" 1 "no successful ci run at v9.9.9" "$SHA" "$REF"
run_case "only-a-pr-named-like-the-tag" ok "$TAG_ON_A_PR_NAMED_LIKE_THE_TAG" "$SUBJECT" 1 "no successful ci run at v9.9.9" "$SHA" "$REF"
run_case "tag-run-twice"       ok "$TAG_TWICE" "$SUBJECT" 1 "must not choose between them" "$SHA" "$REF"
run_case "not-a-tag"           ok "$GREEN"     "$SUBJECT" 1 "is not a tag" "$SHA" refs/heads/main

echo "== a component with its own workflow is required from the definition, at the tag"
KEYPASTE_RELEASE_DEFINITION="$EXTRA_DEFINITION"
run_case "extra-green"      ok "$EXTRA_GREEN"      "$SUBJECT" 0 "every required gate is green" "$SHA" "$REF"
run_case "extra-absent"     ok "$GREEN"            "$SUBJECT" 1 "no successful extra run" "$SHA" "$REF"
run_case "extra-red"        ok "$EXTRA_RED"        "$SUBJECT" 1 "no successful extra run" "$SHA" "$REF"
run_case "extra-dispatched" ok "$EXTRA_DISPATCHED" "$SUBJECT" 1 "no successful extra run" "$SHA" "$REF"
KEYPASTE_RELEASE_DEFINITION=''

echo "== a reply that cannot be counted refuses rather than counting as zero"
run_case "api-fails"   api-fails   "$GREEN" "$SUBJECT" 1 "could not ask" "$SHA" "$REF"
run_case "api-empty"   api-empty   "$GREEN" "$SUBJECT" 1 "refusing without a verified answer" "$SHA" "$REF"
run_case "api-garbage" api-garbage "$GREEN" "$SUBJECT" 1 "refusing without a verified answer" "$SHA" "$REF"

echo "== the tag's ci run counts only whole"
JOBS="$TOOLS_SKIPPED"
run_case "tools-skipped"        ok "$GREEN" "$SUBJECT" 1 "its tools jobs did not all run and pass" "$SHA" "$REF"
JOBS="$TOOLS_ONE_FAILED"
run_case "tools-one-failed"     ok "$GREEN" "$SUBJECT" 1 "its tools jobs did not all run and pass" "$SHA" "$REF"
JOBS="$DESKTOP_SKIPPED"
run_case "desktop-skipped"      ok "$GREEN" "$SUBJECT" 1 "its desktop jobs did not all run and pass" "$SHA" "$REF"
JOBS="$DESKTOP_SCREENS_FAILED"
run_case "screens-failed"       ok "$GREEN" "$SUBJECT" 1 "its desktop jobs did not all run and pass" "$SHA" "$REF"
JOBS="$NO_DESKTOP_JOB"
run_case "lists-no-desktop-job" ok "$GREEN" "$SUBJECT" 1 "its desktop jobs did not all run and pass" "$SHA" "$REF"
JOBS="$PACKAGED_UNSIGNED"
run_case "packaged-unsigned"    ok "$GREEN" "$SUBJECT" 1 "its package-signed jobs did not all run and pass" "$SHA" "$REF"
JOBS="$REPOSITORY_SKIPPED"
run_case "repository-metadata-skipped" ok "$GREEN" "$SUBJECT" 1 "its package-signed jobs did not all run and pass" "$SHA" "$REF"
JOBS="$NO_SIGNED_JOB"
run_case "lists-no-package-signed-job" ok "$GREEN" "$SUBJECT" 1 "its package-signed jobs did not all run and pass" "$SHA" "$REF"
JOBS="$CHECKS_SKIPPED"
run_case "checks-skipped"       ok "$GREEN" "$SUBJECT" 1 "its scripts + workflows job did not pass" "$SHA" "$REF"
JOBS="$A_BLOCKING_JOB_FAILED"
run_case "a-blocking-job-failed" ok "$GREEN" "$SUBJECT" 1 "backend, integration and compat (macos-15) ended failure" "$SHA" "$REF"
JOBS="$WEEKLY_ONLY_JOBS_SKIPPED"
run_case "weekly-only-jobs-skipped" ok "$GREEN" "$SUBJECT" 0 "every required gate is green" "$SHA" "$REF"
JOBS="$PUSH_RUN_SKIPPED"
run_case "push-run-skipped" ok "$GREEN" "$SUBJECT" 0 "every required gate is green" "$SHA" "$REF"
JOBS="$PUSH_RUN_FAILED"
run_case "push-run-failed" ok "$GREEN" "$SUBJECT" 1 "push-run ended failure" "$SHA" "$REF"
JOBS="$AN_UNKNOWN_JOB_SKIPPED"
run_case "an-unknown-job-skipped" ok "$GREEN" "$SUBJECT" 1 "nightly-depth (\${{ matrix.os }}) ended skipped" "$SHA" "$REF"
JOBS="$A_BLOCKING_JOB_SKIPPED"
run_case "a-blocking-job-skipped" ok "$GREEN" "$SUBJECT" 1 "aot publish (linux-x64) ended skipped" "$SHA" "$REF"
JOBS="$ADVISORY_FAILED"
run_case "advisory-jobs-failed" ok "$GREEN" "$SUBJECT" 0 "every required gate is green" "$SHA" "$REF"
JOBS="$WHOLE_RUN"
run_case "jobs-empty"   jobs-empty   "$GREEN" "$SUBJECT" 1 "refusing without a verified answer" "$SHA" "$REF"
run_case "jobs-garbage" jobs-garbage "$GREEN" "$SUBJECT" 1 "refusing without a verified answer" "$SHA" "$REF"

echo "== the Alpine check can skip only when the CLI definition defers this target"
readonly ALPINE="aot publish and KeePassXC (linux-musl-x64)"
# Change only run 22, leaving a successful Alpine job on main at the same commit.
musl_jobs() {
  jq -c '.["22"] |= map(if .name == "'"$ALPINE"'" then ('"$1"') else . end)' <<< "$WHOLE_RUN" | tr -d '\r'
}
MUSL_SKIPPED="$(musl_jobs '.conclusion = "skipped"')"
MUSL_FAILED="$(musl_jobs '.conclusion = "failure"')"
MUSL_ABSENT="$(musl_jobs 'empty')"
KEYPASTE_RELEASE_DEFINITION="$WORK/enabled.json"
jq '(.components.cli.targets[] | select(.rid == "linux-musl-x64")).publish = "release"' release-targets.json > "$KEYPASTE_RELEASE_DEFINITION"
JOBS="$MUSL_ABSENT"
run_case "alpine-missing" ok "$GREEN" "$SUBJECT" 1 "expected exactly one linux-musl-x64 job" "$SHA" "$REF"
JOBS="$(musl_jobs '., .')"
run_case "alpine-duplicate" ok "$GREEN" "$SUBJECT" 1 "expected exactly one linux-musl-x64 job" "$SHA" "$REF"
JOBS="$MUSL_FAILED"
run_case "alpine-failed" ok "$GREEN" "$SUBJECT" 1 "$ALPINE ended failure" "$SHA" "$REF"
JOBS="$MUSL_SKIPPED"
run_case "alpine-skipped" ok "$GREEN" "$SUBJECT" 1 "$ALPINE ended skipped" "$SHA" "$REF"
run_case "alpine-skipped-on-candidate" ok "${GREEN/v9.9.9/v9.9.9-rc.1}" "$SUBJECT" 1 "$ALPINE ended skipped" "$SHA" "$REF-rc.1"
KEYPASTE_RELEASE_DEFINITION="$WORK/default.json"
jq 'del(.components.cli.targets[] | select(.rid == "linux-musl-x64") | .publish)' "$WORK/enabled.json" > "$KEYPASTE_RELEASE_DEFINITION"
run_case "alpine-no-publish-field" ok "$GREEN" "$SUBJECT" 1 "$ALPINE ended skipped" "$SHA" "$REF"
KEYPASTE_RELEASE_DEFINITION="$WORK/absent.json"
jq 'del(.components.cli.targets[] | select(.rid == "linux-musl-x64"))' "$WORK/enabled.json" > "$KEYPASTE_RELEASE_DEFINITION"
run_case "alpine-not-declared" ok "$GREEN" "$SUBJECT" 1 "$ALPINE ended skipped" "$SHA" "$REF"
KEYPASTE_RELEASE_DEFINITION="$WORK/other-deferred.json"
jq '(.components.cli.targets[] | select(.rid == "linux-arm64")).publish = "none"' "$WORK/enabled.json" > "$KEYPASTE_RELEASE_DEFINITION"
run_case "alpine-other-target-deferred" ok "$GREEN" "$SUBJECT" 1 "$ALPINE ended skipped" "$SHA" "$REF"
KEYPASTE_RELEASE_DEFINITION="$WORK/duplicate.json"
jq '.components.cli.targets += [.components.cli.targets[] | select(.rid == "linux-musl-x64") | .publish = "none"]' "$WORK/enabled.json" > "$KEYPASTE_RELEASE_DEFINITION"
run_case "alpine-duplicate-target" ok "$GREEN" "$SUBJECT" 1 "duplicate linux-musl-x64 target" "$SHA" "$REF"
KEYPASTE_RELEASE_DEFINITION="$WORK/deferred.json"
jq '(.components.cli.targets[] | select(.rid == "linux-musl-x64")).publish = "none"' "$WORK/enabled.json" > "$KEYPASTE_RELEASE_DEFINITION"
run_case "alpine-deferred" ok "$GREEN" "$SUBJECT" 0 "every required gate is green" "$SHA" "$REF"
JOBS="$MUSL_FAILED"
run_case "alpine-deferred-failed" ok "$GREEN" "$SUBJECT" 1 "$ALPINE ended failure" "$SHA" "$REF"
JOBS="$MUSL_ABSENT"
run_case "alpine-deferred-missing" ok "$GREEN" "$SUBJECT" 1 "expected exactly one linux-musl-x64 job" "$SHA" "$REF"
JOBS="$(jq -c '.["22"] += [{name:"aot publish and KeePassXC (linux-musl-arm64)",conclusion:"skipped"}]' <<< "$MUSL_SKIPPED")"
run_case "alpine-deferred-unknown-skip" ok "$GREEN" "$SUBJECT" 1 "aot publish and KeePassXC (linux-musl-arm64) ended skipped" "$SHA" "$REF"
JOBS="$(jq -c '(.["22"][] | select(.name == "aot publish (linux-x64)")).conclusion = "skipped"' <<< "$MUSL_SKIPPED")"
run_case "alpine-deferred-glibc-skipped" ok "$GREEN" "$SUBJECT" 1 "aot publish (linux-x64) ended skipped" "$SHA" "$REF"
KEYPASTE_RELEASE_DEFINITION=''
JOBS="$WHOLE_RUN"

echo "== which ci run built this commit's packages on the tag"
run_case "run-id-resolved"       ok "$GREEN"     "$SUBJECT" 0 "run_id=22" --run-id ci "$SHA" "$REF"
run_case "run-id-absent"         ok "$CI_ABSENT" "$SUBJECT" 1 "a release cannot take its evidence or its packages from a run that did not happen" --run-id ci "$SHA" "$REF"
run_case "run-id-not-at-the-tag" ok "$MAIN_ONLY" "$SUBJECT" 1 "a release cannot take its evidence or its packages from a run that did not happen" --run-id ci "$SHA" "$REF"
run_case "run-id-dispatch-at-the-tag" ok "$DISPATCH_AT_THE_TAG" "$SUBJECT" 1 "a release cannot take its evidence or its packages from a run that did not happen" --run-id ci "$SHA" "$REF"
run_case "run-id-ambiguous"      ok "$TAG_TWICE" "$SUBJECT" 1 "must not choose between them" --run-id ci "$SHA" "$REF"
run_case "run-id-from-a-pr"      ok "$TAG_ON_A_PR_NAMED_LIKE_THE_TAG" "$SUBJECT" 1 "a release cannot take its evidence or its packages from a run that did not happen" --run-id ci "$SHA" "$REF"

echo "== the tag's own run is waited for, three polls apart here"
PENDING=2
run_case "wait-then-green"    ok "$GREEN"       "$SUBJECT" 0 "finished green after 3 poll(s)" --wait ci "$SHA" "$REF"
PENDING=0
run_case "wait-still-going"   ok "$TAG_GOING"   "$SUBJECT" 1 "still going after 3 polls" --wait ci "$SHA" "$REF"
run_case "wait-red"           ok "$TAG_RED"     "$SUBJECT" 1 "finished failure" --wait ci "$SHA" "$REF"
run_case "wait-never-started" ok "$MAIN_ONLY"   "$SUBJECT" 1 "appeared in 3 polls" --wait ci "$SHA" "$REF"
run_case "wait-api-fails"     api-fails   "$GREEN" "$SUBJECT" 1 "could not ask" --wait ci "$SHA" "$REF"
run_case "wait-api-garbage"   api-garbage "$GREEN" "$SUBJECT" 1 "refusing without a verified answer" --wait ci "$SHA" "$REF"

echo "== negative controls"
WEAK="$WORK/weakened.sh"
# Deleting the one line that reads the definition leaves `echo ci` behind, which is exactly the
# guard's older required set. Asserted rather than assumed: a copy that still derived
# the set would make this control vacuous and the gate would pass while proving nothing.
sed '/jq -r --arg self/d' "$SUBJECT" > "$WEAK"
grep -q 'jq -r --arg self' "$WEAK" \
  && die "the weakened copy still derives the required set; the control would be vacuous"
KEYPASTE_RELEASE_DEFINITION="$EXTRA_DEFINITION"
run_case "weakened-accepts-extra-absent" ok "$GREEN" "$WEAK" 0 "every required gate is green" "$SHA" "$REF"
KEYPASTE_RELEASE_DEFINITION=''
echo "  the weakened copy accepts a commit with no run of a component's own workflow, so reading the definition is what refuses it"
WITHOUT_JOBS="$WORK/without-jobs.sh"
# Deleting the one line that reads the run's jobs gives back the guard before they were read; asserted as above.
sed '/ci_run_is_whole "/d' "$SUBJECT" > "$WITHOUT_JOBS"
grep -qF 'ci_run_is_whole "' "$WITHOUT_JOBS" \
  && die "the copy without the jobs check still reads the run's jobs; the control would be vacuous"
JOBS="$TOOLS_SKIPPED"
run_case "without-jobs-accepts-tools-skipped" ok "$GREEN" "$WITHOUT_JOBS" 0 "every required gate is green" "$SHA" "$REF"
JOBS="$WHOLE_RUN"
echo "  the copy without the jobs check accepts a tag run that skipped its tools jobs, so reading the jobs is what refuses it"
ANY_RUN="$WORK/any-run.sh"
# Widening the one line that says which runs are evidence to the older shape, any run at the commit but a pull request's.
sed 's/^readonly AT_THE_TAG=.*/readonly AT_THE_TAG='"'"'def at_the_tag: .event != "pull_request";'"'"'/' "$SUBJECT" > "$ANY_RUN"
# shellcheck disable=SC2016 # the text searched for is a jq expression
grep -qF '.event == "push" and .head_branch == $tag' "$ANY_RUN" \
  && die "the widened copy still takes only the tag's push run; the control would be vacuous"
run_case "any-run-accepts-a-dispatch" ok "$DISPATCH_ONLY" "$ANY_RUN" 0 "every required gate is green" "$SHA" "$REF"
echo "  the widened copy accepts a green dispatch with no tag run, so taking only the tag's push run is what refuses it"

DECLARED="$(declared_cases)"
[ -n "$DECLARED" ] || die "no case lines found in $SELF; the count this gate checks itself against is derived from them"
[ "$cases_run" -eq "$DECLARED" ] || die "$cases_run cases ran, but $DECLARED are written in $SELF; a case is defined and not driven"
[ "$accepted" -eq 11 ] \
  || die "$accepted cases were accepted, expected exactly 11 (the tag run green, the Alpine job explicitly deferred, ci and extra green at the tag, the tag run whose weekly-only jobs were skipped, the tag run whose push-run was skipped, the tag run whose advisory jobs failed, the resolved run id, the wait that ended green, and the three weakened controls)"

cat <<EOF
ok: $cases_run cases. One shape was accepted by the real script - each required workflow's own push run
    at the tag green, ci's whole: its tools, desktop, package-signed and scripts + workflows jobs all
    green, one Alpine job when declared, and every other job green, skipped by design or advisory. A missing, red or doubled tag run, a
    green run on main, a dispatch (on main or at the tag), the schedule or a pull request named like the tag
    with no tag run, a ref that is not a tag, a tag run whose tools jobs were skipped or one failed, whose
    desktop jobs were skipped or absent, that packaged unsigned or lists no package-signed job, that
    skipped scripts + workflows, or where a blocking job failed or was skipped, a component whose own run
    at the tag is absent, red or only dispatched, a failed call, and an empty or unparseable reply about
    the runs or a run's jobs all refused. Off the same reply it resolves which ci run built the tag's
    packages, and refuses when there is none, when only a branch, a dispatch or a pull request ran, and
    when two green runs would have to be chosen between. It waits for the tag's own run until it finishes
    green, and refuses one still going at the last poll, one that failed, one that never appeared, a
    failed call and an unparseable reply. Same fixture and same fake: the pre-R.0a shape accepts the commit
    whose component workflow never ran, the shape before the run's jobs were read accepts a tag run that
    skipped its tools, and the shape that took any run at the commit accepts a green dispatch.
not proved here: that the guard step is reached on a tag, which only a tag shows; and that GitHub
    returns runs in the shape this fake does, which the first release-candidate tag observes.
EOF

#!/usr/bin/env bash
# Refuses a release whose tag's own gate runs are not green and whole, and does it somewhere a fixture can reach.
#
# The decision lives here rather than in release.yml's guard because a step
# body is only reachable by the event that runs it, and this one runs on `if: ref_type == 'tag'`.
# A check that only a real tag can execute is a check nobody has watched fail. The release destination
# guard once fell open for two releases exactly that way, and the repair was to move the
# decision into a script and drive it with a fake `aws`. This is the same move with a fake `gh`.
#
# THE EVIDENCE IS THE TAG'S OWN PUSH RUN. Pushing a `v*` tag starts ci.yml at the tag, and that run plans everything,
# runs the real-tools jobs and signs and attests the packages release.yml publishes. It, and only it, is a release's
# evidence: a green dispatch, schedule or branch push at the same commit is another run, whose packages the release
# does not take, so none of them counts. One run that is both the verdict and the packages' origin leaves nothing to
# match between two runs.
#
# WHAT IT DECIDES. release-targets.json advertises seven targets across two components, and three
# of them are checked by ci.yml's desktop and package jobs alone. A guard that counts a ci run
# whose desktop jobs were skipped lets a tag publish while the desktop gate never ran, which makes
# "every advertised target has a matching check" false rather than incomplete.
#
# WHICH WORKFLOWS ARE REQUIRED is read from the definition, not written out here: every component's
# workflow except the release workflow itself, plus `ci`. Self-exclusion is the point - requiring a
# green release.yml at the commit a release is running on cannot ever be satisfied. Add a component
# with its own gate and this starts requiring its run at the tag without an edit.
#
# A RED RUN AND AN ABSENT RUN ARE THE SAME ANSWER, deliberately. The query asks for successful runs,
# so a failed one simply is not in the reply, and no count can tell "it failed" from "it never ran".
# Both mean the same thing to a release and both refuse. Two green runs at the tag refuse too: a release must
# not choose between them.
#
# THE TAG'S CI RUN COUNTS ONLY WHOLE. Its jobs are read, and it counts only when it lists `tools (...)`, `desktop
# tests ...` and `package-signed (...)` jobs and every one of them succeeded, `scripts + workflows` succeeded, and
# every other job succeeded or is one a tag's run skips or may fail by design: `workflow rules`, which runs only when
# no backend job does; the unsigned `package`, which a tag replaces with package-signed; `advisory-report`, which
# runs on main only; `cultures-full` and `scaled-tests (...)`, which run on the weekly schedule only; `push-run`, which
# runs only on a release branch's pull request; and the advisory
# `install-acts` and `branded-browsers`, which a tag's run skips, and `macos-card`, which it runs. A matrix job its condition skipped is listed once,
# with its name unexpanded and its conclusion skipped. release.yml's guard leaves most release selftests to this run's
# `scripts + workflows`, so that job is named rather than left to the rest.
#
# A declared linux-musl-x64 target needs exactly one Alpine job. Only its explicit deferral permits that job to skip.
#
# A TAG'S OWN RUN IS WAITED FOR, NOT READ EARLY. release.yml starts with the tag push, as ci.yml's run at the
# tag does, and asked at once the guard found that run still going and refused, so every tag needed a release
# re-run. --wait polls the workflow's push runs at the tag until each has finished, and refuses when none
# of them succeeded, when none appeared, or when one is still going after the last poll; the guard calls it
# before either question below.
#
# Usage:
#   require-green-gates.sh <sha> <tag-ref>                   # every required workflow's run at the tag is green and whole
#   require-green-gates.sh --run-id <workflow> <sha> <tag-ref>   # prints run_id=<n> for that workflow's run at the tag
#   require-green-gates.sh --wait <workflow> <sha> <tag-ref>     # returns once that workflow's run at the tag finished green
#
# <tag-ref> is refs/tags/v<version>. --run-id answers a second question off the same reply: WHICH run built the
# commit being released, so release.yml takes that run's packages rather than rebuilding them. It is the run the
# first form judged, found by the same filter.
#
# Environment:
#   GITHUB_REPOSITORY        owner/name to ask about        (required)
#   KEYPASTE_RELEASE_DEFINITION   definition to read        (default: release-targets.json)
#   KEYPASTE_RELEASE_WORKFLOW     this workflow's path      (default: .github/workflows/release.yml)
#   KEYPASTE_GATES_WAIT_POLLS     --wait's polls before it refuses   (default: 80)
#   KEYPASTE_GATES_WAIT_SECONDS   seconds between them               (default: 30, so 40 minutes in all)
set -euo pipefail

readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-release-targets.json}"
readonly SELF="${KEYPASTE_RELEASE_WORKFLOW:-.github/workflows/release.yml}"
readonly WAIT_POLLS="${KEYPASTE_GATES_WAIT_POLLS:-80}"
readonly WAIT_SECONDS="${KEYPASTE_GATES_WAIT_SECONDS:-30}"

die() { echo "::error::$*" >&2; exit 1; }

# Windows jq writes CRLF, and a CR riding on a run ID reads as "not a run ID" - the same strip
# require-release-assets.sh applies at every call it makes.
CR="$(printf '\r')"

MODE=gates
WANT_WORKFLOW=""
usage="usage: require-green-gates.sh [--run-id|--wait <workflow>] <sha> <tag-ref>"
case "${1:-}" in
  --run-id | --wait)
    MODE="${1#--}"
    WANT_WORKFLOW="${2:-}"
    shift 2 || die "$usage"
    [ -n "$WANT_WORKFLOW" ] || die "$usage"
    ;;
esac

SHA="${1:-}"
REF="${2:-}"
[ -n "$SHA" ] && [ -n "$REF" ] || die "$usage"
case "$REF" in
  refs/tags/?*) TAG="${REF#refs/tags/}" ;;
  *) die "$REF is not a tag; a release's evidence is its tag's own run" ;;
esac
[ -n "${GITHUB_REPOSITORY:-}" ] || die "GITHUB_REPOSITORY is not set; nothing to ask about"
[ -f "$DEFINITION" ] || die "no release definition at $DEFINITION"
command -v jq >/dev/null 2>&1 || die "no jq; this gate reads a JSON reply and cannot run without it"
command -v gh >/dev/null 2>&1 || die "no gh; this gate asks the API and cannot run without it"

# Which runs are the tag's evidence, on ONE line, so the negative control in verify-green-gates.sh can widen exactly
# this to the guard's older shape, which also counted a dispatch, the schedule or a branch push at the commit.
# A pull request's head_branch is its source branch, which may carry the tag's name, so its event rules it out.
# shellcheck disable=SC2016 # a jq definition, which names its own $tag
readonly AT_THE_TAG='def at_the_tag: .event == "push" and .head_branch == $tag;'

# ci is the shared gate every component depends on and is named here because no component owns it.
# Everything else comes out of the definition, on ONE line, so the negative control in
# verify-green-gates.sh can delete exactly that line and get the pre-R.0a shape back rather
# than a syntax error. A control that cannot reproduce the old behaviour proves nothing.
required_workflows() {
  {
    echo ci
    jq -r --arg self "$SELF" '.components[] | select(.workflow != $self) | .workflow' "$DEFINITION" | sed -E 's#.*/##; s#\.ya?ml$##'
  } | sort -u
}

# The runs the API holds for $SHA, all of them or with "&status=success" as $1; dies rather than answer from nothing.
runs_for_sha() {
  local reply
  reply="$(gh api "repos/$GITHUB_REPOSITORY/actions/runs?head_sha=$SHA&per_page=100$1" 2>/dev/null)" \
    || die "could not ask $GITHUB_REPOSITORY which runs exist for $SHA"
  [ -n "$reply" ] || die "the API returned nothing about $SHA; refusing without a verified answer"
  printf '%s' "$reply"
}

# The runs of workflow $2 in reply $1 that ran at the tag, passed through jq filter $3; dies on a reply it cannot read.
at_the_tag() {
  local out
  out="$(printf '%s' "$1" | jq -r --arg wf "$2" --arg tag "$TAG" "$AT_THE_TAG"'
    .workflow_runs
    | if type == "array" then .[] else error("no workflow_runs") end
    | select(.name == $wf and at_the_tag)
    | '"$3" 2>/dev/null)" \
    || die "could not read which $2 runs exist for $SHA; refusing without a verified answer"
  printf '%s' "$out" | tr -d "$CR"
}

wait_for_tag_runs() {
  local poll=1 reply states
  case "$WAIT_POLLS" in '' | 0 | *[!0-9]*) die "KEYPASTE_GATES_WAIT_POLLS is '$WAIT_POLLS', not a number of polls" ;; esac
  case "$WAIT_SECONDS" in '' | *[!0-9]*) die "KEYPASTE_GATES_WAIT_SECONDS is '$WAIT_SECONDS', not a number of seconds" ;; esac
  while :; do
    reply="$(runs_for_sha '')" || exit 1
    states="$(at_the_tag "$reply" "$WANT_WORKFLOW" '"\(.status) \(.conclusion // "none")"')" || exit 1
    if [ -n "$states" ] && ! grep -qv '^completed ' <<< "$states"; then
      grep -qx 'completed success' <<< "$states" \
        || die "$WANT_WORKFLOW's run at $TAG for $SHA finished $(cut -d' ' -f2 <<< "$states" | sort -u | tr '\n' ' ')- a tag must not ship a commit its gates have not passed"
      echo "  ok  $WANT_WORKFLOW's run at $TAG finished green after $poll poll(s)"
      return 0
    fi
    if [ "$poll" -ge "$WAIT_POLLS" ]; then
      [ -n "$states" ] || die "no $WANT_WORKFLOW run at $TAG for $SHA appeared in $WAIT_POLLS polls ${WAIT_SECONDS}s apart; refusing without the run a release takes its packages from"
      die "$WANT_WORKFLOW's run at $TAG for $SHA is still going after $WAIT_POLLS polls ${WAIT_SECONDS}s apart; re-run this release once it has finished"
    fi
    poll=$((poll + 1))
    sleep "$WAIT_SECONDS"
  done
}

if [ "$MODE" = wait ]; then
  wait_for_tag_runs
  exit 0
fi

runs="$(runs_for_sha '&status=success')" || exit 1

# The one successful run of workflow $1 at the tag, as "run_id=<n>"; otherwise an error, and status 1.
tag_run_id() {
  local ids id n=0
  ids="$(at_the_tag "$runs" "$1" '.id')" || exit 1
  for id in $ids; do
    case "$id" in *[!0-9]*) die "the API named a $1 run that is not a run ID; refusing without a verified answer" ;; esac
    n=$((n + 1))
  done
  if [ "$n" -eq 0 ]; then
    echo "::error::no successful $1 run at $TAG for $SHA - a release cannot take its evidence or its packages from a run that did not happen" >&2
    return 1
  fi
  if [ "$n" -gt 1 ]; then
    echo "::error::$n successful $1 runs at $TAG for $SHA; a release must not choose between them" >&2
    return 1
  fi
  echo "run_id=$ids"
}

if [ "$MODE" = run-id ]; then
  tag_run_id "$WANT_WORKFLOW" || exit 1
  exit 0
fi

# Whether ci run $1 is whole, as the header says; each missing part is named, and an unreadable reply refuses.
ci_run_is_whole() {
  local jobs gaps
  jobs="$(gh api "repos/$GITHUB_REPOSITORY/actions/runs/$1/jobs?per_page=100" 2>/dev/null)" \
    || die "could not ask $GITHUB_REPOSITORY which jobs ci run $1 ran"
  gaps="$(printf '%s' "$jobs" | jq -r --slurpfile definition "$DEFINITION" '
    def alpine: .name == "aot publish and KeePassXC (linux-musl-x64)";
    def all_green(f): [.[] | select(f)] | length > 0 and all(.conclusion == "success");
    def kept: .name | test("^(tools \\(|desktop tests|package-signed \\(|scripts \\+ workflows$)");
    def skipped_by_design: .conclusion == "skipped" and (.name | test("^(workflow rules|package \\(.*\\)|advisory-report|cultures-full|scaled-tests \\(.*\\)|push-run)$"));
    def advisory: .name | test("^(install-acts|branded-browsers|macos-card)( |$)");
    [$definition[].components.cli.targets[] | select(.rid == "linux-musl-x64")] as $musl
    | ($musl | length == 1 and .[0].publish == "none") as $deferred
    | .jobs
    | if type == "array" and length > 0 then . else error("no jobs") end
    | [ (if all_green(.name | startswith("tools (")) then empty else "its tools jobs did not all run and pass" end),
        (if all_green(.name | startswith("desktop tests")) then empty else "its desktop jobs did not all run and pass" end),
        (if all_green(.name | startswith("package-signed (")) then empty else "its package-signed jobs did not all run and pass" end),
        (if all_green(.name == "scripts + workflows") then empty else "its scripts + workflows job did not pass" end),
        (if ($musl | length) > 1 then "duplicate linux-musl-x64 target"
         elif ($musl | length) == 1 and ([.[] | select(alpine)] | length) != 1
         then "expected exactly one linux-musl-x64 job" else empty end),
        (.[] | select((kept or skipped_by_design or advisory or .conclusion == "success"
                       or ($deferred and alpine and .conclusion == "skipped")) | not) | "\(.name) ended \(.conclusion // "unfinished")") ]
    | if length == 0 then "whole" else .[] end' 2>/dev/null | tr -d "$CR" || true)"
  [ -n "$gaps" ] || die "could not read the jobs of ci run $1; refusing without a verified answer"
  [ "$gaps" != whole ] || return 0
  while IFS= read -r gap; do echo "::error::ci run $1 at $TAG: $gap" >&2; done <<< "$gaps"
  return 1
}

required="$(required_workflows | tr '\n' ' ')"
missing=0
for wf in $required; do
  if ! id="$(tag_run_id "$wf")"; then missing=1; continue; fi
  id="${id#run_id=}"
  # One line, so the second negative control in verify-green-gates.sh can delete it and get the shape before the run's jobs were read.
  if [ "$wf" = ci ] && ! ci_run_is_whole "$id"; then missing=1; continue; fi
  echo "  ok  $wf: run $id at $TAG is green for $SHA"
done

if [ "$missing" -ne 0 ]; then
  echo "::error::if a runner failed the tag's run, re-run its failed jobs and then this release's; if a check failed, fix it on main and cut a new tag" >&2
  die "refusing to release $SHA"
fi
echo "every required gate is green at $TAG for $SHA: $required"

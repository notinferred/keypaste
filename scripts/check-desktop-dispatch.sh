#!/usr/bin/env bash
# Refuses a dispatch of install-desktop.yml or upgrade-desktop.yml whose inputs are wrong, and prints its version.
#
# The workflows run this in a first Linux job, so a wrong input fails before any runner builds or installs.
#
# What it refuses:
#   - a release check with no version, or one that is not a published, attested CLI/MCP release in the
#     definition at the dispatched commit, since every leg downloads and verifies that release;
#   - a rehearsal that names a tag or a version, since it takes its packages and CLI/MCP from a branch build;
#   - an install whose ci run ID is not a number;
#   - a dev install whose ci run is not a successful ci.yml run, and a rehearsal's that did not build this commit,
#     unless the ci run is the calling run itself, which is still going.
#
# Usage:
#   check-desktop-dispatch.sh upgrade <rehearsal> <cli_version>
#   check-desktop-dispatch.sh install <rehearsal> <dev> <tag> <ci_run_id>
#   check-desktop-dispatch.sh --selftest    # fake gh and definition; no network, no credential
#
# <rehearsal> and <dev> are true or false. Prints version=<version> for $GITHUB_OUTPUT, empty for a rehearsal.
#
# Environment:
#   KEYPASTE_RELEASE_DEFINITION  the definition to read (default: release-targets.json)
#   GITHUB_REPOSITORY, GITHUB_RUN_ID, GITHUB_SHA  the dispatched run
#   GH_TOKEN                     read access to this repository's workflow runs
set -euo pipefail

readonly SELF="${BASH_SOURCE[0]}"
ROOT="$(cd "$(dirname "$SELF")/.." && pwd)"
readonly ROOT
readonly CR=$'\r'

die() { echo "::error::$*" >&2; exit 1; }
definition() { printf '%s' "${KEYPASTE_RELEASE_DEFINITION:-$ROOT/release-targets.json}"; }

boolean() {
  case "$2" in true | false) ;; *) die "$1 is '$2', not true or false" ;; esac
}

require_published() {
  local listed
  # shellcheck disable=SC2016 # jq expands $v, not bash.
  listed="$(jq -r --arg v "$1" '[.published[] | select(.version == $v and .component == "cli" and .provenance == true)] | length' \
    "$(definition)" | tr -d "$CR")"
  [ "$listed" = 1 ] || die "$1 is not a published, attested CLI/MCP release in $(basename "$(definition)") at this commit"
}

# Prints the ci run's workflow path, conclusion and commit, tab-separated.
ci_run() {
  local run
  run="$(gh api "repos/$GITHUB_REPOSITORY/actions/runs/$1" --jq '[.path, (.conclusion // "none"), .head_sha] | @tsv' \
    | tr -d "$CR")" || die "could not read run $1 of $GITHUB_REPOSITORY"
  printf '%s' "$run"
}

upgrade() {
  [ $# = 2 ] || die "usage: $(basename "$SELF") upgrade <rehearsal> <cli_version>"
  local rehearsal="$1" version="$2"
  boolean rehearsal "$rehearsal"
  if [ "$rehearsal" = true ]; then
    [ -z "$version" ] || die "a rehearsal builds its CLI/MCP from this commit and takes no cli_version, not $version"
  else
    [ -n "$version" ] || die "an upgrade check that is not a rehearsal names the published CLI/MCP release that makes its fixture"
    case "$version" in [0-9]*.[0-9]*.[0-9]*) ;; *) die "$version is not a version" ;; esac
    require_published "$version"
  fi
  echo "version=$version"
}

install() {
  [ $# = 4 ] || die "usage: $(basename "$SELF") install <rehearsal> <dev> <tag> <ci_run_id>"
  local rehearsal="$1" dev="$2" tag="$3" run_id="$4" version='' run path conclusion sha
  boolean rehearsal "$rehearsal"
  boolean dev "$dev"
  case "$run_id" in '' | *[!0-9]*) die "$run_id is not a run ID" ;; esac
  if [ "$rehearsal" = true ]; then
    [ -z "$tag" ] || die "a rehearsal installs a branch build and takes no tag, not $tag"
  else
    [ -n "$tag" ] || die "an install that is not a rehearsal names the candidate's tag"
    case "$tag" in v[0-9]*.[0-9]*.[0-9]*) ;; *) die "$tag is not a version tag" ;; esac
    version="${tag#v}"
    require_published "$version"
  fi

  # A tag's candidates are held to its attestation in each leg instead; the calling run is still going.
  if [ "$run_id" != "${GITHUB_RUN_ID:-}" ] && { [ "$dev" = true ] || [ "$rehearsal" = true ]; }; then
    run="$(ci_run "$run_id")"
    IFS=$'\t' read -r path conclusion sha <<< "$run"
    [ "$path" = .github/workflows/ci.yml ] || die "run $run_id is $path, not ci.yml"
    [ "$conclusion" = success ] || die "ci run $run_id concluded $conclusion, not success"
    if [ "$dev" = true ]; then
      echo "ci run $run_id built $sha; this dev run acts on it with $GITHUB_SHA's scripts and is never evidence" >&2
    else
      [ "$sha" = "$GITHUB_SHA" ] || die "ci run $run_id built $sha, and this rehearsal runs at $GITHUB_SHA"
      echo "ci run $run_id built $sha and succeeded" >&2
    fi
  fi
  echo "version=$version"
}

# ---------------------------------------------------------------------------
selftest() {
  local work cases=0 failures=0
  work="$(mktemp -d)"
  # shellcheck disable=SC2064 # $work is fixed now.
  trap "rm -rf '$work'" EXIT
  mkdir -p "$work/bin"

  # A gh that records each call and answers a run query with $KEYPASTE_FAKE_RUN, or fails when it is 'missing'.
  cat > "$work/bin/gh" <<'FAKE'
#!/usr/bin/env bash
echo "$*" >> "$KEYPASTE_FAKE_GH_LOG"
[ "$KEYPASTE_FAKE_RUN" != missing ] || { echo 'HTTP 404: Not Found' >&2; exit 1; }
printf '%s\n' "$KEYPASTE_FAKE_RUN"
FAKE
  chmod +x "$work/bin/gh"

  # 9.9.9's app entry is the desktop release beside its CLI/MCP, which a lookup must not count.
  cat > "$work/targets.json" <<'JSON'
{"published": [
  {"version": "9.9.9", "component": "app", "provenance": true},
  {"version": "9.9.9", "component": "cli", "provenance": true},
  {"version": "9.9.8", "component": "cli"},
  {"version": "9.9.7", "component": "app", "provenance": true}
]}
JSON
  export KEYPASTE_RELEASE_DEFINITION="$work/targets.json" KEYPASTE_FAKE_GH_LOG="$work/gh.log"
  export GITHUB_REPOSITORY=o/r GITHUB_RUN_ID=500 GITHUB_SHA=aaaa
  local tab=$'\t'
  export KEYPASTE_FAKE_RUN=".github/workflows/ci.yml${tab}success${tab}aaaa"

  expect() { # expect <accept|refuse> <name> <text> -- command...
    local verdict="$1" name="$2" text="$3" rc=0
    shift 4
    cases=$((cases + 1))
    : > "$KEYPASTE_FAKE_GH_LOG"
    PATH="$work/bin:$PATH" "$@" > "$work/out" 2>&1 || rc=$?
    if { [ "$verdict" = accept ] && [ "$rc" -ne 0 ]; } || { [ "$verdict" = refuse ] && [ "$rc" -eq 0 ]; } \
      || ! grep -qF -- "$text" "$work/out"; then
      echo "::error::$name: expected $verdict saying '$text', got exit $rc"
      sed 's/^/    /' "$work/out"
      failures=$((failures + 1))
      return
    fi
    printf '  %-7s %s\n' "$verdict" "$name"
  }
  asked_gh() { # asked_gh <name> <yes|no>: whether the last case called gh
    cases=$((cases + 1))
    if { [ "$2" = yes ] && [ ! -s "$KEYPASTE_FAKE_GH_LOG" ]; } || { [ "$2" = no ] && [ -s "$KEYPASTE_FAKE_GH_LOG" ]; }; then
      echo "::error::$1: expected gh called: $2"
      failures=$((failures + 1))
      return
    fi
    printf '  %-7s %s\n' ok "$1"
  }

  [ "$(PATH="$work/bin:$PATH" command -v gh)" = "$work/bin/gh" ] || die "the fake gh is not first on PATH"

  expect accept upgrade-published "version=9.9.9" -- bash "$SELF" upgrade false 9.9.9
  expect accept upgrade-rehearsal "version=" -- bash "$SELF" upgrade true ''
  expect refuse upgrade-empty "names the published CLI/MCP release" -- bash "$SELF" upgrade false ''
  expect refuse upgrade-not-a-version "is not a version" -- bash "$SELF" upgrade false v9.9.9
  expect refuse upgrade-unattested "9.9.8 is not a published, attested CLI/MCP release" -- bash "$SELF" upgrade false 9.9.8
  expect refuse upgrade-unlisted "9.9.6 is not a published, attested CLI/MCP release" -- bash "$SELF" upgrade false 9.9.6
  expect refuse upgrade-app-only "9.9.7 is not a published, attested CLI/MCP release" -- bash "$SELF" upgrade false 9.9.7
  expect refuse upgrade-rehearsal-with-version "takes no cli_version" -- bash "$SELF" upgrade true 9.9.9
  expect refuse upgrade-not-boolean "not true or false" -- bash "$SELF" upgrade '' 9.9.9

  expect accept install-release "version=9.9.9" -- bash "$SELF" install false false v9.9.9 42
  asked_gh install-release-asks-no-run no
  expect refuse install-no-tag "names the candidate's tag" -- bash "$SELF" install false false '' 42
  expect refuse install-bare-version "is not a version tag" -- bash "$SELF" install false false 9.9.9 42
  expect refuse install-unattested "9.9.8 is not a published, attested CLI/MCP release" -- bash "$SELF" install false false v9.9.8 42
  expect refuse install-unlisted "9.9.6 is not a published, attested CLI/MCP release" -- bash "$SELF" install false false v9.9.6 42
  expect refuse install-no-run-id "is not a run ID" -- bash "$SELF" install false false v9.9.9 ''
  expect refuse install-run-id-not-a-number "is not a run ID" -- bash "$SELF" install true false '' 42x

  expect accept rehearsal-this-commit "version=" -- bash "$SELF" install true false '' 42
  asked_gh rehearsal-asks-for-its-run yes
  expect refuse rehearsal-with-tag "takes no tag" -- bash "$SELF" install true false v9.9.9 42
  expect accept rehearsal-of-the-calling-run "version=" -- bash "$SELF" install true false '' 500
  asked_gh calling-run-asks-no-run no
  expect refuse rehearsal-other-commit "built bbbb, and this rehearsal runs at aaaa" -- \
    env KEYPASTE_FAKE_RUN=".github/workflows/ci.yml${tab}success${tab}bbbb" bash "$SELF" install true false '' 42
  expect refuse rehearsal-failed-run "concluded failure, not success" -- \
    env KEYPASTE_FAKE_RUN=".github/workflows/ci.yml${tab}failure${tab}aaaa" bash "$SELF" install true false '' 42
  expect refuse rehearsal-unfinished-run "concluded none, not success" -- \
    env KEYPASTE_FAKE_RUN=".github/workflows/ci.yml${tab}none${tab}aaaa" bash "$SELF" install true false '' 42
  expect refuse rehearsal-other-workflow "is .github/workflows/release.yml, not ci.yml" -- \
    env KEYPASTE_FAKE_RUN=".github/workflows/release.yml${tab}success${tab}aaaa" bash "$SELF" install true false '' 42
  expect refuse rehearsal-missing-run "could not read run 42" -- \
    env KEYPASTE_FAKE_RUN=missing bash "$SELF" install true false '' 42

  expect accept dev-other-commit "version=" -- \
    env KEYPASTE_FAKE_RUN=".github/workflows/ci.yml${tab}success${tab}bbbb" bash "$SELF" install true true '' 42
  expect refuse dev-failed-run "concluded failure, not success" -- \
    env KEYPASTE_FAKE_RUN=".github/workflows/ci.yml${tab}failure${tab}bbbb" bash "$SELF" install true true '' 42

  echo "$cases cases, $failures failed"
  [ "$failures" = 0 ]
}

case "${1:-}" in
  --selftest) selftest ;;
  upgrade) shift; upgrade "$@" ;;
  install) shift; install "$@" ;;
  *) die "usage: $(basename "$SELF") upgrade <rehearsal> <cli_version> | install <rehearsal> <dev> <tag> <ci_run_id> | --selftest" ;;
esac

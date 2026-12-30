#!/usr/bin/env bash
# Validates desktop dispatch inputs and selects the runners with the files each exercise needs.
#
# The workflows run this in a first Linux job, so a wrong input fails before any runner builds or installs.
#
# What it refuses:
#   - a release check with no version, or one that is not a published, attested CLI/MCP release in the
#     definition at the dispatched commit, since every leg downloads and verifies that release;
#   - an install without published desktop packages for the requested runner;
#   - a rehearsal that names a tag or a version, since it takes its packages and CLI/MCP from a branch build;
#   - an install whose ci run ID is not a number;
#   - a dev install whose ci run is not a successful test.yml run, and a rehearsal's that did not build this commit,
#     unless the ci run is the calling run itself, which is still going.
#
# Usage:
#   check-desktop-dispatch.sh upgrade <rehearsal> <cli_version>
#   check-desktop-dispatch.sh install <rehearsal> <dev> <tag> <ci_run_id> [runner] [back_to]
#   check-desktop-dispatch.sh --selftest    # fake gh and definition; no network, no credential
#
# Prints version (empty for a rehearsal), desktop and linux (the repository jobs) for $GITHUB_OUTPUT.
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

# An upgrade builds the current app and uses the selected CLI to create its fixture.
desktop_jobs() {
  # shellcheck disable=SC2016 # jq expands its own variables.
  jq -L "$ROOT/scripts/lib" -er --arg mode "$1" --arg v "$2" --arg runner "$3" --argjson back_to "${4-false}" '
    include "release-targets";
    def requested:
      $runner == "all" or .runner == $runner or
      ($runner == "windows-and-linux" and (.rid == "win-x64" or .rid == "linux-x64"));

    (if $v == "" then .components.cli else release_component("cli"; $v) end) as $cli
    | (if $v == "" or $mode == "upgrade" then .components.app
       elif any(.published[]; .version == $v and .component == "app") then release_component("app"; $v)
       else error("\($v) has no published desktop app") end) as $app
    | [$app.targets[] | select(requested)] as $targets
    | [$targets[]
       | .rid as $rid
       | [$cli.targets[] | select(.rid == $rid) | .archive] as $archives
       | if $mode == "upgrade" and $v != "" and $archives == [] then empty
         elif $archives != ["tar.gz"] and $archives != ["zip"] then error("\($rid) needs a matching CLI archive")
         else . end
       | [.packages[].kind | select(. == "appimage" or . == "dmg" or . == "msi")] as $kinds
       | if ($kinds | length) != 1 then error("\($rid) needs one desktop installer") else . end
       | {rid, os:.runner, cli:$archives[0], package:(if $kinds[0] == "appimage" then "AppImage" else $kinds[0] end)}
      ] as $desktop
    | if $desktop == [] or ($runner == "windows-and-linux" and ($desktop | length) != 2)
      then error("no matching desktop and CLI for \($runner) in \(if $v == "" then "this rehearsal" else $v end)")
      else . end
    | any($app.targets[]; .rid == "linux-x64" and any(.packages[]; .kind == "repository")) as $repository
    | [$targets[] | select($mode == "install")
       | [.packages[].kind | select(. == "deb" or . == "rpm")] as $kinds
       | select($kinds != [])
       | if $repository and ($kinds | sort) == ["deb","rpm"] then {rid, os:.runner}
         else error("\(.rid) needs a deb, rpm and shared repository") end
      ] as $linux
    | if $back_to and (any($linux[]; .rid == "linux-x64") | not)
      then error("back_to requires the Linux x64 runner") else . end
    | "desktop=\($desktop | tojson)", "linux=\($linux | tojson)"
  ' "$(definition)" | tr -d "$CR"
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
  desktop_jobs upgrade "$version" all
  echo "version=$version"
}

install() {
  [ $# -ge 4 ] && [ $# -le 6 ] || die "usage: $(basename "$SELF") install <rehearsal> <dev> <tag> <ci_run_id> [runner] [back_to]"
  local rehearsal="$1" dev="$2" tag="$3" run_id="$4" version='' run path conclusion sha
  local runner="${5-all}" back_to="${6-false}"
  boolean rehearsal "$rehearsal"
  boolean dev "$dev"
  boolean back_to "$back_to"
  [ "$back_to" = false ] || [ "$rehearsal" = true ] || die "back_to requires a rehearsal"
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
    [ "$path" = .github/workflows/test.yml ] || die "run $run_id is $path, not test.yml"
    [ "$conclusion" = success ] || die "ci run $run_id concluded $conclusion, not success"
    if [ "$dev" = true ]; then
      echo "ci run $run_id built $sha; this dev run acts on it with $GITHUB_SHA's scripts and is never evidence" >&2
    else
      [ "$sha" = "$GITHUB_SHA" ] || die "ci run $run_id built $sha, and this rehearsal runs at $GITHUB_SHA"
      echo "ci run $run_id built $sha and succeeded" >&2
    fi
  fi
  desktop_jobs install "$version" "$runner" "$back_to"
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

  # The new version ships all current packages alongside releases with fewer platforms and formats.
  jq '
    .published += [
      {version:"9.9.9", component:"app", provenance:true, advertised:false, rids:[.components.app.targets[].rid],
       package_kinds:([.components.app.targets[] | {key:.rid, value:[.packages[].kind]}] | from_entries)},
      {version:"9.9.9", component:"cli", provenance:true, advertised:false, rids:[.components.cli.targets[].rid]},
      {version:"9.9.8", component:"cli"},
      {version:"9.9.7", component:"app", provenance:true}
    ]
  ' "$ROOT/release-targets.json" > "$work/targets.json"
  export KEYPASTE_RELEASE_DEFINITION="$work/targets.json" KEYPASTE_FAKE_GH_LOG="$work/gh.log"
  export GITHUB_REPOSITORY=o/r GITHUB_RUN_ID=500 GITHUB_SHA=aaaa
  local tab=$'\t'
  export KEYPASTE_FAKE_RUN=".github/workflows/test.yml${tab}success${tab}aaaa"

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
  rows() { # Exact RIDs and their native runners and file formats from the last accepted dispatch.
    cases=$((cases + 1))
    # shellcheck disable=SC2016 # jq expands its own variables.
    if ! sed -n "s/^$1=//p" "$work/out" | jq -se --arg field "$1" --arg expected "$2" '
      def native:
        {"linux-arm64":["ubuntu-24.04-arm","AppImage","tar.gz"], "linux-x64":["ubuntu-24.04","AppImage","tar.gz"],
         "osx-arm64":["macos-15","dmg","tar.gz"], "osx-x64":["macos-15-intel","dmg","tar.gz"],
         "win-arm64":["windows-11-arm","msi","zip"], "win-x64":["windows-2025","msi","zip"]}[.rid];
      length == 1 and (.[0] | (map(.rid) | sort | join(" ")) == $expected
        and all(.[]; if $field == "linux" then .os == native[0] else [.os,.package,.cli] == native end))
    ' >/dev/null; then
      echo "::error::$1: expected native jobs for '$2'"
      sed 's/^/    /' "$work/out"
      failures=$((failures + 1))
    fi
  }

  [ "$(PATH="$work/bin:$PATH" command -v gh)" = "$work/bin/gh" ] || die "the fake gh is not first on PATH"

  local current='linux-arm64 linux-x64 osx-arm64 osx-x64 win-arm64 win-x64' both='linux-arm64 linux-x64'
  local old_app='linux-x64 osx-arm64 win-x64' old_cli='linux-arm64 linux-x64 osx-arm64 win-x64'
  expect accept upgrade-published "version=9.9.9" -- bash "$SELF" upgrade false 9.9.9
  rows desktop "$current"
  expect accept upgrade-rehearsal "version=" -- bash "$SELF" upgrade true ''
  rows desktop "$current"
  expect accept upgrade-old-cli "version=1.0.2" -- bash "$SELF" upgrade false 1.0.2
  rows desktop "$old_cli"
  expect accept upgrade-cli-only "version=0.3.0" -- bash "$SELF" upgrade false 0.3.0
  rows desktop "$old_cli"
  expect refuse upgrade-empty "names the published CLI/MCP release" -- bash "$SELF" upgrade false ''
  expect refuse upgrade-not-a-version "is not a version" -- bash "$SELF" upgrade false v9.9.9
  expect refuse upgrade-unattested "9.9.8 is not a published, attested CLI/MCP release" -- bash "$SELF" upgrade false 9.9.8
  expect refuse upgrade-unlisted "9.9.6 is not a published, attested CLI/MCP release" -- bash "$SELF" upgrade false 9.9.6
  expect refuse upgrade-app-only "9.9.7 is not a published, attested CLI/MCP release" -- bash "$SELF" upgrade false 9.9.7
  expect refuse upgrade-rehearsal-with-version "takes no cli_version" -- bash "$SELF" upgrade true 9.9.9
  expect refuse upgrade-not-boolean "not true or false" -- bash "$SELF" upgrade '' 9.9.9

  expect accept install-release "version=9.9.9" -- bash "$SELF" install false false v9.9.9 42
  asked_gh install-release-asks-no-run no
  rows desktop "$current"
  rows linux "$both"
  expect accept install-old "version=1.0.2" -- bash "$SELF" install false false v1.0.2 42 all
  rows desktop "$old_app"
  rows linux linux-x64
  expect accept install-before-repository "version=1.0.0" -- bash "$SELF" install false false v1.0.0 42
  rows desktop "$old_app"
  rows linux ''
  expect accept install-one-old "version=1.0.2" -- bash "$SELF" install false false v1.0.2 42 macos-15
  rows desktop osx-arm64
  rows linux ''
  expect refuse install-cli-only "no published desktop app" -- bash "$SELF" install false false v0.3.0 42
  local runner
  for runner in windows-11-arm ubuntu-24.04-arm macos-15-intel; do
    expect refuse "install-old-$runner" "no matching desktop and CLI for $runner in 1.0.2" -- \
      bash "$SELF" install false false v1.0.2 42 "$runner"
  done
  jq '.published[-4].package_kinds["linux-arm64"] -= ["rpm"]' "$work/targets.json" > "$work/bad.json"
  expect refuse install-partial-repository 'needs a deb, rpm and shared repository' -- \
    env KEYPASTE_RELEASE_DEFINITION="$work/bad.json" bash "$SELF" install false false v9.9.9 42
  jq '.published[-3].rids -= ["win-arm64"]' "$work/targets.json" > "$work/bad.json"
  expect refuse install-missing-cli 'win-arm64 needs a matching CLI archive' -- \
    env KEYPASTE_RELEASE_DEFINITION="$work/bad.json" bash "$SELF" install false false v9.9.9 42
  expect refuse install-no-tag "names the candidate's tag" -- bash "$SELF" install false false '' 42
  expect refuse install-bare-version "is not a version tag" -- bash "$SELF" install false false 9.9.9 42
  expect refuse install-unattested "9.9.8 is not a published, attested CLI/MCP release" -- bash "$SELF" install false false v9.9.8 42
  expect refuse install-unlisted "9.9.6 is not a published, attested CLI/MCP release" -- bash "$SELF" install false false v9.9.6 42
  expect refuse install-no-run-id "is not a run ID" -- bash "$SELF" install false false v9.9.9 ''
  expect refuse install-run-id-not-a-number "is not a run ID" -- bash "$SELF" install true false '' 42x

  expect accept rehearsal-this-commit "version=" -- bash "$SELF" install true false '' 42
  asked_gh rehearsal-asks-for-its-run yes
  rows desktop "$current"
  rows linux "$both"
  expect accept rehearsal-all "version=" -- bash "$SELF" install true false '' 42 all
  rows desktop "$current"
  rows linux "$both"
  local targets rid
  targets="$(jq -r '.components.app.targets[] | [.runner, .rid] | @tsv' "$work/targets.json" | tr -d "$CR")"
  while read -r runner rid; do
    expect accept "rehearsal-$runner" "version=" -- bash "$SELF" install true false '' 42 "$runner"
    rows desktop "$rid"
    case "$rid" in
      linux-*) rows linux "$rid" ;;
      *) rows linux '' ;;
    esac
  done <<< "$targets"
  expect accept rehearsal-captures "version=" -- bash "$SELF" install true true '' 500 windows-and-linux
  rows desktop 'linux-x64 win-x64'
  rows linux linux-x64
  asked_gh captures-asks-no-run no
  expect refuse unknown-runner "no matching desktop and CLI" -- bash "$SELF" install true false '' 42 unknown
  expect refuse back-to-tag "back_to requires a rehearsal" -- bash "$SELF" install false false v1.0.2 42 all true
  expect refuse back-to-arm "back_to requires the Linux x64 runner" -- bash "$SELF" install true false '' 42 ubuntu-24.04-arm true
  expect accept back-to-x64 "version=" -- bash "$SELF" install true false '' 42 ubuntu-24.04 true
  rows linux linux-x64
  expect refuse rehearsal-with-tag "takes no tag" -- bash "$SELF" install true false v9.9.9 42
  expect accept rehearsal-of-the-calling-run "version=" -- bash "$SELF" install true false '' 500
  asked_gh calling-run-asks-no-run no
  expect refuse rehearsal-other-commit "built bbbb, and this rehearsal runs at aaaa" -- \
    env KEYPASTE_FAKE_RUN=".github/workflows/test.yml${tab}success${tab}bbbb" bash "$SELF" install true false '' 42
  expect refuse rehearsal-failed-run "concluded failure, not success" -- \
    env KEYPASTE_FAKE_RUN=".github/workflows/test.yml${tab}failure${tab}aaaa" bash "$SELF" install true false '' 42
  expect refuse rehearsal-unfinished-run "concluded none, not success" -- \
    env KEYPASTE_FAKE_RUN=".github/workflows/test.yml${tab}none${tab}aaaa" bash "$SELF" install true false '' 42
  expect refuse rehearsal-other-workflow "is .github/workflows/release.yml, not test.yml" -- \
    env KEYPASTE_FAKE_RUN=".github/workflows/release.yml${tab}success${tab}aaaa" bash "$SELF" install true false '' 42
  expect refuse rehearsal-missing-run "could not read run 42" -- \
    env KEYPASTE_FAKE_RUN=missing bash "$SELF" install true false '' 42

  expect accept dev-other-commit "version=" -- \
    env KEYPASTE_FAKE_RUN=".github/workflows/test.yml${tab}success${tab}bbbb" bash "$SELF" install true true '' 42
  expect refuse dev-failed-run "concluded failure, not success" -- \
    env KEYPASTE_FAKE_RUN=".github/workflows/test.yml${tab}failure${tab}bbbb" bash "$SELF" install true true '' 42

  echo "$cases cases, $failures failed"
  [ "$failures" = 0 ]
}

case "${1:-}" in
  --selftest) selftest ;;
  upgrade) shift; upgrade "$@" ;;
  install) shift; install "$@" ;;
  *) die "usage: $(basename "$SELF") upgrade <rehearsal> <cli_version> | install <rehearsal> <dev> <tag> <ci_run_id> [runner] [back_to] | --selftest" ;;
esac

#!/usr/bin/env bash
# Refuses a pull request unless each commit it adds is signed off by its author.
#
# Usage: require-signoff.sh <base> <head>
#        require-signoff.sh --selftest
set -euo pipefail

# Dependabot signs off with a mail address other than the one it commits with.
readonly DEPENDABOT='dependabot[bot] <49699333+dependabot[bot]@users.noreply.github.com>'
readonly DEPENDABOT_SIGNS='dependabot[bot] <support@github.com>'

require_signed_off() {
  local commits sha author signed missing=0
  commits="$(git rev-list "$1..$2")"
  for sha in ${commits:?the pull request adds no commit}; do
    # The trailer must name the author, ignoring case since mail addresses do.
    author="$(git show -s --format='%an <%ae>' "$sha")"
    signed="$(git show -s --format='%(trailers:key=Signed-off-by,valueonly=true)' "$sha")"
    grep -qiFx -- "$author" <<< "$signed" && continue
    [ "$author" = "$DEPENDABOT" ] && grep -qFx -- "$DEPENDABOT_SIGNS" <<< "$signed" && continue
    missing=1
    echo "::error::$(git show -s --format='%h %s' "$sha") is not signed off by its author, $author; use 'git commit -s', or 'git rebase --signoff' for a branch"
  done
  return "$missing"
}

selftest() {
  work="$(mktemp -d)"
  trap 'rm -rf "$work"' EXIT
  export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1 GIT_COMMITTER_NAME=t GIT_COMMITTER_EMAIL=t@example.com
  git init -q "$work"
  cd "$work"
  local failed=0 ada='Ada <ada@example.com>'
  add() { git commit -q --allow-empty --author="$1" -m change ${2:+-m "Signed-off-by: $2"}; }
  # <accepted|refused> <what> <author> <signer>: one commit on its own.
  expect() {
    local got=accepted
    add "$3" "$4"
    require_signed_off HEAD~1 HEAD > /dev/null || got=refused
    if [ "$got" = "$1" ]; then echo "  ok  $1: $2"; else failed=1; echo "FAIL  $got, not $1: $2"; fi
  }
  add "$ada" ''
  expect accepted 'signed off by its author' "$ada" "$ada"
  expect accepted 'the author in another case' "$ada" 'ada <Ada@Example.com>'
  expect refused 'not signed off' "$ada" ''
  expect refused 'signed off by someone else' "$ada" 'Bob <bob@example.com>'
  expect accepted "Dependabot's own pair" "$DEPENDABOT" "$DEPENDABOT_SIGNS"
  expect refused 'Dependabot without a sign-off' "$DEPENDABOT" ''
  expect refused "someone else with Dependabot's sign-off" "$ada" "$DEPENDABOT_SIGNS"
  expect refused "Dependabot's name with another address" 'dependabot[bot] <bot@example.com>' "$DEPENDABOT_SIGNS"
  expect refused "Dependabot signed off by another address" "$DEPENDABOT" 'dependabot[bot] <bot@example.com>'
  if require_signed_off HEAD~2 HEAD > /dev/null; then failed=1; echo 'FAIL  a bad commit among several passed'; else echo '  ok  refused: a bad commit among several'; fi
  return "$failed"
}

case "${1:-}" in
  --selftest) selftest ;;
  *)
    [ $# -eq 2 ] || { echo 'usage: require-signoff.sh <base> <head>' >&2; exit 1; }
    require_signed_off "$1" "$2"
    ;;
esac

#!/usr/bin/env bash
# Holds a packaged keypaste.app's unlock card to being a panel, the one window macOS gives the keyboard while another app
# stays in front. The app makes the card without showing it, started by LaunchServices as Finder starts it.
#
# AppKit makes an app's windows by the SDK its executable names, and only from macOS 26 on does it put a class of its own
# on them, so the answer counts for the macOS this runs on. test.yml asks it on macOS 26 of the bundle its package job made.
# The app's own words decide: one that never started, hung, or found no display to make a window for fails.
#
# Usage: check-macos-card.sh <keypaste.app>
set -euo pipefail

die() { echo "::error::$*" >&2; exit 1; }

[ $# -eq 1 ] || die "usage: check-macos-card.sh <keypaste.app>"
app="$1"
[ "$(uname -s)" = Darwin ] || die "the unlock card is a panel on macOS alone"
[ -x "$app/Contents/MacOS/keypaste-app" ] || die "no keypaste-app in $app"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
: > "$work/said"
: > "$work/errors"

code=0
perl -e 'alarm shift; exec @ARGV' 60 open -W -n -g --stdout "$work/said" --stderr "$work/errors" "$app" --args --selftest-card 2> "$work/open" || code=$?
grep -qx 'keypaste-app: the unlock card is a panel' "$work/said" || {
  pkill -f "$app/Contents/MacOS/" || true
  [ "$code" -ne 142 ] || die "$app did not answer --selftest-card within 60 seconds: $(cat "$work/said" "$work/errors")"
  die "the unlock card of $app was not shown to be a panel that can take the keyboard: $(cat "$work/said" "$work/errors" "$work/open")"
}
echo "the unlock card is a panel on macOS $(sw_vers -productVersion)"

#!/usr/bin/env bash
# Builds and exercises one throwaway Safari extension on the isolated hosted Mac.
set -euo pipefail

die() { echo "::error::$*" >&2; exit 1; }
report() { echo "$*"; printf -- '- %s\n' "$*" >> "$GITHUB_STEP_SUMMARY"; }
fail() { report "Failed — $*"; failed=1; }

[ "${GITHUB_ACTIONS:-}" = true ] && [ "${RUNNER_ENVIRONMENT:-}" = github-hosted ] \
  && [ "${GITHUB_REPOSITORY:-}" = notinferred/keypaste ] && [ "${GITHUB_ACTOR_ID:-}" = 365371489 ] \
  && [ "${GITHUB_REF:-}" = refs/heads/experiment/safari-26-registration ] \
  && [ "${GITHUB_EVENT_NAME:-}" = push ] && [ "${GITHUB_RUN_ATTEMPT:-}" = 1 ] \
  || die "the Safari experiment needs its first hosted branch push"
[ "$(git rev-parse HEAD)" = "$GITHUB_SHA" ] \
  && [ "$(git log -1 --format=%P)" = 0d89ee6d8a176d78e2a73119f81ca682813a52f2 ] \
  && [ "$(git log -1 --format='%(trailers:key=Signed-off-by,valueonly)')" = "$(git log -1 --format='%an <%ae>')" ] \
  || die "expected one signed-off experiment commit on the reviewed base"
git diff --quiet HEAD -- scripts packaging/macos .github/workflows/safari-probe.yml || die "changed experiment inputs"
[ ! -e "$RUNNER_TEMP/keypaste-signing.keychain-db" ] && [ ! -e "$RUNNER_TEMP/keypaste-notary" ] \
  || die "clean up the signing identity and notary key before testing"

work="$PWD/artifacts/safari"
src=packaging/macos/safari-probe
archive="$work/keypaste.app.zip"
probe=Contents/PlugIns/SafariProbe.appex
control=Contents/Helpers/SafariControl.app

prepare() {
  local app="$work/keypaste.app" base="$work/base" stage="$work/payload" executable=Contents/MacOS/SafariProbe
  local extension="$app/$probe" other="$app/$control" bundle_version
  local flags=(-target arm64-apple-macos15.0 -fobjc-arc -Wall -Wextra -Werror -framework Foundation -framework SafariServices -framework Security)

  # Build the ordinary app before importing any credential. Only the final signed copy includes the extension.
  mkdir -p "$stage"
  cp -R artifacts/app/osx-arm64/. "$stage/"
  rm -rf "$stage"/*.pdb "$stage"/*.dSYM
  cp LICENSE THIRD_PARTY_NOTICES.md "$stage/"
  scripts/build-macos-app.sh "$stage" "$VERSION" "$REPORTED" "$base"
  ditto -x -k "$base/keypaste.app.zip" "$work"
  bundle_version="$(plutil -extract CFBundleVersion raw -o - "$app/Contents/Info.plist")"

  mkdir -p "$extension/Contents/MacOS" "$extension/Contents/Resources" "$other/Contents/MacOS"
  sed "s/{version}/$bundle_version/g" "$src/Info.plist" > "$extension/Contents/Info.plist"
  plutil -lint "$extension/Contents/Info.plist"
  jq --arg version "$bundle_version" '.version = $version' "$src/manifest.json" > "$extension/Contents/Resources/manifest.json"
  cp "$src/background.js" "$extension/Contents/Resources/"
  # The same linker entry as Xcode's app-extension product.
  xcrun clang "${flags[@]}" -fapplication-extension -Wl,-e,_NSExtensionMain "$src/Extension.m" -o "$extension/$executable"
  xcrun clang "${flags[@]}" -dynamiclib -Wl,-install_name,@executable_path/libSafariProbe.dylib \
    "$src/Registration.m" "$src/Relay.m" -o "$app/Contents/MacOS/libSafariProbe.dylib"

  # Identical client and entitlements with another signing identifier to test refusal.
  cp "$extension/$executable" "$other/$executable"
  cp "$extension/Contents/Info.plist" "$other/Contents/Info.plist"
  plutil -remove NSExtension "$other/Contents/Info.plist"
  plutil -replace CFBundlePackageType -string APPL "$other/Contents/Info.plist"
  plutil -replace CFBundleIdentifier -string com.keypaste.app.SafariControl "$other/Contents/Info.plist"
}

check_signatures() {
  local app="$1" team path details rights="$work/rights.plist"
  team="$(codesign -dv "$app" 2>&1 | sed -n 's/^TeamIdentifier=//p')"
  [ -n "$team" ] || die "no signing team"
  [ ! -e "$app/$probe/Contents/embedded.provisionprofile" ] || die "unexpected profile in the extension"
  codesign --verify --deep --strict "$app"
  for path in "$app" "$app/Contents/MacOS/keypaste" "$app/$probe" "$app/$control"; do
    details="$(codesign -dvv "$path" 2>&1)"
    [[ "$details" == *"TeamIdentifier=$team"* && "$details" == *"Authority=Developer ID Application: "* \
      && "$details" == *"Timestamp="* && "$details" == *"flags=0x"*"runtime"* ]] || die "invalid signature on $path"
    codesign -d --entitlements - --xml "$path" > "$rights"
    [ "$(/usr/libexec/PlistBuddy -c 'Print :com.apple.security.application-groups:0' "$rights")" = "$team.com.keypaste" ] \
      || die "wrong group on $path"
    if [ "$path" = "$app/$probe" ] || [ "$path" = "$app/$control" ]; then
      grep -Fxq "Identifier=$(plutil -extract CFBundleIdentifier raw -o - "$path/Contents/Info.plist")" <<< "$details" \
        || die "wrong signing identifier on $path"
      [ "$(/usr/libexec/PlistBuddy -c 'Print :com.apple.security.app-sandbox' "$rights")" = true ] \
        || die "missing sandbox on $path"
    fi
  done
}

check_registration() {
  local app="$1" log="$work/registration.log" listing="$work/plugins.log"
  : > "$work/host.log"
  : > "$log"
  # Safari starts only on this disposable runner. Enabling the extension requires separate consent.
  open -gj -a Safari about:blank || fail "Safari launch"
  if ! open -W -n -g --stdout "$work/host.log" --stderr "$log" "$app" --args --safari-probe 2> "$work/open.log"; then
    grep -q 'kevent() failed: No such process' "$work/open.log" || fail "containing app launch"
    cat "$work/open.log"
  fi
  cat "$log"
  if pluginkit -mAvv -p com.apple.Safari.web-extension -i com.keypaste.app.SafariProbe > "$listing" \
      && grep -F "$app/$probe" "$listing"; then
    report "PluginKit lists the installed web extension."
  else
    cat "$listing"
    fail "PluginKit did not list the installed copy"
  fi
  if grep -qx "Safari registered the extension, disabled" "$log"; then
    report "SafariServices recognized the appex and rejected the absent identifier. Safari left it disabled."
    report "Safari native messaging remains untested. The direct socket check runs independently."
  elif grep -qx "Safari registered the extension, enabled" "$log"; then
    report "SafariServices recognized the enabled appex and rejected the absent identifier."
    if grep -qx "Signature accepted a Safari native request" "$work/relay.log" \
        && grep -qx "Safari JavaScript acknowledged the native response" "$work/relay.log"; then
      report "Safari native messaging completed a round trip."
    else
      fail "no acknowledged native round trip from Safari"
    fi
  else
    fail "SafariServices did not distinguish the extension from the missing identifier"
  fi
}

exercise() {
  local app="$HOME/Applications/keypaste.app" outside="$work/outside.txt" log="$work/relay.log"
  local refusal=0 direct=0 failed=0

  [ ! -e "$app" ] || die "this runner already has a copy"
  ditto -x -k "$archive" "$HOME/Applications"
  xcrun stapler validate "$app"
  check_signatures "$app"
  report "Verified the stapled bundle, Developer ID signatures, group and sandbox entitlements. The appex has no profile."
  printf 'sandbox control\n' > "$outside"
  [ -r "$outside" ] || die "sandbox control is unreadable"

  # Give a sandboxed group member the first opportunity to create the container.
  "$app/$probe/Contents/MacOS/SafariProbe" --resolve-group || fail "sandboxed group lookup"
  "$app/Contents/MacOS/keypaste" --safari-probe > "$log" 2>&1 &
  relay=$!
  trap 'kill "$relay" 2>/dev/null || true' EXIT
  for _ in {1..10}; do
    grep -qx "Relay listening in the team group" "$log" && break
    kill -0 "$relay" 2>/dev/null || break
    sleep 1
  done
  if grep -qx "Relay listening in the team group" "$log"; then
    "$app/$control/Contents/MacOS/SafariProbe" --direct-probe "$outside" || refusal=$?
    [ "$refusal" = 2 ] || fail "refusal control exited $refusal instead of receiving a signature refusal"
  else
    fail "relay startup"
    cat "$log"
  fi

  check_registration "$app"

  if grep -qx "Relay listening in the team group" "$log"; then
    "$app/$probe/Contents/MacOS/SafariProbe" --direct-probe "$outside" || direct=$?
    [ "$direct" = 0 ] || fail "direct sandboxed appex exchange exited $direct"
  fi
  if wait "$relay" && [ "$refusal" = 2 ] && [ "$direct" = 0 ]; then
    report "Direct launch succeeded. The relay verified the socket peer by audit token and refused the same-team control."
  else
    fail "relay did not verify both the positive and negative exchanges"
  fi
  trap - EXIT
  cat "$log"
  [ "$failed" = 0 ]
}

case "${1:-}" in
  preflight) report "Verified a single signed-off commit on the experiment base." ;;
  prepare) prepare ;;
  archive)
    check_signatures "$work/keypaste.app"
    ditto -c -k --norsrc --noextattr --noacl --keepParent "$work/keypaste.app" "$archive"
    rm -rf "$work/keypaste.app"
    shasum -a 256 "$archive" > "$archive.sha256" ;;
  exercise) exercise ;;
  *) die "expected preflight, prepare, archive or exercise" ;;
esac

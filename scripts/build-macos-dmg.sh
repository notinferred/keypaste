#!/usr/bin/env bash
# Wraps the keypaste.app that build-macos-app.sh zipped and checked in the disk image release-targets.json
# declares: the bundle beside a link to /Applications, in the window macos-dmg-window.py lays out, built by hdiutil
# and signed with KEYPASTE_MACOS_IDENTITY, which the workflow then notarizes; an ad-hoc build leaves the image unsigned. The image is then attached read-only and checked as a person would open it: its entries,
# the bundle's bytes and modes against the zip's, its seal verified strictly with no extended attribute added, the plist
# versions, the binary's version and the bridge from the image, and a --selftest started through LaunchServices from a
# copy dragged out of it, as a person installs it; the image is detached afterwards.
#
# Build logs go to stderr; the path of the image is the only line on stdout.
#
# Usage: build-macos-dmg.sh <app-zip> <version> <binary-version> <out-dir>
#        build-macos-dmg.sh --selftest
# Environment: KEYPASTE_RELEASE_DEFINITION  the definition to read (default: release-targets.json)
#              KEYPASTE_MACOS_IDENTITY     the codesign identity (default: -, ad hoc)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-$ROOT/release-targets.json}"
# The bundle is checked by starting it, so it is this Mac's own build.
# shellcheck source=scripts/lib/rid.sh
. "$ROOT/scripts/lib/rid.sh"
RID="$(host_rid)"
readonly RID
# The Python libraries macos-dmg-window.py writes the window's .DS_Store with, without Finder, which a runner may not
# have a session for: <url> <sha256>, each a pure-Python wheel; these versions run on any Python 3.7 or later.
readonly WINDOW_LIBRARIES='
https://files.pythonhosted.org/packages/47/bf/b1c10362a0d670ee8ae086d92c3ab795fca2a927e4ff25e7cd15224d3863/ds_store-1.3.1-py3-none-any.whl fbacbb0bd5193ab3e66e5a47fff63619f15e374ffbec8ae29744251a6c8f05b5
https://files.pythonhosted.org/packages/39/a1/4136777ed6a56df83e7c748ad28892f0672cbbcdc3b3d15a57df6ba72443/mac_alias-2.2.2-py3-none-any.whl 504ab8ac546f35bbd75ad014d6ad977c426660aa721f2cd3acf3dc2f664141bd
'

die() { echo "::error::$*" >&2; exit 1; }
jqr() { command jq -r "$@" | tr -d '\r'; }

# Resolved, because mount(8) reports /var/folders under /private.
new_work() { work="$(cd "$(mktemp -d)" && pwd -P)"; volume="$work/volume"; fill="$work/fill"; }
attached() { grep -qF " on $1 (" < <(mount); }
cleanup() {
  local point
  for point in "$fill" "$volume"; do
    if attached "$point"; then hdiutil detach "$point" -force >&2 || true; fi
  done
  attached "$fill" || attached "$volume" || rm -rf "$work"
}

# The image is the filled volume converted, so it mounts with the fill volume's UUID and file IDs, and LaunchServices keeps
# a record of the fill volume as still mounted: a bundle started from the image can resolve to the fill mount point,
# gone by then ("its executable is missing"), and registering it there can fail (-9499). A copy dragged out of the image,
# as a person installs it, shares neither, so LaunchServices starts that copy.
copy_out() {
  local app="$1" copy="$2"
  ditto "$app" "$copy"
  codesign --verify --deep --strict "$copy" >&2 || die "the copy of $(basename "$app") dragged out of the image does not verify strictly"
}

# open -W waits for the app to quit, which a start that hangs never does, so perl's alarm bounds it, as verify.sh's
# timeouts do without GNU timeout; the copy's processes are ended if it fires.
# Usage: open_bounded <seconds> <app> <stdout-file> <stderr-file> [argument...], the arguments going to the app.
open_bounded() {
  local seconds="$1" app="$2" stdout="$3" stderr="$4" code=0
  shift 4
  perl -e 'alarm shift; exec @ARGV' "$seconds" open -W -n -g --stdout "$stdout" --stderr "$stderr" "$app" --args "$@" || code=$?
  [ "$code" -ne 0 ] || return 0
  pkill -f "$app/Contents/MacOS/" || true
  [ "$code" -ne 142 ] || die "LaunchServices did not start and finish $app within $seconds seconds"
  die "open could not start $app (exit $code): $(cat "$stderr")"
}

# A service still reading the filled volume can make its eject busy, so it is asked again before being forced; the checks
# on the attached final image catch a write the force cut short.
detach_filled() {
  local attempt
  for attempt in 1 2 3 4 5; do
    hdiutil detach "$fill" >&2 && return
    echo "the blank image at $fill did not detach (attempt $attempt); asking again" >&2
    sleep 2
  done
  hdiutil detach "$fill" -force >&2 || die "the blank image did not detach from $fill after ditto filled it, even forced"
}

# Puts the window's background beside the bundle and its link, in a folder Finder hides.
stage_window() {
  mkdir -p "$1/.background"
  cp "$ROOT/packaging/macos/dmg-background.tiff" "$1/.background/background.tiff"
}

# Unpacks each pinned library for macos-dmg-window.py into $work/python/<name>, once.
window_libraries() {
  local url sha
  [ ! -d "$work/python" ] || return 0
  while read -r url sha; do
    [ -n "$url" ] || continue
    "$ROOT/scripts/fetch-pinned-asset.sh" "$url" "$sha" "$work/$(basename "$url")" >&2
    ditto -x -k "$work/$(basename "$url")" "$work/python/$(basename "$url" .whl)"
  done <<< "$WINDOW_LIBRARIES"
}

# Writes folder into a UDZO image through a blank HFS+ volume that ditto fills without attributes. makehybrid -hfs,
# which attaches nothing, gave every entry a com.apple.FinderInfo that codesign --strict refuses; -nobrowse at a
# private mount point keeps Spotlight off the volume, whose busy eject made create -srcfolder fail. The window's
# .DS_Store is written on the mounted volume, at its root alone, since its alias of the background names that volume;
# nothing is written on keypaste.app.
write_image() {
  local folder="$1" image="$2" size python
  # A quarter more than the files, and 32 MB for the HFS+ journal and catalog, which a small volume cannot spare.
  size=$(($(du -sk "$folder" | cut -f1) * 5 / 4 + 32768))
  hdiutil create -size "${size}k" -fs HFS+ -volname keypaste -o "$work/blank.dmg" >&2
  mkdir -p "$fill"
  hdiutil attach "$work/blank.dmg" -nobrowse -noautoopen -mountpoint "$fill" >&2
  ditto --norsrc --noextattr --noqtn --noacl "$folder" "$fill"
  window_libraries
  python=("$work"/python/*)
  python3 -I "$ROOT/scripts/macos-dmg-window.py" layout "$fill" "${python[@]}" >&2 \
    || die "the window's .DS_Store could not be written on the blank image"
  detach_filled
  hdiutil convert "$work/blank.dmg" -format UDZO -o "$image" >&2
  rm -f "$work/blank.dmg"
}

# The seal as a copy dragged out of the image meets it. macOS writes com.apple.provenance on the files a tracked process
# creates and keeps it, and codesign --strict accepts it, so it is the one attribute let through.
sealed_without_attributes() {
  local app="$1" what="$2" listed added
  codesign --verify --deep --strict --verbose=2 "$app" >&2 || die "the keypaste.app in $what does not verify strictly"
  listed="$(xattr -r "$app")" || die "the extended attributes of the keypaste.app in $what could not be listed"
  added="$(grep -v ': com\.apple\.provenance$' <<< "$listed" || true)"
  [ -z "$added" ] || die "the keypaste.app in $what carries extended attributes: $added"
}

entries() { (cd "$1" && find . -mindepth 1 -maxdepth 1 | sed 's|^\./||' | LC_ALL=C sort | tr '\n' ' '); }
# The window's layout and background, then the link and the bundle, in the order entries lists them.
readonly IMAGE_ENTRIES='.DS_Store .background Applications keypaste.app '

selftest() {
  if [ "$(uname -s)" != Darwin ]; then
    echo "build-macos-dmg.sh --selftest: skipped, since hdiutil and codesign are macOS's"
    return
  fi
  new_work
  trap cleanup EXIT
  local stage="$work/stage" app="$work/stage/keypaste.app" copy="$work/copy.app" tool
  mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
  printf '#include <stdio.h>\nint main(int argc, char **argv) { printf("selftest bundle ran with %%s\\n", argc > 1 ? argv[1] : "nothing"); return 0; }\n' > "$work/main.c"
  for tool in keypaste-app keypaste; do cc -o "$app/Contents/MacOS/$tool" "$work/main.c"; done
  plutil -create xml1 "$app/Contents/Info.plist"
  plutil -insert CFBundleExecutable -string keypaste-app "$app/Contents/Info.plist"
  plutil -insert CFBundleIdentifier -string com.keypaste.selftest "$app/Contents/Info.plist"
  plutil -insert CFBundlePackageType -string APPL "$app/Contents/Info.plist"
  echo resource > "$app/Contents/Resources/resource.txt"
  codesign --sign - --options runtime --force "$app/Contents/MacOS/keypaste" 2> /dev/null
  codesign --sign - --options runtime --force "$app" 2> /dev/null
  ln -s /Applications "$stage/Applications"
  stage_window "$stage"

  refuses() {
    local why="$1" expected="$2"
    if (sealed_without_attributes "$copy" fixture) 2> "$work/refusal"; then die "selftest: accepted a bundle $why"; fi
    grep -qF "$expected" "$work/refusal" || die "selftest: refused a bundle $why for another reason: $(cat "$work/refusal")"
    rm -rf "$copy"
  }
  ditto "$app" "$copy"
  # The icon position (-1, -1) makehybrid -hfs wrote on each entry of 1.0.0's image.
  xattr -wx com.apple.FinderInfo 00000000000000000000FFFFFFFF000000000000000000000000000000000000 "$copy/Contents/MacOS/keypaste"
  refuses 'whose keypaste carries a FinderInfo' 'does not verify strictly'
  ditto "$app" "$copy"
  xattr -w com.keypaste.selftest stray "$copy/Contents/Resources/resource.txt"
  refuses 'whose resource carries an attribute' 'carries extended attributes: '

  write_image "$stage" "$work/image.dmg"
  mkdir -p "$volume"
  hdiutil attach "$work/image.dmg" -readonly -nobrowse -noautoopen -mountpoint "$volume" > /dev/null
  sealed_without_attributes "$volume/keypaste.app" 'the selftest image'
  [ "$(entries "$volume")" = "$IMAGE_ENTRIES" ] || die "selftest: the image holds $(entries "$volume")rather than $IMAGE_ENTRIES"
  [ -s "$volume/.DS_Store" ] || die "selftest: the image's .DS_Store is empty"
  # Started as the build starts keypaste.app: copied out of the image, then by LaunchServices within a bound.
  copy_out "$volume/keypaste.app" "$work/opened/keypaste.app"
  : > "$work/launched"
  open_bounded 60 "$work/opened/keypaste.app" "$work/launched" "$work/launched.err" --selftest
  grep -qx 'selftest bundle ran with --selftest' "$work/launched" || die "selftest: LaunchServices did not start the bundle copied out of the image"
  hdiutil detach "$volume" > /dev/null || die "selftest: the image did not detach from $volume"
  echo "build-macos-dmg.sh: an image it writes holds its window's layout and keeps a signed bundle strictly verified, without attributes and, copied out, started by LaunchServices; a FinderInfo and a stray attribute refused"
}

if [ "${1:-}" = "--selftest" ]; then
  [ $# -eq 1 ] || die "usage: build-macos-dmg.sh --selftest"
  selftest
  exit 0
fi

[ $# -eq 4 ] || die "usage: build-macos-dmg.sh <app-zip> <version> <binary-version> <out-dir>"
zip="$1" version="$2" binary_version="$3" out="$4"
[ "$(uname -s)" = Darwin ] || die "a disk image is built and checked on macOS"
[ -f "$zip" ] || die "no app bundle archive at $zip"

# The numeric prefix build-macos-app.sh writes into Info.plist.
bundle_version="${version%%-*}"

# shellcheck disable=SC2016 # jq expands $rid, not bash.
package='.components.app.targets[] | select(.rid == $rid) | .packages[] | select(.kind == "dmg")'
[ "$(jqr --arg rid "$RID" "[$package] | length" "$DEFINITION" 2>/dev/null || true)" = "1" ] || die "$DEFINITION does not declare exactly one dmg package for app/$RID"
name="$(jqr --arg rid "$RID" "$package | .pattern" "$DEFINITION" | sed -e "s/{version}/$version/g" -e "s/{rid}/$RID/g")"

new_work
trap cleanup EXIT

stage="$work/stage"
mkdir -p "$stage"
ditto -x -k "$zip" "$stage"
[ "$(entries "$stage")" = "keypaste.app " ] || die "$zip holds $(entries "$stage")rather than keypaste.app alone"
ln -s /Applications "$stage/Applications"
stage_window "$stage"

mkdir -p "$out"
rm -f "$out/$name"
write_image "$stage" "$out/$name"
identity="${KEYPASTE_MACOS_IDENTITY:--}"
if [ "$identity" != - ]; then codesign --sign "$identity" --timestamp "$out/$name" >&2; fi
hdiutil verify "$out/$name" >&2

mkdir -p "$volume"
hdiutil attach "$out/$name" -readonly -nobrowse -noautoopen -mountpoint "$volume" >&2
attached "$volume" || die "$name did not attach at $volume"
[ "$(entries "$volume")" = "$IMAGE_ENTRIES" ] || die "$name holds $(entries "$volume")rather than $IMAGE_ENTRIES"
[ -L "$volume/Applications" ] && [ "$(readlink "$volume/Applications")" = /Applications ] \
  || die "$name's Applications is not a link to /Applications"

diff -r "$stage/keypaste.app" "$volume/keypaste.app" >&2 || die "the keypaste.app in $name differs from the one in $(basename "$zip")"
modes() { (cd "$1" && find . -print0 | xargs -0 stat -f '%Lp %N' | LC_ALL=C sort); }
[ "$(modes "$stage/keypaste.app")" = "$(modes "$volume/keypaste.app")" ] \
  || die "the keypaste.app in $name carries other file modes than the one in $(basename "$zip")"
sealed_without_attributes "$volume/keypaste.app" "$name"

contents="$volume/keypaste.app/Contents"
plist() { plutil -extract "$1" raw -o - "$contents/Info.plist"; }
for key in CFBundleShortVersionString CFBundleVersion; do
  [ "$(plist "$key")" = "$bundle_version" ] || die "$name's Info.plist says $key $(plist "$key"), not $bundle_version"
done
executable="$contents/MacOS/$(plist CFBundleExecutable)"
[ -x "$executable" ] || die "$name's bundle names CFBundleExecutable $(plist CFBundleExecutable), which is not executable"
reported="$("$executable" --version | tr -d '[:space:]')"
[ "$reported" = "$binary_version" ] || die "the binary in $name reports $reported, not $binary_version"
[ -x "$contents/MacOS/keypaste" ] || die "$name carries no executable keypaste"
case "$("$contents/MacOS/keypaste" mcp --help 2>&1)" in "the MCP server your AI tools start"*) ;; *) die "the keypaste in $name does not answer mcp --help" ;; esac

copy_out "$volume/keypaste.app" "$work/opened/keypaste.app"
: > "$work/launched"
open_bounded 180 "$work/opened/keypaste.app" "$work/launched" "$work/launched.err" --selftest
grep -q '^keypaste-app: selftest ok ' "$work/launched" \
  || die "the bundle copied out of $name and started through LaunchServices did not pass --selftest: $(cat "$work/launched" "$work/launched.err")"
grep -q '^keypaste-app: Argon2 derived natively by .*/keypaste\.app/Contents/MacOS/libargon2\.1\.dylib$' "$work/launched" \
  || die "the bundle copied out of $name did not derive with the libargon2.1.dylib in its Contents/MacOS: $(cat "$work/launched")"
cat "$work/launched" >&2

hdiutil detach "$volume" >&2 || die "$name did not detach from $volume after its checks"
! attached "$volume" || die "$name is still attached at $volume after its checks"

echo "$out/$name"

#!/usr/bin/env bash
# Wraps the keypaste.app that build-macos-app.sh zipped and checked in the disk image release-targets.json
# declares: the bundle beside a link to /Applications, built by hdiutil and signed with KEYPASTE_MACOS_IDENTITY, which
# the workflow then notarizes; an ad-hoc build leaves the image unsigned. The image is then attached read-only and checked as a person would open it: its entries,
# the bundle's bytes and modes against the zip's, its seal verified strictly with no extended attribute added, the plist
# versions, the binary's version, the bridge, and a --selftest started through LaunchServices from the image, which is
# detached afterwards.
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
readonly RID='osx-arm64'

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

readonly LSREGISTER=/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister

# The image is the filled volume converted, so it mounts with the fill volume's UUID and file IDs, and LaunchServices
# can resolve a bundle it recorded there to the fill mount point, gone by then: open says the executable is missing. So
# LaunchServices forgets the fill copy before its volume goes, and records the image's copy where it is mounted, which
# its database must show before anything opens it.
forget_registration() { "$LSREGISTER" -u "$1" > /dev/null 2>&1 || true; }
register_at() {
  local app="$1"
  "$LSREGISTER" -f "$app" >&2 || die "LaunchServices did not register $app"
  grep -qF "$app (0x" < <("$LSREGISTER" -dump 2> /dev/null | grep '^path:') \
    || die "LaunchServices does not list $app after registering it, so open could start another copy or none"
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

# Writes folder into a UDZO image through a blank HFS+ volume that ditto fills without attributes. makehybrid -hfs,
# which attaches nothing, gave every entry a com.apple.FinderInfo that codesign --strict refuses; -nobrowse at a
# private mount point keeps Spotlight off the volume, whose busy eject made create -srcfolder fail.
write_image() {
  local folder="$1" image="$2" size
  # A quarter more than the files, and 32 MB for the HFS+ journal and catalog, which a small volume cannot spare.
  size=$(($(du -sk "$folder" | cut -f1) * 5 / 4 + 32768))
  hdiutil create -size "${size}k" -fs HFS+ -volname keypaste -o "$work/blank.dmg" >&2
  mkdir -p "$fill"
  hdiutil attach "$work/blank.dmg" -nobrowse -noautoopen -mountpoint "$fill" >&2
  ditto --norsrc --noextattr --noqtn --noacl "$folder" "$fill"
  local bundle
  for bundle in "$fill"/*.app; do forget_registration "$bundle"; done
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

selftest() {
  if [ "$(uname -s)" != Darwin ]; then
    echo "build-macos-dmg.sh --selftest: skipped, since hdiutil and codesign are macOS's"
    return
  fi
  new_work
  trap cleanup EXIT
  local stage="$work/stage" app="$work/stage/keypaste.app" copy="$work/copy.app" tool
  mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
  printf '#include <stdio.h>\nint main(void) { puts("selftest bundle ran"); return 0; }\n' > "$work/main.c"
  for tool in keypaste-app keypaste; do cc -o "$app/Contents/MacOS/$tool" "$work/main.c"; done
  plutil -create xml1 "$app/Contents/Info.plist"
  plutil -insert CFBundleExecutable -string keypaste-app "$app/Contents/Info.plist"
  plutil -insert CFBundleIdentifier -string com.keypaste.selftest "$app/Contents/Info.plist"
  plutil -insert CFBundlePackageType -string APPL "$app/Contents/Info.plist"
  echo resource > "$app/Contents/Resources/resource.txt"
  codesign --sign - --options runtime --force "$app/Contents/MacOS/keypaste" 2> /dev/null
  codesign --sign - --options runtime --force "$app" 2> /dev/null
  ln -s /Applications "$stage/Applications"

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
  # Opened as the build opens keypaste.app: registered where the image is mounted, then started by LaunchServices.
  register_at "$volume/keypaste.app"
  : > "$work/launched"
  open -W -n -g --stdout "$work/launched" "$volume/keypaste.app"
  grep -qx 'selftest bundle ran' "$work/launched" || die "selftest: LaunchServices did not start the bundle from the image"
  hdiutil detach "$volume" > /dev/null || die "selftest: the image did not detach from $volume"
  echo "build-macos-dmg.sh: an image it writes keeps a signed bundle strictly verified, without attributes and opened by LaunchServices; a FinderInfo and a stray attribute refused"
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

package='.components.app.targets[] | select(.rid == "osx-arm64") | .packages[] | select(.kind == "dmg")'
[ "$(jqr "[$package] | length" "$DEFINITION" 2>/dev/null || true)" = "1" ] || die "$DEFINITION does not declare exactly one dmg package for app/$RID"
name="$(jqr "$package | .pattern" "$DEFINITION" | sed -e "s/{version}/$version/g" -e "s/{rid}/$RID/g")"

new_work
trap cleanup EXIT
entries() { (cd "$1" && find . -mindepth 1 -maxdepth 1 | sed 's|^\./||' | LC_ALL=C sort | tr '\n' ' '); }

stage="$work/stage"
mkdir -p "$stage"
ditto -x -k "$zip" "$stage"
[ "$(entries "$stage")" = "keypaste.app " ] || die "$zip holds $(entries "$stage")rather than keypaste.app alone"
ln -s /Applications "$stage/Applications"

mkdir -p "$out"
rm -f "$out/$name"
write_image "$stage" "$out/$name"
identity="${KEYPASTE_MACOS_IDENTITY:--}"
if [ "$identity" != - ]; then codesign --sign "$identity" --timestamp "$out/$name" >&2; fi
hdiutil verify "$out/$name" >&2

mkdir -p "$volume"
hdiutil attach "$out/$name" -readonly -nobrowse -noautoopen -mountpoint "$volume" >&2
attached "$volume" || die "$name did not attach at $volume"
[ "$(entries "$volume")" = "Applications keypaste.app " ] || die "$name holds $(entries "$volume")rather than keypaste.app beside Applications"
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

: > "$work/launched"
register_at "$volume/keypaste.app"
open -W -n -g --stdout "$work/launched" --stderr "$work/launched.err" "$volume/keypaste.app" --args --selftest
grep -q '^keypaste-app: selftest ok ' "$work/launched" \
  || die "the bundle started from $name through LaunchServices did not pass --selftest: $(cat "$work/launched" "$work/launched.err")"
grep -q '^keypaste-app: Argon2 derived natively by .*/keypaste\.app/Contents/MacOS/libargon2\.1\.dylib$' "$work/launched" \
  || die "the bundle started from $name did not derive with the libargon2.1.dylib in its Contents/MacOS: $(cat "$work/launched")"
cat "$work/launched" >&2

hdiutil detach "$volume" >&2 || die "$name did not detach from $volume after its checks"
! attached "$volume" || die "$name is still attached at $volume after its checks"

echo "$out/$name"

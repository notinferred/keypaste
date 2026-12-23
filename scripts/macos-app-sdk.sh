#!/usr/bin/env bash
# Records in keypaste-app the macOS SDK its window code was built with, which macOS reads to choose the look of its windows.
#
# macOS gives an app the window buttons, corners, menus and panels of the release whose SDK the app's executable names.
# Ours is .NET's prebuilt single-file host, which names the older SDK .NET is built with, while the library that makes
# the windows, libAvaloniaNative.dylib, names a newer one. `set` writes the library's SDK into the executable with
# Apple's vtool and leaves the least macOS it runs on alone; it runs before sign-macos.sh, since it breaks the
# signature. `check` refuses an app that names another SDK than the library, or one older than macOS 26's, whose
# window look keypaste's title bar is drawn for.
#
# Usage: macos-app-sdk.sh set <directory>    the directory holds keypaste-app and libAvaloniaNative.dylib
#        macos-app-sdk.sh check <directory>
#        macos-app-sdk.sh --selftest
set -euo pipefail

readonly LEAST_SDK=26

die() { echo "::error::$*" >&2; exit 1; }

# Prints what a Mach-O file's build record says of a field, minos or sdk, once however many processors it is built for.
recorded() {
  local values
  values="$(vtool -show-build "$2" | awk -v field="$1" '$1 == field { print $2 }' | sort -u)"
  [ -n "$values" ] || die "$(basename "$2") records no $1"
  [ "$(printf '%s\n' "$values" | wc -l)" -eq 1 ] || die "$(basename "$2") records more than one $1: $(echo "$values" | tr '\n' ' ')"
  echo "$values"
}

check() {
  local app library
  app="$(recorded sdk "$1/keypaste-app")"
  library="$(recorded sdk "$1/libAvaloniaNative.dylib")"
  [ "$app" = "$library" ] || die "keypaste-app names the macOS $app SDK and libAvaloniaNative.dylib the $library one, so macOS gives its windows an older look"
  [ "${app%%.*}" -ge "$LEAST_SDK" ] || die "keypaste-app names the macOS $app SDK, older than $LEAST_SDK, so macOS gives its windows an older look"
}

set_sdk() {
  local app="$1/keypaste-app" least sdk
  least="$(recorded minos "$app")"
  sdk="$(recorded sdk "$1/libAvaloniaNative.dylib")"
  vtool -set-build-version macos "$least" "$sdk" -replace -output "$app.sdk" "$app" >&2
  chmod 755 "$app.sdk"
  mv "$app.sdk" "$app"
  [ "$(recorded minos "$app")" = "$least" ] || die "keypaste-app no longer runs on macOS $least"
  check "$1"
}

# Runs where there is no vtool, so a stand-in keeps each file's record as text.
selftest() {
  local work
  work="$(mktemp -d)"
  # shellcheck disable=SC2064 # the path is known now and local
  trap "rm -rf '$work'" EXIT
  mkdir "$work/bin" "$work/app"
  cat > "$work/bin/vtool" <<'VTOOL'
#!/usr/bin/env bash
case "$1" in
  -show-build) cat "$2" ;;
  -set-build-version) printf 'platform MACOS\n    minos %s\n      sdk %s\n' "$3" "$4" > "$7" ;;
esac
VTOOL
  chmod +x "$work/bin/vtool"
  export PATH="$work/bin:$PATH"

  # Writes a file's record: its least macOS and SDK, a pair for each processor.
  record() {
    local file="$work/app/$1"
    shift
    : > "$file"
    while [ $# -gt 0 ]; do printf 'platform MACOS\n    minos %s\n      sdk %s\n' "$1" "$2" >> "$file"; shift 2; done
  }
  passes() {
    if (check "$work/app") > "$work/said" 2>&1; then echo "ok   $1"; else cat "$work/said" >&2; die "selftest: $1 was refused"; fi
  }
  refuses() {
    if ("$3" "$work/app") > "$work/said" 2>&1; then die "selftest: $1 passed"; fi
    grep -q "$2" "$work/said" || { cat "$work/said" >&2; die "selftest: $1 was refused for another reason"; }
    echo "ok   $1 is refused"
  }

  record libAvaloniaNative.dylib 12.0 26.5 12.0 26.5
  record keypaste-app 14.0 15.5
  refuses "the SDK .NET's host names" "names the macOS 15.5 SDK" check
  (set_sdk "$work/app") > /dev/null
  passes "the SDK set from the library"
  grep -q 'minos 14.0' "$work/app/keypaste-app" || die "selftest: setting the SDK changed the least macOS"
  record libAvaloniaNative.dylib 12.0 15.5
  record keypaste-app 14.0 15.5
  refuses "a library built with an old SDK" "older than 26" set_sdk
  record libAvaloniaNative.dylib 12.0 26.5 12.0 26.2
  refuses "a library whose two halves differ" "more than one sdk" set_sdk
  : > "$work/app/keypaste-app"
  refuses "an app with no record" "records no minos" set_sdk
}

case "${1:-}" in
  --selftest) selftest ;;
  set | check)
    [ $# -eq 2 ] || die "usage: macos-app-sdk.sh $1 <directory>"
    for file in keypaste-app libAvaloniaNative.dylib; do [ -f "$2/$file" ] || die "no $file in $2"; done
    if [ "$1" = set ]; then set_sdk "$2"; else check "$2"; fi ;;
  *) die "usage: macos-app-sdk.sh set|check <directory>, or --selftest" ;;
esac

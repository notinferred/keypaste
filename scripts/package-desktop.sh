#!/usr/bin/env bash
# Publishes the desktop app for one target and packages it as release-targets.json declares, in two phases. Signing
# runs between them as the workflow's own steps, where verify-release-matrix.sh holds its order: the payload before
# Package and hash, the MSI before any upload.
#
#   payload   The locked restore, the self-contained app with the libargon2 it carries and the NativeAOT bridge, and
#             the checks before anything signs it: its native assets, its start with no ICU on Linux, its selftest,
#             the bridge's doctor and the version it reports.
#   package   The archive and its .sha256, the publisher metadata and notices checks, and the AppImage, .deb and .rpm,
#             or the app bundle, its terminal link and the DMG, that the target declares. The workflow builds and signs
#             the MSI, and builds the one repository metadata archive from every Linux target's .deb and .rpm.
#
# With no phase it runs both, unsigned, as on a development machine; a runner must name the phase. <rid> must be this
# machine's.
#
# Environment:
#   GITHUB_REF_TYPE, GITHUB_REF_NAME  a tag builds its own version and requires the binary to report it; any other
#                                     build is <reported version>-dryrun
#   GITHUB_OUTPUT                     receives version and reported from payload, and zip, the app bundle, from package
#   VERSION, REPORTED                 package alone: the versions payload resolved
#   GITHUB_ACTIONS                    true on a runner, where package installs the AppImage tools
#   KEYPASTE_MACOS_IDENTITY           the codesign identity build-macos-app.sh and build-macos-dmg.sh sign with
#
# Usage: package-desktop.sh <rid> [payload|package]
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/.."

die() { echo "::error::$*" >&2; exit 1; }

[ $# -ge 1 ] && [ $# -le 2 ] || die 'usage: package-desktop.sh <rid> [payload|package]'
rid="$1" phase="${2:-all}"
case "$phase" in all|payload|package) ;; *) die "no phase $phase; use payload or package" ;; esac
# A workflow signs between the phases, so a run that skipped that could package an unsigned payload.
if [ "$phase" = all ] && [ "${GITHUB_ACTIONS:-}" = true ]; then die 'a runner names the phase: payload or package'; fi
# shellcheck source=scripts/lib/rid.sh
. scripts/lib/rid.sh
require_host_rid "$rid" || exit 1
target="$(jq -c --arg rid "$rid" '.components.app.targets[] | select(.rid == $rid)' release-targets.json)"
[ -n "$target" ] || die "release-targets.json packages no app target $rid"
payload="artifacts/app/$rid"
exe=''
case "$rid" in win-*) exe=.exe ;; esac
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

output() {
  echo "$1=$2"
  if [ -n "${GITHUB_OUTPUT:-}" ]; then echo "$1=$2" >> "$GITHUB_OUTPUT"; fi
}

declares() {
  [ "$(jq --arg kind "$1" '[.packages[]? | select(.kind == $kind)] | length' <<<"$target")" -gt 0 ]
}

sha256_of() {
  if command -v sha256sum >/dev/null 2>&1; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi
}

# Both checksum tools accept two spaces, while their default output formats differ.
write_sha256() {
  local dir="$1" file="$2" hash
  hash="$(cd "$dir" && sha256_of "$file")"
  [ "${#hash}" -eq 64 ] || die "bad checksum '$hash' for $file"
  printf '%s  %s\n' "$hash" "$file" > "$dir/$file.sha256"
  if command -v sha256sum >/dev/null 2>&1; then
    (cd "$dir" && sha256sum -c "$file.sha256")
  else
    (cd "$dir" && shasum -a 256 -c "$file.sha256")
  fi
}

publish_payload() {
  local suffix='' tag framework args found bin library carried code argon2 where want
  dotnet restore keypaste.app.slnx --locked-mode

  if [ "${GITHUB_REF_TYPE:-}" = tag ]; then
    tag="${GITHUB_REF_NAME#v}"
    case "$tag" in *-*) suffix="${tag#*-}" ;; esac
  fi
  echo "prerelease suffix: ${suffix:-<none>}"

  # Keypaste.Core's project puts it in the payload beside the app and its keypaste.
  bash scripts/build-argon2.sh "$rid"

  # The Windows package is the app's Windows target, which reaches Windows Hello.
  framework=net11.0
  case "$rid" in win-*) framework=net11.0-windows10.0.19041.0 ;; esac
  # Only these packages name where crash reports go; a source build sends none.
  args=(-c Release -r "$rid" -f "$framework" --self-contained --no-restore -o "$payload" -p:KeypasteCrashEndpoint=https://api.keypaste.com)
  if [ -n "$suffix" ]; then args+=("-p:VersionSuffix=$suffix"); fi
  dotnet publish src/Keypaste.Desktop/Keypaste.Desktop.csproj "${args[@]}"

  # A client connected from the app starts this copy, so the package carries it. No empty array: macOS bash 3.2 refuses
  # one under set -u.
  bash scripts/publish-desktop-bridge.sh "$rid" "$payload" ${suffix:+"-p:VersionSuffix=$suffix"}

  found=$(find "$payload" -iname '*SkiaSharp*' -o -iname '*HarfBuzzSharp*' | wc -l)
  echo "native asset files: $found"
  [ "$found" -ge 2 ] || die "Skia/HarfBuzz natives missing from $payload"

  case "$rid" in linux-*) bash scripts/verify-no-icu.sh "$payload" ;; esac

  # The headless selftest cannot exercise native libraries that load on first render. It does derive a vault's key,
  # and names the libargon2 it derived with: the payload's on Windows and macOS, the system's on Linux.
  bin="$payload/keypaste-app$exe"
  [ -x "$bin" ] || die "no binary at $bin"
  "$bin" --selftest | tr -d '\r' > "$work/selftest.out"
  cat "$work/selftest.out"
  library="$(sed -n 's/^keypaste-app: Argon2 derived natively by //p' "$work/selftest.out")"
  carried="$(bash scripts/build-argon2.sh --name "$rid")"
  if [ -n "$carried" ]; then
    case "$library" in
      *"$carried") ;;
      *) die "the payload derived Argon2 with ${library:-managed code}, not the $carried it carries" ;;
    esac
  else
    [ -n "$library" ] || die "the payload derived Argon2 in managed code: no system libargon2 loaded"
  fi

  # The NativeAOT keypaste beside it must derive as the app does, which its doctor names.
  code=0
  "$payload/keypaste$exe" doctor --json > "$work/doctor.json" || code=$?
  [ "$code" -eq 0 ] || [ "$code" -eq 7 ] || die "keypaste doctor exited $code"
  argon2="$(jq -c '.[] | select(.area == "argon2")' "$work/doctor.json" | tr -d '\r')"
  echo "$argon2"
  [ "$(jq -r .status <<<"$argon2")" = ok ] \
    || die "the payload's keypaste derived Argon2 in managed code: $(jq -r .says <<<"$argon2")"
  where="$(jq -r '.where // ""' <<<"$argon2")"
  if [ -n "$carried" ]; then
    case "$where" in
      *"$carried") ;;
      *) die "the payload's keypaste derived Argon2 with ${where:-a system library}, not the $carried it carries" ;;
    esac
  fi

  REPORTED="$("$bin" --version | tr -d '[:space:]')"
  echo "binary reports $REPORTED"
  if [ "${GITHUB_REF_TYPE:-}" = tag ]; then
    want="${GITHUB_REF_NAME#v}"
    [ "$REPORTED" = "$want" ] || die "tag $GITHUB_REF_NAME says $want but the binary reports $REPORTED"
    VERSION="$want"
  else
    VERSION="$REPORTED-dryrun"
  fi
  output reported "$REPORTED"
  output version "$VERSION"
}

package_payload() {
  local out=artifacts/dist stage=artifacts/stage archive name image bundle
  [ -n "${VERSION:-}" ] && [ -n "${REPORTED:-}" ] || die 'VERSION and REPORTED are unset; the payload phase resolves them'
  archive="$(jq -r .archive <<<"$target")"

  mkdir -p "$out"
  rm -rf "$stage"; mkdir -p "$stage"
  cp -R "$payload"/. "$stage"/
  rm -rf "$stage"/*.pdb "$stage"/*.dSYM
  cp LICENSE THIRD_PARTY_NOTICES.md "$stage"/
  name="keypaste-app-${VERSION}-${rid}"
  if [ "$archive" = zip ]; then
    (cd "$stage" && /c/Windows/System32/tar.exe -a -c -f "../dist/$name.zip" ./*)
  else
    # Exclude macOS AppleDouble metadata from release archives.
    COPYFILE_DISABLE=1 tar -czf "$out/$name.tar.gz" -C "$stage" .
  fi
  write_sha256 "$out" "$name.$archive"
  ls -l "$out"

  bash scripts/verify-publisher-metadata.sh "$stage"
  bash scripts/third-party-notices.sh check desktop "$stage/THIRD_PARTY_NOTICES.md"

  if declares appimage; then
    if [ "${GITHUB_ACTIONS:-}" = true ]; then
      bash scripts/apt-install.sh --no-install-recommends squashfs-tools desktop-file-utils file
    fi
    image="$(bash scripts/build-linux-appimage.sh "$stage" "$VERSION" "$out")"
    bash scripts/verify-linux-appimage.sh "$image" "$VERSION" "$REPORTED" "$stage"
    bash scripts/verify-no-icu.sh "$image"
    write_sha256 "$out" "$(basename "$image")"
  fi

  if declares deb; then
    if [ "${GITHUB_ACTIONS:-}" = true ]; then
      bash scripts/apt-install.sh --no-install-recommends rpm cpio
    fi
    linux_packages=()
    while IFS= read -r package; do linux_packages+=("$package"); done < <(bash scripts/build-linux-packages.sh "$stage" "$VERSION" "$out")
    [ "${#linux_packages[@]}" -eq 2 ] || die "build-linux-packages.sh named ${#linux_packages[@]} files, not the .deb and the .rpm"
    bash scripts/verify-linux-packages.sh "${linux_packages[@]}" "$VERSION" "$REPORTED" "$stage"
    for package in "${linux_packages[@]}"; do write_sha256 "$out" "$(basename "$package")"; done
  fi

  if declares dmg; then
    # The zipped bundle is the DMG's input and no release package, so it stays out of artifacts/dist.
    bundle="$(bash scripts/build-macos-app.sh "$stage" "$VERSION" "$REPORTED" artifacts/bundle)"
    output zip "$bundle"
    # Every build's bundle, as install-desktop checks only a dispatched candidate's installed copy.
    bash scripts/verify-macos-cli-link.sh "$bundle" "$REPORTED"
    image="$(bash scripts/build-macos-dmg.sh "$bundle" "$VERSION" "$REPORTED" "$out")"
    write_sha256 "$out" "$(basename "$image")"
  fi
}

if [ "$phase" != package ]; then publish_payload; fi
if [ "$phase" != payload ]; then package_payload; fi

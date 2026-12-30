#!/usr/bin/env bash
# Builds, from this commit, one unpublished desktop candidate per numeric version, for installing over one
# another. Nothing here is signed, attested or published.
#
# Each candidate carries the `upgrade` prerelease suffix, so no real release can be confused with it, and its
# binary must report the version it was asked for before the package is built.
#
# Build logs go to stderr; the paths of the packages are the lines on stdout, in the order asked for.
#
# Usage: build-upgrade-candidates.sh <rid> <out-dir> <numeric-version>...
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly SUFFIX='upgrade'

die() { echo "::error::$*" >&2; exit 1; }

[ $# -ge 3 ] || die 'usage: build-upgrade-candidates.sh <rid> <out-dir> <numeric-version>...'
rid="$1" out="$2"
shift 2
case "$rid" in win-* | linux-* | osx-*) ;; *) die "$rid has no desktop package to upgrade" ;; esac
# The Windows package is the app's Windows target, as package.yml publishes it.
framework=net11.0
case "$rid" in win-*) framework=net11.0-windows10.0.19041.0 ;; esac

mkdir -p "$out"
# Each candidate carries the libargon2 its release package does.
"$ROOT/scripts/build-argon2.sh" "$rid" >&2
for prefix in "$@"; do
  case "$prefix" in
    [0-9]*.[0-9]*.[0-9]*) ;;
    *) die "$prefix is not a numeric version, which an MSI ProductVersion and a bundle version need" ;;
  esac
  version="$prefix-$SUFFIX"
  published="$ROOT/artifacts/app/$rid"
  stage="$ROOT/artifacts/stage"
  rm -rf "$published" "$stage"
  dotnet publish "$ROOT/src/Keypaste.Desktop/Keypaste.Desktop.csproj" -c Release -r "$rid" -f "$framework" --self-contained \
    --no-restore -o "$published" -p:VersionPrefix="$prefix" -p:VersionSuffix="$SUFFIX" >&2

  "$ROOT/scripts/publish-desktop-bridge.sh" "$rid" "$published" -p:VersionPrefix="$prefix" -p:VersionSuffix="$SUFFIX" >&2

  binary="$published/keypaste-app"
  case "$rid" in win-*) binary="$published/keypaste-app.exe" ;; esac
  "$binary" --selftest >&2
  reported="$("$binary" --version | tr -d '[:space:]')"
  [ "$reported" = "$version" ] || die "the binary reports $reported, not $version"

  mkdir -p "$stage"
  cp -R "$published"/. "$stage"/
  rm -rf "$stage"/*.pdb "$stage"/*.dSYM
  cp "$ROOT/LICENSE" "$ROOT/THIRD_PARTY_NOTICES.md" "$stage"/
  case "$rid" in
    win-*)
      "$ROOT/scripts/build-windows-installer.sh" "$stage" "$version" "$reported" "$out"
      ;;
    osx-*)
      # The DMG is the macOS candidate (release-targets.json); the zip it is made from is not one.
      zip="$("$ROOT/scripts/build-macos-app.sh" "$stage" "$version" "$reported" "$out")"
      "$ROOT/scripts/build-macos-dmg.sh" "$zip" "$version" "$reported" "$out"
      rm -f "$zip"
      ;;
    *)
      image="$("$ROOT/scripts/build-linux-appimage.sh" "$stage" "$version" "$out")"
      "$ROOT/scripts/verify-linux-appimage.sh" "$image" "$version" "$reported" "$stage" >&2
      echo "$image"
      ;;
  esac
done

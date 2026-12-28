#!/usr/bin/env bash
# Puts the pinned KeePassXC on a runner and prints the path of its keepassxc-cli, once it reports the pinned version.
#
# One owner for the versions and the digests: every workflow that needs KeePassXC calls this, so no copy can drift from
# the one the compat gate proves. Windows and macOS take upstream's 2.8.0; Linux takes ubuntu-24.04's own package at
# 2.7.6, so CI also reads with docs/security-model.md law 14's oldest 2.7. ubuntu-22.04 packages 2.6.6, below the law, so none is
# pinned there: a job that builds on 22.04 for its glibc floor has its binary read by KeePassXC on 24.04. Alpine 3.23, the
# musl CLI's floor, takes its own package at 2.7.11.
#
# Install logs go to stderr; the path of keepassxc-cli is the only line on stdout.
#
# Usage: install-keepassxc.sh [dest-dir]   (default: the working directory; on macOS the app goes to /Applications,
#        on Linux apt or apk installs it)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly VERSION='2.8.0'
# In-repo checksums remain independent of the download origin.
readonly WINDOWS_SHA256='48ff4f088e9ce70e241da1270e5081528dba77c38b17dae4aa6690ffc50fc828'
readonly WINDOWS_ARM64_SHA256='408a44bc121d089ec7c63945fce0774044aea82316a4094033a9524493ab512e'
readonly MACOS_SHA256='85f0e75e258ef513f0fc7f5bf470cad0943b7d7e8191b2171f9898ad32e62b9c'
readonly MACOS_INTEL_SHA256='28492c5535570020179150b2871b3c54abd032cbb8cdee2f1b3fa7c46cdba43e'
readonly RELEASE="https://github.com/keepassxreboot/keepassxc/releases/download/$VERSION"
readonly UBUNTU_2404_PACKAGE='2.7.6+dfsg.1-1build3'
readonly ALPINE_323_PACKAGE='2.7.11-r0'

die() { echo "::error::$*" >&2; exit 1; }

[ $# -le 1 ] || die 'usage: install-keepassxc.sh [dest-dir]'
dest="${1:-$PWD}"
mkdir -p "$dest"
expected=$VERSION

case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*)
    # shellcheck source=scripts/lib/rid.sh
    . "$ROOT/scripts/lib/rid.sh"
    case "$(host_rid)" in
      win-arm64) zip="KeePassXC-$VERSION-ARM64.zip" sha256=$WINDOWS_ARM64_SHA256 ;;
      *) zip="KeePassXC-$VERSION-x64.zip" sha256=$WINDOWS_SHA256 ;;
    esac
    "$ROOT/scripts/fetch-pinned-asset.sh" "$RELEASE/$zip" "$sha256" "$dest/$zip" >&2
    # Git Bash's GNU tar cannot read ZIP files; Windows supplies bsdtar.
    bsdtar='/c/Windows/System32/tar.exe'
    [ -x "$bsdtar" ] || die "$bsdtar not found"
    "$bsdtar" -xf "$dest/$zip" -C "$dest" >&2
    # Printed in POSIX form, whatever form the destination came in: every caller runs it from bash.
    cli="$(cygpath -u "$dest/${zip%.zip}/keepassxc-cli.exe")"
    ;;
  Darwin)
    # Upstream's rebuild: the first 2.8.0 image's Qt traps on its wait cursor on macOS 15.8.2 (keepassxc#13822).
    case "$(uname -m)" in
      arm64) dmg="KeePassXC-$VERSION-1-arm64.dmg" sha256=$MACOS_SHA256 ;;
      x86_64) dmg="KeePassXC-$VERSION-1-x86_64.dmg" sha256=$MACOS_INTEL_SHA256 ;;
      *) die "no macOS build is pinned for $(uname -m)" ;;
    esac
    "$ROOT/scripts/fetch-pinned-asset.sh" "$RELEASE/$dmg" "$sha256" "$dest/$dmg" >&2
    mount="$dest/keepassxc-dmg"
    hdiutil attach -quiet -nobrowse -readonly -mountpoint "$mount" "$dest/$dmg" >&2
    rm -rf /Applications/KeePassXC.app
    ditto "$mount/KeePassXC.app" /Applications/KeePassXC.app
    hdiutil detach -quiet "$mount" >&2
    cli=/Applications/KeePassXC.app/Contents/MacOS/keepassxc-cli
    ;;
  Linux)
    # Read, not sourced: os-release sets VERSION, which this script holds read-only, even in a subshell.
    os_field() { sed -n "s/^$1=\"\{0,1\}\([^\"]*\)\"\{0,1\}\$/\1/p" /etc/os-release; }
    release="$(os_field ID)-$(os_field VERSION_ID)"
    # Alpine's VERSION_ID names its patch release, such as 3.23.2.
    case "$release" in
      ubuntu-24.04)
        package=$UBUNTU_2404_PACKAGE
        "$ROOT/scripts/apt-install.sh" --no-install-recommends "keepassxc=$package" >&2
        expected=${package%%+*}
        ;;
      alpine-3.23.*)
        package=$ALPINE_323_PACKAGE
        apk add --no-cache "keepassxc=$package" >&2
        expected=${package%%-r*}
        ;;
      *) die "no KeePassXC package is pinned for $release; law 14's 2.7 is pinned for ubuntu-24.04 and alpine-3.23" ;;
    esac
    cli="$(command -v keepassxc-cli)" || die "keepassxc=$package installed no keepassxc-cli"
    ;;
  *) die 'this installs KeePassXC on Windows, macOS, Ubuntu or Alpine' ;;
esac

[ -x "$cli" ] || die "the pinned build holds no keepassxc-cli at $cli"
# macOS answers "KeePassXC 2.8.0", Linux "keepassxc-cli 2.7.6", and some builds the bare version.
reported="$("$cli" --version | tr -d '\r' | sed -n 1p)"
case "$reported" in
  "$expected" | "KeePassXC $expected" | "keepassxc-cli $expected") ;;
  *) die "keepassxc-cli at $cli reports '$reported', not the pinned $expected" ;;
esac
echo "$cli"

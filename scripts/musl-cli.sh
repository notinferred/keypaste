#!/usr/bin/env bash
# Run the musl CLI checks in containers on a native x64 runner. GitHub's own steps run on Ubuntu.
#   publish          Build the CLI with the pinned Alpine SDK and run its NativeAOT gates.
#   check [archive]  Install that tarball on the floor, then have Alpine's KeePassXC read what it writes.
#                    Before a release, ci supplies the binary and this script makes the test archive.
#   install          Exercise the published archive through the documented Linux install commands.
set -euo pipefail

readonly RID=linux-musl-x64
readonly SDK_IMAGE='mcr.microsoft.com/dotnet/sdk@sha256:e45a956765e71c38aec75534672dfdd4f2395ef652d1cf8717016e181edcbeb6' # 11.0.101-alpine3.24-aot-amd64
readonly FLOOR_IMAGE='alpine@sha256:469c9ea410b9215eaee7976ba6c0639039b444be8e5d638f7abbada189971eb2' # 3.23
# What verify.sh and the gates run with, beyond Alpine's base: GNU coreutils' timeout and od, procps' ps, and the
# compilers, make and OpenSSL 3 build-libsodium.sh uses.
readonly TOOLS='bash coreutils procps findutils file git jq curl'
readonly BUILD='build-base clang lld zlib-dev openssl argon2-libs'

die() { echo "::error::$*" >&2; exit 1; }

usage='usage: musl-cli.sh publish | check [archive] | install'
case "$#:${1:-}" in 1:publish | 1:check | 2:check | 1:install) ;; *) die "$usage" ;; esac
[ "$(uname -s)-$(uname -m)" = Linux-x86_64 ] || die "the Alpine check needs a native x64 Linux runner"
command -v docker >/dev/null 2>&1 || die 'no docker; the musl CLI is built and checked in containers'

if [ "$1" = install ]; then
  [ "${KEYPASTE_RID:-}" = "$RID" ] || die "expected a $RID install"
  [ -n "${KEYPASTE_EXPECT_VERSION:-}" ] || die 'missing published version'
  doc="${KEYPASTE_INSTALL_DOC:-$PWD/docs/install.md}"
  [ -f "$doc" ] || die "no install page at $doc"
  docker run --rm -v "$PWD:$PWD:ro" -w "$PWD" -v "$doc:/install.md:ro" \
    -e KEYPASTE_INSTALL_DOC=/install.md -e KEYPASTE_RID -e KEYPASTE_EXPECT_VERSION "$FLOOR_IMAGE" sh -euc '
      apk add --no-cache bash coreutils curl >/dev/null
      bash scripts/verify-install.sh "$KEYPASTE_RID" --negative --version "$KEYPASTE_EXPECT_VERSION"'
  exit 0
fi

owner="$(stat -c %u:%g . 2>/dev/null || stat -f %u:%g .)"
packages="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
mkdir -p "$packages"
# The same paths inside as outside, so what a build records of its paths holds on both sides.
container=(--rm -v "$PWD:$PWD" -w "$PWD" -v "$packages:$packages"
  -e KEYPASTE_RID="$RID" -e KEYPASTE_RELEASE_VERSION -e CI -e GITHUB_ACTIONS -e NUGET_PACKAGES="$packages" -e OWNER="$owner")

# Both containers run as root for apk and hand what they wrote back to the runner on exit.
cleanup="trap 'chown -R \"\$OWNER\" artifacts \"\$NUGET_PACKAGES\" 2>/dev/null || true' EXIT"

case "$1" in
  publish)
    container+=(-e TOOLS="$TOOLS" -e BUILD="$BUILD")
    script="$(cat <<'BUILD'
      apk add --no-cache $TOOLS $BUILD >/dev/null
      git config --global --add safe.directory "$PWD"
      bash scripts/verify.sh aot --prepare-only
BUILD
)"
    docker run "${container[@]}" "$SDK_IMAGE" sh -euc "$cleanup; $script"
    ;;
  check)
    if [ "$#" -eq 2 ]; then
      archive="$2"
    else
      archive=artifacts/dist/keypaste-ci-$RID.tar.gz
      mkdir -p artifacts/dist
      tar -czf "$archive" LICENSE THIRD_PARTY_NOTICES.md -C "artifacts/release/$RID" keypaste
      (cd artifacts/dist && sha256sum "${archive##*/}" > "${archive##*/}.sha256")
    fi
    [ -f "$archive" ] && [ -f "$archive.sha256" ] || die "missing archive or checksum for $archive"
    container+=(-e ARCHIVE="$archive" -e TOOLS="$TOOLS")
    script="$(cat <<'CHECK'
      # Use only Alpine base until the installed binary proves it runs on the floor.
      bin="$HOME/.local/bin/keypaste"
      mkdir -p "$HOME/.local/bin" /tmp/unpack
      (cd "$(dirname "$ARCHIVE")" && sha256sum -c "$(basename "$ARCHIVE").sha256")
      tar -xzf "$ARCHIVE" -C /tmp/unpack
      mv /tmp/unpack/keypaste "$bin"
      version="$("$bin" --version)"
      echo "Installed $version on Alpine $(cat /etc/alpine-release)"
      [ "$version" = "${KEYPASTE_RELEASE_VERSION:-$version}" ] && [ -n "$version" ] || exit 1
      "$bin" --selftest

      apk add --no-cache $TOOLS argon2-libs >/dev/null
      git config --global --add safe.directory "$PWD"
      KPXC_CLI="$(bash scripts/install-keepassxc.sh)"
      export KPXC_CLI
      bash scripts/verify.sh aot --test-only
CHECK
)"
    docker run "${container[@]}" "$FLOOR_IMAGE" sh -euc "$cleanup; $script"
    ;;
esac

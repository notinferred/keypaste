#!/usr/bin/env bash
# Downloads a build tool and keeps it only if its SHA-256 is the pin.
#
# The file is written to <out> only after its digest matches; a mismatch leaves nothing behind for a
# later step to pick up by name, and is never retried.
#
# A failed download is tried again, up to five times with a growing pause, since a release host's error
# page fails a whole CI job otherwise. A file whose digest matched is kept in the cache, named by that
# digest, and served from there once its digest matches again: KEYPASTE_PINNED_CACHE, or on a GitHub
# runner ~/.cache/keypaste-pinned, which the workflows keep with actions/cache.
#
# Usage: fetch-pinned-asset.sh <url> <sha256> <out>
#        fetch-pinned-asset.sh --unpinned <url> <out>   for a file another check verifies, such as a signature
#        fetch-pinned-asset.sh --selftest
# Environment: KEYPASTE_FETCH_PAUSE   the first pause in seconds between attempts (default 2), doubled each time
set -euo pipefail

die() { echo "::error::$*" >&2; exit 1; }

# Read on stdin, so the digest is never prefixed: GNU coreutils escapes a name holding a backslash
# by putting one in front of the line, and a Windows destination path is full of them.
sha256_of() {
  if command -v sha256sum >/dev/null 2>&1; then sha256sum < "$1" | cut -d' ' -f1
  else shasum -a 256 < "$1" | cut -d' ' -f1
  fi
}

readonly ATTEMPTS=5

cache_dir() {
  if [ -n "${KEYPASTE_PINNED_CACHE:-}" ]; then echo "$KEYPASTE_PINNED_CACHE"
  elif [ "${GITHUB_ACTIONS:-}" = true ]; then echo "$HOME/.cache/keypaste-pinned"
  fi
}

# download <url> <out>: the URL's bytes in <out>, tried again with a growing pause, or nothing and a failure.
download() {
  local url="$1" out="$2" attempt pause="${KEYPASTE_FETCH_PAUSE:-2}"
  for attempt in $(seq 1 "$ATTEMPTS"); do
    rm -f "$out"
    if curl -fsSL --connect-timeout 30 --max-time 900 -o "$out" "$url"; then return 0; fi
    rm -f "$out"
    [ "$attempt" -lt "$ATTEMPTS" ] || break
    echo "could not download $url (attempt $attempt of $ATTEMPTS); trying again in ${pause}s" >&2
    sleep "$pause"
    pause=$((pause * 2))
  done
  return 1
}

fetch() {
  local url="$1" want="$2" out="$3" partial observed cache cached
  case "$want" in
    *[!0-9a-f]*) die "pin '$want' for $url is not a lowercase SHA-256" ;;
  esac
  [ "${#want}" -eq 64 ] || die "pin '$want' for $url is not a lowercase SHA-256"

  partial="$out.partial"
  rm -f "$partial" "$out"
  cache="$(cache_dir)"
  cached="${cache:+$cache/$want}"

  if [ -n "$cached" ] && [ -f "$cached" ] && cp "$cached" "$partial" && [ "$(sha256_of "$partial")" = "$want" ]; then
    mv "$partial" "$out"
    echo "$(basename "$out"): $want matches its pin, from the cache"
    return 0
  fi
  # A cached copy that no longer matches is dropped and fetched again, never used.
  rm -f "$partial"
  [ -z "$cached" ] || rm -f "$cached"

  download "$url" "$partial" || die "could not download $url"
  observed="$(sha256_of "$partial")"
  if [ "$observed" != "$want" ]; then
    rm -f "$partial"
    die "$url has SHA-256 $observed; the pin is $want"
  fi
  if [ -n "$cached" ] && mkdir -p "$cache" && cp "$partial" "$cached.partial"; then mv "$cached.partial" "$cached"; fi
  mv "$partial" "$out"
  echo "$(basename "$out"): $observed matches its pin"
}

selftest() {
  local url pin
  work="$(mktemp -d)"
  trap 'rm -rf "$work"' EXIT
  # No runner's cache: each case below fetches afresh until the cache's own cases.
  unset GITHUB_ACTIONS KEYPASTE_PINNED_CACHE
  printf 'pinned tool bytes\n' > "$work/tool"
  pin="$(sha256_of "$work/tool")"
  url="file://$work/tool"
  if command -v cygpath >/dev/null 2>&1; then url="file:///$(cygpath -m "$work/tool")"; fi

  ( fetch "$url" "$pin" "$work/accepted" ) >/dev/null || die "selftest: the pinned bytes were refused"
  cmp -s "$work/tool" "$work/accepted" || die "selftest: the accepted file is not the pinned bytes"

  printf 'pinned tool byteS\n' > "$work/tool"
  if ( fetch "$url" "$pin" "$work/changed" ) 2>/dev/null; then die "selftest: a changed byte was accepted"; fi
  [ ! -e "$work/changed" ] && [ ! -e "$work/changed.partial" ] || die "selftest: a refused download was left on disk"

  if ( fetch "$url" "$(printf '%s' "$pin" | tr '[:lower:]' '[:upper:]')" "$work/malformed" ) 2>/dev/null; then die "selftest: a malformed pin was accepted"; fi

  # A destination whose path holds backslashes, which is every Windows destination. Reading the
  # digest from the named file made coreutils escape it, and the pinned bytes were refused.
  printf 'pinned tool bytes\n' > "$work/tool"
  local backslashed
  if command -v cygpath >/dev/null 2>&1; then backslashed="$(cygpath -w "$work")\\accepted-windows"
  else backslashed="$work/back\\slashed"
  fi
  ( fetch "$url" "$pin" "$backslashed" ) >/dev/null || die "selftest: a destination path holding a backslash refused the pinned bytes"
  cmp -s "$work/tool" "$backslashed" || die "selftest: the file written to a backslashed path is not the pinned bytes"

  # The cache: a matching copy is served without the network, and one that no longer matches is fetched again.
  export KEYPASTE_PINNED_CACHE="$work/cache" KEYPASTE_FETCH_PAUSE=0
  ( fetch "$url" "$pin" "$work/to-cache" ) >/dev/null || die "selftest: the pinned bytes were refused with a cache"
  [ -f "$KEYPASTE_PINNED_CACHE/$pin" ] || die "selftest: the matching bytes were not cached by their digest"
  ( fetch "file:///nowhere/keypaste-missing" "$pin" "$work/from-cache" ) >/dev/null || die "selftest: a cached copy was not served"
  cmp -s "$work/tool" "$work/from-cache" || die "selftest: the cached copy served is not the pinned bytes"
  printf 'tampered\n' > "$KEYPASTE_PINNED_CACHE/$pin"
  ( fetch "$url" "$pin" "$work/refetched" ) >/dev/null || die "selftest: a cached copy that no longer matches was not fetched again"
  cmp -s "$work/tool" "$work/refetched" || die "selftest: a tampered cached copy was used"
  printf 'tampered\n' > "$KEYPASTE_PINNED_CACHE/$pin"
  if ( fetch "file:///nowhere/keypaste-missing" "$pin" "$work/tampered" ) 2>/dev/null; then die "selftest: a tampered cached copy was accepted"; fi
  [ ! -e "$work/tampered" ] || die "selftest: a tampered cached copy was left on disk"

  # A download that keeps failing ends after its attempts, leaving nothing.
  if ( download "file:///nowhere/keypaste-missing" "$work/missing" ) 2>/dev/null; then die "selftest: a missing file downloaded"; fi
  [ ! -e "$work/missing" ] || die "selftest: a failed download was left on disk"
  unset KEYPASTE_PINNED_CACHE KEYPASTE_FETCH_PAUSE

  echo "fetch-pinned-asset.sh: pinned bytes accepted, including to a backslashed path and from the cache; a changed byte, a malformed pin and a tampered cached copy refused, leaving nothing"
}

case "${1:-}" in
  --selftest) [ $# -eq 1 ] || die "usage: fetch-pinned-asset.sh --selftest"; selftest ;;
  --unpinned) [ $# -eq 3 ] || die "usage: fetch-pinned-asset.sh --unpinned <url> <out>"; download "$2" "$3" || die "could not download $2" ;;
  *) [ $# -eq 3 ] || die "usage: fetch-pinned-asset.sh <url> <sha256> <out>"; fetch "$1" "$2" "$3" ;;
esac

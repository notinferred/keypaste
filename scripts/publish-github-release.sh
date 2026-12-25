#!/usr/bin/env bash
# Copies a published release from dl.keypaste.com to GitHub Releases, or rehearses the copy without writing to GitHub.
#
# Usage:
#   publish-github-release.sh --download <version> <dir>   # what dl.keypaste.com serves, held to its attestations
#   publish-github-release.sh --publish <version> <dir>    # needs GH_TOKEN with contents: write
#   publish-github-release.sh --rehearse <version> <dir>   # needs GH_TOKEN with contents: read
#   publish-github-release.sh --selftest
# COMPONENTS names the release's components. release-completion.sh lists each one's files.
set -euo pipefail

need_components() { [ -n "${COMPONENTS:-}" ] || { echo "::error::COMPONENTS names no released component" >&2; exit 1; }; }

usage() {
  echo "usage: publish-github-release.sh --download|--publish|--rehearse <version> <dir> | --selftest" >&2
  exit 1
}

case "${1:-}" in
  --selftest)
    [ "$#" -eq 1 ] || usage
    exec python3 -B scripts/verify-github-release.py ;;
  --download)
    [ "$#" -eq 3 ] || usage
    need_components
    for component in $COMPONENTS; do
      scripts/verify-provenance.sh --component "$component" "$2" "$3"
    done
    exit ;;
  --publish | --rehearse)
    [ "$#" -eq 3 ] || usage
    need_components ;;
  *) usage ;;
esac

# The whole list is written before it is read, so a listing that fails partway can't pass for a smaller release.
names="$(mktemp)"
trap 'rm -f "$names"' EXIT
for component in $COMPONENTS; do
  for field in names manifest-name bundle-name; do
    scripts/release-completion.sh --component "$component" "$field" "$2" >> "$names"
  done
done

case "$1" in
  --publish) python3 -I scripts/github_release.py "$@" < "$names" ;;
  --rehearse) python3 -B scripts/verify-github-release.py "$@" < "$names" ;;
esac

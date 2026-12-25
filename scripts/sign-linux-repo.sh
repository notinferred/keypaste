#!/usr/bin/env bash
# Signs a published release's apt and dnf metadata with keypaste's repository key on the founder's own computer, so the
# key never reaches CI or an agent, and hands the signatures to publish-linux-repo.yml, which uploads them (docs/RELEASE.md).
#
# What it refuses, before anything is signed:
#   - a version release-targets.json does not record published for the app and advertised, or a prerelease;
#   - a release whose public bytes verify-provenance.sh does not find attested by release.yml for its own tag;
#   - a live repository that already names this version or a later one;
#   - a key whose fingerprint is not packaging/linux/keypaste.asc's, the public key the repository publishes;
#   - a computer with no memory-backed folder for the key: a RAM disk on macOS, /dev/shm on Linux;
#   - a gh with no login, which could not hand the signatures on.
#
# The key is read from KEYPASTE_REPO_SIGNING_KEY, which `keypaste get` fills for this one command alone, imported into a
# GnuPG home on that memory-backed folder, and removed with it on any exit. It writes three signatures, InRelease and
# Release.gpg over dists/stable/Release and repomd.xml.asc over rpm/repodata/repomd.xml, checks each with the public key,
# and dispatches publish-linux-repo.yml on main with them as inputs, with the person's own gh login. It holds no bucket
# credential: the workflow checks each signature again and uploads with the release workflow's.
#
# After a withdrawal, with --back-to, it signs instead the last known good's metadata that publish-linux-repo.yml's
# prepare run rebuilt dated now, once it finds that run on main, the live version withdrawn and the metadata naming
# exactly the published release's packages, dated later; the old signed metadata is never served again.
#
# Usage:
#   KEYPASTE_REPO_SIGNING_KEY="$(keypaste get <item> --field KEYPASTE_REPO_SIGNING_KEY --reveal)" scripts/sign-linux-repo.sh <version>
#   KEYPASTE_REPO_SIGNING_KEY="$(keypaste get <item> --field KEYPASTE_REPO_SIGNING_KEY --reveal)" scripts/sign-linux-repo.sh --back-to <version> <prepare-run-id>
# Never put the key in a file, a shell profile or an argument.
#
# Environment:
#   KEYPASTE_REPO_SIGNING_KEY     the secret key, exported by gpg and base64-encoded on one line
#   KEYPASTE_RELEASE_DEFINITION   the definition to read (default: release-targets.json)
set -euo pipefail

# The key leaves the environment first, so no program this script starts inherits it.
signing_key="${KEYPASTE_REPO_SIGNING_KEY:-}"
unset KEYPASTE_REPO_SIGNING_KEY
# A GnuPG home the person's environment names is never this script's to use or delete.
unset GNUPGHOME

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-$ROOT/release-targets.json}"
readonly ORIGIN='https://dl.keypaste.com'
readonly PUBLIC_KEY="$ROOT/packaging/linux/keypaste.asc"

die() { echo "error: $*" >&2; exit 1; }
# shellcheck source=scripts/lib/linux-repo.sh
. "$ROOT/scripts/lib/linux-repo.sh"

back_run=''
case "${1:-}" in
  --back-to) [ $# -eq 3 ] || die "usage: ... scripts/sign-linux-repo.sh --back-to <version> <prepare-run-id>"; version="$2" back_run="$3" ;;
  *) [ $# -eq 1 ] || die "usage: ... scripts/sign-linux-repo.sh <version>"; version="$1" ;;
esac
[ -z "$back_run" ] || [[ "$back_run" =~ ^[0-9]+$ ]] || die "$back_run is not a workflow run id"
for tool in gpg gpgv curl jq tar gzip gh base64; do command -v "$tool" >/dev/null 2>&1 || die "no $tool on this computer"; done
[ -n "$signing_key" ] || die "KEYPASTE_REPO_SIGNING_KEY is unset; the usage at the top of this script fills it from keypaste get for this one command"
[ -f "$PUBLIC_KEY" ] || die "no public key at $PUBLIC_KEY"
gh auth status >/dev/null 2>&1 || die "gh has no login, so the signatures could not reach publish-linux-repo.yml; run gh auth login first"
linux_repo_require_advertised "$DEFINITION" "$version"
repo="$(jq -r '.components.app.provenance.repository // empty' "$DEFINITION" | tr -d '\r')"
[ -n "$repo" ] || die "$DEFINITION names no provenance repository for the app"

# The key's home lives in memory only, and goes with everything else this run made.
work="$(mktemp -d)"
ramdisk='' memory='' gnupg_home=''
cleanup() {
  if [ -n "$gnupg_home" ]; then GNUPGHOME="$gnupg_home" gpgconf --kill all >/dev/null 2>&1 || true; fi
  if [ -n "$memory" ]; then rm -rf "$memory"; fi
  if [ -n "$ramdisk" ]; then hdiutil detach "$ramdisk" -force >/dev/null 2>&1 || echo "warning: detach the RAM disk $ramdisk by hand" >&2; fi
  rm -rf "$work"
}
trap cleanup EXIT
trap 'exit 130' INT TERM
case "$(uname -s)" in
  Darwin)
    ramdisk="$(hdiutil attach -nomount ram://32768 | awk '{print $1}')"
    [ -n "$ramdisk" ] || die "no RAM disk; the key is kept off the drive"
    diskutil erasevolume HFS+ "kp-sign-$$" "$ramdisk" >/dev/null
    [ -d "/Volumes/kp-sign-$$" ] || die "the RAM disk did not mount at /Volumes/kp-sign-$$"
    memory="/Volumes/kp-sign-$$/run" ;;
  Linux)
    [ -d /dev/shm ] || die "no /dev/shm; the key is kept off the drive"
    memory="$(mktemp -d /dev/shm/kp-sign-XXXXXX)" ;;
  *) die "no memory-backed folder known on $(uname -s)" ;;
esac
mkdir -p "$memory"
mkdir -m 700 "$memory/gnupg"
gnupg_home="$memory/gnupg"
export GNUPGHOME="$gnupg_home"

# 1. The release as published, attested by release.yml for its tag.
linux_repo_fetch "$ROOT" "$DEFINITION" "$version" "$work"

if [ -z "$back_run" ]; then
  # 2. Only forward.
  linux_repo_require_forward "$ORIGIN" "$version" "$work" later
else
  # 2. Only back to the last known good, from a withdrawn version, with the metadata the prepare run on main rebuilt.
  linux_repo_require_back_to "$ORIGIN" "$DEFINITION" "$version" "$work" "$ROOT"
  [ "$(gh run view "$back_run" --repo "$repo" --json workflowName,headBranch,conclusion --jq '"\(.workflowName) \(.headBranch) \(.conclusion)"')" = 'publish-linux-repo main success' ] \
    || die "run $back_run is not a successful publish-linux-repo.yml run on main"
  gh run download "$back_run" --repo "$repo" --name "back-to-$version" --dir "$work/rebuilt" || die "run $back_run holds no back-to-$version"
  linux_repo_check_rebuilt "$work" "$work/rebuilt"
  rm -rf "$work/dists" "$work/rpm"
  cp -R "$work/rebuilt/dists" "$work/rebuilt/rpm" "$work/"
  cp "$work/rebuilt/keypaste.sources" "$work/rebuilt/keypaste.repo" "$work/"
fi

# 3. The key, from the vault, matching the published public key.
gpg --batch --quiet --import "$PUBLIC_KEY"
want="$(gpg --batch --with-colons --fingerprint | awk -F: '$1 == "fpr" {print $10; exit}')"
# One line of base64, so the key pastes into a single field.
printf '%s' "$signing_key" | base64 -d | gpg --batch --quiet --import
signing_key=
have="$(gpg --batch --with-colons --list-secret-keys | awk -F: '$1 == "fpr" {print $10; exit}')"
[ -n "$want" ] && [ "$have" = "$want" ] || die "the vault's key is ${have:-none}, not $want, the key packaging/linux/keypaste.asc publishes"

# 4. Sign, then check each signature with the public key alone, as the workflow will.
sign=(gpg --batch --yes --local-user "$want" --digest-algo SHA512)
"${sign[@]}" --clearsign -o "$work/dists/stable/InRelease" "$work/dists/stable/Release"
"${sign[@]}" --detach-sign --armor -o "$work/dists/stable/Release.gpg" "$work/dists/stable/Release"
"${sign[@]}" --detach-sign --armor -o "$work/rpm/repodata/repomd.xml.asc" "$work/rpm/repodata/repomd.xml"
linux_repo_verify_signatures "$PUBLIC_KEY" "$work"

# 5. Hand the signatures, and nothing else, to the workflow that uploads.
jq -n --arg version "$version" --arg back_run "$back_run" --rawfile in_release "$work/dists/stable/InRelease" \
  --rawfile release_gpg "$work/dists/stable/Release.gpg" --rawfile repomd_asc "$work/rpm/repodata/repomd.xml.asc" \
  '{version: $version, in_release: $in_release, release_gpg: $release_gpg, repomd_asc: $repomd_asc}
    + (if $back_run == "" then {} else {back_to_run: $back_run} end)' \
  | gh workflow run publish-linux-repo.yml --repo "$repo" --ref main --json >&2 \
  || die "publish-linux-repo.yml was not dispatched; nothing was published; run this again"
echo "keypaste $version's repository metadata is signed by $want and handed to publish-linux-repo.yml on $repo;"
echo "it is live once that run passes: gh run list --repo $repo --workflow publish-linux-repo.yml --limit 1"

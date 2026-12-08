#!/usr/bin/env bash
# Signs a published release's apt and dnf metadata with keypaste's repository key and makes it the live repository at
# dl.keypaste.com, on the founder's own computer, so the key never reaches CI or an agent (docs/RELEASE.md).
#
# What it refuses, before anything is signed:
#   - a version release-targets.json does not record published for the app and advertised, or a prerelease;
#   - a release whose public bytes verify-provenance.sh does not find attested by release.yml for its own tag;
#   - a live repository that already names this version or a later one;
#   - a key whose fingerprint is not packaging/linux/keypaste.asc's, the public key the repository publishes;
#   - a computer with no memory-backed folder for the key: a RAM disk on macOS, /dev/shm on Linux.
#
# The key is read from KEYPASTE_REPO_SIGNING_KEY, which `keypaste run` sets for this process alone, imported into a
# GnuPG home on that memory-backed folder, and removed with it on any exit. It writes dists/stable/ (Release, InRelease,
# Release.gpg, Packages, Packages.gz), rpm/repodata/, keypaste.asc and keypaste.gpg, and nothing else; publish-release.sh writes the
# version folders the metadata names. Each signature is checked with the public key before upload, and again as
# dl.keypaste.com serves it after.
#
# Usage:
#   keypaste run keypaste-repository --stage release -- scripts/sign-linux-repo.sh <version>
#
# Environment:
#   KEYPASTE_REPO_SIGNING_KEY                                   the secret key, exported by gpg and base64-encoded on one line
#   R2_ACCOUNT_ID, AWS_ACCESS_KEY_ID, AWS_SECRET_ACCESS_KEY     a token that writes the bucket keypaste-public-dl
#   KEYPASTE_RELEASE_DEFINITION                                 the definition to read (default: release-targets.json)
set -euo pipefail

# The secrets leave the environment first, so no program this script starts inherits them: the key stays in this shell
# alone and the bucket's credentials go only to aws.
signing_key="${KEYPASTE_REPO_SIGNING_KEY:-}"
r2_account="${R2_ACCOUNT_ID:-}" r2_key_id="${AWS_ACCESS_KEY_ID:-}" r2_secret="${AWS_SECRET_ACCESS_KEY:-}"
unset KEYPASTE_REPO_SIGNING_KEY R2_ACCOUNT_ID AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY
# A GnuPG home the person's environment names is never this script's to use or delete.
unset GNUPGHOME

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-$ROOT/release-targets.json}"
readonly ORIGIN='https://dl.keypaste.com'
readonly BUCKET='keypaste-public-dl'
readonly PUBLIC_KEY="$ROOT/packaging/linux/keypaste.asc"

die() { echo "error: $*" >&2; exit 1; }
jqr() { command jq -r "$@" | tr -d '\r'; }
sha256_of() {
  if command -v sha256sum >/dev/null 2>&1; then sha256sum < "$1" | cut -d' ' -f1; else shasum -a 256 < "$1" | cut -d' ' -f1; fi
}

[ $# -eq 1 ] || die "usage: keypaste run <project> --stage <stage> -- scripts/sign-linux-repo.sh <version>"
version="$1"
[[ "$version" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] \
  || die "$version is not a release version; the repository carries releases only, never a prerelease"
for tool in gpg gpgv aws curl jq tar gzip gh base64; do command -v "$tool" >/dev/null 2>&1 || die "no $tool on this computer"; done
[ -n "$signing_key" ] || die "KEYPASTE_REPO_SIGNING_KEY is unset; run this through keypaste run"
[ -n "$r2_account" ] && [ -n "$r2_key_id" ] && [ -n "$r2_secret" ] \
  || die "R2_ACCOUNT_ID, AWS_ACCESS_KEY_ID and AWS_SECRET_ACCESS_KEY are not all set; run this through keypaste run"
[ -f "$PUBLIC_KEY" ] || die "no public key at $PUBLIC_KEY; the key steps in docs/RELEASE.md commit it first"

# shellcheck disable=SC2016 # jq expands these variables, not bash.
[ "$(jqr --arg v "$version" '[.published[] | select(.version == $v and .component == "app" and .advertised == true)] | length' "$DEFINITION")" -ge 1 ] \
  || die "$DEFINITION does not record $version published for the app and advertised"
repository="$(jqr '.components.app.targets[] | select(.rid == "linux-x64") | .packages[] | select(.kind == "repository") | .pattern' "$DEFINITION" \
  | sed -e "s/{version}/$version/g" -e 's/{rid}/linux-x64/g')"
[ -n "$repository" ] || die "$DEFINITION declares no repository metadata for app/linux-x64"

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
bash "$ROOT/scripts/verify-provenance.sh" --component app "$version" "$work/release" >&2
[ -f "$work/release/$repository" ] || die "the published release holds no $repository"
tar -xzf "$work/release/$repository" -C "$work" dists rpm
[ ! -e "$work/dists/stable/InRelease" ] && [ ! -e "$work/rpm/repodata/repomd.xml.asc" ] || die "$repository already carries a signature"

# 2. Only forward: the live Packages names an earlier version, or there is none yet.
# Only a 404 means there is none; any other failure is no answer, and nothing is signed without one.
status="$(curl -sS -o "$work/live-Packages" -w '%{http_code}' "$ORIGIN/dists/stable/main/binary-amd64/Packages")" \
  || die "dl.keypaste.com did not answer for the live Packages; refusing without a verified answer"
if [ "$status" = 200 ]; then
  live="$(sed -n 's|^Filename: v\([0-9.]*\)/.*|\1|p' "$work/live-Packages" | head -n 1)"
  [ -n "$live" ] || die "the live Packages names no version; refusing without a verified answer"
  [ "$live" != "$version" ] || die "the live repository already carries $version"
  [ "$(printf '%s\n%s\n' "$live" "$version" | sort -V | tail -n 1)" = "$version" ] || die "the live repository carries $live, later than $version"
  echo "the live repository carries $live; moving it to $version" >&2
elif [ "$status" = 404 ]; then
  echo "no live repository yet; publishing the first, $version" >&2
else
  die "dl.keypaste.com answered $status for the live Packages; refusing without a verified answer"
fi

# 3. The key, from the vault, matching the published public key.
gpg --batch --quiet --import "$PUBLIC_KEY"
want="$(gpg --batch --with-colons --fingerprint | awk -F: '$1 == "fpr" {print $10; exit}')"
# One line of base64, so the key pastes into a single field.
printf '%s' "$signing_key" | base64 -d | gpg --batch --quiet --import
signing_key=
have="$(gpg --batch --with-colons --list-secret-keys | awk -F: '$1 == "fpr" {print $10; exit}')"
[ -n "$want" ] && [ "$have" = "$want" ] || die "the vault's key is ${have:-none}, not $want, the key packaging/linux/keypaste.asc publishes"
# apt reads a binary keyring as keypaste.gpg; dnf and rpm import the armored keypaste.asc.
gpg --batch --dearmor < "$PUBLIC_KEY" > "$work/keyring.gpg"

# 4. Sign, then check each signature with the public key alone.
sign=(gpg --batch --yes --local-user "$want" --digest-algo SHA512)
"${sign[@]}" --clearsign -o "$work/dists/stable/InRelease" "$work/dists/stable/Release"
"${sign[@]}" --detach-sign --armor -o "$work/dists/stable/Release.gpg" "$work/dists/stable/Release"
"${sign[@]}" --detach-sign --armor -o "$work/rpm/repodata/repomd.xml.asc" "$work/rpm/repodata/repomd.xml"
gpgv --keyring "$work/keyring.gpg" "$work/dists/stable/InRelease" 2>/dev/null || die "InRelease does not verify"
gpgv --keyring "$work/keyring.gpg" "$work/dists/stable/Release.gpg" "$work/dists/stable/Release" 2>/dev/null || die "Release.gpg does not verify"
gpgv --keyring "$work/keyring.gpg" "$work/rpm/repodata/repomd.xml.asc" "$work/rpm/repodata/repomd.xml" 2>/dev/null || die "repomd.xml.asc does not verify"

# 5. Upload: what the signed files name first, the signed files last, so a reader meets old or new and rarely a mix.
endpoint="https://${r2_account}.r2.cloudflarestorage.com"
put() { # put <file> <key> <cache-control>
  env AWS_ACCESS_KEY_ID="$r2_key_id" AWS_SECRET_ACCESS_KEY="$r2_secret" AWS_DEFAULT_REGION=auto aws s3 cp "$1" "s3://$BUCKET/$2" --endpoint-url "$endpoint" --cache-control "$3" --no-progress >&2
}
for file in "$work"/rpm/repodata/*; do
  case "$(basename "$file")" in repomd.xml | repomd.xml.asc) continue ;; esac
  put "$file" "rpm/repodata/$(basename "$file")" 'public, max-age=31536000, immutable'
done
put "$work/dists/stable/main/binary-amd64/Packages" dists/stable/main/binary-amd64/Packages no-cache
put "$work/dists/stable/main/binary-amd64/Packages.gz" dists/stable/main/binary-amd64/Packages.gz no-cache
put "$PUBLIC_KEY" keypaste.asc no-cache
put "$work/keyring.gpg" keypaste.gpg no-cache
for name in Release Release.gpg InRelease; do put "$work/dists/stable/$name" "dists/stable/$name" no-cache; done
put "$work/rpm/repodata/repomd.xml.asc" rpm/repodata/repomd.xml.asc no-cache
put "$work/rpm/repodata/repomd.xml" rpm/repodata/repomd.xml no-cache

# 6. What the origin serves now is what was signed here.
for key in dists/stable/Release dists/stable/Release.gpg dists/stable/InRelease dists/stable/main/binary-amd64/Packages \
  dists/stable/main/binary-amd64/Packages.gz rpm/repodata/repomd.xml rpm/repodata/repomd.xml.asc; do
  curl -fsS -H 'Cache-Control: no-cache' -o "$work/served" "$ORIGIN/$key" || die "$ORIGIN/$key is not served"
  [ "$(sha256_of "$work/served")" = "$(sha256_of "$work/$key")" ] || die "$ORIGIN/$key is not what was signed here"
done
echo "keypaste $version is the live apt and dnf repository at $ORIGIN, signed by $want"

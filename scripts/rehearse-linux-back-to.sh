#!/usr/bin/env bash
# Rehearses moving the Linux repository back to the last known good against a staging copy, with a throwaway key: the
# real publish-linux-repo.sh --prepare-back-to and --back-to, run on a ci run's packages, then a repository archive of
# what the moved-back origin serves, for exercise-linux-packages.sh to install from with apt and dnf.
#
# What is not the real thing, and why: the origin is a local folder that fake curl and aws read and write, since the
# rehearsal holds no bucket credential; verify-provenance.sh is a stand-in that copies the ci run's files, since no
# release.yml attestation exists for them; the key is a throwaway, since the repository key never reaches CI; and
# the definition is a scratch one where <good> is the last known good and <withdrawn> is published and withdrawn.
# Check the ci archive first, then index those same packages under the rehearsal's stable version and file names.
#
# Usage: rehearse-linux-back-to.sh <ci-files-dir> <out-dir>
#   <ci-files-dir>  a ci run's app-linux-<rid> and app-linux-repository artifacts together: every Linux target's .deb and
#                   .rpm and the repository archive naming them, any version
#   <out-dir>       receives the origin, repository archive, x64 packages, original binary-version and log
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly GOOD='9.9.8' WITHDRAWN='9.9.9'

die() { echo "::error::$*" >&2; exit 1; }
# shellcheck source=scripts/lib/linux-repo.sh
. "$ROOT/scripts/lib/linux-repo.sh"

[ $# -eq 2 ] || die "usage: rehearse-linux-back-to.sh <ci-files-dir> <out-dir>"
ci="$(cd "$1" && pwd)"
mkdir -p "$2"
out="$(cd "$2" && pwd)"
for tool in gpg gpgv jq apt-ftparchive createrepo_c dpkg-deb python3; do command -v "$tool" >/dev/null 2>&1 || die "no $tool"; done

name() { # the definition's file name for <kind> at <version>, for <rid> or linux-x64
  linux_repo_package_name "$ROOT/release-targets.json" "$1" "${3:-linux-x64}" "$2"
}
pattern="$(name deb VERSION)"
deb="$(find "$ci" -maxdepth 1 -type f -name "${pattern%%VERSION*}*${pattern#*VERSION}")"
[ -f "$deb" ] || die "$ci holds no single linux-x64 .deb"
version="$(basename "$deb")"
version="${version#"${pattern%%VERSION*}"}"
version="${version%"${pattern#*VERSION}"}"
bash "$ROOT/scripts/verify-linux-packages.sh" --repository "$ci/$(name repository "$version")" "$version" "$ci/"*.deb "$ci/"*.rpm

stage="$(mktemp -d)"
trap 'GNUPGHOME="$stage/gnupg" gpgconf --kill all >/dev/null 2>&1 || true; rm -rf "$stage"' EXIT

# The staging copy: this checkout's scripts, a throwaway public key and a scratch definition.
mkdir -p "$stage/root/packaging/linux" "$stage/bin" "$stage/release"
cp -R "$ROOT/scripts" "$stage/root/"
jq --arg good "$GOOD" --arg bad "$WITHDRAWN" '.published += [
    {version: $good, component: "app", advertised: true}, {version: $good, component: "cli", advertised: true},
    {version: $bad, component: "app", advertised: false}, {version: $bad, component: "cli", advertised: false}]' \
  "$ROOT/release-targets.json" > "$stage/root/release-targets.json"
export GNUPGHOME="$stage/gnupg"
mkdir -m 700 "$GNUPGHOME"
gpg --batch --quiet --passphrase '' --quick-generate-key 'throwaway rehearsal key' ed25519 sign 1d
gpg --batch --armor --export > "$stage/root/packaging/linux/keypaste.asc"

# The last known good, as published: its files under the definition's names, which verify-provenance.sh's stand-in hands over.
for rid in $(linux_repo_rids "$ROOT/release-targets.json"); do
  cp "$ci/$(name deb "$version" "$rid")" "$stage/release/$(name deb "$GOOD" "$rid")"
  cp "$ci/$(name rpm "$version" "$rid")" "$stage/release/$(name rpm "$GOOD" "$rid")"
done
bash "$ROOT/scripts/build-linux-packages.sh" --repository "$GOOD" "$stage/release" "$stage/release/"*.deb "$stage/release/"*.rpm
# Release records whole seconds. The subsequent rebuild must genuinely be later.
sleep 1
cat > "$stage/root/scripts/verify-provenance.sh" <<STANDIN
#!/usr/bin/env bash
# Stand-in for the rehearsal: the ci run's files, never attested by release.yml.
set -euo pipefail
dir="\${*: -1}"
mkdir -p "\$dir" && cp "$stage/release/"* "\$dir/"
STANDIN

# The origin: a folder, where the withdrawn version's Packages is live.
origin="$out/origin"
rm -rf "$origin"
mkdir -p "$origin/dists/stable/main/binary-amd64"
printf 'Package: keypaste\nFilename: v%s/%s\n' "$WITHDRAWN" "$(name deb "$WITHDRAWN")" > "$origin/dists/stable/main/binary-amd64/Packages"
cat > "$stage/bin/curl" <<'CURL'
#!/usr/bin/env bash
# curl over the rehearsal's origin folder: -o, -w '%{http_code}' and a URL under https://dl.keypaste.com/.
out='' write='' url=''
while [ $# -gt 0 ]; do
  case "$1" in -o) out="$2"; shift 2 ;; -w) write="$2"; shift 2 ;; -H) shift 2 ;; -*) shift ;; *) url="$1"; shift ;; esac
done
file="$REHEARSAL_ORIGIN/${url#https://dl.keypaste.com/}"
if [ -f "$file" ]; then cp "$file" "${out:-/dev/stdout}"; code=200; else code=404; fi
if [ -n "$write" ]; then printf '%s' "$code"; elif [ "$code" != 200 ]; then exit 22; fi
CURL
cat > "$stage/bin/aws" <<'AWS'
#!/usr/bin/env bash
# aws s3 cp into the rehearsal's origin folder.
[ "$1 $2" = 's3 cp' ] || { echo "rehearsal aws: only s3 cp" >&2; exit 1; }
key="${4#s3://*/}"
mkdir -p "$(dirname "$REHEARSAL_ORIGIN/$key")" && cp "$3" "$REHEARSAL_ORIGIN/$key"
AWS
chmod +x "$stage/bin/curl" "$stage/bin/aws" "$stage/root/scripts/verify-provenance.sh"
export PATH="$stage/bin:$PATH" REHEARSAL_ORIGIN="$origin" KEYPASTE_RELEASE_DEFINITION="$stage/root/release-targets.json"
export R2_ACCOUNT_ID=rehearsal AWS_ACCESS_KEY_ID=rehearsal AWS_SECRET_ACCESS_KEY=rehearsal

{
  echo "1. publish-linux-repo.sh --prepare-back-to $GOOD, with $WITHDRAWN live and withdrawn:"
  bash "$stage/root/scripts/publish-linux-repo.sh" --prepare-back-to "$GOOD" "$stage/back-to" 2>&1

  echo "2. Signed with the throwaway key, as sign-linux-repo.sh --back-to signs with the repository key:"
  sign=(gpg --batch --yes --digest-algo SHA512)
  mkdir -p "$stage/signatures"
  "${sign[@]}" --clearsign -o "$stage/signatures/InRelease" "$stage/back-to/dists/stable/Release"
  "${sign[@]}" --detach-sign --armor -o "$stage/signatures/Release.gpg" "$stage/back-to/dists/stable/Release"
  "${sign[@]}" --detach-sign --armor -o "$stage/signatures/repomd.xml.asc" "$stage/back-to/rpm/repodata/repomd.xml"
  echo "   InRelease, Release.gpg and repomd.xml.asc"

  echo "3. Old metadata, the published $GOOD's, signed again, refused:"
  mkdir -p "$stage/old/dists/stable" "$stage/old-signatures"
  tar -xzf "$stage/release/$(name repository "$GOOD")" -C "$stage/old" dists rpm keypaste.sources keypaste.repo
  "${sign[@]}" --clearsign -o "$stage/old-signatures/InRelease" "$stage/old/dists/stable/Release"
  "${sign[@]}" --detach-sign --armor -o "$stage/old-signatures/Release.gpg" "$stage/old/dists/stable/Release"
  "${sign[@]}" --detach-sign --armor -o "$stage/old-signatures/repomd.xml.asc" "$stage/old/rpm/repodata/repomd.xml"
  if bash "$stage/root/scripts/publish-linux-repo.sh" --back-to "$GOOD" "$stage/old" "$stage/old-signatures" > "$stage/old.log" 2>&1; then
    cat "$stage/old.log"; die "--back-to published the old metadata"
  fi
  grep -F 'the rebuilt Release is not dated later than the published one' "$stage/old.log" \
    || { cat "$stage/old.log"; die "--back-to did not refuse the replay for its date"; }

  echo "4. publish-linux-repo.sh --back-to $GOOD with the rebuilt metadata and its signatures:"
  bash "$stage/root/scripts/publish-linux-repo.sh" --back-to "$GOOD" "$stage/back-to" "$stage/signatures" 2>&1
} | tee "$out/rehearsal.log"

grep -qxF "Filename: v$GOOD/$(name deb "$GOOD")" "$origin/dists/stable/main/binary-amd64/Packages" \
  || die "the origin's Packages does not name the last known good's .deb"
# What the origin now serves, as a repository archive exercise-linux-packages.sh installs from.
tar --sort=name --owner=0 --group=0 --numeric-owner -czf "$out/back-to-repository.tar.gz" -C "$origin" dists rpm keypaste.sources keypaste.repo
cp "$stage/release/$(name deb "$GOOD")" "$stage/release/$(name rpm "$GOOD")" "$out/"
printf '%s\n' "${version%-dryrun}" > "$out/binary-version"
echo "rehearsed: $WITHDRAWN withdrawn, the repository moved back to $GOOD with metadata rebuilt and signed again; the old metadata refused" | tee -a "$out/rehearsal.log"

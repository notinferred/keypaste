#!/usr/bin/env bash
# Makes a release's apt and dnf metadata, with the signatures the founder made, the live repository at dl.keypaste.com;
# run by publish-linux-repo.yml, which holds the bucket's credentials and never the key that signs (docs/RELEASE.md).
#
# What it refuses, before anything is uploaded:
#   - a version release-targets.json does not record published for the app and advertised, or a prerelease;
#   - a release whose public bytes verify-provenance.sh does not find attested by release.yml for its own tag;
#   - a live repository that names a later version, since older metadata keeps a valid signature for good; the same
#     version is accepted, so a publication that stopped part way can run again;
#   - a signature packaging/linux/keypaste.asc does not verify, or one over other metadata than this release's: the
#     signatures arrive as workflow inputs anyone who may dispatch it can write, so only the committed public key is trusted.
#
# After a withdrawal, --prepare-back-to rebuilds the last known good's metadata dated now, from its published Packages and
# .rpm, for sign-linux-repo.sh --back-to to sign; --back-to then publishes that metadata with those signatures. Both
# refuse unless the live repository names a later version the definition no longer advertises and the version given is
# the last known good, and --back-to refuses metadata that names other packages than the published release's or is not
# dated later than it, so the old signed metadata is never served again.
#
# It uploads what the signed files name first and the signed files last, so a reader meets old or new and rarely a mix,
# then reads back each file as dl.keypaste.com serves it. It writes dists/stable/ (Release, InRelease, Release.gpg,
# Packages, Packages.gz), rpm/repodata/, keypaste.asc, keypaste.gpg, and keypaste.sources and keypaste.repo, the sources
# people are given, from the release's attested archive, and nothing else; publish-release.sh writes the
# version folders the metadata names.
#
# Usage:
#   publish-linux-repo.sh <version> <signatures-dir>   # InRelease, Release.gpg and repomd.xml.asc, from sign-linux-repo.sh
#   publish-linux-repo.sh --prepare-back-to <version> <out-dir>                 # the metadata to sign, rebuilt
#   publish-linux-repo.sh --back-to <version> <metadata-dir> <signatures-dir>   # that metadata, signed, made live
#   publish-linux-repo.sh --selftest                   # a throwaway key and a fake origin; no network, no credential
#
# Environment:
#   R2_ACCOUNT_ID, AWS_ACCESS_KEY_ID, AWS_SECRET_ACCESS_KEY   a token that writes the bucket keypaste-public-dl
#   KEYPASTE_RELEASE_DEFINITION                               the definition to read (default: release-targets.json)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-$ROOT/release-targets.json}"
readonly ORIGIN='https://dl.keypaste.com'
readonly BUCKET='keypaste-public-dl'
readonly PUBLIC_KEY="$ROOT/packaging/linux/keypaste.asc"
readonly SIGNATURES=(dists/stable/InRelease dists/stable/Release.gpg rpm/repodata/repomd.xml.asc)

die() { echo "::error::$*" >&2; exit 1; }
# shellcheck source=scripts/lib/linux-repo.sh
. "$ROOT/scripts/lib/linux-repo.sh"
sha256_of() {
  if command -v sha256sum >/dev/null 2>&1; then sha256sum < "$1" | cut -d' ' -f1; else shasum -a 256 < "$1" | cut -d' ' -f1; fi
}

selftest() {
  local tmp failed=0
  tmp="$(mktemp -d)"
  # shellcheck disable=SC2064 # the folder is known now.
  trap "GNUPGHOME='$tmp/signer' gpgconf --kill all >/dev/null 2>&1; GNUPGHOME='$tmp/other' gpgconf --kill all >/dev/null 2>&1; GNUPGHOME='$tmp/verifier' gpgconf --kill all >/dev/null 2>&1; rm -rf '$tmp'" EXIT
  mkdir -m 700 "$tmp/signer" "$tmp/other" "$tmp/verifier"
  # The checks' own gpg runs in a home of their own, never the person's.
  export GNUPGHOME="$tmp/verifier"
  GNUPGHOME="$tmp/signer" gpg --batch --quiet --passphrase '' --quick-generate-key 'throwaway repository key' ed25519 sign 1d 2>/dev/null
  GNUPGHOME="$tmp/other" gpg --batch --quiet --passphrase '' --quick-generate-key 'another key' ed25519 sign 1d 2>/dev/null
  GNUPGHOME="$tmp/signer" gpg --batch --armor --export > "$tmp/public.asc"

  # A release's metadata as build-linux-packages.sh lays it out, signed by <home>.
  metadata() { # metadata <folder> <home> <release-text>
    mkdir -p "$1/dists/stable" "$1/rpm/repodata"
    printf '%s\n' "$3" > "$1/dists/stable/Release"
    printf '<repomd/>\n' > "$1/rpm/repodata/repomd.xml"
    local sign=(env GNUPGHOME="$2" gpg --batch --yes --digest-algo SHA512)
    "${sign[@]}" --clearsign -o "$1/dists/stable/InRelease" "$1/dists/stable/Release"
    "${sign[@]}" --detach-sign --armor -o "$1/dists/stable/Release.gpg" "$1/dists/stable/Release"
    "${sign[@]}" --detach-sign --armor -o "$1/rpm/repodata/repomd.xml.asc" "$1/rpm/repodata/repomd.xml"
  }
  expect() { # expect <accepted|refused> <what> <command...>
    local want="$1" what="$2" got
    shift 2
    # shellcheck disable=SC2329 # the library's functions call this die.
    if (die() { echo "$*" >&2; exit 1; }; "$@") >"$tmp/out" 2>&1; then got=accepted; else got=refused; fi
    if [ "$got" != "$want" ]; then echo "FAIL: $what $got, expected $want" >&2; cat "$tmp/out" >&2; failed=1
    elif [ "$got" = refused ]; then echo "ok: $what refused: $(tail -n 1 "$tmp/out")"
    else echo "ok: $what accepted"; fi
  }

  metadata "$tmp/good" "$tmp/signer" 'Origin: keypaste'
  expect accepted 'signatures by the published key over this metadata' linux_repo_verify_signatures "$tmp/public.asc" "$tmp/good"

  metadata "$tmp/forged" "$tmp/other" 'Origin: keypaste'
  expect refused 'signatures by another key' linux_repo_verify_signatures "$tmp/public.asc" "$tmp/forged"

  metadata "$tmp/older" "$tmp/signer" 'Origin: keypaste (an older release)'
  cp -R "$tmp/good" "$tmp/replayed"
  cp "$tmp/older/dists/stable/InRelease" "$tmp/replayed/dists/stable/InRelease"
  expect refused 'an InRelease signed by the published key over another Release' linux_repo_verify_signatures "$tmp/public.asc" "$tmp/replayed"

  cp -R "$tmp/good" "$tmp/changed"
  printf 'Suite: other\n' >> "$tmp/changed/dists/stable/Release"
  expect refused 'a Release changed after signing' linux_repo_verify_signatures "$tmp/public.asc" "$tmp/changed"

  cp -R "$tmp/good" "$tmp/changed-rpm"
  printf '<more/>\n' >> "$tmp/changed-rpm/rpm/repodata/repomd.xml"
  expect refused 'a repomd.xml changed after signing' linux_repo_verify_signatures "$tmp/public.asc" "$tmp/changed-rpm"

  # The origin, as a curl that answers with FAKE_STATUS and a Packages naming FAKE_LIVE.
  mkdir -p "$tmp/bin"
  cat > "$tmp/bin/curl" <<'CURL'
#!/usr/bin/env bash
out=''
while [ $# -gt 0 ]; do case "$1" in -o) out="$2"; shift 2 ;; *) shift ;; esac; done
[ "$FAKE_STATUS" != fail ] || exit 6
[ -z "$out" ] || printf 'Package: keypaste\nFilename: v%s/keypaste_%s_amd64.deb\n' "$FAKE_LIVE" "$FAKE_LIVE" > "$out"
printf '%s' "$FAKE_STATUS"
CURL
  chmod +x "$tmp/bin/curl"
  # shellcheck disable=SC2329 # expect runs it.
  forward() { PATH="$tmp/bin:$PATH" FAKE_STATUS="$1" FAKE_LIVE="$2" linux_repo_require_forward "$ORIGIN" "$3" "$tmp" "$4"; }
  expect accepted 'the first repository' forward 404 '' 1.0.2 same
  expect accepted 'a later version than the live one' forward 200 1.0.1 1.0.2 same
  expect accepted 'the live version again, to finish a publication' forward 200 1.0.2 1.0.2 same
  expect refused 'the live version again, to sign' forward 200 1.0.2 1.0.2 later
  expect refused 'an earlier version than the live one' forward 200 1.0.10 1.0.9 same
  expect refused 'an origin that answers 500' forward 500 '' 1.0.2 same
  expect refused 'an origin that does not answer' forward fail '' 1.0.2 same

  # A move back: a definition where 1.0.1 is the last known good and 1.0.2 is withdrawn, or still advertised.
  definition() { # definition <file> <1.0.2 advertised: true|false>
    jq -n --argjson bad "$2" '{published: [
      {version: "1.0.0", component: "app", advertised: true}, {version: "1.0.1", component: "app", advertised: true},
      {version: "1.0.3", component: "cli", advertised: true}, {version: "1.0.2", component: "app", advertised: $bad}]}' > "$1"
  }
  definition "$tmp/withdrawn.json" false
  definition "$tmp/advertised.json" true
  # shellcheck disable=SC2329 # expect runs it.
  back() { PATH="$tmp/bin:$PATH" FAKE_STATUS="$1" FAKE_LIVE="$2" linux_repo_require_back_to "$ORIGIN" "$tmp/$3.json" "$4" "$tmp" "$ROOT"; }
  expect accepted 'back to the last known good from a withdrawn version' back 200 1.0.2 withdrawn 1.0.1
  expect refused 'back from a version still advertised' back 200 1.0.2 advertised 1.0.1
  expect refused 'back to a version that is not the last known good' back 200 1.0.2 withdrawn 1.0.0
  expect refused 'back to the version already live' back 200 1.0.1 withdrawn 1.0.1
  expect refused 'back with no live repository' back 404 '' withdrawn 1.0.1
  expect refused 'back with an origin that does not answer' back fail '' withdrawn 1.0.1

  # Rebuilt metadata: the published Packages and packages, dated later.
  rebuilt() { # rebuilt <folder> <date> <rpm-sha256> <Packages text>
    mkdir -p "$1/dists/stable/main/binary-amd64" "$1/rpm/repodata"
    printf '%s\n' "$4" > "$1/dists/stable/main/binary-amd64/Packages"
    gzip -9 -n -c "$1/dists/stable/main/binary-amd64/Packages" > "$1/dists/stable/main/binary-amd64/Packages.gz"
    printf 'Origin: keypaste\nDate: %s\n' "$2" > "$1/dists/stable/Release"
    printf '<package><checksum type="sha256" pkgid="YES">%s</checksum></package>\n' "$3" | gzip -n > "$1/rpm/repodata/abc-primary.xml.gz"
    printf 'Types: deb\n' > "$1/keypaste.sources"
    printf 'repo_gpgcheck=1\n' > "$1/keypaste.repo"
  }
  rebuilt "$tmp/published" 'Tue, 01 Dec 2026 10:00:00 UTC' aaaa 'Filename: v1.0.1/keypaste.deb'
  rebuilt "$tmp/later" 'Wed, 09 Dec 2026 10:00:00 UTC' aaaa 'Filename: v1.0.1/keypaste.deb'
  rebuilt "$tmp/same-date" 'Tue, 01 Dec 2026 10:00:00 UTC' aaaa 'Filename: v1.0.1/keypaste.deb'
  rebuilt "$tmp/other-rpm" 'Wed, 09 Dec 2026 10:00:00 UTC' bbbb 'Filename: v1.0.1/keypaste.deb'
  rebuilt "$tmp/other-deb" 'Wed, 09 Dec 2026 10:00:00 UTC' aaaa 'Filename: v1.0.2/keypaste.deb'
  expect accepted 'rebuilt metadata naming the published packages, dated later' linux_repo_check_rebuilt "$tmp/published" "$tmp/later"
  expect refused 'rebuilt metadata dated no later, the old one replayed' linux_repo_check_rebuilt "$tmp/published" "$tmp/same-date"
  expect refused 'rebuilt metadata naming another .rpm' linux_repo_check_rebuilt "$tmp/published" "$tmp/other-rpm"
  expect refused 'rebuilt metadata with another Packages' linux_repo_check_rebuilt "$tmp/published" "$tmp/other-deb"
  rebuilt "$tmp/other-repo" 'Wed, 09 Dec 2026 10:00:00 UTC' aaaa 'Filename: v1.0.1/keypaste.deb'
  printf 'repo_gpgcheck=0\n' > "$tmp/other-repo/keypaste.repo"
  expect refused 'rebuilt metadata with another keypaste.repo' linux_repo_check_rebuilt "$tmp/published" "$tmp/other-repo"
  # Each architecture's index: a release that indexed arm64 too is rebuilt with it, and with no other set.
  arm64() { mkdir -p "$1/dists/stable/main/binary-arm64"; printf '%s\n' "$2" > "$1/dists/stable/main/binary-arm64/Packages"; gzip -9 -n -c "$1/dists/stable/main/binary-arm64/Packages" > "$1/dists/stable/main/binary-arm64/Packages.gz"; }
  rebuilt "$tmp/published-both" 'Tue, 01 Dec 2026 10:00:00 UTC' aaaa 'Filename: v1.0.1/keypaste.deb'; arm64 "$tmp/published-both" 'Filename: v1.0.1/keypaste-arm64.deb'
  rebuilt "$tmp/later-both" 'Wed, 09 Dec 2026 10:00:00 UTC' aaaa 'Filename: v1.0.1/keypaste.deb'; arm64 "$tmp/later-both" 'Filename: v1.0.1/keypaste-arm64.deb'
  rebuilt "$tmp/other-arm64" 'Wed, 09 Dec 2026 10:00:00 UTC' aaaa 'Filename: v1.0.1/keypaste.deb'; arm64 "$tmp/other-arm64" 'Filename: v1.0.2/keypaste-arm64.deb'
  expect accepted 'rebuilt metadata naming both architectures the published one did' linux_repo_check_rebuilt "$tmp/published-both" "$tmp/later-both"
  expect refused 'rebuilt metadata dropping the arm64 index' linux_repo_check_rebuilt "$tmp/published-both" "$tmp/later"
  expect refused 'rebuilt metadata adding an arm64 index' linux_repo_check_rebuilt "$tmp/published" "$tmp/later-both"
  expect refused 'rebuilt metadata with another arm64 Packages' linux_repo_check_rebuilt "$tmp/published-both" "$tmp/other-arm64"

  [ "$failed" -eq 0 ] || die "publish-linux-repo.sh's refusals do not hold"
  echo "publish-linux-repo.sh refuses what it should"
}

if [ "${1:-}" = --selftest ]; then
  for tool in gpg gpgv gpgconf; do command -v "$tool" >/dev/null 2>&1 || die "no $tool on this computer"; done
  selftest
  exit 0
fi

usage() { die "usage: publish-linux-repo.sh <version> <signatures-dir> | --prepare-back-to <version> <out-dir> | --back-to <version> <metadata-dir> <signatures-dir> | --selftest"; }
mode=forward
case "${1:-}" in
  --prepare-back-to) [ $# -eq 3 ] || usage; mode=prepare version="$2" out="$3" ;;
  --back-to) [ $# -eq 4 ] || usage; mode=back version="$2" metadata="$3" signatures="$4" ;;
  *) [ $# -eq 2 ] || usage; version="$1" signatures="$2" ;;
esac
for tool in gpg gpgv curl jq tar gh; do command -v "$tool" >/dev/null 2>&1 || die "no $tool on this runner"; done
[ -f "$PUBLIC_KEY" ] || die "no public key at $PUBLIC_KEY"
linux_repo_require_advertised "$DEFINITION" "$version"

work="$(mktemp -d)"
GNUPGHOME="$(mktemp -d)"
export GNUPGHOME
trap 'gpgconf --kill all >/dev/null 2>&1 || true; rm -rf "$work" "$GNUPGHOME"' EXIT

# 1. The release as published, attested by release.yml for its tag: the metadata comes from there, never from the inputs.
linux_repo_fetch "$ROOT" "$DEFINITION" "$version" "$work"

if [ "$mode" = prepare ]; then
  for tool in apt-ftparchive createrepo_c; do command -v "$tool" >/dev/null 2>&1 || die "no $tool; it rebuilds the metadata"; done
  linux_repo_require_back_to "$ORIGIN" "$DEFINITION" "$version" "$work" "$ROOT"
  mkdir -p "$out/rpm" "$work/rpms"
  # Each architecture the published metadata indexed, and each .rpm the release published: a release before arm64 joined
  # has amd64's alone, and linux_repo_check_rebuilt refuses any other set than the published one.
  for index in $(linux_repo_indexes "$work"); do
    mkdir -p "$out/$(dirname "$index")"
    cp "$work/$index" "$out/$index"
  done
  cp "$work/keypaste.sources" "$work/keypaste.repo" "$out/"
  linux_repo_write_release "$out/dists/stable"
  for rid in $(linux_repo_rids "$DEFINITION"); do
    rpm_name="$(jq -r --arg rid "$rid" '.components.app.targets[] | select(.rid == $rid) | .packages[] | select(.kind == "rpm") | .pattern' "$DEFINITION" \
      | tr -d '\r' | sed -e "s/{version}/$version/g" -e "s/{rid}/$rid/g")"
    if [ -f "$work/release/$rpm_name" ]; then cp "$work/release/$rpm_name" "$work/rpms/"; fi
  done
  [ -n "$(ls "$work/rpms")" ] || die "the published release holds no .rpm"
  createrepo_c --no-database --general-compress-type gz --revision "$(date -u +%s)" --baseurl "$ORIGIN/v$version/" \
    --outputdir "$out/rpm" "$work/rpms" >&2
  linux_repo_check_rebuilt "$work" "$out"
  echo "keypaste $version's metadata is rebuilt in $out, dated $(sed -n 's/^Date: //p' "$out/dists/stable/Release"), for sign-linux-repo.sh --back-to to sign"
  exit 0
fi

for v in R2_ACCOUNT_ID AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY; do [ -n "${!v:-}" ] || die "$v is not set"; done
command -v aws >/dev/null 2>&1 || die "no aws on this runner"
for file in "${SIGNATURES[@]}"; do [ -s "$signatures/$(basename "$file")" ] || die "no $(basename "$file") in $signatures"; done

if [ "$mode" = back ]; then
  # 2. Only back to the last known good, from a withdrawn version, with metadata that names exactly its packages.
  linux_repo_require_back_to "$ORIGIN" "$DEFINITION" "$version" "$work" "$ROOT"
  linux_repo_check_rebuilt "$work" "$metadata"
  rm -rf "$work/dists" "$work/rpm"
  cp -R "$metadata/dists" "$metadata/rpm" "$work/"
  cp "$metadata/keypaste.sources" "$metadata/keypaste.repo" "$work/"
else
  # 2. Only forward, or this version again.
  linux_repo_require_forward "$ORIGIN" "$version" "$work" same
fi

# 3. The signatures over exactly that metadata, by the committed public key.
for file in "${SIGNATURES[@]}"; do cp "$signatures/$(basename "$file")" "$work/$file"; done
linux_repo_verify_signatures "$PUBLIC_KEY" "$work"
# apt reads a binary keyring as keypaste.gpg; dnf and rpm import the armored keypaste.asc.
gpg --batch --dearmor < "$PUBLIC_KEY" > "$work/keyring.gpg"
fingerprint="$(gpg --batch --with-colons --show-keys "$PUBLIC_KEY" | awk -F: '$1 == "fpr" {print $10; exit}')"

# 4. Upload: what the signed files name first, the signed files last.
endpoint="https://${R2_ACCOUNT_ID}.r2.cloudflarestorage.com"
put() { # put <file> <key> <cache-control>
  AWS_DEFAULT_REGION=auto aws s3 cp "$1" "s3://$BUCKET/$2" --endpoint-url "$endpoint" --cache-control "$3" --no-progress >&2
}
for file in "$work"/rpm/repodata/*; do
  case "$(basename "$file")" in repomd.xml | repomd.xml.asc) continue ;; esac
  put "$file" "rpm/repodata/$(basename "$file")" 'public, max-age=31536000, immutable'
done
for index in $(linux_repo_indexes "$work"); do put "$work/$index" "$index" no-cache; done
put "$PUBLIC_KEY" keypaste.asc no-cache
put "$work/keypaste.sources" keypaste.sources no-cache
put "$work/keypaste.repo" keypaste.repo no-cache
put "$work/keyring.gpg" keypaste.gpg no-cache
for name in Release Release.gpg InRelease; do put "$work/dists/stable/$name" "dists/stable/$name" no-cache; done
put "$work/rpm/repodata/repomd.xml.asc" rpm/repodata/repomd.xml.asc no-cache
put "$work/rpm/repodata/repomd.xml" rpm/repodata/repomd.xml no-cache

# 5. What the origin serves now is what was verified here.
for key in dists/stable/Release dists/stable/Release.gpg dists/stable/InRelease $(linux_repo_indexes "$work") \
  rpm/repodata/repomd.xml rpm/repodata/repomd.xml.asc keypaste.gpg keypaste.sources keypaste.repo; do
  curl -fsS -H 'Cache-Control: no-cache' -o "$work/served" "$ORIGIN/$key" || die "$ORIGIN/$key is not served"
  local_copy="$work/$key"
  [ "$key" != keypaste.gpg ] || local_copy="$work/keyring.gpg"
  [ "$(sha256_of "$work/served")" = "$(sha256_of "$local_copy")" ] || die "$ORIGIN/$key is not what was verified here"
done
curl -fsS -H 'Cache-Control: no-cache' -o "$work/served" "$ORIGIN/keypaste.asc" || die "$ORIGIN/keypaste.asc is not served"
[ "$(sha256_of "$work/served")" = "$(sha256_of "$PUBLIC_KEY")" ] || die "$ORIGIN/keypaste.asc is not packaging/linux/keypaste.asc"
echo "keypaste $version is the live apt and dnf repository at $ORIGIN, signed by $fingerprint"

#!/usr/bin/env bash
# Builds the .deb, the .rpm and the unsigned repository metadata release-targets.json declares for app/linux-x64, from
# the staged payload the AppImage wraps.
#
# nfpm builds both packages from packaging/linux/nfpm.yaml without dpkg-deb or rpmbuild, fetched against the
# definition's SHA-256 pin. The repository archive holds what apt and dnf read: dists/stable's Packages and Release,
# and rpm/repodata, both naming the packages at the release's own immutable folder, v<version>/. Nothing here signs:
# scripts/sign-linux-repo.sh signs the metadata on the founder's computer and scripts/publish-linux-repo.sh publishes the live repository.
#
# A package version is the release's with its prerelease '-' as '~', which apt and rpm both sort before the release.
#
# Build logs go to stderr; the three files' paths are the only lines on stdout: the .deb, the .rpm, the archive.
#
# Usage: build-linux-packages.sh <staged-payload-dir> <version> <out-dir>
#        build-linux-packages.sh --package-version <version>
#        build-linux-packages.sh --selftest
# Environment: KEYPASTE_RELEASE_DEFINITION  the definition to read (default: release-targets.json)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-$ROOT/release-targets.json}"
readonly RID='linux-x64'
readonly ID='com.keypaste.app'
readonly ORIGIN='https://dl.keypaste.com'

die() { echo "::error::$*" >&2; exit 1; }
jqr() { command jq -r "$@" | tr -d '\r'; }

package_version() {
  case "$1" in
    '' | *[!0-9A-Za-z.-]* | -* | *~*) return 1 ;;
    *-*) printf '%s~%s\n' "${1%%-*}" "${1#*-}" ;;
    *) printf '%s\n' "$1" ;;
  esac
}

selftest() {
  local want got failures=0
  while IFS=' ' read -r input want; do
    got="$(package_version "$input" || echo refused)"
    [ "$got" = "$want" ] || { echo "FAIL: $input became $got, not $want" >&2; failures=$((failures + 1)); }
  done <<'CASES'
1.0.2 1.0.2
1.0.2-rc.1 1.0.2~rc.1
1.0.2-dryrun 1.0.2~dryrun
1.0.2-rc.1-x 1.0.2~rc.1-x
1.0.2~rc.1 refused
-1.0.2 refused
1.0.2;rm refused
CASES
  [ "$failures" -eq 0 ] || die "selftest: $failures version mappings wrong"
  # nfpm reads a contents entry's src literally unless it says expand: true, and the build then finds no such path.
  unexpanded="$(awk '/^  - / { if (open) print open; open = "" } /^  - src: .*\$\{/ { open = $0 }
    /^    expand: true$/ { open = "" } /^[^ ]/ { if (open) print open; open = "" } END { if (open) print open }' \
    "$ROOT/packaging/linux/nfpm.yaml")"
  [ -z "$unexpanded" ] || die "selftest: nfpm.yaml names a variable in src without expand: true: $unexpanded"
  echo "build-linux-packages.sh: a prerelease's '-' becomes '~', anything apt or rpm would read otherwise is refused, and nfpm expands every src that names a variable"
}

case "${1:-}" in
  --selftest) [ $# -eq 1 ] || die "usage: build-linux-packages.sh --selftest"; selftest; exit 0 ;;
  --package-version) [ $# -eq 2 ] || die "usage: build-linux-packages.sh --package-version <version>"; package_version "$2" || die "no package version for $2"; exit 0 ;;
esac

[ $# -eq 3 ] || die "usage: build-linux-packages.sh <staged-payload-dir> <version> <out-dir>"
payload="$1" version="$2" out="$3"
[ -f "$payload/keypaste-app" ] && [ -f "$payload/keypaste" ] || die "no keypaste-app and keypaste in $payload"
for required in apt-ftparchive createrepo_c; do
  command -v "$required" >/dev/null 2>&1 || die "no $required; it writes the repository metadata"
done
pkgversion="$(package_version "$version")" || die "no package version for $version"

named() {
  local kind="$1" pattern
  # shellcheck disable=SC2016 # jq expands these variables, not bash.
  pattern="$(jqr --arg kind "$kind" '[.components.app.targets[] | select(.rid == "linux-x64") | .packages[] | select(.kind == $kind)] | if length == 1 then .[0].pattern else empty end' "$DEFINITION")"
  [ -n "$pattern" ] || die "$DEFINITION does not declare exactly one $kind package for app/$RID"
  printf '%s' "$pattern" | sed -e "s/{version}/$version/g" -e "s/{rid}/$RID/g"
}
pin() {
  # shellcheck disable=SC2016 # jq expands these variables, not bash.
  jqr --arg kind "$1" --arg field "$2" '.components.app.targets[] | select(.rid == "linux-x64") | .packages[] | select(.kind == $kind) | .[$field] // empty' "$DEFINITION"
}

deb="$(named deb)" rpm="$(named rpm)" repository="$(named repository)"
[ "$(pin deb tool_version)" = "$(pin rpm tool_version)" ] && [ "$(pin deb tool_sha256)" = "$(pin rpm tool_sha256)" ] \
  || die "the deb and rpm packages pin different nfpm releases; one build makes both"
tool_version="$(pin deb tool_version)"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
"$ROOT/scripts/fetch-pinned-asset.sh" \
  "https://github.com/goreleaser/nfpm/releases/download/v${tool_version}/nfpm_${tool_version}_Linux_x86_64.tar.gz" \
  "$(pin deb tool_sha256)" "$work/nfpm.tar.gz" >&2
tar -xzf "$work/nfpm.tar.gz" -C "$work" nfpm

files="$work/files"
mkdir -p "$files"
cp "$ROOT/packaging/linux/$ID.svg" "$ROOT/packaging/linux/$ID.png" "$ROOT/packaging/linux/$ID.links.desktop" "$files/"
# The AppImage's entry, less the line only an AppImage reads; Exec names /usr/bin/keypaste-app.
sed -e "s/{version}/$version/g" -e '/^X-AppImage-Version=/d' "$ROOT/packaging/linux/$ID.desktop" > "$files/$ID.desktop"
sed "s/{version}/$version/g" "$ROOT/packaging/linux/$ID.appdata.xml" > "$files/$ID.appdata.xml"

mkdir -p "$out"
for kind in deb rpm; do
  name="$deb"
  if [ "$kind" = rpm ]; then name="$rpm"; fi
  KEYPASTE_PACKAGE_VERSION="$pkgversion" KEYPASTE_PACKAGE_PAYLOAD="$(cd "$payload" && pwd)" KEYPASTE_PACKAGE_FILES="$files" \
    "$work/nfpm" package --config "$ROOT/packaging/linux/nfpm.yaml" --packager "$kind" --target "$out/$name" >&2
  [ -f "$out/$name" ] || die "nfpm produced no $out/$name"
done

# apt reads Filename from the origin's root and dnf reads xml:base, so both name the version's own folder.
repo="$work/repository"
mkdir -p "$repo/v$version" "$repo/dists/stable/main/binary-amd64" "$repo/rpm"
cp "$out/$deb" "$repo/v$version/"
(cd "$repo" && apt-ftparchive packages "v$version") > "$repo/dists/stable/main/binary-amd64/Packages"
gzip -9 -n -k "$repo/dists/stable/main/binary-amd64/Packages"
apt-ftparchive \
  -o APT::FTPArchive::Release::Origin=keypaste -o APT::FTPArchive::Release::Label=keypaste \
  -o APT::FTPArchive::Release::Suite=stable -o APT::FTPArchive::Release::Codename=stable \
  -o APT::FTPArchive::Release::Architectures=amd64 -o APT::FTPArchive::Release::Components=main \
  release "$repo/dists/stable" > "$work/Release"
mv "$work/Release" "$repo/dists/stable/Release"
rm -rf "${repo:?}/v$version"

mkdir -p "$work/rpms"
cp "$out/$rpm" "$work/rpms/"
createrepo_c --no-database --general-compress-type gz --baseurl "$ORIGIN/v$version/" --outputdir "$repo/rpm" "$work/rpms" >&2
[ -f "$repo/rpm/repodata/repomd.xml" ] || die "createrepo_c wrote no repomd.xml"

tar --sort=name --owner=0 --group=0 --numeric-owner -czf "$out/$repository" -C "$repo" dists rpm

echo "$out/$deb"
echo "$out/$rpm"
echo "$out/$repository"

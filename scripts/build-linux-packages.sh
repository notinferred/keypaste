#!/usr/bin/env bash
# Builds the .deb and the .rpm release-targets.json declares for this machine's RID, linux-x64 or linux-arm64, from the
# staged payload the AppImage wraps; with --repository, the one unsigned repository metadata archive naming every CPU's.
#
# nfpm builds both packages from packaging/linux/nfpm.yaml without dpkg-deb or rpmbuild, fetched against the
# definition's SHA-256 pin. The repository archive holds what apt and dnf read: dists/stable's Packages and Release,
# for each architecture and rpm/repodata, all naming the packages at the release's own immutable folder, v<version>/. It
# keeps the linux-x64 name it had before arm64 joined, so the signing and publishing steps read the archive they always
# did. Nothing here signs: scripts/sign-linux-repo.sh signs the metadata on a local computer, never in CI, and
# scripts/publish-linux-repo.sh publishes the live repository.
#
# A package version is the release's with its prerelease '-' as '~', which apt and rpm both sort before the release.
#
# Build logs go to stderr; the files' paths are the only lines on stdout: the .deb and the .rpm, or the archive.
#
# Usage: build-linux-packages.sh <staged-payload-dir> <version> <out-dir>
#        build-linux-packages.sh --repository <version> <out-dir> <deb-or-rpm>...
#        build-linux-packages.sh --package-version <version>
#        build-linux-packages.sh --selftest
# Environment: KEYPASTE_RELEASE_DEFINITION  the definition to read (default: release-targets.json)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-$ROOT/release-targets.json}"
readonly ID='com.keypaste.app'
readonly ORIGIN='https://dl.keypaste.com'

die() { echo "::error::$*" >&2; exit 1; }
# shellcheck source=scripts/lib/linux-repo.sh
. "$ROOT/scripts/lib/linux-repo.sh"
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

named() { # named <kind> <rid> <version>
  local pattern
  # shellcheck disable=SC2016 # jq expands these variables, not bash.
  pattern="$(jqr --arg kind "$1" --arg rid "$2" '[.components.app.targets[] | select(.rid == $rid) | .packages[] | select(.kind == $kind)] | if length == 1 then .[0].pattern else empty end' "$DEFINITION")"
  [ -n "$pattern" ] || die "$DEFINITION does not declare exactly one $1 package for app/$2"
  printf '%s' "$pattern" | sed -e "s/{version}/$3/g" -e "s/{rid}/$2/g"
}

if [ "${1:-}" = --repository ]; then
  [ $# -ge 4 ] || die "usage: build-linux-packages.sh --repository <version> <out-dir> <deb-or-rpm>..."
  version="$2" out="$3"
  shift 3
  for required in apt-ftparchive createrepo_c dpkg-deb; do
    command -v "$required" >/dev/null 2>&1 || die "no $required; it writes the repository metadata"
  done
  package_version "$version" >/dev/null || die "no package version for $version"
  repository="$(named repository linux-x64 "$version")"
  work="$(mktemp -d)"
  trap 'rm -rf "$work"' EXIT

  # apt reads Filename from the origin's root and dnf reads xml:base, so both name the version's own folder.
  repo="$work/repository"
  mkdir -p "$repo/rpm" "$work/rpms"
  for file in "$@"; do
    [ -f "$file" ] || die "no file at $file"
    case "$file" in
      *.deb)
        arch="$(dpkg-deb -f "$file" Architecture)"
        [ ! -e "$repo/dists/stable/main/binary-$arch" ] || die "two .debs for $arch"
        mkdir -p "$repo/v$version" "$repo/dists/stable/main/binary-$arch"
        rm -f "$repo/v$version"/*.deb
        cp "$file" "$repo/v$version/"
        (cd "$repo" && apt-ftparchive packages "v$version") > "$repo/dists/stable/main/binary-$arch/Packages"
        gzip -9 -n -k "$repo/dists/stable/main/binary-$arch/Packages" ;;
      *.rpm) cp "$file" "$work/rpms/" ;;
      *) die "$(basename "$file") is neither a .deb nor an .rpm" ;;
    esac
  done
  [ -d "$repo/dists/stable/main" ] || die "no .deb given"
  linux_repo_write_release "$repo/dists/stable"
  rm -rf "${repo:?}/v$version"
  createrepo_c --no-database --general-compress-type gz --baseurl "$ORIGIN/v$version/" --outputdir "$repo/rpm" "$work/rpms" >&2
  [ -f "$repo/rpm/repodata/repomd.xml" ] || die "createrepo_c wrote no repomd.xml"

  # The sources people are given, published beside the metadata so the release attests them with it.
  cp "$ROOT/packaging/linux/keypaste.sources" "$ROOT/packaging/linux/keypaste.repo" "$repo/"
  mkdir -p "$out"
  tar --sort=name --owner=0 --group=0 --numeric-owner -czf "$out/$repository" -C "$repo" dists rpm keypaste.sources keypaste.repo
  echo "$out/$repository"
  exit 0
fi

[ $# -eq 3 ] || die "usage: build-linux-packages.sh <staged-payload-dir> <version> <out-dir>"
payload="$1" version="$2" out="$3"
[ -f "$payload/keypaste-app" ] && [ -f "$payload/keypaste" ] || die "no keypaste-app and keypaste in $payload"
pkgversion="$(package_version "$version")" || die "no package version for $version"
# shellcheck source=scripts/lib/rid.sh
. "$ROOT/scripts/lib/rid.sh"
RID="$(host_rid)" || exit 1
readonly RID
read -r deb_arch _ <<<"$(linux_repo_arches "$RID")"
# nfpm's own name for this machine's CPU in its release files.
case "$RID" in linux-x64) nfpm_arch=x86_64 ;; *) nfpm_arch=arm64 ;; esac

pin() {
  # shellcheck disable=SC2016 # jq expands these variables, not bash.
  jqr --arg rid "$RID" --arg kind "$1" --arg field "$2" '.components.app.targets[] | select(.rid == $rid) | .packages[] | select(.kind == $kind) | .[$field] // empty' "$DEFINITION"
}

deb="$(named deb "$RID" "$version")" rpm="$(named rpm "$RID" "$version")"
[ "$(pin deb tool_version)" = "$(pin rpm tool_version)" ] && [ "$(pin deb tool_sha256)" = "$(pin rpm tool_sha256)" ] \
  || die "the deb and rpm packages pin different nfpm releases; one build makes both"
tool_version="$(pin deb tool_version)"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
"$ROOT/scripts/fetch-pinned-asset.sh" \
  "https://github.com/goreleaser/nfpm/releases/download/v${tool_version}/nfpm_${tool_version}_Linux_${nfpm_arch}.tar.gz" \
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
  KEYPASTE_PACKAGE_VERSION="$pkgversion" KEYPASTE_PACKAGE_ARCH="$deb_arch" KEYPASTE_PACKAGE_PAYLOAD="$(cd "$payload" && pwd)" KEYPASTE_PACKAGE_FILES="$files" \
    "$work/nfpm" package --config "$ROOT/packaging/linux/nfpm.yaml" --packager "$kind" --target "$out/$name" >&2
  [ -f "$out/$name" ] || die "nfpm produced no $out/$name"
done

echo "$out/$deb"
echo "$out/$rpm"

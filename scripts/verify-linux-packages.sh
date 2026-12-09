#!/usr/bin/env bash
# Holds the built .deb, .rpm and repository archive to what release-targets.json and packaging/linux declare.
#
# What it refuses:
#   - a file name other than the declared pattern expanded for this version;
#   - a package not named keypaste, at another version or architecture, or without the glibc floor in its dependencies;
#   - a package with maintainer scripts: removal then takes away exactly the files the package installed;
#   - a /usr/lib/keypaste whose files differ from the staged payload, which verify-linux-appimage.sh holds the
#     AppImage's usr/bin to, so all three packages carry the same bytes;
#   - a /usr/bin/keypaste or /usr/bin/keypaste-app that is not a link to its program in /usr/lib/keypaste, a link handler
#     other than packaging/linux's, or a desktop entry other than the AppImage's less its AppImage line;
#   - a payload whose keypaste reports another version;
#   - apt metadata whose Packages does not name this .deb at v<version>/ with its SHA-256, or whose Release does not
#     hash that Packages, and dnf metadata whose primary does not name this .rpm under v<version>/ with its SHA-256.
#
# Installing them is install-desktop.yml's job; this reads them as files.
#
# Usage: verify-linux-packages.sh <deb> <rpm> <repository.tar.gz> <version> <binary-version> <staged-payload-dir>
# Environment: KEYPASTE_RELEASE_DEFINITION  the definition to read (default: release-targets.json)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-$ROOT/release-targets.json}"
readonly RID='linux-x64'
readonly ID='com.keypaste.app'

die() { echo "::error::$*" >&2; exit 1; }
jqr() { command jq -r "$@" | tr -d '\r'; }

[ $# -eq 6 ] || die "usage: verify-linux-packages.sh <deb> <rpm> <repository.tar.gz> <version> <binary-version> <staged-payload-dir>"
deb="$1" rpm="$2" repository="$3" version="$4" binary_version="$5" payload="$6"
for file in "$deb" "$rpm" "$repository"; do [ -f "$file" ] || die "no file at $file"; done
[ -d "$payload" ] || die "no staged payload at $payload"
for tool in dpkg-deb rpm rpm2cpio cpio; do command -v "$tool" >/dev/null 2>&1 || die "no $tool; the packages cannot be read"; done

for kind in deb rpm repository; do
  file="$deb"
  case "$kind" in rpm) file="$rpm" ;; repository) file="$repository" ;; esac
  # shellcheck disable=SC2016 # jq expands these variables, not bash.
  want="$(jqr --arg kind "$kind" '[.components.app.targets[] | select(.rid == "linux-x64") | .packages[] | select(.kind == $kind)] | if length == 1 then .[0].pattern else empty end' "$DEFINITION" \
    | sed -e "s/{version}/$version/g" -e "s/{rid}/$RID/g")"
  [ -n "$want" ] || die "$DEFINITION does not declare exactly one $kind package for app/$RID"
  [ "$(basename "$file")" = "$want" ] || die "the $kind file is named $(basename "$file"); the definition names it $want"
done

pkgversion="$("$ROOT/scripts/build-linux-packages.sh" --package-version "$version")"
sha256_of() { sha256sum < "$1" | cut -d' ' -f1; }

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# Package records.
[ "$(dpkg-deb -f "$deb" Package)" = keypaste ] || die "the .deb is not the package keypaste"
[ "$(dpkg-deb -f "$deb" Version)" = "$pkgversion-1" ] || die "the .deb is version $(dpkg-deb -f "$deb" Version), not $pkgversion-1"
[ "$(dpkg-deb -f "$deb" Architecture)" = amd64 ] || die "the .deb is not for amd64"
case ", $(dpkg-deb -f "$deb" Depends), " in *", libc6 (>= 2.39), "*) ;; *) die "the .deb does not depend on libc6 (>= 2.39)" ;; esac
[ "$(rpm -qp --queryformat '%{NAME} %{VERSION} %{RELEASE} %{ARCH}' "$rpm" 2>/dev/null)" = "keypaste $pkgversion 1 x86_64" ] \
  || die "the .rpm is $(rpm -qp --queryformat '%{NAME} %{VERSION} %{RELEASE} %{ARCH}' "$rpm" 2>/dev/null), not keypaste $pkgversion 1 x86_64"
grep -qxF 'glibc >= 2.39' <<<"$(rpm -qp --requires "$rpm" 2>/dev/null)" || die "the .rpm does not require glibc >= 2.39"

dpkg-deb --ctrl-tarfile "$deb" | tar -t | sed 's|^\./||; /^$/d' | sort > "$work/control"
printf '%s\n' control md5sums | diff - "$work/control" >&2 || die "the .deb carries control files beyond control and md5sums"
[ -z "$(rpm -qp --scripts "$rpm" 2>/dev/null)" ] || die "the .rpm carries scriptlets"

# Package contents.
mkdir -p "$work/deb" "$work/rpm"
dpkg-deb -x "$deb" "$work/deb"
# rpm2cpio reads the package before cpio changes folder, so a relative path still names it.
rpm2cpio "$rpm" | (cd "$work/rpm" && cpio -idm --quiet)

listing() { (cd "$1" && find . -type f -exec sha256sum {} + | sort -k2); }
expected_desktop="$work/$ID.desktop"
sed -e "s/{version}/$version/g" -e '/^X-AppImage-Version=/d' "$ROOT/packaging/linux/$ID.desktop" > "$expected_desktop"
for kind in deb rpm; do
  root="$work/$kind"
  diff <(listing "$payload") <(listing "$root/usr/lib/keypaste") > "$work/$kind.diff" \
    || { cat "$work/$kind.diff" >&2; die "the .$kind's /usr/lib/keypaste is not the staged payload"; }
  [ "$(readlink "$root/usr/bin/keypaste")" = /usr/lib/keypaste/keypaste ] || die "the .$kind's /usr/bin/keypaste is not a link to /usr/lib/keypaste/keypaste"
  [ "$(readlink "$root/usr/bin/keypaste-app")" = /usr/lib/keypaste/keypaste-app ] || die "the .$kind's /usr/bin/keypaste-app is not a link to /usr/lib/keypaste/keypaste-app"
  cmp -s "$root/usr/share/applications/$ID.desktop" "$expected_desktop" || die "the .$kind's desktop entry is not the AppImage's less its AppImage line"
  cmp -s "$root/usr/share/applications/$ID.links.desktop" "$ROOT/packaging/linux/$ID.links.desktop" || die "the .$kind's link handler is not packaging/linux's"
  [ -f "$root/usr/share/metainfo/$ID.appdata.xml" ] || die "the .$kind holds no AppStream record"
  [ -f "$root/usr/share/icons/hicolor/256x256/apps/$ID.png" ] && [ -f "$root/usr/share/icons/hicolor/scalable/apps/$ID.svg" ] \
    || die "the .$kind holds no icons"
done
reported="$("$work/deb/usr/lib/keypaste/keypaste" --version | tr -d '[:space:]')"
[ "$reported" = "$binary_version" ] || die "the packaged keypaste reports $reported, expected $binary_version"

# Repository metadata.
mkdir -p "$work/repository"
tar -xzf "$repository" -C "$work/repository"
dists="$work/repository/dists/stable"
packages="$dists/main/binary-amd64/Packages"
[ -f "$packages" ] && [ -f "$packages.gz" ] && [ -f "$dists/Release" ] || die "the repository archive holds no dists/stable Packages and Release"
field() { sed -n "s/^$1: //p" "$packages"; }
[ "$(field Package)" = keypaste ] && [ "$(field Version)" = "$pkgversion-1" ] || die "Packages does not name keypaste $pkgversion-1"
[ "$(field Filename)" = "v$version/$(basename "$deb")" ] || die "Packages names $(field Filename), not v$version/$(basename "$deb")"
[ "$(field SHA256)" = "$(sha256_of "$deb")" ] || die "Packages does not carry the .deb's SHA-256"
cmp -s "$packages" <(gzip -dc "$packages.gz") || die "Packages.gz is not Packages"
for index in main/binary-amd64/Packages main/binary-amd64/Packages.gz; do
  grep -qE "^ $(sha256_of "$dists/$index") +[0-9]+ $index\$" "$dists/Release" || die "Release does not hash $index"
done
grep -qxF 'Suite: stable' "$dists/Release" || die "Release does not name the suite stable"
[ ! -e "$dists/InRelease" ] && [ ! -e "$dists/Release.gpg" ] || die "the repository archive carries a signature, which only sign-linux-repo.sh writes"

for source in keypaste.sources keypaste.repo; do
  cmp -s "$work/repository/$source" "$ROOT/packaging/linux/$source" || die "the repository archive's $source is not packaging/linux's"
done
grep -qx 'repo_gpgcheck=1' "$work/repository/keypaste.repo" || die "keypaste.repo does not turn on repo_gpgcheck"

repodata="$work/repository/rpm/repodata"
[ -f "$repodata/repomd.xml" ] || die "the repository archive holds no rpm/repodata/repomd.xml"
[ ! -e "$repodata/repomd.xml.asc" ] || die "the repository archive carries a signature, which only sign-linux-repo.sh writes"
primary="$(find "$repodata" -name '*primary.xml.gz' | head -n 1)"
[ -n "$primary" ] || die "rpm/repodata holds no primary.xml.gz"
gzip -dc "$primary" > "$work/primary.xml"
grep -qF "<location xml:base=\"https://dl.keypaste.com/v$version/\" href=\"$(basename "$rpm")\"/>" "$work/primary.xml" \
  || die "primary.xml does not locate $(basename "$rpm") under https://dl.keypaste.com/v$version/"
grep -qF ">$(sha256_of "$rpm")</checksum>" "$work/primary.xml" || die "primary.xml does not carry the .rpm's SHA-256"

echo "$(basename "$deb") and $(basename "$rpm"): keypaste $pkgversion, $(listing "$payload" | wc -l | tr -d ' ') payload files byte-identical to the AppImage's, no maintainer scripts; $(basename "$repository") names both at v$version/, unsigned."

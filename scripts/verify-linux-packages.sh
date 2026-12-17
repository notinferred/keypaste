#!/usr/bin/env bash
# Holds the built .deb and .rpm, and the one repository archive naming every CPU's, to what release-targets.json and
# packaging/linux declare.
#
# What it refuses of the packages, built on a runner of their own CPU:
#   - a file name other than the declared pattern expanded for this version and this machine's RID;
#   - a package not named keypaste, at another version or architecture, or without the glibc floor in its dependencies;
#   - a package with maintainer scripts: removal then takes away exactly the files the package installed;
#   - a /usr/lib/keypaste whose files differ from the staged payload, which verify-linux-appimage.sh holds the
#     AppImage's usr/bin to, so all three packages carry the same bytes;
#   - a /usr/bin/keypaste or /usr/bin/keypaste-app that is not a link to its program in /usr/lib/keypaste, a link handler
#     other than packaging/linux's, or a desktop entry other than the AppImage's less its AppImage line;
#   - a payload whose keypaste reports another version.
#
# What it refuses of the repository archive, with --repository:
#   - a file name other than the declared pattern, or a package given that is not a declared .deb or .rpm of this version;
#   - apt metadata whose binary-<arch>/Packages does not name each .deb at v<version>/ with its SHA-256, names another,
#     or whose Release does not hash every Packages and name exactly the .debs' architectures, and dnf metadata whose
#     primary does not name each .rpm under v<version>/ with its SHA-256, or names another;
#   - sources other than packaging/linux's, or a signature, which only sign-linux-repo.sh writes.
#
# Installing them is install-desktop.yml's job; this reads them as files.
#
# Usage: verify-linux-packages.sh <deb> <rpm> <version> <binary-version> <staged-payload-dir>
#        verify-linux-packages.sh --repository <repository.tar.gz> <version> <deb-or-rpm>...
# Environment: KEYPASTE_RELEASE_DEFINITION  the definition to read (default: release-targets.json)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-$ROOT/release-targets.json}"
readonly ID='com.keypaste.app'

die() { echo "::error::$*" >&2; exit 1; }
jqr() { command jq -r "$@" | tr -d '\r'; }
sha256_of() { sha256sum < "$1" | cut -d' ' -f1; }
# shellcheck source=scripts/lib/linux-repo.sh
. "$ROOT/scripts/lib/linux-repo.sh"

# The declared name of <kind> for <rid> at <version>.
declared() { # declared <kind> <rid> <version>
  # shellcheck disable=SC2016 # jq expands these variables, not bash.
  jqr --arg kind "$1" --arg rid "$2" '[.components.app.targets[] | select(.rid == $rid) | .packages[] | select(.kind == $kind)] | if length == 1 then .[0].pattern else empty end' "$DEFINITION" \
    | sed -e "s/{version}/$3/g" -e "s/{rid}/$2/g"
}

if [ "${1:-}" = --repository ]; then
  [ $# -ge 4 ] || die "usage: verify-linux-packages.sh --repository <repository.tar.gz> <version> <deb-or-rpm>..."
  repository="$2" version="$3"
  shift 3
  [ -f "$repository" ] || die "no file at $repository"
  command -v dpkg-deb >/dev/null 2>&1 || die "no dpkg-deb; the .debs cannot be read"
  want="$(declared repository linux-x64 "$version")"
  [ -n "$want" ] || die "$DEFINITION does not declare exactly one repository package for app/linux-x64"
  [ "$(basename "$repository")" = "$want" ] || die "the repository file is named $(basename "$repository"); the definition names it $want"
  pkgversion="$("$ROOT/scripts/build-linux-packages.sh" --package-version "$version")"

  # Every .deb and .rpm the definition declares for this version, each given exactly once.
  declared_names="$(for rid in $(linux_repo_rids "$DEFINITION"); do declared deb "$rid" "$version"; echo; declared rpm "$rid" "$version"; echo; done | sed '/^$/d' | sort)"
  given_names="$(for file in "$@"; do basename "$file"; done | sort)"
  [ "$declared_names" = "$given_names" ] || die "the packages given are $(echo "$given_names" | tr '\n' ' '), not the declared $(echo "$declared_names" | tr '\n' ' ')"

  work="$(mktemp -d)"
  trap 'rm -rf "$work"' EXIT
  mkdir -p "$work/repository"
  tar -xzf "$repository" -C "$work/repository"
  dists="$work/repository/dists/stable"
  [ -f "$dists/Release" ] || die "the repository archive holds no dists/stable/Release"
  [ ! -e "$dists/InRelease" ] && [ ! -e "$dists/Release.gpg" ] || die "the repository archive carries a signature, which only sign-linux-repo.sh writes"
  grep -qxF 'Suite: stable' "$dists/Release" || die "Release does not name the suite stable"

  arches=''
  rpms=0
  for file in "$@"; do
    [ -f "$file" ] || die "no file at $file"
    case "$file" in
      *.deb)
        arch="$(dpkg-deb -f "$file" Architecture)"
        arches="$arches $arch"
        packages="$dists/main/binary-$arch/Packages"
        [ -f "$packages" ] && [ -f "$packages.gz" ] || die "the repository archive holds no binary-$arch Packages for $(basename "$file")"
        field() { sed -n "s/^$1: //p" "$packages"; }
        [ "$(field Package)" = keypaste ] && [ "$(field Version)" = "$pkgversion-1" ] || die "binary-$arch's Packages does not name keypaste $pkgversion-1"
        [ "$(field Filename)" = "v$version/$(basename "$file")" ] || die "binary-$arch's Packages names $(field Filename), not v$version/$(basename "$file")"
        [ "$(field SHA256)" = "$(sha256_of "$file")" ] || die "binary-$arch's Packages does not carry $(basename "$file")'s SHA-256"
        cmp -s "$packages" <(gzip -dc "$packages.gz") || die "binary-$arch's Packages.gz is not its Packages"
        for index in "main/binary-$arch/Packages" "main/binary-$arch/Packages.gz"; do
          grep -qE "^ $(sha256_of "$dists/$index") +[0-9]+ $index\$" "$dists/Release" || die "Release does not hash $index"
        done ;;
      *.rpm) rpms=$((rpms + 1)) ;;
      *) die "$(basename "$file") is neither a .deb nor an .rpm" ;;
    esac
  done
  # shellcheck disable=SC2086 # each architecture is one word
  arches="$(printf '%s\n' $arches | sort | tr '\n' ' ' | sed 's/ $//')"
  [ "$(find "$dists/main" -mindepth 1 -maxdepth 1 -type d -name 'binary-*' | sed 's|.*/binary-||' | sort | tr '\n' ' ' | sed 's/ $//')" = "$arches" ] \
    || die "dists/stable/main holds indexes for other architectures than the .debs' $arches"
  [ "$(sed -n 's/^Architectures: //p' "$dists/Release")" = "$arches" ] || die "Release does not name exactly the architectures $arches"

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
  [ "$(grep -c '<package type="rpm">' "$work/primary.xml")" = "$rpms" ] || die "primary.xml names other packages than the $rpms .rpm given"
  for file in "$@"; do
    case "$file" in *.rpm) ;; *) continue ;; esac
    grep -qF "<location xml:base=\"https://dl.keypaste.com/v$version/\" href=\"$(basename "$file")\"/>" "$work/primary.xml" \
      || die "primary.xml does not locate $(basename "$file") under https://dl.keypaste.com/v$version/"
    grep -qF ">$(sha256_of "$file")</checksum>" "$work/primary.xml" || die "primary.xml does not carry $(basename "$file")'s SHA-256"
  done
  echo "$(basename "$repository") names $# packages at v$version/ for $arches, unsigned."
  exit 0
fi

# shellcheck source=scripts/lib/rid.sh
. "$ROOT/scripts/lib/rid.sh"
RID="$(host_rid)" || exit 1
readonly RID
read -r deb_arch rpm_arch <<<"$(linux_repo_arches "$RID")"

[ $# -eq 5 ] || die "usage: verify-linux-packages.sh <deb> <rpm> <version> <binary-version> <staged-payload-dir>"
deb="$1" rpm="$2" version="$3" binary_version="$4" payload="$5"
for file in "$deb" "$rpm"; do [ -f "$file" ] || die "no file at $file"; done
[ -d "$payload" ] || die "no staged payload at $payload"
for tool in dpkg-deb rpm rpm2cpio cpio; do command -v "$tool" >/dev/null 2>&1 || die "no $tool; the packages cannot be read"; done

for kind in deb rpm; do
  file="$deb"
  [ "$kind" = deb ] || file="$rpm"
  want="$(declared "$kind" "$RID" "$version")"
  [ -n "$want" ] || die "$DEFINITION does not declare exactly one $kind package for app/$RID"
  [ "$(basename "$file")" = "$want" ] || die "the $kind file is named $(basename "$file"); the definition names it $want"
done

pkgversion="$("$ROOT/scripts/build-linux-packages.sh" --package-version "$version")"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# Package records.
[ "$(dpkg-deb -f "$deb" Package)" = keypaste ] || die "the .deb is not the package keypaste"
[ "$(dpkg-deb -f "$deb" Version)" = "$pkgversion-1" ] || die "the .deb is version $(dpkg-deb -f "$deb" Version), not $pkgversion-1"
[ "$(dpkg-deb -f "$deb" Architecture)" = "$deb_arch" ] || die "the .deb is not for $deb_arch"
case ", $(dpkg-deb -f "$deb" Depends), " in *", libc6 (>= 2.39), "*) ;; *) die "the .deb does not depend on libc6 (>= 2.39)" ;; esac
[ "$(rpm -qp --queryformat '%{NAME} %{VERSION} %{RELEASE} %{ARCH}' "$rpm" 2>/dev/null)" = "keypaste $pkgversion 1 $rpm_arch" ] \
  || die "the .rpm is $(rpm -qp --queryformat '%{NAME} %{VERSION} %{RELEASE} %{ARCH}' "$rpm" 2>/dev/null), not keypaste $pkgversion 1 $rpm_arch"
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

echo "$(basename "$deb") and $(basename "$rpm"): keypaste $pkgversion for $deb_arch, $(listing "$payload" | wc -l | tr -d ' ') payload files byte-identical to the AppImage's, no maintainer scripts."
